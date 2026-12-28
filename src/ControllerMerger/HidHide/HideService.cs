using System.Collections.Frozen;
using ControllerMerger.Core;
using ControllerMerger.Engine;
using ControllerMerger.Services;

namespace ControllerMerger.HidHide;

/// <summary>Unter welcher Geräteinstanz-ID führt Windows einen Controller, und kann er versteckt werden?</summary>
public sealed record PadHideInfo(string? DeviceId, bool CanHide);

/// <summary>Was die Oberfläche über das Verstecken wissen muss (Echtbetrieb: <see cref="HideService"/>).</summary>
public interface IHideSource
{
    HidHideStatus Status { get; }

    /// <summary>Lokalisierungsschlüssel eines Problems, das das Verstecken gerade verhindert (sonst null).</summary>
    string? ProblemKey { get; }

    /// <param name="padId">Siehe <see cref="PadSnapshot.InstanceId"/>.</param>
    PadHideInfo? Get(uint padId);

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst.</summary>
    event Action? Changed;

    /// <summary>Status und Zuordnung der Controller neu prüfen (z. B. nach der Installation von HidHide).</summary>
    void Refresh();
}

/// <summary>
/// Versteckt Controller über HidHide, solange die App läuft (Nutzerentscheidung 1.3).
/// <para>
/// Alles läuft auf EINEM eigenen Worker-Thread: Geräte-IDs auflösen, HidHide-Listen lesen und schreiben.
/// Änderungen werden kurz gesammelt und dann in einer einzigen Sitzung angewendet. Der Input-Thread wird nie berührt.
/// </para>
/// <para>
/// Ein Journal (<c>%LOCALAPPDATA%\K26KControllerMerger\hidhide.json</c>, <see cref="HideJournal"/>) hält fest, was die App
/// selbst in HidHide eingetragen hat – und zwar VOR jedem Schreibzugriff. Nach einem Absturz räumt der nächste Start damit
/// auf; beim Beenden werden genau diese Einträge wieder entfernt. Fremde Einträge bleiben immer unangetastet. Lässt sich das
/// Journal nicht lesen oder schreiben, wird nichts Neues versteckt: Nach einem Absturz bliebe es sonst für immer versteckt.
/// </para>
/// <para>
/// Nebenbei liefert der Worker der Engine die Geräteinstanz-IDs (<see cref="DeviceIds"/>), an denen sie Controller
/// wiedererkennt – auch dann, wenn HidHide gar nicht installiert ist.
/// </para>
/// </summary>
internal sealed class HideService : IHideSource, IDisposable
{
    /// <summary><see cref="ProblemKey"/>, wenn sich das Journal nicht lesen oder schreiben lässt.</summary>
    public const string JournalProblem = "HhProblemJournal";

    private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(1);
    private const int DebounceMs = 150;
    private const int RetryMs = 3000;
    private const int ProblemRetryMs = 10_000;

    /// <summary>
    /// In diesen Abständen wird nach einer Änderung erneut nachgesehen, solange ein XInput-Controller noch nicht zugeordnet
    /// ist: Beim Verbinden blinkt die Spieler-LED kurz, und sein HID-Gerät erscheint manchmal erst Sekunden später. Anfangs
    /// schnell, weil die Engine auf die Zuordnung wartet (siehe <see cref="PhysicalPad.Identifying"/>).
    /// </summary>
    private static readonly int[] FollowUpMs = [500, 1000, 3000, 3000, 3000, 3000];

    private const int TakeoverRetryMs = 500;
    private const int TakeoverMaxMs = 10_000;

    private readonly object _gate = new();
    private readonly object _applyGate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly string _journalPath = Path.Combine(Log.Directory, "hidhide.json");
    private volatile bool _stop;

    /// <summary>null, solange nicht feststeht, was die App in HidHide eingetragen hat (siehe <see cref="LoadJournal"/>).</summary>
    private HideJournal? _journal;

