#!/bin/sh
# End-to-end test inside a throwaway container of another distribution (CI only): scan, update everything,
# and check that nothing is left to update. Runs as root, so pkexec isn't involved.
set -eu
app=/app/AppUltimator
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1

if command -v dnf > /dev/null; then
    dnf -q -y install libstdc++ > /dev/null
    source=dnf
elif command -v zypper > /dev/null; then
    zypper -q --non-interactive refresh > /dev/null
    zypper -q --non-interactive install libstdc++6 > /dev/null
    # The image is usually current, so go back to an older version of something small.
    for name in curl openssl-3 libxml2-2 vim-small less gzip tar; do
        old="$(zypper -q search -s --match-exact -t package "$name" | awk -F'|' '$5 ~ /x86_64/ { gsub(/ /, "", $4); print $4 }' | tail -n 1)"
        [ -n "$old" ] || continue
        zypper -q --non-interactive install --oldpackage --force-resolution "$name=$old" > /dev/null 2>&1 || continue
        zypper -q list-updates | grep -q " $name " && { echo "Testing with $name, now $old"; break; }
    done
    source=zypper
else
    # A partial upgrade is fine in a container that is thrown away.
    pacman -Sy --noconfirm pacman-contrib fakeroot > /dev/null
    source=pacman
fi

echo "== $source: scan"
$app scan --json > /tmp/before.json
grep -q "\"id\": \"$source\"" /tmp/before.json
$app scan
# A current Fedora or Arch image may have nothing to update; the log shows it.
if [ "$source" = zypper ]; then
    grep -q '"status": "updateAvailable"' /tmp/before.json || { echo "Expected an update."; exit 1; }
fi
echo "== $source: update"
$app update --all
echo "== $source: scan again"
$app scan
$app scan --json > /tmp/after.json
if grep -q '"status": "updateAvailable"' /tmp/after.json; then
    echo "Updates are left after updating."
    exit 1
fi

echo "== $source: search and install"
$app search tree > /tmp/search.txt
head -n 5 /tmp/search.txt
$app install "$source:tree" "$source:nano"
tree --version
nano --version | head -n 1

echo "== $source: uninstall two programs in one go"
# Two small programs with a menu entry, which is what makes them listed.
case "$source" in
    dnf) dnf -q -y install galculator mousepad > /dev/null ;;
    zypper) zypper -q --non-interactive install --no-recommends galculator mousepad > /dev/null ;;
    pacman) pacman -S --noconfirm galculator mousepad > /dev/null ;;
esac
$app uninstall "$source:galculator" "$source:mousepad" --yes
if [ -e /usr/bin/galculator ] || [ -e /usr/bin/mousepad ]; then echo "They are still installed."; exit 1; fi
