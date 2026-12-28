# K26K Controller Merger

**All your gamepads as one single Xbox 360 controller.** K26K Controller Merger permanently creates a virtual Xbox 360 controller through ViGEmBus and merges the input of every connected controller into it. It's ideal for helping a child on a second controller: both of you steer the same character at the same time. And also for moonlight/sunshine game streaming, when you know you know

![Overview](docs/design/screenshots/en-settings-overview-dark.png)

## Features

- **Always there:** the virtual Xbox 360 controller exists permanently, even when no physical controller is connected.
- **Fully automatic:** new controllers are detected via hot-plug and take effect immediately. No manual assignment needed.
- **True merging:**
  - Buttons: logical OR
  - Triggers: the stronger value wins
  - Analog sticks: largest deflection wins, either per *whole stick* (default) or per *individual axis*
  - D-pad: OR; opposite directions cancel each other out
  - Dead zone for sticks and triggers, applied per controller *before* merging, so drift on an idle controller never wins
- **Rumble** from games is forwarded to all active controllers.
- **Pause individual controllers:** they stay connected but no longer steer.
- **Hide controllers from games:** one switch per controller hides it from games and other apps through [HidHide](https://github.com/nefarius/HidHide) while the app is running, so games only see the merged controller and never react twice. K26K Controller Merger keeps reading hidden controllers. If HidHide is missing, the app installs it on request (pinned version 1.5.230, verified by SHA-256 and digital signature).
- **Remembers every controller:** whether it is paused or hidden still applies after reconnecting it or restarting the PC. See [Recognizing controllers](#recognizing-controllers).
- **Supported controllers:** XInput (Xbox 360/One/Series), DualShock 4, DualSense, Switch Pro, Joy-Cons, and generic DirectInput/HID gamepads.
- **Low latency:** polling every 1, 2, 4 (default) or 8 ms with a high-resolution timer, at about 0.03 % CPU when idle (measured).
- **Tray app:** right-click shows the status, double-click opens the settings. Light and dark mode follow Windows.
- **German and English UI**, switchable live in the settings. The default follows the Windows display language.
- **Autostart** can be turned on in the settings.
- **Updates from within the app:** it looks for new releases on GitHub (weekly by default) and installs them with one click after checking the SHA-256 hash. See [Updates](#updates).

## Ideal for Moonlight / Sunshine game streaming

K26K Controller Merger is a natural fit when you stream games from your Windows PC with [Sunshine](https://github.com/LizardByte/Sunshine) (host) to [Moonlight](https://moonlight-stream.org) (client, e.g. on a TV, tablet or handheld):

- **Streamed and local controllers become one.** Sunshine turns every controller connected to a Moonlight client into its own virtual gamepad on the host (an Xbox controller by default). K26K Controller Merger picks these up like any other controller and merges them with the controllers plugged into the PC. Someone in the living room on Moonlight and someone at the PC can then steer the same character together, perfect for helping out without handing over the controller.
- **Single-player games often react to only one controller.** If two Moonlight users (or one streamed and one local controller) play, only one of them steers. The merged controller carries the input of both, so both steer as soon as the game uses the merged controller. The tips below make sure it does.
- **One driver for both.** Sunshine can use ViGEmBus for its gamepads, too. If it is already installed, the setup wizard detects it and skips the driver installation.
- **Steady controller for the game.** Moonlight clients connect and disconnect while the merged controller stays put. Games don't lose their controller when a streaming session ends or a pad reconnects.
- **Low overhead on the streaming host.** About 0.03 % CPU when idle and a 4 ms default polling interval add practically nothing to encoding load or input latency.

**Tips:**
- The game may see Sunshine's per-client controllers in addition to the merged one. Turn on **Hide** for them in the overview: games then only see the merged controller, while K26K Controller Merger keeps reading them. Restart a game that was already running so it notices.
- Some games only listen to player 1. Turn on *Start with Windows*: the merged controller is then usually there first and becomes player 1.
- Windows supports at most four Xbox controllers at a time. Sunshine's controllers, local Xbox controllers and the merged controller share these four slots.

## Installation (users)

1. Download `K26KControllerMerger.exe` from the [latest release](../../releases/latest) and put it in a permanent location, e.g. `%LOCALAPPDATA%\Programs\K26K Controller Merger\`. No .NET installation is required. Choose a folder you can write to without administrator rights, so the app can update itself there.
2. Run it. On **first launch**, a setup wizard checks whether the **ViGEmBus** driver is installed. If it isn't, the wizard
   - downloads it from GitHub (pinned version **1.22.0**),
   - verifies it by **SHA-256 and digital signature** (Nefarius Software Solutions e.U.),
   - installs it with administrator rights (Windows will ask).
3. If Windows asks for a restart, K26K Controller Merger starts again automatically afterwards. If you closed the setup window during the installation, start the app again: it continues where it was.
4. Done: the icon appears in the notification area of the taskbar.

If the driver is missing or broken on a later start, a repair view with step-by-step solutions opens.

## Usage

| Action | Result |
|---|---|
| **Right-click** the tray icon | Status popup: virtual controller, connected controllers, available update, quit |
| **Double-click** the tray icon | Settings |
| Starting the EXE a second time | Opens the settings of the running app |

**Tray icon:**
- Filled green dot: controllers are steering.
- Ring: ready, no active controller.
- Yellow dot with "!": waiting, because all four Xbox slots of Windows are taken. It continues by itself.
- Red dot with "!": a problem, e.g. a missing driver.

### Settings

| Page | Options |
|---|---|
| Overview | Virtual controller status, "controlled by", list of all controllers with switches to pause ("Use input") or hide ("Hide") each one |
| Input | Stick merge mode, dead zone (sticks/triggers), invert axes, polling interval |
| General | Updates (check now, automatic check), forward rumble, start with Windows (also shows if this is turned off in Windows), color scheme, language (Deutsch/English), technical details (including the HidHide status), help, log file, licenses |

Settings are stored in `%APPDATA%\K26KControllerMerger\settings.json`, the log in `%LOCALAPPDATA%\K26KControllerMerger\log.txt`. While controllers are hidden, `%LOCALAPPDATA%\K26KControllerMerger\hidhide.json` records which HidHide entries the app added, so they can be removed reliably.

### Recognizing controllers

The switches "Use input" and "Hide" belong to one particular controller and still apply when it reconnects. How the app recognizes it depends on the controller:

- **PlayStation and Switch controllers** are the same controller over cable and Bluetooth.
- **Xbox controllers** are recognized separately for each way of connecting them. Set the switches once with the cable and once wirelessly.
- **Controllers without an ID of their own** are recognized by the USB port. In another port, they count as new.

After an update from version 1.4 or earlier, check the "Use input" switches once: Xbox controllers were remembered by their player number until then.

### Hiding controllers

- Hidden controllers are invisible to games and other apps **only while K26K Controller Merger is running**. Quitting, logging off or shutting down makes them visible again; the next start hides them again.
- Xbox controllers are hidden completely: from XInput as well as from DirectInput, RawInput and Steam Input.
- Games, Steam and other apps that were already running keep seeing a controller until you restart them.
- When you switch to another Windows user without signing out, the app pauses and makes your controllers visible until you come back.
- The app never hides its own virtual controller and never touches HidHide entries made by you or other tools.
- After a crash or a power failure, the next start of the app takes over its own HidHide entries, so no controller stays hidden for good.
- A controller that can't be identified reliably (for example several pads on one wireless receiver) shows "Can't be hidden" instead of the switch.

### Updates

![Updates](docs/design/screenshots/en-settings-update-dark.png)

- The app looks for a new [release](../../releases) once a week. Under *General → Updates* you can change this to daily, monthly or off, and **Check now** looks right away.
- For every new version, Windows shows one notification, and the status popup and the settings show a hint. Nothing is downloaded or installed until you click **Update now**.
- Before the new version replaces the old one, the app compares the size and the **SHA-256 hash** of the download with the values published by GitHub, checks the product name and version of the file and starts it once for a self-check.
- The app then restarts by itself, and the virtual controller is gone for a few seconds. While a full-screen game is running, the restart waits until you leave full screen. Hidden controllers stay hidden during the update.
- If the new version doesn't start, the app returns to the previous version and your previous settings.
- The check only asks GitHub for the latest release. It sends neither the installed version nor anything about you or your PC; as with any website, GitHub sees your IP address.
- Versions up to 1.3 can't update themselves: download the current EXE once and replace the old one.
- What's new in each version is described in the [release notes](../../releases).

## Building (developers)

**Requirements:** Windows 10/11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build ControllerMerger.sln
```

```bash
dotnet test tests/ControllerMerger.Tests
```

```bash
dotnet publish src/ControllerMerger -c Release -o artifacts/publish
```

The result is `artifacts/publish/K26KControllerMerger.exe`, a self-contained single-file EXE (≈ 74 MB, compressed) with SDL3 included.

### Developer modes

```bash
K26KControllerMerger.exe --snapshot artifacts/snapshots
```
Renders every screen in light and dark mode to PNG files, without a driver or controllers. This is what the design council reviewed.

```bash
K26KControllerMerger.exe --export-icon src/ControllerMerger/Assets/AppIcon.ico
```
Regenerates the app icon.

```bash
K26KControllerMerger.exe --self-check
```
Loads all libraries and windows without showing anything or changing settings, and exits with code 2626 if everything works. An installed app runs this on a downloaded update before installing it. For testing updates against a local server, see [Releasing](docs/RELEASING.md#testing-updates-locally).

### Updating SDL

SDL 3.4.20 (official release, zlib license) is vendored in `lib/SDL3`. To update, change `$Version` and `$Sha256` in `tools/fetch-sdl.ps1` and run:

```bash
powershell -ExecutionPolicy Bypass -File tools/fetch-sdl.ps1
```

## Troubleshooting

| Problem | Solution |
|---|---|
| **A game reacts twice** | The game sees the real controllers in addition to the virtual one. Select the virtual Xbox 360 controller in the game, or turn on **Hide** for the real controllers in the overview and restart the game. |
| A hidden controller still works in a game | The game (or Steam) was already running when you hid it. Restart the game or Steam. |
| A game doesn't react at all | Some games only listen to player 1. The overview shows which player the merged controller is: Windows numbers Xbox controllers in the order they connect. Quit the app, turn off or unplug all Xbox controllers, start the app and connect them again. |
| "HidHide is busy" | The HidHide configuration app is open. Close it; the app continues automatically. |
| "Can't hide anything new right now" | The app can't write `hidhide.json`, because the drive is full or another program is blocking the file. Free up space or restart Windows; the app continues automatically. Controllers that are already hidden stay hidden. |
| Controllers stay hidden after the app was force-closed | Start K26K Controller Merger again and quit it from the tray icon: it then removes its own HidHide entries. |
| PlayStation/Switch controller not detected while Steam is running | Steam Input or DS4Windows can hold the device exclusively. Disable Steam Input for that device or close the other tool. |
| A controller doesn't appear in the overview | SDL doesn't know its button layout yet. Look up your controller in the [community database](https://github.com/mdqinc/SDL_GameControllerDB), which also explains how to create a new entry. Save its line as the Windows environment variable `SDL_GAMECONTROLLERCONFIG`, then sign out of Windows and in again. |
| "The controller driver is not running" | Restart Windows. Then reinstall the driver from the wizard and check whether Memory Integrity or an antivirus is blocking it. |
| "All four Xbox slots are taken" | Windows supports at most four Xbox controllers at a time, and the merged controller needs one of these slots. Virtual controllers from other apps count too, e.g. from Sunshine or DS4Windows. Turn off or unplug an Xbox controller; the app continues automatically. Three Xbox controllers and any number of other controllers work together. |
| The app doesn't start with Windows | It may be turned off in Task Manager or the Windows settings under *Startup apps*. *General → Start with Windows* then shows "Off"; turning it on there is enough. |
| "K26K Controller Merger is already running" | The running app was started as administrator, so a normal start can't open its window. Double-click the tray icon instead. |
| "The app can't replace itself in this folder" | The EXE is in a folder you can't write to, e.g. `C:\Program Files`. Replace it by hand, or move the app to a folder such as `%LOCALAPPDATA%\Programs\K26K Controller Merger\`. |
| "The new version doesn't start" after an update | The previous version keeps running. An antivirus may be blocking the new EXE: allow it there and try again, or download it from the release page. The log file has the details. |
| No Windows notification about a new version | Notifications are turned off in Windows (*Settings → System → Notifications*). The hint in the status popup and the settings appears anyway. |
| SmartScreen warning | The EXE is not code-signed. |

## Architecture and decisions

- [Architecture](docs/ARCHITECTURE.md): threads, data flow, feedback-loop protection, extensibility
- [Architecture council](docs/council/architecture-council.md): language, libraries, UI framework, distribution and security, with scores
- [Design council](docs/council/design-council.md): three iteration rounds until every member rated 9/10
- [Version 1.3: hiding controllers](docs/council/v1.3-hide-controllers.md): architecture and design council for the HidHide integration
- [Version 1.4: updates](docs/council/v1.4-updates.md): architecture and design council for the update function
- [Version 1.4.1: fixes](docs/council/v1.4.1-fixes.md): recognizing controllers, reliable hiding, four Xbox slots, driver setup
- [Releasing](docs/RELEASING.md): release workflow, what installed apps rely on, code signing

**In short:**
- **C# / .NET 10 + WPF:** Nefarius.ViGEm.Client is the reference implementation, and WPF allows a fully custom design system.
- **SDL3 through a thin, custom P/Invoke layer:** the broadest controller support (HIDAPI for PlayStation and Switch) and full control over hints and version.
- **Dedicated input thread** with MMCSS, a high-resolution timer and an allocation-free hot path.
- **Feedback-loop protection:** the virtual controller's own XInput slot is detected and never read back.
- **Self-contained single file:** users need nothing but the EXE.

## License

K26K Controller Merger is licensed under the [GNU Affero General Public License v3.0](LICENSE).

### Third-party components

The license texts are included in the EXE: *General → Open licenses* shows them. See also [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

| Component | License |
|---|---|
| [.NET 10 and WPF](https://github.com/dotnet) | MIT |
| [SDL 3](https://libsdl.org) | zlib |
| [Nefarius.ViGEm.Client](https://github.com/nefarius/ViGEm.NET) | MIT |
| [Hardcodet.NotifyIcon.Wpf](https://github.com/hardcodet/wpf-notifyicon) | MIT |
| [ViGEmBus](https://github.com/nefarius/ViGEmBus) (installed at runtime, not bundled) | BSD-3-Clause |
| [HidHide](https://github.com/nefarius/HidHide) (installed on request at runtime, not bundled) | MIT |
