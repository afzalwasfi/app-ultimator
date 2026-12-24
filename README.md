<div align="center">

<img src="assets/icon-256.png" width="128" alt="App Ultimator icon">

# App Ultimator

**Installs apps on Windows and Linux, many in one go, and keeps your programs up to date.**

[![CI](https://img.shields.io/github/actions/workflow/status/afzalwasfi/app-ultimator/ci.yml?branch=main&label=CI)](https://github.com/afzalwasfi/app-ultimator/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/afzalwasfi/app-ultimator?label=release)](https://github.com/afzalwasfi/app-ultimator/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Platform: Windows | Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-1F4FB8)](#download)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot-dark.png">
  <img src="docs/screenshot-light.png" alt="The Install apps page with four apps ticked and a button that says Install 4 apps" width="900">
</picture>

</div>

Setting up a computer? Tick the apps you want and install them all with one click. App Ultimator also finds the programs you already have that are outdated, and updates the ones you choose. It uninstalls in one go too. It works through the package managers your system already trusts, so nothing comes from download portals. It's free and open source, with no account, ads or telemetry.

## Download

Get the files from the [latest release](https://github.com/afzalwasfi/app-ultimator/releases/latest).

| System | File | Notes |
| --- | --- | --- |
| Windows 10 and 11 (x64) | `AppUltimator-Setup-<version>-win-x64.exe` | Installer. Doesn't need administrator rights. |
| Windows 10 and 11 (x64) | `AppUltimator-<version>-win-x64-portable.zip` | Unzip and run `AppUltimator.exe`. |
| Ubuntu 22.04+, Debian 12+ (x64) | `app-ultimator_<version>_amd64.deb` | `sudo apt install ./app-ultimator_<version>_amd64.deb` |
| Other Linux (x64) | `AppUltimator-<version>-x86_64.AppImage` | `chmod +x` it, then run it. |

Windows may say "Windows protected your PC", because the installer isn't code-signed. Compare the file with `SHA256SUMS.txt` from the same release, then choose **More info** and **Run anyway**.

## How it works

**Install apps**

1. **Tick.** Pick from popular apps by category, or search the whole catalog (<kbd>Ctrl</kbd>+<kbd>F</kbd>). Apps you already have are marked. Hover over an app to see its exact package id and source.
2. **Install.** One click installs everything you ticked. On Windows the installers run one after another, because Windows Installer refuses to run two at once. If one fails, the row says why and the others carry on.

**Update programs**

1. **Scan.** A scan runs when the app opens, and again with <kbd>F5</kbd>. It only reads; it never changes a program.
2. **Choose.** Everything safe to update is already ticked. Click a row to see where the download comes from, or to skip that program from now on.
3. **Update.** Choose **Update programs** (<kbd>Ctrl</kbd>+<kbd>U</kbd>). Close those programs first.

<p align="center">
  <img src="docs/demo.gif" alt="Three apps are ticked and installed one after another, then six programs are updated" width="880">
</p>

Finished with some of them? Tick them under **Uninstall apps** and confirm once. App Ultimator checks that they are gone, then lists the files they left behind.

<p align="center">
  <img src="docs/screenshot-uninstall.png" alt="Three apps uninstalled, with four leftover folders listed and a button that says Remove 4 leftovers" width="880">
</p>

## Where programs come from

| Source | System | What it covers | What is checked |
| --- | --- | --- | --- |
| winget | Windows | Desktop programs. Its catalog links to installers, normally on the publisher's own site | SHA-256 of every installer |
| Chocolatey | Windows | About ten thousand more packages, made by the community and moderated | Checksums in each package |
| GitHub releases | Windows | Installers from projects with at least 100 stars. Nobody reviews them, so check the owner | The checksum GitHub publishes; without one, nothing is run |
| Microsoft Store | Windows | Store apps that winget can match | Store signatures |
| apt, dnf, zypper, pacman | Linux | Everything from your distribution | Repository signatures |
| Flatpak | Linux | Apps from Flathub and other remotes you added | Remote signatures |
| Snap Store | Linux | Installed snaps | Store signatures |

Except for GitHub downloads, which App Ultimator checks itself, these checks are done by the package managers, and App Ultimator never turns them off. If an app needs Chocolatey and you don't have it, the install button says that it will set it up first. If no catalog has an app, a button searches the web in your browser; App Ultimator never installs what a web search finds. Entries in winget, Flathub and the Snap Store can be maintained by the community as well as by a program's publisher. On Windows, a row's details show the exact site and checksum before you update.

## What it won't do

- **Guess.** A program that no catalog covers is listed under **Not covered**, not as up to date.
- **Remove anything without asking.** Uninstalling always shows the full list and waits for a second click. Parts of Windows and App Ultimator itself aren't offered, and on Linux it stops if another package needs what you chose. Leftover files are listed first and go to the Recycle Bin or Trash. A folder is only listed when it has exactly the program's name and no remaining program could be using it, so now and then something small stays behind. On Linux, helper packages that were installed along with a program are kept too; your package manager can clear those, for example with `apt autoremove`. The registry is not cleaned, apart from dead winget folders in your PATH.
- **Choose risky updates for you.** Programs you pinned, whose installed version can't be read, or that ask to be updated only by name are shown but not ticked.
- **Add a source.** On Linux, Flatpak apps are offered only if you have set up Flathub or another remote yourself.
- **Interrupt an installer.** **Stop** finishes the program being updated and starts no more.

<details>
<summary><b>Notes for Linux</b></summary>

- Popular apps come from Flathub if you have it, and otherwise from your distribution. Search looks in all of them. Snaps that need classic confinement are left out.
- Programs with a menu entry are listed one by one. Libraries and system components are one **System packages** item; open it to see them all.
- You enter your password in your system's own prompt (polkit), once for each package manager.
- **apt:** scans download fresh package lists to App Ultimator's own cache, so they don't need root.
- **Arch:** updating only some packages isn't supported there, so the app offers one full `pacman -Syu`. Install `pacman-contrib` so scans use fresh lists.
- **openSUSE:** zypper refreshes its lists only as root, so a scan uses the ones already on your computer. Updating refreshes them first.
</details>

<details>
<summary><b>Notes for Windows</b></summary>

- App Ultimator needs winget, which is part of Windows 11 and current Windows 10. If it's missing, install **App Installer** from the Microsoft Store.
- Open the app normally, not as administrator. Windows asks for permission when an installer needs it.
- Many built-in Windows apps are under **Not covered**, because Windows or the Microsoft Store updates them.
</details>

## Command line

The same program works in a terminal. On Linux with the `.deb`:

```bash
app-ultimator search video           # look for programs to install
app-ultimator install vlc gimp       # install by id, as shown by search
app-ultimator uninstall vlc gimp --yes --clean   # remove programs and what they leave behind
app-ultimator scan                   # list updates
app-ultimator scan --json            # everything installed, as JSON
app-ultimator update --all           # update everything the window would tick
app-ultimator update gimp            # update by id, as shown by scan
```

On Windows, use `AppUltimator.exe` from its folder and pipe the output, so PowerShell waits for it: `.\AppUltimator.exe scan | Out-Host`.

The exit code is 0 when everything worked, 1 when something failed and 2 for wrong usage.

## Privacy

App Ultimator sends nothing to its developer. The package managers contact their own servers, as they do when you run them yourself. On Windows, what you type in the app search also goes to chocolatey.org. It goes to GitHub when the other catalogs find little, or when you ask for it. Settings and logs stay on your computer: in `%LOCALAPPDATA%\AppUltimator` on Windows, and in the `AppUltimator` folders under `~/.config`, `~/.local/state` and `~/.cache` on Linux.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/afzalwasfi/app-ultimator.git
cd app-ultimator
dotnet test
dotnet run --project src/AppUltimator.App -- --demo   # sample programs, changes nothing
```

To build the packages into `dist/`:

- **Windows:** `./build.ps1` (also needs [Inno Setup 6](https://jrsoftware.org/isdl.php))
- **Linux:** `bash packaging/linux/build-linux.sh` (also needs `dpkg-deb` and `curl`)

See [CONTRIBUTING.md](CONTRIBUTING.md) to help, and [SECURITY.md](SECURITY.md) to report a security problem.

## License

[MIT](LICENSE). Bundled components are credited in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Made by [afzalwasfi](https://github.com/afzalwasfi). See also [Driver Ultimator](https://github.com/afzalwasfi/driver-ultimator), which does the same for drivers.
