#!/usr/bin/env bash
# Says at the end of a GitHub build on which system and with which tools it was compiled.
set -euo pipefail

case "$(uname -s)" in
  Darwin)
    system="macOS $(sw_vers -productVersion) ($(sw_vers -buildVersion))"
    # Virtual machines may hide some of this.
    cpu="$(sysctl -n machdep.cpu.brand_string 2>/dev/null || echo unknown)"
    cores="$(sysctl -n hw.ncpu)"
    memory=$(($(sysctl -n hw.memsize) / 1073741824))
    model="$(sysctl -n hw.model 2>/dev/null || echo Mac)"
    runs="macOS $(sed -n 's:.*LSMinimumSystemVersion</key><string>\(.*\)</string>.*:\1:p' packaging/macos/Info.plist) or later" ;;
  Linux)
    system="$(. /etc/os-release && echo "${PRETTY_NAME}")"
    cpu="$(lscpu | sed -n 's/^Model name: *//p' | head -n 1)"
    cores="$(nproc)"
    memory=$((($(sed -n 's/^MemTotal: *\([0-9]*\).*/\1/p' /proc/meminfo) + 524288) / 1048576))
    model="$(cat /sys/class/dmi/id/product_name 2>/dev/null || echo unknown)"
    runs="Linux with glibc, GTK 3 and WebKitGTK" ;;
  *)
    system="$(powershell -NoProfile -Command '$o = Get-CimInstance Win32_OperatingSystem; "$($o.Caption) $($o.Version)"' | tr -d '\r')"
    IFS='|' read -r cpu cores memory model < <(powershell -NoProfile -Command '$c = Get-CimInstance Win32_ComputerSystem; $p = @(Get-CimInstance Win32_Processor)[0]; "$($p.Name.Trim())|$($c.NumberOfLogicalProcessors)|$([math]::Round($c.TotalPhysicalMemory / 1GB))|$($c.Model)"' | tr -d '\r')
    runs="Windows 10 2004 or later, x64" ;;
esac

# The disk that holds the build.
disk="$(df -Pk . | awk 'NR == 2 {printf "%.0f GB, %.0f GB free", $2 / 1048576, $4 / 1048576}')"

report="Compiled on: ${system}
Computer: ${model}, ${RUNNER_ARCH:-$(uname -m)}
Processor: ${cpu:-unknown}, ${cores} threads
Memory: ${memory} GB
Disk: ${disk}
Image: ${ImageOS:-local} ${ImageVersion:-}
.NET SDK: $(dotnet --version)
App: $(sed -n 's:.*<AppVersion>\(.*\)</AppVersion>.*:\1:p' Directory.Build.props | head -n 1), commit $(git rev-parse --short HEAD)${1:+, for $1}
Runs on: ${runs}"
echo "${report}"
if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  { echo "### Build system"; echo; sed 's/^/- /' <<<"${report}"; } >> "${GITHUB_STEP_SUMMARY}"
fi
