# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

A desktop app, not a website: C# on .NET 10 with Avalonia 12 (Fluent2 theme) for Windows 10/11 and Linux. "web" above is the nearest platform Impeccable records. Shipped as a Windows installer (Inno Setup), a portable zip, a .deb and an AppImage. The same program has `scan` and `update` commands for the terminal.

## Users

People who want the programs on their PC current without visiting a dozen websites: home users, and whoever looks after the family's or a small office's PCs.

## Product Purpose

First, install or uninstall many apps in one go; second, find outdated programs and update them. Installs and updates come from official sources. Success is a PC with the programs the user wants, all current, and nothing changed that they didn't choose.

## Positioning

One window over the package managers the systems already trust. It never downloads installers from third-party download sites and never adds sources of its own. Free, open source (MIT), no telemetry, no account, no ads.

## Capabilities and Constraints

- Windows: winget, with the winget and Microsoft Store catalogs, then Chocolatey and GitHub releases for what winget lacks. Web search results are only ever opened in the browser. Linux: apt, dnf, zypper or pacman, plus Flatpak and Snap.
- The popular apps list is bundled and holds only names, ids and logos (Simple Icons, CC0). Versions and downloads always come from the package manager.
- Installers run one after another. Installing, uninstalling and updating never overlap.
- Uninstalling needs a second click on a page that lists everything that will go. System parts are never offered; shared runtimes sit in a group of their own.
- Leftover files are found by exact name in known places, shown before anything happens, and moved to the Recycle Bin or Trash, never deleted outright. When a folder could belong to a program that stays, it isn't listed.
- Programs no catalog covers are listed as "Not covered", never as up to date.
- Unknown versions, pinned programs and explicit-only packages are offered but never pre-selected.
- Linux system packages are one item. Arch gets one full system update.
- On Windows the app stays unelevated; Windows prompts for each installer that needs it.
- The Windows installer is not code-signed (SmartScreen warns).

## Brand Commitments

- Name: App Ultimator. The sole contributor is afzalwasfi. A sibling of Driver Ultimator, sharing its type, layout and component rules.
- Voice: plain, active, sentence case; errors say what happened and what to do.
- No testimonials, user counts or benchmarks exist; don't invent any.

## Accessibility & Inclusion

WCAG AA contrast in light and dark, full keyboard use, visible focus, accessible names on icons, status never by colour alone, and Reduce motion that follows the system.