    // Eingänge (unter _gate)
    private EngineSnapshot _snapshot = EngineSnapshot.Initial;
    private bool _padsDirty = true;
    private bool _refresh = true;
    private bool _suspended;
    private IReadOnlyList<string> _userHidden = [];

    // Nur Worker:
    private Dictionary<uint, string?> _resolved = new();
    private HashSet<string> _resolvedSafe = new(Cmp);
    private HashSet<string> _neverBlock = new(Cmp);
    private Dictionary<string, IReadOnlyList<string>> _companions = new(Cmp);
    private int _followUps;
    private int _failures;

    /// <summary>
    /// Aus der letzten Sitzung sind noch Controller versteckt (nach einem Update oder Absturz). Sie bleiben es, bis der
    /// eigene virtuelle Controller bereit ist und alle zugeordnet sind: Wären sie dazwischen kurz sichtbar, würden Spiele
    /// und Steam sie öffnen und bis zu ihrem Neustart behalten.
    /// </summary>
    private bool _takeover;
    private long _takeoverUntil;

    // Ausgänge
    private volatile FrozenDictionary<uint, PadHideInfo> _pads = FrozenDictionary<uint, PadHideInfo>.Empty;
    private volatile FrozenDictionary<uint, string> _deviceIds = FrozenDictionary<uint, string>.Empty;
    private volatile HidHideStatus _status = HidHideStatus.Unknown;
    private volatile string? _problemKey;

    public event Action? Changed;

    public HideService() => _thread = new Thread(Run) { Name = "ControllerMerger.HidHide", IsBackground = true };

    public HidHideStatus Status => _status;
    public string? ProblemKey => _problemKey;
    public PadHideInfo? Get(uint padId) => _pads.GetValueOrDefault(padId);

    /// <summary>Geräteinstanz-IDs aller zugeordneten Controller nach <see cref="PadSnapshot.InstanceId"/>.</summary>
    public FrozenDictionary<uint, string> DeviceIds => _deviceIds;

    public void Start()
    {
        _thread.Start();
        Signal();
    }

    public void UpdatePads(EngineSnapshot snapshot)
    {
        lock (_gate) { _snapshot = snapshot; _padsDirty = true; }
        Signal();
    }

    /// <param name="ids">Siehe <see cref="PadPreferences.IdsToHide"/>.</param>
    public void SetHidden(IReadOnlyList<string> ids)
    {
        lock (_gate)
        {
            // Kommt bei jeder Einstellungsänderung (auch bei jeder Slider-Bewegung) – nur echte Änderungen zählen.
            if (_userHidden.SequenceEqual(ids, Cmp)) return;
            _userHidden = ids;
        }
        Signal();
    }

    /// <summary>
    /// Windows-Sitzung inaktiv (schneller Benutzerwechsel): nichts verstecken, damit Programme des anderen Benutzers
    /// – auch dessen eigene Instanz dieser App – die Controller sehen.
    /// </summary>
    public void SetSuspended(bool suspended)
    {
        lock (_gate)
        {
            if (_suspended == suspended) return;
            _suspended = suspended;
        }
        Signal();
    }

    public void Refresh()
    {
        lock (_gate) _refresh = _padsDirty = true;
        Signal();
    }

