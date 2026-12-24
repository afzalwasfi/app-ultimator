# Design

A calm utility that installs what you tick and says what is outdated. It shares Driver Ultimator's bones (IBM Plex Sans, one panel of hairline rows, one primary action) and has its own colour and its own memorable element.

## Colors

Defined in `src/AppUltimator.App/Styles/Tokens.axaml`. One accent; status colours always come with an icon and words.

| Role | Light | Dark |
| --- | --- | --- |
| Page | `#F4F5F8` | `#14171F` |
| Sidebar | `#EAEDF3` | `#0F1219` |
| Panel | `#FFFFFF` | `#1C202B` |
| Ink | `#171B26` | `#E7EAF2` |
| Muted ink | `#565D6E` | `#9FA7B8` |
| Cobalt (accent, up to date) | `#1F4FB8` | `#8FB0FF` |
| Update amber | `#8F5A00`, fill `#B7791F` | `#E3A84A` |
| Failed red | `#B42318` | `#F28B7F` |

Fluent2 shifts the lightness of its accent, so the palette inputs in `App.axaml` are pre-compensated to land on the values above.

## Type, space, shape

IBM Plex Sans only: display 32, title 20, subtitle 16, body 14, caption 12, set in `Styles/Controls.axaml` and never inline. Tabular figures for versions. A 4 px grid, radii of 4 (controls) and 8 (surfaces), no shadows.

## Window

A 216 px sidebar holds **Install apps** and **Uninstall apps** first, then the update sections with their counts, and Settings. The main column holds, in order, the headline and the one primary action, the shelf, a toolbar (select all, search) and the list. Sections without results are off until a scan ends, and while updates run.

## Rows

Tick box, 32 px icon, name, then old version, arrow, new version. The arrows line up down the list. A second line under the name appears only when it says something the section doesn't: a caution, a source other than winget, or progress. The whole row opens its details.

## The catalog

Popular apps under category headings, three cells across. The whole 64 px cell is the tick box: ticked is a cobalt border, a light tint and a filled box. Installed apps lose the box and the panel fill, and say so. What is ticked is always named beside the search box, because a search can hide it. A run uses the same rows as an update. **Uninstall apps** uses the same cells for what is installed. Its confirmation is the only red button.

## Program icons

Installed programs show the icon they already have on the computer. Well-known apps that aren't installed show a bundled logo: a one-colour mark on a tile in the brand's colour. Nothing is downloaded. Icons that are only white or only black shapes get a plate so they show in both themes. Without an icon, a letter tile takes one of six hues picked from the name. The hues stay clear of amber and red, which mean something here.

## The app shelf

One small tile per program, standing on a line. A program with an update sticks up out of the row in amber; when it has been updated it drops into line and turns cobalt. A failure stays up, in red. Blank tiles with a travelling light mean a scan is running. Long lists fold in proportion, and every status keeps at least one tile. The counts in words are in the sidebar, and in a legend under the shelf after an update.

## States

First run, scanning, results, updating, done, up to date, a source that failed, and no package manager. The primary action moves through **Scan now**, **Update N programs** and **Scan again**.

## Motion

Only in answer to something: 160 ms reveals, a 220 ms drop on the shelf, the scan light. Reduce motion turns all of it off.

## Icon

A white app tile rising from behind its old version, with an upward arrow. The app draws it itself: `AppUltimator --render-icon assets`.
