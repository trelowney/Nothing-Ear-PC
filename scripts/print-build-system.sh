#!/usr/bin/env bash
# Says at the end of a GitHub build on which system and with which tools it was compiled.
set -euo pipefail

case "$(uname -s)" in
  Darwin)
    system="macOS $(sw_vers -productVersion) ($(sw_vers -buildVersion))"
    runs="macOS $(sed -n 's:.*LSMinimumSystemVersion</key><string>\(.*\)</string>.*:\1:p' packaging/macos/Info.plist) or later" ;;
  Linux)
    system="$(. /etc/os-release && echo "${PRETTY_NAME}")"
    runs="Linux with glibc, GTK 3 and WebKitGTK" ;;
  *)
    system="$(powershell -NoProfile -Command '$o = Get-CimInstance Win32_OperatingSystem; "$($o.Caption) $($o.Version)"' | tr -d '\r')"
    runs="Windows 10 2004 or later, x64" ;;
esac

report="Compiled on: ${system}
Machine: ${RUNNER_ARCH:-$(uname -m)}, image ${ImageOS:-local} ${ImageVersion:-}
.NET SDK: $(dotnet --version)
App: $(sed -n 's:.*<AppVersion>\(.*\)</AppVersion>.*:\1:p' Directory.Build.props | head -n 1), commit $(git rev-parse --short HEAD)${1:+, for $1}
Runs on: ${runs}"
echo "${report}"
if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  { echo "### Build system"; echo; sed 's/^/- /' <<<"${report}"; } >> "${GITHUB_STEP_SUMMARY}"
fi
