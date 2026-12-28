using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ControllerMerger.Core;
using ControllerMerger.Interop;
using ControllerMerger.Services;
using Nefarius.ViGEm.Client.Exceptions;

namespace ControllerMerger.Engine;

/// <summary>
/// Die Merge-Engine. Läuft komplett auf EINEM dedizierten Thread:
/// <list type="number">
/// <item>ViGEm-Pad verbinden, dann dessen XInput-Slot ermitteln (Schutz vor Feedback-Loop).</item>
/// <item>SDL3 nur mit Gamepad-Subsystem starten; RawInput/WGI/HIDAPI-Xbox aus, damit Xbox-Pads
///       über das XInput-Backend laufen und der eigene Slot sicher erkennbar ist.</item>
/// <item>Pro Tick (1–8 ms, hochauflösender Waitable Timer, MMCSS "Games"): Hotplug-Events,
///       Zustände lesen, mergen, Report nur bei Änderung senden, Rumble weiterreichen.</item>
/// </list>
/// Der Hot-Path ist allokationsfrei. Die UI liest nur unveränderliche <see cref="EngineSnapshot"/>s.
/// </summary>
public sealed class InputService : IDisposable
{
    private const int MaxPads = 16;
    private const long SnapshotIntervalMs = 100;
    private const long PowerIntervalMs = 2000;
    private const long RumbleRefreshMs = 1000;
    private const long ReconnectIntervalMs = 2000;
    private const long SlotProbeIntervalMs = 100;
    /// <summary>Windows kann XInput-Slots neu vergeben, etwa nach dem Aufwachen aus dem Energiesparmodus.</summary>
    private const long SlotRecheckIntervalMs = 1000;
    private const long ErrorLogIntervalMs = 10_000;
    /// <summary>Solange die Windows-Sitzung inaktiv ist, genügt ein sehr langsamer Takt (nur Hotplug-Events).</summary>
    private const int SuspendedIntervalMs = 100;
    /// <summary>Spätestens alle 500 ms den Zustand erneut senden (hält den Report frisch, kostet fast nichts).</summary>
    private const long KeepAliveMs = 500;
    /// <summary>
    /// So lange werden Eingaben eines neuen Controllers höchstens zurückgehalten, bis feststeht, ob er pausiert ist. Sonst
    /// würde ein pausierter Xbox-Controller nach jedem Verbinden kurz mitsteuern.
    /// </summary>
    private const long IdentifyMs = 2000;
    /// <summary>Meldet Windows so lange "kein Slot", sind wirklich alle belegt.</summary>
    private const long NoSlotMs = 1000;

    private readonly Thread _thread;
    private volatile bool _stop;

    // Von der UI gesetzte Konfiguration – immer als ganze, unveränderliche Objekte ersetzt.
    private volatile MergeOptions _merge = MergeOptions.Default;
    private volatile int _intervalMs = 4;
    private volatile bool _rumbleEnabled = true;
    private volatile bool _suspended;
    private volatile string[] _pausedEntries = [];
    private volatile FrozenDictionary<uint, string> _deviceIds = FrozenDictionary<uint, string>.Empty;

    // Rumble-Mailbox: Treiber-Thread schreibt, Input-Thread liest. (large << 8 | small) + Sequenznummer.
    private int _rumbleValue;
    private int _rumbleSeq;

    private volatile EngineSnapshot _snapshot = EngineSnapshot.Initial;
    private string _lastSignature = "";

    // Nur vom Input-Thread benutzt:
    private readonly List<PhysicalPad> _pads = new(MaxPads);
    private readonly GamepadState[] _scratch = new GamepadState[MaxPads];
    private readonly VirtualPad _virtual = new();
    private EngineState _state = EngineState.Starting;
    private string? _message;
    private string _sdlVersion = "–";
    private bool _sdlReady;
    /// <summary>Gesetzt, wenn SDL nicht starten konnte. Dieser Fehler bleibt, auch wenn der virtuelle Controller neu verbindet.</summary>
    private string? _sdlError;
    private int _virtualSlot = -1;
    private long _noSlotSince = -1;
    // Stand, zu dem "Paused" zuletzt berechnet wurde, und wann es ohne neue Daten wieder nötig ist.
    private string[]? _seenPausedEntries;
    private FrozenDictionary<uint, string>? _seenDeviceIds;
    private long _nextPausedUpdate;
    private GamepadState _lastSent;
    private GamepadState _lastOutput;
    private bool _forceSend = true;

