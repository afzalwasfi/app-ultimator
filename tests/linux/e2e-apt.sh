#!/usr/bin/env bash
# End-to-end test of the apt source on a disposable Ubuntu machine (CI only: it changes installed packages).
# Installs an older version of a small package, deletes the system's package lists, and checks that an
# unprivileged scan still finds the update and that the update installs it.
set -euo pipefail
app="${1:?usage: e2e-apt.sh <app-ultimator>}"

sudo apt-get -q update
sudo DEBIAN_FRONTEND=noninteractive apt-get -q -y --with-new-pkgs upgrade > /dev/null
package=""
for name in wget less patch rsync tcpdump vim-tiny nano busybox-static file; do
    mapfile -t versions < <(apt-cache madison "$name" | awk -F'|' '{ gsub(/ /, "", $2); print $2 }' | uniq)
    [ "${#versions[@]}" -ge 2 ] || continue
    if sudo DEBIAN_FRONTEND=noninteractive apt-get -q -y --allow-downgrades install "$name=${versions[-1]}" > /dev/null \
        && [ "$(dpkg-query -W -f '${Version}' "$name")" != "${versions[0]}" ]; then
        package="$name"
        break
    fi
done
[ -n "$package" ] || { echo "No package with an older version to test with."; exit 1; }
old="$(dpkg-query -W -f '${Version}' "$package")"
echo "Testing with $package, now $old"

sudo find /var/lib/apt/lists -type f -delete
"$app" scan --json > scan.json
python3 - "$package" <<'PY'
import json, sys
scan = json.load(open("scan.json"))
print(json.dumps(scan["sources"], indent=1))
apt = [i for i in scan["items"] if i["source"] == "apt"]
names = {i["id"] for i in apt if i["status"] == "updateAvailable"} | {p["name"] for i in apt for p in i.get("packages", [])}
assert sys.argv[1] in names, f"{sys.argv[1]} is not among the updates: {sorted(names)}"
assert any(i["status"] == "upToDate" and i["id"] == "app-ultimator" for i in apt), "App Ultimator's own menu entry was not matched to its package"
PY

# As a normal user, the way people run it: root comes from pkexec, which this rule answers in place of a person.
sudo tee /etc/polkit-1/rules.d/49-app-ultimator-ci.rules > /dev/null <<JS
polkit.addRule(function (action, subject) {
    if (action.id == "org.freedesktop.policykit.exec" && subject.user == "$(id -un)") return polkit.Result.YES;
});
JS
sudo systemctl restart polkit
sudo apt-mark auto "$package"
"$app" update --all
apt-mark showauto "$package" | grep -qx "$package" || { echo "$package lost its automatically installed mark"; exit 1; }
grep -h "Running pkexec" ~/.local/state/AppUltimator/logs/*.log | tail -n 1 | cut -c1-60
new="$(dpkg-query -W -f '${Version}' "$package")"
echo "$package: $old -> $new"
dpkg --compare-versions "$new" gt "$old"

echo "== install two packages in one go"
sudo apt-get -q update
sudo DEBIAN_FRONTEND=noninteractive apt-get -q -y purge tree sl > /dev/null
"$app" install apt:tree apt:sl
dpkg-query -W -f '${Package} ${Version} ${Status}\n' tree sl
[ "$(dpkg-query -W -f '${db:Status-Status} ' tree sl)" = "installed installed " ]

echo "== uninstall two programs in one go"
sudo DEBIAN_FRONTEND=noninteractive apt-get -q -y install galculator mousepad > /dev/null
"$app" uninstall apt:galculator apt:mousepad && { echo "It must ask for --yes first."; exit 1; }
dpkg -s galculator > /dev/null
mkdir -p ~/.config/galculator ~/.config/unrelated && echo x > ~/.config/galculator/galculator.conf
"$app" uninstall apt:galculator apt:mousepad --yes --clean
[ ! -e ~/.config/galculator ] && [ -e ~/.config/unrelated ] && [ -e ~/.local/share/Trash/files/galculator/galculator.conf ]
for name in galculator mousepad; do
    [ "$(dpkg-query -W -f '${db:Status-Status}' "$name" 2> /dev/null || true)" != installed ] || { echo "$name is still installed"; exit 1; }
done

echo "== refuse when another package would go too"
mkdir -p needs/DEBIAN
printf 'Package: needs-galculator\nVersion: 1\nArchitecture: all\nMaintainer: CI <ci@example.com>\nDepends: galculator\nDescription: test\n' > needs/DEBIAN/control
dpkg-deb --build needs needs.deb > /dev/null
sudo DEBIAN_FRONTEND=noninteractive apt-get -q -y install ./needs.deb > /dev/null
"$app" uninstall apt:galculator --yes | tee refused.txt && { echo "It must not remove the other package."; exit 1; }
grep -q needs-galculator refused.txt
dpkg -s galculator needs-galculator > /dev/null
