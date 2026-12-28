# Releasing and code signing

Release builds are produced by GitHub Actions on GitHub-hosted runners. Signing through [SignPath](https://about.signpath.io) with a certificate of the [SignPath Foundation](https://signpath.org) (free for open source projects) is prepared but not active: the first application was declined because the project did not yet have enough public visibility. Reapply once it has gained more adoption. See the [code signing policy](../CODE_SIGNING_POLICY.md).

## Workflows

| Workflow | Trigger | What it does |
|---|---|---|
| [`ci.yml`](../.github/workflows/ci.yml) | push to `main`, pull requests | build and run the unit tests |
| [`release.yml`](../.github/workflows/release.yml) | tag `v*`, or "Run workflow" | compare tag and version, test, publish the single-file EXE, sign it via SignPath, check the signature, run the self-check, attach EXE and `.sha256` to the release |

A new tag creates a **draft** release with the EXE. Write the release notes, then publish the draft. If the release already exists, its assets are replaced. "Run workflow" does everything except creating the release, which makes it a dry run.

[`global.json`](../global.json) pins the .NET 10 SDK. Without it, the runner would use the newest SDK it has installed, and releases could differ from local builds.

Signing only runs when the repository variable `SIGNPATH_ORGANIZATION_ID` is set. Without it, the workflow attaches the unsigned EXE.

## One-time setup

### 1. Apply at the SignPath Foundation
Apply for the open source program on [signpath.org](https://signpath.org). Requirements include an OSI-approved license (AGPL-3.0), a public repository, the [code signing policy](../CODE_SIGNING_POLICY.md), builds on GitHub-hosted runners and multi-factor authentication for all team members on GitHub and SignPath.

### 2. Configure the SignPath project (after approval)
1. Link the predefined **GitHub.com** trusted build system to the project.
2. Install the **SignPath GitHub App** for this repository.
3. Create an artifact configuration with the content of [`.signpath/artifact-configuration.xml`](../.signpath/artifact-configuration.xml).
4. Use the signing policy for releases (manual approval).
5. Create an API token for a user with submitter permission.

### 3. Add the values to GitHub
In the repository under *Settings → Secrets and variables → Actions*:

| Type | Name | Value |
|---|---|---|
| Secret | `SIGNPATH_API_TOKEN` | the API token from SignPath |
| Variable | `SIGNPATH_ORGANIZATION_ID` | organization ID from SignPath |
| Variable | `SIGNPATH_PROJECT_SLUG` | project slug |
| Variable | `SIGNPATH_SIGNING_POLICY_SLUG` | signing policy slug, e.g. `release-signing` |
| Variable | `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG` | artifact configuration slug |

## Creating a release

1. Bump `<Version>` in `Directory.Build.props`, commit and push.
2. Create and push the tag: `v` and the version without a trailing `.0`, e.g. `git tag v1.4` and `git push origin v1.4`. The workflow stops if tag and `<Version>` don't match.
3. Approve the signing request in SignPath (the workflow waits up to one hour). Skipped as long as signing is not active.
4. Write the release notes in the draft release and publish it as the latest release. From then on, installed apps offer the new version.

Notes:
- Never replace the EXE of a published release. Installed apps only compare version numbers, so nobody who already has that version would get the new file. Publish a fixed version with a higher number instead.
- If a release turns out to be broken, delete it or mark it as a pre-release. Installed apps then see the previous release as the latest one and stop offering the broken version.
- Once signing is active, Windows shows "SignPath Foundation" as the publisher.
- SmartScreen builds reputation over time, so a warning may still appear for the first downloads of a new signed release.

## What installed apps rely on

Since 1.4, installed apps update themselves. A version that is already installed can't be changed afterwards, so the following points must stay the same in every release. Breaking one of them means that users have to download the next version by hand.

| Item | Rule |
|---|---|
| Repository | `unikum-sol/K26K-Controller-Merger`; don't rename or move it |
| Release | published as the latest release, not a draft or pre-release |
| Tag | `v` and the short version, e.g. `v1.4` or `v1.4.1` |
| Asset | named exactly `K26KControllerMerger.exe`, at most 300 MB; GitHub provides size and SHA-256 (`digest`) for it |
| File properties | product name `K26K Controller Merger`, file version equal to the release version |
| `--self-check` | loads all libraries and windows, shows nothing, changes nothing and exits with code 2626 if everything works |
| `--updated` | first start after an update; the new version sets the event `Local\K26KControllerMerger.UpdateReady` once tray icon and engine are running. If it exits with an error within 60 seconds, the previous version restores itself. |
| `--update-failed` | start of the restored previous version; it shows that the update didn't work |
| `--show-updates` | added when the settings were open before the update; opens them again |

New versions must be able to read the settings file of older ones, and older versions the file of newer ones (after a rollback by hand). The same applies to `hidhide.json`: during an update, controllers stay hidden, and the old version hands over its HidHide entries to the new one in this file.

## Testing updates locally

Release builds only know GitHub. For tests, two builds with different versions can use a local server instead:

```bash
dotnet publish src/ControllerMerger -c Release -o artifacts/update-test/old -p:Version=1.4.0 -p:UpdateTestServer=http://127.0.0.1:8000/
```

```bash
dotnet publish src/ControllerMerger -c Release -o artifacts/update-test/new -p:Version=1.5.0 -p:UpdateTestServer=http://127.0.0.1:8000/
```

The server has to provide two files:

- `latest.json` with the fields the app reads from the GitHub API:
  `{ "tag_name": "v1.5", "draft": false, "prerelease": false, "assets": [ { "name": "K26KControllerMerger.exe", "state": "uploaded", "size": 77326460, "digest": "sha256:..." } ] }`
- `v1.5/K26KControllerMerger.exe`, the new EXE. `size` and `digest` have to match it.

For example, put both into one folder and run `python -m http.server 8000 --bind 127.0.0.1` there. Then start the old build and click **Check now** and **Update now**.
