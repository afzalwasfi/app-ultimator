# Design

A calm utility that says what is outdated and does one thing about it. It shares Driver Ultimator's bones (IBM Plex Sans, one panel of hairline rows, one primary action) and has its own colour and its own memorable element.

## Colors

Defined in `src/AppUpdater.App/Styles/Tokens.axaml`. One accent; status colours always come with an icon and words.

| Role | Light | Dark |
| --- | --- | --- |
| Page | `#F4F5F8` | `#14171F` |
| Panel | `#FFFFFF` | `#1C202B` |
| Ink | `#171B26` | `#E7EAF2` |
| Muted ink | `#565D6E` | `#9FA7B8` |
| Cobalt (accent, up to date) | `#1F4FB8` | `#8FB0FF` |
| Update amber | `#8F5A00`, fill `#B7791F` | `#E3A84A` |
| Failed red | `#B42318` | `#F28B7F` |

Fluent2 shifts the lightness of its accent, so the palette inputs in `App.axaml` are pre-compensated to land on the values above.

## Type, space, shape

IBM Plex Sans only: display 32, title 20, subtitle 16, body 14, caption 12, set in `Styles/Controls.axaml` and never inline. Tabular figures for versions. A 4 px grid, radii of 4 (controls) and 8 (surfaces), no shadows.

## The app shelf

One small tile per program, standing on a line. A program with an update sticks up out of the row in amber; when it has been updated it drops into line and turns cobalt. A failure stays up, in red. Blank tiles with a travelling light mean a scan is running. Long lists fold in proportion, and every status keeps at least one tile. The legend beside it gives the counts in words.

## States

First run, scanning, results, updating, done, up to date, a source that failed, and no package manager. The primary action moves through **Scan now**, **Update N programs** and **Scan again**.

## Motion

Only in answer to something: 160 ms reveals, a 220 ms drop on the shelf, the scan light. Reduce motion turns all of it off.

## Icon

A white app tile rising from behind its old version, with an upward arrow. The app draws it itself: `AppUpdater --render-icon assets`.
