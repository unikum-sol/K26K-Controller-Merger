# Code signing policy

Code signing is not active yet. Current releases are not signed. This policy describes how signing will work once the project is accepted into the [SignPath Foundation](https://signpath.org) program.

## What is signed

Only `K26KControllerMerger.exe` attached to the [releases](https://github.com/unikum-sol/K26K-Controller-Merger/releases) of this repository is signed. It is built by the [release workflow](.github/workflows/release.yml) on GitHub-hosted runners directly from the source code in this repository, and every signing request is approved manually before the certificate is used.

The ViGEmBus and HidHide driver installers are not part of this project and are not signed by it. The app downloads them only when the user starts the installation, and checks their SHA-256 hash and their original publisher signature (Nefarius Software Solutions e.U.) before running them.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [unikum-sol](https://github.com/unikum-sol) |
| Approvers | [unikum-sol](https://github.com/unikum-sol) |

All team members use multi-factor authentication for GitHub and SignPath.

## Privacy policy

No usage data, telemetry or personal data is collected or sent. The app contacts only GitHub, and only for these purposes:

| When | What happens |
|---|---|
| Update check: once a week by default, or when the user clicks "Check now" | The app asks GitHub for the latest release of this repository. The request contains the name of the app, but not the installed version and nothing about the user or the PC. The user can change the interval to daily or monthly or turn the check off under *General → Updates*. |
| Update: only when the user clicks "Update now" | The new EXE is downloaded from the release page of this repository, checked against the SHA-256 hash published by GitHub and installed. |
| Driver installation: only when the user starts it (ViGEmBus in the setup wizard, HidHide via the "Install HidHide" button) | The installer is downloaded from the driver's official GitHub release page. |

As with every web request, GitHub sees the IP address of the PC. Apart from this, the program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.
