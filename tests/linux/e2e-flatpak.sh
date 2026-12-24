#!/usr/bin/env bash
# End-to-end test of the Flatpak source (CI only): installs an older build of a small Flathub app for
# the user, without its runtime, and checks that a scan finds the update and that updating installs it.
set -euo pipefail
app="${1:?usage: e2e-flatpak.sh <app-ultimator>}"
id=com.github.tchx84.Flatseal

flatpak remote-add --user --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
flatpak install --user -y --noninteractive --no-deps --no-related flathub "$id"
newest="$(flatpak info --user --show-commit "$id")"
older="$(flatpak remote-info --user --log flathub "$id" | awk '/Commit:/ { print $2 }' | grep -v "$newest" | head -n 1)"
[ -n "$older" ] || { echo "Flathub lists no older build."; exit 1; }
flatpak update --user -y --noninteractive --no-deps --no-related --commit="$older" "$id"
[ "$(flatpak info --user --show-commit "$id")" = "$older" ]

echo "flatpak prints:"
flatpak remote-ls --updates --app --user --columns=application,version | cat -A
flatpak list --app --user --columns=application,version,active,latest | cat -A
"$app" scan
"$app" scan --json | python3 -c '
import json, sys
item = next(i for i in json.load(sys.stdin)["items"] if i["source"] == "flatpak")
print(item)
assert item["status"] == "updateAvailable" and item["name"] == "Flatseal"'
"$app" update "user/$id"
[ "$(flatpak info --user --show-commit "$id")" = "$newest" ]
echo "Flatpak: $older -> $newest"

echo "== search and install"
flatpak uninstall --user -y --noninteractive "$id"
"$app" search Flatseal
"$app" install "flatpak:user/$id"
flatpak info --user "$id"

echo "== uninstall"
mkdir -p ~/.var/app/"$id"/config
"$app" uninstall "user/$id" --yes --clean
[ ! -e ~/.var/app/"$id" ]
if flatpak info --user "$id" > /dev/null 2>&1; then echo "$id is still installed"; exit 1; fi
