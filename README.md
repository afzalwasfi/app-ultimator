<div align="center">

<img src="assets/icon-256.png" width="128" alt="App Updater icon">

# App Updater

**Finds outdated programs on Windows and Linux, and updates them from official sources.**

[![CI](https://img.shields.io/github/actions/workflow/status/afzalwasfi/app-updater/ci.yml?branch=main&label=CI)](https://github.com/afzalwasfi/app-updater/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/afzalwasfi/app-updater?label=release)](https://github.com/afzalwasfi/app-updater/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Platform: Windows | Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-1F4FB8)](#download)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
  <img src="docs/screenshot-light.png" alt="App Updater listing seven programs with updates, six of them selected" width="900">
</picture>

</div>

App Updater lists the programs on your computer that have a newer version, and updates the ones you choose. It works through the package managers your system already trusts, so nothing comes from third-party download sites. It's free and open source, with no account, ads or telemetry.

## Download

Get the files from the [latest release](https://github.com/afzalwasfi/app-updater/releases/latest).

| System | File | Notes |
| --- | --- | --- |
| Windows 10 and 11 (x64) | `AppUpdater-Setup-<version>-win-x64.exe` | Installer. Doesn't need administrator rights. |
| Windows 10 and 11 (x64) | `AppUpdater-<version>-win-x64-portable.zip` | Unzip and run `AppUpdater.exe`. |
| Ubuntu 22.04+, Debian 12+ (x64) | `app-updater_<version>_amd64.deb` | `sudo apt install ./app-updater_<version>_amd64.deb` |
| Other Linux (x64) | `AppUpdater-<version>-x86_64.AppImage` | `chmod +x` it, then run it. |

Windows may say "Windows protected your PC", because the installer isn't code-signed. Compare the file with `SHA256SUMS.txt` from the same release, then choose **More info** and **Run anyway**.

## How it works

1. **Scan.** Choose **Scan now** (<kbd>F5</kbd>). A scan only reads; it never changes a program.
2. **Choose.** Everything safe to update is already ticked. Open a row to see where the download comes from, or to skip that program from now on.
3. **Update.** Choose **Update programs** (<kbd>Ctrl</kbd>+<kbd>U</kbd>). Close those programs first. If one fails, the row says why and the others carry on.

<p align="center">
  <img src="docs/demo.gif" alt="A scan finds seven updates, then six programs update one after another" width="880">
</p>

## Where updates come from

| Source | System | What it covers | What is checked |
| --- | --- | --- | --- |
| winget | Windows | Desktop programs. Its catalog links to installers, normally on the publisher's own site | SHA-256 of every installer |
| Microsoft Store | Windows | Store apps that winget can match | Store signatures |
| apt, dnf, zypper, pacman | Linux | Everything from your distribution | Repository signatures |
| Flatpak | Linux | Apps from Flathub and other remotes you added | Remote signatures |
| Snap Store | Linux | Installed snaps | Store signatures |

These checks are done by the package managers themselves, and App Updater never turns them off or adds a source of its own. Entries in winget, Flathub and the Snap Store can be maintained by the community as well as by a program's publisher. On Windows, a row's details show the exact site and checksum before you update.

## What it won't do

- **Guess.** A program that no catalog covers is listed under **Not covered**, not as up to date.
- **Choose risky updates for you.** Programs you pinned, whose installed version can't be read, or that ask to be updated only by name are shown but not ticked.
- **Interrupt an installer.** **Stop** finishes the program being updated and starts no more.

<details>
<summary><b>Notes for Linux</b></summary>

- Programs with a menu entry are listed one by one. Libraries and system components are one **System packages** item; open it to see them all.
- You enter your password in your system's own prompt (polkit), once for each package manager.
- **apt:** scans download fresh package lists to App Updater's own cache, so they don't need root.
- **Arch:** updating only some packages isn't supported there, so the app offers one full `pacman -Syu`. Install `pacman-contrib` so scans use fresh lists.
- **openSUSE:** zypper refreshes its lists only as root, so a scan uses the ones already on your computer. Updating refreshes them first.
</details>

<details>
<summary><b>Notes for Windows</b></summary>

- App Updater needs winget, which is part of Windows 11 and current Windows 10. If it's missing, install **App Installer** from the Microsoft Store.
- Open the app normally, not as administrator. Windows asks for permission when an installer needs it.
- Many built-in Windows apps are under **Not covered**, because Windows or the Microsoft Store updates them.
</details>

## Command line

The same program works in a terminal. On Linux with the `.deb`:

```bash
app-updater scan                   # list updates
app-updater scan --json            # everything installed, as JSON
app-updater update --all           # update everything the window would tick
app-updater update gimp            # update by id, as shown by scan
```

On Windows, use `AppUpdater.exe` from its folder and pipe the output, so PowerShell waits for it: `.\AppUpdater.exe scan | Out-Host`.

The exit code is 0 when everything worked, 1 when something failed and 2 for wrong usage.

## Privacy

App Updater sends nothing to its developer. The package managers contact their own servers, as they do when you run them yourself. Settings and logs stay on your computer: in `%LOCALAPPDATA%\AppUpdater` on Windows, and in the `AppUpdater` folders under `~/.config`, `~/.local/state` and `~/.cache` on Linux.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/afzalwasfi/app-updater.git
cd app-updater
dotnet test
dotnet run --project src/AppUpdater.App -- --demo   # sample programs, changes nothing
```

To build the packages into `dist/`:

- **Windows:** `./build.ps1` (also needs [Inno Setup 6](https://jrsoftware.org/isdl.php))
- **Linux:** `bash packaging/linux/build-linux.sh` (also needs `dpkg-deb` and `curl`)

See [CONTRIBUTING.md](CONTRIBUTING.md) to help, and [SECURITY.md](SECURITY.md) to report a security problem.

## License

[MIT](LICENSE). Bundled components are credited in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Made by [afzalwasfi](https://github.com/afzalwasfi). See also [Driver Ultimator](https://github.com/afzalwasfi/driver-ultimator), which does the same for drivers.