    private void Signal()
    {
        // Beim Beenden kann die Engine noch eine letzte Statusänderung melden.
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ Worker

    private void Run()
    {
        while (!_stop)
        {
            bool woken = _wake.WaitOne(NextWaitMs());
            if (_stop) break;
            if (woken) Thread.Sleep(DebounceMs); // schnelle Klickfolgen zu einer Sitzung zusammenfassen
            try
            {
                Reconcile();
                _failures = 0;
            }
            catch (Exception ex)
            {
                Log.Error("HidHide-Abgleich", ex);
                if (++_failures <= FollowUpMs.Length) _followUps = Math.Max(_followUps, 1);
            }
        }
    }

    /// <summary>Belegt oder noch nicht alles zugeordnet: bald wieder. Bekanntes Problem: gelegentlich. Sonst nur bei Änderungen.</summary>
    private int NextWaitMs() =>
        _takeover ? TakeoverRetryMs
        : _followUps > 0 ? FollowUpMs[^_followUps]
        : _status == HidHideStatus.Busy || _problemKey == JournalProblem ? RetryMs
        : _problemKey is not null ? ProblemRetryMs
        : Timeout.Infinite;

    private void Reconcile()
    {
        EngineSnapshot snapshot;
        bool padsDirty, refresh, suspended;
        IReadOnlyList<string> userHidden;
        lock (_gate)
        {
            snapshot = _snapshot;
            padsDirty = _padsDirty;
            refresh = _refresh;
            suspended = _suspended;
            userHidden = _userHidden;
            _padsDirty = false;
            _refresh = false;
        }

        if (_journal is null) LoadJournal(userHidden);

        if (padsDirty || _takeover || _followUps > 0)
        {
            if (padsDirty) _followUps = FollowUpMs.Length;
            else if (!_takeover) _followUps--;
            bool resolved = ResolvePads(snapshot);
            Publish(snapshot); // schon jetzt: Die Engine wartet darauf, das Übrige kann dauern
            // Alles zugeordnet: nach einer Änderung noch genau einmal nachsehen (spät erscheinende HID-Geräte).
            if (resolved) _followUps = padsDirty || _takeover ? 1 : 0;

            if (_takeover && (snapshot.VirtualSlot < 0 || !resolved) && Environment.TickCount64 < _takeoverUntil) return;
            _takeover = false;
        }

        // Ohne Platz für den virtuellen Controller lässt sich kein Xbox-Controller zuordnen. Was schon versteckt ist, bleibt es
        // trotzdem: Wäre es kurz sichtbar, würden Spiele es öffnen und bis zu ihrem Neustart behalten.
        var safe = snapshot.VirtualSlot >= 0 || _journal is null
            ? _resolvedSafe
            : _resolvedSafe.Concat(_journal.Blacklist).ToHashSet(Cmp);
        var desired = HidePlanner.Desired(suspended ? [] : userHidden, safe, _neverBlock, _companions);
        bool needsDriver = desired.Count > 0 || _journal is not { IsEmpty: true } || refresh ||
                           _status == HidHideStatus.Busy || _problemKey is not null ||
                           userHidden.Count > 0 && _status != HidHideStatus.Ready;
        if (needsDriver)
        {
            lock (_applyGate)
            {
                if (_stop) return; // inzwischen beendet und alles zurückgesetzt – nichts mehr neu verstecken
                using var client = HidHideClient.Open(OpenTimeout, out var status);
                if (status == HidHideStatus.Busy && _status != HidHideStatus.Busy)
                    Log.Warn("HidHide ist gerade belegt – neuer Versuch folgt.");
                _status = status;
                // Erst am Ende zuweisen: Die Oberfläche liest den Wert jederzeit und soll beim Nachprüfen nicht flackern.
                _problemKey = client is null ? (status == HidHideStatus.Busy ? "HhProblemBusy" : null)
                    : _journal is null ? JournalProblem
                    : Apply(client, _journal, desired);
            }
        }
        Publish(snapshot);
    }

    /// <summary>
    /// Ordnet jedem verbundenen Controller seine Geräte-ID zu und bestimmt, was nie gesperrt werden darf.
    /// </summary>
    /// <returns>true, wenn jeder XInput-Controller zugeordnet werden konnte.</returns>
    private bool ResolvePads(EngineSnapshot snapshot)
    {
        var resolved = new Dictionary<uint, string?>();
        var never = new HashSet<string>(Cmp);

        List<XusbDevice> xusb = [];
        bool slotKnown = snapshot.VirtualSlot >= 0;
        bool needXusb = slotKnown || snapshot.Pads.Any(p => p.IsXInput) || _journal is { Blacklist.Count: > 0 };
        if (needXusb)
        {
            try { xusb = DeviceResolver.EnumerateXusb(); }
            catch (Exception ex) { Log.Error("XUSB-Aufzählung", ex); }
        }

        // Eigener virtueller Controller: am ViGEmBus UND im Slot unseres virtuellen Controllers.
        // ViGEm-Geräte mit unklarem Slot könnten unserer sein → ebenfalls nie sperren. Ohne eigenen Slot gilt das für alle.
        var self = xusb.Where(d => d.IsViGEm && d.Slot >= 0 && d.Slot == snapshot.VirtualSlot).ToList();
        foreach (var d in xusb.Where(d => d.IsViGEm && (!slotKnown || d.Slot < 0 || d.Slot == snapshot.VirtualSlot)))
        {
            never.Add(d.InstanceId);
            never.UnionWith(d.HidIds);
        }
        // Ohne sicher erkannten eigenen Controller wird kein XInput-Gerät zugeordnet (fail-closed).
        bool xinputReliable = slotKnown && self.Count == 1;

        var bySlot = xusb.Where(d => d.Slot >= 0).GroupBy(d => d.Slot).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var pad in snapshot.Pads)
        {
            string? id = null;
            if (pad.IsXInput)
            {
                if (xinputReliable && pad.XInputSlot >= 0 &&
                    bySlot.TryGetValue(pad.XInputSlot, out var list) && list.Count == 1 &&
                    !never.Contains(list[0].InstanceId))
                    id = list[0].InstanceId;
            }
            else
            {
                try { id = DeviceResolver.InstanceIdFromInterfacePath(pad.DevicePath); }
                catch (Exception ex) { Log.Error("Geräte-ID auflösen", ex); }
            }
            resolved[pad.InstanceId] = id;
        }

        // Zwei Controller mit derselben ID (z. B. mehrere Pads an einem Funkempfänger) → keiner versteckbar.
        foreach (var dup in resolved.Where(kv => kv.Value is not null)
                     .GroupBy(kv => kv.Value!, Cmp).Where(g => g.Count() > 1).ToList())
            foreach (var kv in dup) resolved[kv.Key] = null;

        var companions = new Dictionary<string, IReadOnlyList<string>>(Cmp);
        foreach (var d in xusb) companions[d.InstanceId] = d.HidIds;

        _resolved = resolved;
        _neverBlock = never;
        _companions = companions;
        _resolvedSafe = new HashSet<string>(resolved.Values.OfType<string>(), Cmp);
        return snapshot.Pads.All(p => !p.IsXInput || resolved.GetValueOrDefault(p.InstanceId) is not null);
    }

