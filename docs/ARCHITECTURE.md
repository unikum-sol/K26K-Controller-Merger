# Architecture

## Overview

```
┌──────────────────────────── K26KControllerMerger.exe (WPF, .NET 10) ───────────────────────┐
│                                                                                            │
│  UI thread                                    Input thread (MMCSS "Games", 1–8 ms)         │
│  ─────────                                    ────────────────────────────────────         │
│  App ─ TrayController (Hardcodet)             InputService                                 │
│   │     ├ right-click → StatusPopup            ├ VirtualPad ──► ViGEmBus (Xbox 360)        │
│   │     └ double-click → SettingsWindow        │     ▲ rumble callback (driver thread)     │
│   ├ SetupWindow (ViGEmBus wizard)              │     └─► atomic mailbox                    │
│   ├ MainViewModel ◄── EngineSnapshot (10 Hz) ──┤                                           │
│   ├ Loc (DE/EN, live switching)                │                                           │
│   ├ HideService (own worker) ──► HidHide       │                                           │
│   ├ UpdateService ──► GitHub releases          │                                           │
│   └ SettingsStore ── MergeOptions (atomic) ───►├ SDL3 (custom P/Invoke layer)              │
│                                                │   XInput · HIDAPI (PS4/PS5/Switch) · DInput│
│                                                └ MergeEngine (ControllerMerger.Core)        │
└────────────────────────────────────────────────────────────────────────────────────────────┘
```

## Projects

| Project | Contents | Dependencies |
|---|---|---|
| `src/ControllerMerger.Core` | `GamepadState`, `MergeEngine` (OR, max deflection, dead zone, SOCD, inversion), `AppSettings` (JSON, source generator), `HidePlanner` (pure HidHide reconciliation rules), `Updates` (version comparison, release parsing, schedule, file check, EXE swap) | none |
| `src/ControllerMerger` | WPF app: engine, SDL interop, ViGEm, HidHide, updates, tray, windows, setup, design system, localization | Core, Nefarius.ViGEm.Client, Hardcodet.NotifyIcon.Wpf, SDL3.dll |
| `tests/ControllerMerger.Tests` | xUnit tests for merge logic, settings, hide reconciliation and updates | Core |

## Data flow per tick

1. `SDL_UpdateGamepads` + `SDL_PumpEvents`: hot-plug events (`GAMEPAD_ADDED/REMOVED`) open or close devices. High-frequency state events are disabled; states are read directly.
2. For every active, non-paused pad that is **not** our own virtual controller, `PhysicalPad.Read()` converts SDL's representation (positional buttons, Y pointing down) to XInput format (Y pointing up, triggers 0–255).
3. `MergeEngine.Merge(span, options)`: dead zone per input, then buttons OR, triggers max, sticks largest deflection (per stick or per axis), D-pad with SOCD cleaning, and finally inversion.
4. A report is sent to ViGEm **only when it changes** (plus a keep-alive every 500 ms).
5. Rumble: when the mailbox changed, `SDL_RumbleGamepad` goes to all active pads (refreshed every 1 s, duration 1.5 s).
6. Every 100 ms an immutable `EngineSnapshot` is produced. If its status fingerprint changed, `StatusChanged` fires (used for the tray icon).

## Feedback-loop protection

To Windows, the virtual Xbox 360 controller is a real XInput device. Without filtering, it would be read back in.

- SDL hints `SDL_JOYSTICK_RAWINPUT=0`, `SDL_JOYSTICK_WGI=0`, `SDL_JOYSTICK_HIDAPI_XBOX=0` guarantee that Xbox devices go through the XInput backend (path `XInput#n`, GUID marker `'x'`).
- ViGEm connects first and its `UserIndex` is read; only then does SDL start.
- An XInput pad with `slot == UserIndex` is **self**. While the index is unknown, all XInput pads stay quarantined.
- Windows can reassign XInput slots, for example after sleep. The index is therefore read again every second.
- Rumble is never sent to *self*.
- With fast user switching, two instances could read each other's virtual controller. While its Windows session is inactive, the app removes the virtual controller, hides nothing and connects again afterwards.

## Timing

- `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` with an absolute deadline (no drift). If the thread falls far behind, it resynchronizes.
- Measured: **250 Hz at 4 ms**, about 0.03 % CPU when idle.
- The hot path is allocation-free (pre-allocated arrays, structs, `FrozenSet` for paused devices).

## Threading rules

| Resource | Access |
|---|---|
| SDL | input thread only |
| `MergeOptions`, interval, paused devices | `volatile` immutable objects, replaced by the UI |
| Rumble | driver thread → `Interlocked` mailbox → input thread |
| UI status | `EngineSnapshot` (immutable); UI timer at 4 Hz only while a window is open |
| Localization | immutable string table + volatile language flag; safe to read from any thread |
| HidHide | `HideService` worker only; it receives snapshots and settings through a lock and publishes an immutable per-pad result |
| Updates | state lives on the UI thread, so only one operation runs at a time; download, checks and file operations run on background threads |

## Localization

