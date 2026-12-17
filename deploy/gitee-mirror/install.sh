#!/usr/bin/env bash
# Installs (or updates) the GitHub -> Gitee release mirror on a Linux server in mainland China.
# Run as root from this folder's parent repo:   sudo bash deploy/gitee-mirror/install.sh
# Re-run after changing scripts/mirror-gitee*.ps1 to deploy the new copies. See docs/gitee-mirror-plan.md.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"

command -v aria2c >/dev/null && command -v git >/dev/null && command -v curl >/dev/null \
  || DEBIAN_FRONTEND=noninteractive apt-get install -y aria2 git curl

# PowerShell 7, from its GitHub release (Microsoft's apt feed lags new Ubuntu releases).
if [ ! -x /opt/microsoft/powershell/7/pwsh ]; then
  tag="$(curl -fsSLI -o /dev/null -w '%{url_effective}' https://github.com/PowerShell/PowerShell/releases/latest | sed 's#.*/tag/##')"
  ver="${tag#v}"
  tmp="$(mktemp -d)"
  # One connection to GitHub's downloads crawls from mainland China; aria2 opens sixteen.
  aria2c -q -x16 -s16 -k1M --file-allocation=none --max-tries=10 -d "$tmp" -o pwsh.tar.gz \
    "https://github.com/PowerShell/PowerShell/releases/download/$tag/powershell-$ver-linux-x64.tar.gz"
  mkdir -p /opt/microsoft/powershell/7
  tar -xzf "$tmp/pwsh.tar.gz" -C /opt/microsoft/powershell/7
  chmod +x /opt/microsoft/powershell/7/pwsh
  rm -rf "$tmp"
fi

id termfold-mirror >/dev/null 2>&1 || useradd --system --home-dir /var/lib/termfold-mirror --shell /usr/sbin/nologin termfold-mirror
install -d -o termfold-mirror -g termfold-mirror -m 750 /var/lib/termfold-mirror
install -d -o root -g root -m 755 /opt/termfold-mirror
install -o root -g root -m 644 "$repo/scripts/mirror-gitee.ps1" "$repo/scripts/mirror-gitee-poll.ps1" /opt/termfold-mirror/
install -o root -g root -m 755 "$here/termfold-mirror-status" /usr/local/bin/termfold-mirror-status

install -d -o root -g root -m 700 /etc/termfold-mirror
[ -e /etc/termfold-mirror/gitee.env ] || install -o root -g root -m 600 /dev/null /etc/termfold-mirror/gitee.env

install -o root -g root -m 644 "$here/termfold-gitee-mirror.service" "$here/termfold-gitee-mirror.timer" /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now termfold-gitee-mirror.timer

echo "Installed. pwsh: $(/opt/microsoft/powershell/7/pwsh -NoProfile -Command '$PSVersionTable.PSVersion.ToString()')"
if [ ! -s /etc/termfold-mirror/gitee.env ]; then
  echo "Next, as root: read -rsp 'Gitee token: ' t && printf 'GITEE_TOKEN=%s\\n' \"\$t\" > /etc/termfold-mirror/gitee.env && unset t"
  echo "Then:         systemctl start termfold-gitee-mirror.service && journalctl -u termfold-gitee-mirror -f"
fi