    /// <summary>Wendet den Soll-Zustand in einer offenen HidHide-Sitzung an (Reihenfolge ist sicherheitsrelevant).</summary>
    /// <returns>Lokalisierungsschlüssel des Problems, das das Verstecken verhindert, sonst null.</returns>
    private string? Apply(HidHideClient client, HideJournal journal, HashSet<string> desired)
    {
        // 1) Was ist zu tun? Verstecken setzt voraus, dass die eigene EXE freigegeben ist (sonst sperrt sich die App selbst
        //    aus) und dass HidHide aktiv ist.
        string? problem = null, unlisted = null;
        if (desired.Count > 0 && (problem = CheckOwnAccess(client, out unlisted)) is not null) desired.Clear();
        bool activate = desired.Count > 0 && !client.GetActive();
        var blacklist = client.GetBlacklist();
        var change = HidePlanner.Apply(blacklist, journal.Blacklist, desired);

        // 2) Im Journal festhalten, bevor HidHide etwas davon erfährt. Geht das nicht, kommt nichts Neues dazu.
        var planned = new HideJournal
        {
            Blacklist = [.. journal.Blacklist.Union(change.Added, Cmp)],
            Whitelist = unlisted is null ? journal.Whitelist : [.. journal.Whitelist.Union([unlisted], Cmp)],
            WeActivated = journal.WeActivated || activate,
        };
        if (planned.SameAs(journal) || SaveJournal(planned)) journal = planned;
        else
        {
            problem = JournalProblem;
            if (unlisted is not null) desired.Clear(); // was schon versteckt ist, könnte die App selbst nicht mehr lesen
            else desired.IntersectWith(journal.Blacklist);
            unlisted = null;
            activate = false;
            change = HidePlanner.Apply(blacklist, journal.Blacklist, desired);
        }

        // 3) Erst freigeben und aktivieren, dann sperren.
        if (unlisted is not null)
        {
            client.SetWhitelist([.. client.GetWhitelist(), unlisted]);
            Log.Info($"HidHide: App freigegeben ({unlisted}).");
        }
        if (activate)
        {
            client.SetActive(true);
            Log.Info("HidHide: Verstecken aktiviert.");
        }
        if (change.HasChanges)
        {
            client.SetBlacklist(change.NewList);
            foreach (var id in change.Added) Log.Info($"HidHide: versteckt {id}");
            foreach (var id in change.Removed) Log.Info($"HidHide: wieder sichtbar {id}");
        }

        // 4) Nichts mehr von uns versteckt → eigene Freigabe und Aktivierung zurücknehmen.
        var result = new HideJournal { Blacklist = [.. change.NewOwned], Whitelist = journal.Whitelist, WeActivated = journal.WeActivated };
        if (desired.Count == 0 && change.NewOwned.Count == 0)
        {
            if (journal.WeActivated)
            {
                client.SetActive(false);
                Log.Info("HidHide: Verstecken wieder deaktiviert.");
            }
            if (journal.Whitelist.Count > 0)
            {
                var whitelist = client.GetWhitelist();
                if (whitelist.RemoveAll(p => journal.Whitelist.Contains(p, Cmp)) > 0) client.SetWhitelist(whitelist);
            }
            result = new();
        }
        if (!result.SameAs(journal)) SaveJournal(result);
        return problem;
    }

