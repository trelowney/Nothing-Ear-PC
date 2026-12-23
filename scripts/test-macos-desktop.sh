#!/usr/bin/env bash
# Drives the real app on a macOS desktop with simulated headphones.
# Usage: test-macos-desktop.sh <NothingEarPC.app> <screenshot folder>
set -euo pipefail

SHOTS="$(mkdir -p "$2" && cd "$2" && pwd)"
WORK="$(cd "$(mktemp -d)" && pwd -P)"
cp -R "$1" "${WORK}/NothingEarPC.app"
touch "${WORK}/portable.mode"
mkdir -p "${WORK}/data"
APP="${WORK}/NothingEarPC.app/Contents/MacOS/NothingEarPC"
SETTINGS="${WORK}/data/settings.json"
cat > "${SETTINGS}" <<'JSON'
{
  "Language": "cs", "Theme": "dark", "StartWithWindows": false, "CloseToTray": true, "CheckForUpdates": false,
  "GlobalHotkeysEnabled": true, "Hotkeys": { "ancOn": "Ctrl+Alt+N" },
  "MainWindowBounds": { "Left": 40, "Top": 50, "Width": 940, "Height": 640, "Maximized": false },
  "AppProfiles": [
    { "Id": "a", "Name": "Calculator", "Programs": "calculator", "Trigger": "foreground", "Anc": "transparency" }
  ],
  "RememberedDevices": [
    { "BluetoothAddress": "AA:BB:CC:11:22:33", "DeviceName": "Nothing Ear (Mock)", "Sku": "FEB1C7", "ModelBase": "B171", "ModelJson": "" }
  ]
}
JSON

shot() { screencapture -x "${SHOTS}/$1.png"; }
fail() {
  trap - ERR
  echo "FAILED: $1"
  shot failure || true
  "${APP}" --status || true
  cat "${WORK}/app.log" "${WORK}"/data/Logs/* 2>/dev/null | tail -n 60
  exit 1
}
status() { "${APP}" --status 2>/dev/null | jq -r "$1" 2>/dev/null || true; }
expect() { # description, jq filter, value
  for _ in $(seq 1 60); do
    if [[ "$(status "$2")" == "$3" ]]; then echo "ok: $1"; return; fi
    sleep 0.25
  done
  fail "$1 (wanted $3, got $(status "$2"))"
}
start() {
  "${APP}" --mock >"${WORK}/app.log" 2>&1 &
  APP_PID=$!
}
quit() {
  "${APP}" --quit >/dev/null
  for _ in $(seq 1 40); do
    kill -0 "${APP_PID}" 2>/dev/null || { wait "${APP_PID}" || fail "exit code $?"; return; }
    sleep 0.25
  done
  fail "the app did not quit"
}
events() { osascript -e "tell application \"System Events\" to $1"; }
geometry() { events "tell (first process whose unix id is ${APP_PID}) to get {position, size} of window \"Nothing Ear (PC)\"" | tr -d ' '; }

trap 'fail "line ${LINENO}: ${BASH_COMMAND}"' ERR

start
expect "remembered headphones connect by themselves" .state.isConnected true
expect "noise cancellation is read" .state.anc.mode on
expect "battery is read" .state.battery.right 90
sleep 3
shot main
[[ "$(geometry)" == "40,50,940,640" ]] || fail "window opens where it was (got $(geometry))"
echo "ok: window opens where it was"

"${APP}" --run cycleAnc >/dev/null
expect "command line changes noise control" .state.anc.mode transparency
events "key code 0 using {control down, option down}"
expect "shortcut runs the same action" .state.anc.mode off
events "key code 45 using {control down, option down}"
expect "changed shortcut works" .state.anc.mode on
if "${APP}" --run nonsense >/dev/null 2>&1; then fail "unknown action was accepted"; fi

open -a Calculator
expect "program profile applies to the active program" .state.anc.mode transparency
killall Calculator
open -a Finder
expect "previous setting returns" .state.anc.mode on

"${APP}" --flyout >/dev/null
sleep 3
shot panel
"${APP}" --flyout >/dev/null
"${APP}" --open profiles >/dev/null
sleep 3
shot profiles
events "key code 53"
sleep 1
"${APP}" --open settings >/dev/null
sleep 3
shot settings
events "key code 53"
sleep 1

events "tell (first process whose unix id is ${APP_PID}) to set position of window \"Nothing Ear (PC)\" to {90, 80}"
events "tell (first process whose unix id is ${APP_PID}) to set size of window \"Nothing Ear (PC)\" to {910, 610}"
sleep 1
quit
jq -e '.MainWindowBounds | .Left == 90 and .Top == 80 and .Width == 910 and .Height == 610' "${SETTINGS}" >/dev/null || fail "window was not saved: $(jq -c .MainWindowBounds "${SETTINGS}")"
echo "ok: window position and size are saved"

# A window left on a monitor that is gone must come back to a visible place.
jq '.MainWindowBounds.Left = 5000 | .Theme = "light"' "${SETTINGS}" > "${SETTINGS}.new" && mv "${SETTINGS}.new" "${SETTINGS}"
# This time the earbuds are out of the case.
export EARPC_MOCK_WITHOUT_CASE=1
start
expect "restarts and connects again" .state.isConnected true
expect "last level of the case is remembered" .state.battery.lastCaseLevel 75
LEFT="$(geometry | cut -d, -f1)"
[[ "${LEFT}" -ge 0 && "${LEFT}" -lt 1000 ]] || fail "window is off screen at ${LEFT}"
echo "ok: window returns from a missing monitor"
sleep 2
shot light
"${APP}" --flyout >/dev/null
sleep 3
shot panel-case
"${APP}" --flyout >/dev/null

# Closing keeps the app in the menu bar, still connected; opening it again shows the window.
events "tell (first process whose unix id is ${APP_PID}) to click button 1 of window \"Nothing Ear (PC)\""
sleep 2
expect "stays connected with the window closed" .state.isConnected true
# Shows whether the app answers slowly, or the computer is slow at starting any program.
TIMEFORMAT='answer with the window closed: %R s'
time "${APP}" --run cycleAnc >/dev/null
expect "works with the window closed" .state.anc.mode transparency
TIMEFORMAT='second answer: %R s'
time "${APP}" --status >/dev/null
TIMEFORMAT='starting without asking the app: %R s'
time "${APP}" --version >/dev/null
"${APP}" --show >/dev/null
sleep 1
geometry >/dev/null
echo "ok: window opens again"
quit

if grep -hE '^\[[^]]*\] (ERR|WEB-ERR)' "${WORK}"/data/Logs/*; then fail "the app recorded errors"; fi
if [[ -s "${WORK}/app.log" ]]; then fail "the app wrote messages"; fi
echo "Desktop test passed."
