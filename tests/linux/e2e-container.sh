#!/bin/sh
# End-to-end test inside a throwaway container of another distribution (CI only): scan, update everything,
# and check that nothing is left to update. Runs as root, so pkexec isn't involved.
set -eu
app=/app/AppUpdater
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1

if command -v dnf > /dev/null; then
    dnf -q -y install libstdc++ > /dev/null
    source=dnf
elif command -v zypper > /dev/null; then
    zypper -q --non-interactive refresh > /dev/null
    zypper -q --non-interactive install libstdc++6 > /dev/null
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
if [ -n "${MUST_HAVE_UPDATES:-}" ]; then
    grep -q '"status": "updateAvailable"' /tmp/before.json || { echo "Expected updates in this image."; exit 1; }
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