- `UI/Strings.cs` holds every user-facing text in German and English. `UI/Loc.cs` provides `Loc.T(key)` / `Loc.F(key, args)` for code and the `{ui:T Key}` markup extension for XAML.
- Switching the language raises `Item[]` on the `Loc` singleton, so all XAML bindings update immediately without a restart. View models recompute their computed texts via `Loc.Changed`.
- The default follows the Windows display language (German if it's German, English otherwise). An explicit choice is stored in `settings.json`.

## Hiding controllers (HidHide)

Since 1.3, every controller can be hidden from games and other apps while the app runs. Details and the council record: [v1.3-hide-controllers.md](council/v1.3-hide-controllers.md).

- `HidHide/HidHideClient.cs`: own P/Invoke layer for the control device `\\.\HidHide` (no administrator rights needed). The device is opened only briefly per session; list changes are read-modify-write.
- `HidHide/DeviceResolver.cs`: maps controllers to Windows instance IDs. HID/DirectInput controllers via the SDL device path; XInput controllers via XUSB enumeration and the player LED (slot). Windows creates a second, HID device below every XInput controller (`HID\...&IG_00\...`), which DirectInput, RawInput and Steam use. HidHide only blocks exactly the listed devices, so both are always hidden together.
- `HidHide/HideService.cs`: worker thread. Order per session: allow the app's own EXE first, switch hiding on if needed, then reconcile the device list. A journal records what the app added, before each write; quitting, logoff and shutdown remove exactly these entries. After a crash or an update, the next start takes over the entries from the journal: hidden controllers stay hidden until everything is mapped again, because games would open a controller that becomes visible even briefly.
- `Core/HidePlanner.cs`: pure rules (only remove own entries, never touch foreign ones, HID IDs may be hidden in advance, all other IDs only while connected and mapped).
- The own virtual controller is never hidden: a ViGEm device in the virtual controller's slot or with an unknown slot is excluded, and without a reliably detected own controller no XInput controller is mapped (fail-closed).
- Installing HidHide reuses the pinned installer flow (`Setup/DriverInstaller.cs`): HidHide 1.5.230, SHA-256 and publisher signature checked, started with UAC.

## Updates

Since 1.4, the app updates itself from the GitHub releases of this repository. Decisions and the council record: [v1.4-updates.md](council/v1.4-updates.md). What published versions rely on: [RELEASING.md](RELEASING.md#what-installed-apps-rely-on).

```
 every hour: check due? ──► latest release (GitHub API) ──► newer? ──► one notification, hint in popup and settings
                                                                             │ click
 restart with rollback ◄── swap EXE ◄── full screen over? ◄── self-check ◄── size, SHA-256, version ◄── download
```

**Checking**
- `Updates/UpdateService.cs` runs on the UI thread. A timer looks once an hour whether a check is due (first time one minute after the start), so sleep and long uptimes don't matter. Calendar days count: "daily" means the first run on a new day.
- `Updates/ReleaseClient.cs` asks `api.github.com` for the latest release, without signing in. Only the last *successful* check is stored; after an error, the next attempt follows an hour later. An error in the background only appears in the settings.
- A version that was found is stored in the settings, so the hint is still there after a restart. The Windows notification appears once per version, and only while Windows accepts notifications (no full-screen app, no quiet hours).

**Installing** (`Updates/UpdateInstaller.cs`)
1. The release is queried again, in case it was replaced or withdrawn.
2. The EXE is downloaded into a folder next to the installed one, so the swap later is only a rename on the same drive.
3. `Core/Updates/UpdateVerifier.cs` compares size and SHA-256 with the values GitHub publishes for the file, and product name and version with the release. A release without a SHA-256 value is never installed.
4. `Updates/SelfCheck.cs` starts the new EXE with `--self-check`. It loads every library and window without showing anything and answers with exit code 2626. An antivirus block, a damaged file or a full disk shows up here, before anything has changed.
5. While a full-screen app is running, the restart waits.
6. `Core/Updates/ExeSwap.cs` gives the running EXE a second name (hard link) and then moves the new file over the program path in one step. There is a complete EXE at that path at any time, even after a power failure. Drives without hard links use two renames.
7. The app quits and starts the new version as its very last step. The old process waits until the new one signals that tray icon and engine are running (event `Local\K26KControllerMerger.UpdateReady`). If the new version exits with an error instead, the old EXE and the old settings are restored and started again.

Everything runs without administrator rights. If the app can't write to its folder, it offers the download page instead.

**Extracted files**
- The single-file EXE extracts its libraries to `%TEMP%\.net\K26KControllerMerger\<id>`. Windows Storage Sense deletes unused files there after a while, so `Updates/ExtractionGuard.cs` keeps them open while the app runs.
- One minute after a start, the app removes the previous EXE and the extracted files of earlier versions.

## Error handling

- Driver missing at startup → setup wizard (first run) or repair view with step-by-step solutions (later starts).
- Driver lost at runtime → state `DriverMissing`, automatic reconnect every 2 s, "Set up driver" in the popup and the overview.
- A failing tick is logged (at most every 10 s) but never stops the engine.
- Unhandled exceptions are logged (`%LOCALAPPDATA%\K26KControllerMerger\log.txt`, rotated at 1 MB). If the app can't start, it says so and exits instead of staying invisible.
- Settings are saved atomically (temp file, flush to disk, replace). A corrupt file falls back to defaults and is kept as `settings.json.bad`; a file that is briefly locked is read again; an unknown value for a single choice only resets that choice.

## Extensibility

- **Signed updates:** `UpdateVerifier` is the place to require a publisher signature once releases are signed.
- **Other output backend** (ViGEmBus is end-of-life): `Engine/VirtualPad.cs` is the only place that touches the driver.
- **HidHide session list:** once a HidHide release supports the per-process session list, `HideService` can switch to it and drop the journal.
- **New merge rules:** `MergeEngine` is a pure, testable function; `MergeOptions` can grow new fields.
- **New controller families:** `PhysicalPad.Classify` + `PadNames` (display name, family, monogram).
- **Design:** new colors only as tokens in both theme files; controls only in `Themes/Controls.xaml`.
- **Another language:** extend the `(De, En)` tuple in `Strings.cs` with a third column, add a value to `UiLanguage`, and let `Loc.T` pick it.