    /// <summary>Wird (auf dem Input-Thread!) ausgelöst, wenn sich der für Tray/Popup relevante Status ändert.</summary>
    public event Action<EngineSnapshot>? StatusChanged;

    public InputService()
    {
        _thread = new Thread(Run)
        {
            Name = "ControllerMerger.Input",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _virtual.RumbleReceived += (large, small) =>
        {
            Volatile.Write(ref _rumbleValue, large << 8 | small);
            Interlocked.Increment(ref _rumbleSeq);
        };
    }

    public EngineSnapshot Snapshot => _snapshot;

    public void Start() => _thread.Start();

    /// <summary>Übernimmt Einstellungen threadsicher; wirkt ab dem nächsten Tick.</summary>
    public void ApplySettings(AppSettings s)
    {
        _merge = s.ToMergeOptions();
        _intervalMs = s.PollingIntervalMs;
        _rumbleEnabled = s.RumbleEnabled;
        _pausedEntries = [.. s.DisabledDevices];
        Interlocked.Increment(ref _rumbleSeq); // Rumble ggf. sofort stoppen/anwenden
    }

    /// <summary>
    /// Geräteinstanz-IDs der verbundenen Controller (nach <see cref="PadSnapshot.InstanceId"/>). Sie zu ermitteln dauert zu
    /// lange für den Input-Thread, das übernimmt der HidHide-Worker. Threadsicher.
    /// </summary>
    public void SetDeviceIds(FrozenDictionary<uint, string> ids) => _deviceIds = ids;

    /// <summary>
    /// Pausiert die Engine, solange die Windows-Sitzung inaktiv ist (schneller Benutzerwechsel): Der virtuelle Controller
    /// wird entfernt und danach neu verbunden. Sonst würden zwei Instanzen in zwei Sitzungen den virtuellen Controller
    /// der jeweils anderen einlesen – gedrückte Tasten blieben hängen.
    /// </summary>
    public void SetSuspended(bool suspended) => _suspended = suspended;

    // ------------------------------------------------------------------ Thread

    private void Run()
    {
        nint mmcss = 0;
        nint timer = 0;
        try
        {
            uint taskIndex = 0;
            mmcss = Native.AvSetMmThreadCharacteristics("Games", ref taskIndex);
            timer = Native.CreateWaitableTimerEx(0, 0, Native.CreateWaitableTimerHighResolution, Native.TimerAllAccess);
            if (timer == 0) Log.Warn("Hochauflösender Timer nicht verfügbar – Fallback auf Thread.Sleep.");

            var clock = Stopwatch.StartNew();
            ConnectVirtual(clock);
            InitSdl();

            long freq = Stopwatch.Frequency;
            long next = clock.ElapsedTicks;
            long lastSnapshot = 0, lastPower = 0, lastRumble = 0, lastReconnect = 0, lastSlotProbe = 0, lastSend = 0;
            int ticks = 0, seenRumbleSeq = -1;
            long rateWindowStart = clock.ElapsedTicks;
            double rate = 0;
            bool rateLogged = false, wasSuspended = false;
            long lastErrorLog = -ErrorLogIntervalMs;
            int suppressedErrors = 0;

            while (!_stop)
            {
                long nowMs = clock.ElapsedMilliseconds;
                bool suspended = _suspended;

                try
                {
                    // 0) Windows-Sitzung wurde inaktiv oder wieder aktiv.
                    if (suspended != wasSuspended)
                    {
                        wasSuspended = suspended;
                        if (suspended) Suspend();
                        else lastReconnect = nowMs - ReconnectIntervalMs; // sofort neu verbinden
                    }

                    // 1) Kein virtueller Controller, weil der Treiber fehlt oder alle Xbox-Plätze belegt sind? → regelmäßig neu versuchen.
                    if (!suspended && !_virtual.IsConnected && nowMs - lastReconnect >= ReconnectIntervalMs)
                    {
                        lastReconnect = nowMs;
                        if (_state != EngineState.NoFreeSlot || Native.HasFreeXInputSlot()) ConnectVirtual(clock);
                    }

                    // 2) XInput-Slot des virtuellen Pads nachladen, solange er unbekannt ist, und regelmäßig nachprüfen.
                    //    Eine Änderung unbemerkt zu lassen hieße, die eigene Ausgabe wieder einzulesen.
                    if (_virtual.IsConnected &&
                        nowMs - lastSlotProbe >= (_virtualSlot < 0 ? SlotProbeIntervalMs : SlotRecheckIntervalMs))
                    {
                        lastSlotProbe = nowMs;
                        CheckVirtualSlot(nowMs);
                    }

                    if (_sdlReady)
                    {
                        // 3) SDL aktualisieren + Hotplug.
                        Sdl.SDL_UpdateGamepads();
                        PumpEvents();
                        UpdatePaused();
                    }

                    if (_sdlReady && !suspended)
                    {
                        // 4) Lesen + Mergen.
                        int count = 0;
                        foreach (var pad in _pads)
                        {
                            if (pad.IsSelf || pad.Paused || pad.Identifying || count >= MaxPads) continue;
                            _scratch[count++] = pad.Read();
                        }

                        var output = MergeEngine.Merge(_scratch.AsSpan(0, count), _merge);
                        _lastOutput = output;

                        // 5) Senden – nur bei Änderung oder als seltenes Keep-Alive.
                        if (_virtual.IsConnected && (_forceSend || output != _lastSent || nowMs - lastSend >= KeepAliveMs))
                        {
                            try
                            {
                                _virtual.Submit(output);
                                _lastSent = output;
                                _forceSend = false;
                                lastSend = nowMs;
                            }
                            catch (Exception ex)
                            {
                                OnVirtualLost(ex);
                            }
                        }

                        // 6) Rumble weiterleiten (bei Änderung sofort, sonst periodisch auffrischen).
                        int seq = Volatile.Read(ref _rumbleSeq);
                        int value = Volatile.Read(ref _rumbleValue);
                        if (seq != seenRumbleSeq || (value != 0 && nowMs - lastRumble >= RumbleRefreshMs))
                        {
                            seenRumbleSeq = seq;
                            lastRumble = nowMs;
                            ApplyRumble(_rumbleEnabled ? value : 0);
                        }

                        // 7) Akkustände selten abfragen.
                        if (nowMs - lastPower >= PowerIntervalMs)
                        {
                            lastPower = nowMs;
                            foreach (var pad in _pads) pad.RefreshPower();
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Ein fehlerhafter Tick darf die Engine nie beenden – und ein dauerhafter Fehler nicht das Log fluten.
                    if (nowMs - lastErrorLog >= ErrorLogIntervalMs)
                    {
                        Log.Error(suppressedErrors > 0 ? $"Fehler im Input-Tick (dazu {suppressedErrors} weitere)" : "Fehler im Input-Tick", ex);
                        lastErrorLog = nowMs;
                        suppressedErrors = 0;
                    }
                    else suppressedErrors++;
                }

                // 8) Messung + Snapshot für die UI.
                ticks++;
                long nowTicks = clock.ElapsedTicks;
                if (nowTicks - rateWindowStart >= freq)
                {
                    rate = ticks * (double)freq / (nowTicks - rateWindowStart);
                    ticks = 0;
                    rateWindowStart = nowTicks;
                    if (!rateLogged && nowMs > 3000)
                    {
                        rateLogged = true;
                        Log.Info($"Abfragerate: {rate:0} Hz (Intervall {_intervalMs} ms, {(timer != 0 ? "High-Res-Timer" : "Sleep")}).");
                    }
                }
                if (nowMs - lastSnapshot >= SnapshotIntervalMs)
                {
                    lastSnapshot = nowMs;
                    PublishSnapshot(rate);
                }

                // 9) Bis zum nächsten Tick warten (driftfrei über absolute Deadline).
                long period = (suspended ? SuspendedIntervalMs : _intervalMs) * freq / 1000;
                next += period;
                long remaining = next - clock.ElapsedTicks;
                if (remaining <= 0)
                {
                    if (-remaining > period * 4) next = clock.ElapsedTicks; // weit hinterher → neu synchronisieren
                    continue;
                }
                Wait(timer, remaining, freq);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Input-Thread beendet", ex);
            _state = EngineState.Error;
            _message = ex.Message;
            PublishSnapshot(0);
        }
        finally
        {
            Shutdown();
            if (timer != 0) Native.CloseHandle(timer);
            if (mmcss != 0) Native.AvRevertMmThreadCharacteristics(mmcss);
        }
    }

    private static void Wait(nint timer, long remainingTicks, long freq)
    {
        if (timer != 0)
        {
            long due = -(remainingTicks * 10_000_000 / freq); // negativ = relativ, 100-ns-Einheiten
            if (Native.SetWaitableTimer(timer, due, 0, 0, 0, false))
            {
                Native.WaitForSingleObject(timer, Native.Infinite);
                return;
            }
        }
        Thread.Sleep(Math.Max(1, (int)(remainingTicks * 1000 / freq)));
    }

    // ------------------------------------------------------------------ Virtueller Controller

    private void ConnectVirtual(Stopwatch clock)
    {
        try
        {
            _virtual.Connect();
            _forceSend = true;
            Log.Info("Virtueller Xbox-360-Controller verbunden.");

            // Der Slot wird von Windows asynchron vergeben – kurz darauf warten (max. ~1 s), Rest im Tick.
            long until = clock.ElapsedMilliseconds + 1000;
            int slot;
            while ((slot = _virtual.TryGetUserIndex()) < 0 && clock.ElapsedMilliseconds < until && !_stop)
                Thread.Sleep(20);
            _state = _sdlError is null ? EngineState.Running : EngineState.Error;
            _message = _sdlError;
            if (slot >= 0) UpdateVirtualSlot(slot);
            else if (slot == VirtualPad.NoFreeSlot) SetNoFreeSlot();
        }
        catch (VigemBusNotFoundException)
        {
            SetDriverMissing("ViGEmBus wurde nicht gefunden.");
        }
        catch (VigemBusVersionMismatchException)
        {
            SetDriverMissing("Die installierte ViGEmBus-Version ist nicht kompatibel.");
        }
        catch (VigemBusAccessFailedException)
        {
            SetDriverMissing("Kein Zugriff auf ViGEmBus (Treiber beschädigt oder blockiert).");
        }
        catch (Exception ex)
        {
            Log.Error("Virtueller Controller konnte nicht verbunden werden", ex);
            SetDriverMissing("Virtueller Controller konnte nicht erstellt werden: " + ex.Message);
        }
    }

    private void Suspend()
    {
        DisconnectVirtual();
        ApplyRumble(0);
        _lastOutput = GamepadState.Neutral;
        if (_sdlError is null)
        {
            _state = EngineState.Starting;
            _message = null;
        }
        Log.Info("Windows-Sitzung inaktiv – virtueller Controller entfernt, bis sie wieder aktiv ist.");
    }

    private void SetDriverMissing(string message)
    {
        // Der Neuversuch läuft alle 2 s – nur Änderungen protokollieren.
        if (_state != EngineState.DriverMissing || _message != message) Log.Warn(message);
        DisconnectVirtual();
        _state = EngineState.DriverMissing;
        _message = message;
    }

    private void DisconnectVirtual()
    {
        _virtual.Dispose();
        UpdateVirtualSlot(-1);
        _noSlotSince = -1;
        // Das Spiel kann die Vibration jetzt nicht mehr abschalten – sonst brummen die Controller endlos weiter.
        Volatile.Write(ref _rumbleValue, 0);
        Interlocked.Increment(ref _rumbleSeq);
    }

    private void OnVirtualLost(Exception ex)
    {
        Log.Error("Verbindung zum virtuellen Controller verloren", ex);
        SetDriverMissing("Verbindung zu ViGEmBus verloren – neuer Versuch läuft …");
    }

    private void CheckVirtualSlot(long nowMs)
    {
        int slot = _virtual.TryGetUserIndex();
        if (slot != VirtualPad.NoFreeSlot)
        {
            _noSlotSince = -1;
            if (slot >= 0) UpdateVirtualSlot(slot);
        }
        else if (_noSlotSince < 0) _noSlotSince = nowMs; // kann beim Neuverteilen der Slots kurz vorkommen
        else if (nowMs - _noSlotSince >= NoSlotMs) SetNoFreeSlot();
    }

    /// <summary>
    /// Der virtuelle Controller wird entfernt, bis ein Platz frei ist. Bliebe er verbunden, bekäme er den nächsten freien Platz
    /// zwar von selbst, aber ViGEm meldet das nicht: Der eigene Slot bliebe unbekannt.
    /// </summary>
    private void SetNoFreeSlot()
    {
        if (_state != EngineState.Running) return;
        Log.Warn("Alle vier Xbox-Plätze von Windows sind belegt – der virtuelle Controller wartet auf einen freien.");
        DisconnectVirtual();
        _state = EngineState.NoFreeSlot;
    }

    private void UpdateVirtualSlot(int slot)
    {
        if (slot == _virtualSlot) return;
        _virtualSlot = slot;
        if (slot >= 0) Log.Info($"Virtueller Controller belegt XInput-Slot {slot + 1}.");
        foreach (var pad in _pads)
        {
            pad.IsSelf = IsSelf(pad);
            // Xbox-Controller lassen sich erst zuordnen, wenn der eigene Slot bekannt ist – ihre Wartezeit beginnt also jetzt.
            if (pad.IsXInput && slot >= 0) pad.IdentifyUntil = Environment.TickCount64 + IdentifyMs;
        }
        _nextPausedUpdate = 0;
    }

    /// <summary>
    /// Feedback-Loop-Schutz: Ein XInput-Pad im Slot des virtuellen Controllers ist der virtuelle Controller.
    /// Solange der Slot unbekannt ist, bleiben ALLE XInput-Pads in Quarantäne (lieber kurz ignorieren als loopen).
    /// </summary>
    private bool IsSelf(PhysicalPad pad) => pad.IsXInput && (_virtualSlot < 0 || pad.XInputSlot == _virtualSlot);

    // ------------------------------------------------------------------ SDL

    private unsafe void InitSdl()
    {
        try
        {
            // SDL lädt diese DLLs nur über den Dateinamen, und dann sucht Windows zuerst neben der EXE. Dort liegt gern einmal
            // eine XInput1_4.dll, die Controller umbelegt. Sind die von Windows schon geladen, nimmt SDL sie.
            foreach (var dll in (string[])["XInput1_4.dll", "hid.dll"])
                NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, dll), out _);

            Sdl.SDL_SetHint(Sdl.HintJoystickRawInput, "0");
            Sdl.SDL_SetHint(Sdl.HintJoystickWgi, "0");
            Sdl.SDL_SetHint(Sdl.HintJoystickHidapiXbox, "0");
            Sdl.SDL_SetHint(Sdl.HintXInputEnabled, "1");
            Sdl.SDL_SetHint(Sdl.HintJoystickAllowBackgroundEvents, "1");
            Sdl.SDL_SetHint(Sdl.HintCombineJoyCons, "1");

            if (!Sdl.SDL_Init(Sdl.InitGamepad))
            {
                SetSdlError(UI.Loc.F("EngSdlFailed", Sdl.LastError));
                return;
            }

            // Hochfrequente Zustands-Events abschalten – wir lesen Zustände direkt. Hotplug bleibt aktiv.
            foreach (uint t in (uint[])[0x600, 0x601, 0x602, 0x603, 0x604, 0x607, Sdl.EventJoystickUpdateComplete,
                         Sdl.EventGamepadAxisMotion, Sdl.EventGamepadButtonDown, Sdl.EventGamepadButtonUp,
                         Sdl.EventGamepadTouchpadDown, 0x657, 0x658, 0x659, Sdl.EventGamepadUpdateComplete])
                Sdl.SDL_SetEventEnabled(t, false);

            _sdlVersion = Sdl.VersionString;
            _sdlReady = true;
            Log.Info($"SDL {_sdlVersion} gestartet.");

            int count = 0;
            uint* ids = Sdl.SDL_GetGamepads(&count);
            if (ids != null)
            {
                for (int i = 0; i < count; i++) AddPad(ids[i]);
                Sdl.SDL_free(ids);
            }
        }
        catch (DllNotFoundException ex)
        {
            SetSdlError(UI.Loc.T("EngSdlMissing"), ex);
        }
    }

    private void SetSdlError(string message, Exception? ex = null)
    {
        Log.Error(message, ex);
        _sdlError = _message = message;
        _state = EngineState.Error;
    }

    private unsafe void PumpEvents()
    {
        Sdl.SDL_PumpEvents();
        Sdl.Event ev;
        while (Sdl.SDL_PollEvent(&ev))
        {
            switch (ev.Type)
            {
                case Sdl.EventGamepadAdded: AddPad(ev.Which); break;
                case Sdl.EventGamepadRemoved: RemovePad(ev.Which); break;
            }
        }
    }

    private void AddPad(uint id)
    {
        foreach (var p in _pads) if (p.InstanceId == id) return;
        if (_pads.Count >= MaxPads) return;

        var pad = PhysicalPad.Open(id, Environment.TickCount64 + IdentifyMs);
        if (pad is null) return;
        // Baugleiche Controller melden manchmal dieselbe Seriennummer oder Adresse → über den Gerätepfad bzw. die
        // Geräteinstanz-ID unterscheiden, sonst teilen sie sich die Schalter "Mitsteuern" und "Verstecken".
        if (_pads.Exists(p => p.Key == pad.Key)) pad.Key += "|" + (pad.DevicePath ?? id.ToString());
        if (_pads.Exists(p => p.Address == pad.Address)) pad.Address = null;
        pad.IsSelf = IsSelf(pad);
        _pads.Add(pad);
        _nextPausedUpdate = 0;
        Interlocked.Increment(ref _rumbleSeq); // laufendes Rumble sofort auch auf das neue Pad geben
        Log.Info($"Controller verbunden: {pad.RawName} ({pad.Kind}, {pad.Connection}, XInput={pad.IsXInput}/{pad.XInputSlot}, self={pad.IsSelf})");
    }

    private void RemovePad(uint id)
    {
        for (int i = 0; i < _pads.Count; i++)
        {
            if (_pads[i].InstanceId != id) continue;
            var pad = _pads[i];
            _pads.RemoveAt(i);
            pad.Close();
            Log.Info($"Controller getrennt: {pad.RawName}");
            return;
        }
    }

    /// <summary>
    /// Bestimmt, welche Controller nicht mitsteuern – nur, wenn sich dafür etwas geändert hat, denn der Takt soll keinen
    /// Speicher anfordern.
    /// </summary>
    private void UpdatePaused()
    {
        var entries = _pausedEntries;
        var ids = _deviceIds;
        long now = Environment.TickCount64;
        if (ReferenceEquals(entries, _seenPausedEntries) && ReferenceEquals(ids, _seenDeviceIds) && now < _nextPausedUpdate) return;
        _seenPausedEntries = entries;
        _seenDeviceIds = ids;
        _nextPausedUpdate = long.MaxValue;
        foreach (var pad in _pads)
        {
            pad.DeviceId = ids.GetValueOrDefault(pad.InstanceId);
            var identity = pad.Identity;
            pad.Paused = identity.IsIn(entries);
            pad.Identifying = !pad.Paused && now < pad.IdentifyUntil && identity.MayBeIn(entries);
            if (pad.Identifying) _nextPausedUpdate = Math.Min(_nextPausedUpdate, pad.IdentifyUntil);
        }
        Interlocked.Increment(ref _rumbleSeq); // laufendes Rumble sofort nur noch auf die richtigen Controller geben
    }

    private void ApplyRumble(int value)
    {
        byte large = (byte)(value >> 8), small = (byte)value;
        foreach (var pad in _pads)
        {
            if (pad.IsSelf) continue; // niemals an den eigenen virtuellen Controller zurückgeben
            bool active = !pad.Paused && !pad.Identifying;
            pad.Rumble(active ? large : (byte)0, active ? small : (byte)0);
        }
    }

    // ------------------------------------------------------------------ Snapshot

    private void PublishSnapshot(double rate)
    {
        var pads = new List<PadSnapshot>(_pads.Count);
        foreach (var p in _pads)
            if (!p.IsSelf) pads.Add(p.ToSnapshot());

        var state = _state == EngineState.Starting && _virtual.IsConnected && _sdlReady ? EngineState.Running : _state;
        var snap = new EngineSnapshot(state, _virtualSlot, pads, Math.Round(rate), _intervalMs, _sdlVersion, _message, _lastOutput);
        _snapshot = snap;

        var sig = snap.StatusSignature;
        if (sig != _lastSignature)
        {
            _lastSignature = sig;
            try { StatusChanged?.Invoke(snap); }
            catch (Exception ex) { Log.Error("StatusChanged-Handler", ex); }
        }
    }

    private void Shutdown()
    {
        try
        {
            ApplyRumble(0);
            foreach (var pad in _pads) pad.Close();
            _pads.Clear();
            if (_sdlReady) Sdl.SDL_Quit();
        }
        catch (Exception ex) { Log.Error("SDL-Shutdown", ex); }
        _virtual.Dispose();
        _state = EngineState.Stopped;
    }

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive && !_thread.Join(2000))
            Log.Warn("Input-Thread hat nicht rechtzeitig beendet.");
    }
}
