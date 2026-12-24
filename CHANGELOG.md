# Changelog

## 1.1.0 (2026-12-24)

App Updater is now **App Ultimator**. It installs apps too, in a clearer window.

- The new name also applies to the program file and the terminal command (`app-ultimator`). Installing over 1.0.0 keeps your settings and removes the old program.
- **Install apps:** tick any number of popular apps, or search the whole catalog, and install them in one go. Works with winget and the Microsoft Store, apt, dnf, zypper, pacman, Flatpak and Snap.
- On Windows, search also covers Chocolatey and GitHub releases, and can hand over to a web search in your browser.
- **Uninstall apps:** tick any number of programs, confirm once, and they are removed one after another. A scan afterwards checks that they are gone, then the files and folders they left behind are listed and moved to the Recycle Bin (Trash on Linux) with one click. Parts of Windows can't be ticked, shared runtimes are kept apart, and on Linux nothing is removed that another package needs. Programs installed for everyone on the PC go together behind one Windows permission prompt.
- `search`, `install` and `uninstall` commands for the terminal.
- A scan runs by itself when the app opens.
- Programs show their own icons, read from your computer. One without an icon gets a letter tile.
- A sidebar holds **Updates**, **Up to date**, **Not covered** and **Skipped**, with counts, in place of the folded groups.
- Each row shows the old and new version side by side, and clicking anywhere on it opens the details.
- One tick box selects or clears every update.
- Search looks in every section at once.
- The list shows placeholder rows while a scan runs.

## 1.0.0 (2026-12-24)

First release.

- Finds outdated programs with winget on Windows, and apt, dnf, zypper, pacman, Flatpak and Snap on Linux.
- Updates the ones you choose, one source at a time, and says in plain words why an update failed.
- Skip list, filter, light and dark themes, and `scan` and `update` commands for the terminal.
- Windows installer and portable zip, `.deb` and AppImage.
