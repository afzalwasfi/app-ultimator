# Security policy

App Ultimator starts installers that can change your system, so security reports are taken seriously.

## Supported versions

Only the [latest release](https://github.com/afzalwasfi/app-ultimator/releases/latest) receives security fixes. Please check that the problem still exists in it before reporting.

| Version | Supported |
| --- | --- |
| Latest release | Yes |
| Older releases | No |

## Reporting a vulnerability

Please **do not** open a public issue for a security problem.

Report it privately through GitHub Security Advisories:

1. Open the repository's [Security tab](https://github.com/afzalwasfi/app-ultimator/security).
2. Click **Report a vulnerability**.
3. Describe the problem, the affected version and platform, and the steps to reproduce it. A proof of concept helps.

You'll get a reply as soon as possible. Once a fix is released, the advisory is published and you are credited, unless you prefer not to be.

## Scope

In scope:

- Code in this repository: the scan engine, the winget, apt, dnf, zypper, pacman, Flatpak and Snap sources, and the update pipeline.
- Anything that could make App Ultimator use an unofficial source, turn off a verification step, or run a command the user didn't approve.
- Privilege problems, such as abuse of the pkexec commands on Linux.
- The release packages: the Windows installer and portable zip, the `.deb` and the AppImage, and the build and release workflows that produce them.

Out of scope:

- Vulnerabilities in the programs being updated. Report those to their publisher or your distribution.
- Problems in winget, the Microsoft Store, Flathub, the Snap Store or a distribution repository. Report those to their maintainers.
- Problems in third-party tools App Ultimator calls, such as winget, pkexec or your package manager, unless App Ultimator uses them unsafely.
- The Windows SmartScreen warning on the unsigned installer. This is known.