    /// <summary>Kann die App versteckte Controller selbst noch lesen? Dazu muss ihre EXE in HidHide freigegeben sein.</summary>
    /// <param name="unlisted">Der Programmpfad, falls er dafür noch einzutragen ist.</param>
    /// <returns>Lokalisierungsschlüssel des Problems, sonst null.</returns>
    private string? CheckOwnAccess(HidHideClient client, out string? unlisted)
    {
        unlisted = null;
        if (OwnPath() is not { } path) return Problem("HhProblemPath", "Programmpfad lässt sich nicht freigeben (z. B. Netzlaufwerk)");

        bool listed = client.GetWhitelist().Contains(path, Cmp);
        if (client.GetInverse())
            return listed ? Problem("HhProblemBlocked", "Die App steht in der (invertierten) Sperrliste für Programme") : null;
        if (!listed) unlisted = path;
        return null;

        string Problem(string key, string reason)
        {
            if (_problemKey != key) Log.Warn($"HidHide: {reason} – nichts wird versteckt.");
            return key;
        }
    }

    /// <summary>Eigener Programmpfad, wie HidHide ihn schreibt; null, wenn es dafür keinen gibt (Netzlaufwerk).</summary>
    private static string? OwnPath() => Environment.ProcessPath is { } exe ? HidHideClient.ToDosDevicePath(exe) : null;

    private void Publish(EngineSnapshot snapshot)
    {
        bool usable = _status == HidHideStatus.Ready && _problemKey is null;
        // Lässt sich das Journal nicht schreiben, kommt nichts Neues dazu. Schon Verstecktes bleibt es und lässt sich wieder zeigen.
        var stillHidden = _status == HidHideStatus.Ready && _problemKey == JournalProblem ? _journal?.Blacklist : null;
        _pads = snapshot.Pads.ToFrozenDictionary(p => p.InstanceId, p =>
        {
            var id = _resolved.GetValueOrDefault(p.InstanceId);
            return new PadHideInfo(id, id is not null && (usable || stillHidden?.Contains(id, Cmp) == true));
        });
        _deviceIds = _resolved.Where(r => r.Value is not null).ToFrozenDictionary(r => r.Key, r => r.Value!);
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Error("HidHide-Changed-Handler", ex); }
    }

    // ------------------------------------------------------------------ Beenden

    private void StopWorker()
    {
        _stop = true;
        Signal();
        if (_thread.IsAlive) _thread.Join(1500);
    }

    /// <summary>
    /// Beenden für ein Update: Versteckte Controller bleiben versteckt, die neue Version übernimmt sie über das Journal
    /// (siehe <see cref="_takeover"/>).
    /// </summary>
    public void HandOver() => StopWorker();

    /// <summary>
    /// Macht alle von der App versteckten Controller wieder sichtbar (Beenden, Abmelden, Herunterfahren).
    /// Zeitlich begrenzt; was nicht klappt, räumt der nächste Start über das Journal auf.
    /// </summary>
    public void RestoreAll()
    {
        StopWorker();
        try
        {
            lock (_applyGate)
            {
                // Nicht gelesen: Die App hat noch nichts versteckt, und was von früher stammt, räumt der nächste Start auf.
                if (_journal is null or { IsEmpty: true }) return;
                using var client = HidHideClient.Open(TimeSpan.FromSeconds(1.5), out _);
                if (client is null)
                {
                    Log.Warn("HidHide beim Beenden nicht erreichbar – Aufräumen beim nächsten Start.");
                    return;
                }
                Apply(client, _journal, []);
            }
        }
        catch (Exception ex) { Log.Error("HidHide beim Beenden zurücksetzen", ex); }
    }

    public void Dispose()
    {
        RestoreAll();
        _wake.Dispose();
    }

    // ------------------------------------------------------------------ Journal

    /// <summary>
    /// Stellt fest, was die App in der letzten Sitzung eingetragen hat. Gelingt das nicht, bleibt <see cref="_journal"/> null,
    /// und der nächste Durchgang versucht es wieder.
    /// </summary>
    private void LoadJournal(IReadOnlyList<string> userHidden)
    {
        HideJournal journal;
        try { journal = HideJournal.Load(_journalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_problemKey != JournalProblem) Log.Error("HidHide-Journal lesen – bis das gelingt, wird nichts versteckt", ex);
            return;
        }

        if (journal.IsDamaged)
        {
            using var client = HidHideClient.Open(OpenTimeout, out var status);
            if (client is null && status != HidHideStatus.NotInstalled) return;
            if (client is not null)
                journal = HideJournal.Recover(client.GetBlacklist(), client.GetWhitelist(), client.GetActive(), userHidden, OwnPath());
            Log.Warn($"HidHide-Journal war beschädigt (Kopie: {_journalPath}.bad) – aus HidHide und den Einstellungen neu aufgebaut.");
            if (!SaveJournal(journal)) return;
        }
        _journal = journal;
        if (journal.IsEmpty) return;
        Log.Info($"HidHide: Einträge aus letzter Sitzung gefunden ({journal.Blacklist.Count} Geräte) – werden übernommen.");
        _takeover = journal.Blacklist.Count > 0;
        _takeoverUntil = Environment.TickCount64 + TakeoverMaxMs;
    }

    private bool SaveJournal(HideJournal journal)
    {
        try { journal.Save(_journalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_problemKey != JournalProblem) Log.Error("HidHide-Journal schreiben", ex);
            return false;
        }
        _journal = journal;
        return true;
    }
}
