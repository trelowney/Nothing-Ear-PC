#!/usr/bin/env bash
# Drives the real app on a virtual X11 desktop with simulated headphones: shortcuts, program profiles,
# window placement, language and command line. Usage: test-linux-desktop.sh <NothingEarPC> <screenshot folder>
set -euo pipefail

if [[ -z "${EAR_DESKTOP_TEST:-}" ]]; then
  export EAR_DESKTOP_TEST=1
  exec dbus-run-session -- xvfb-run -a -s '-screen 0 1280x900x24' bash "$0" "$@"
fi

SHOTS="$(mkdir -p "$2" && cd "$2" && pwd)"
WORK="$(mktemp -d)"
APP="${WORK}/NothingEarPC"
SETTINGS="${WORK}/data/settings.json"
cp "$1" "${APP}"
mkdir -p "${WORK}/data"
export HOME="${WORK}/home" XDG_RUNTIME_DIR="${WORK}/run"
unset WAYLAND_DISPLAY XDG_SESSION_TYPE
mkdir -p "${HOME}" && mkdir -m 0700 -p "${XDG_RUNTIME_DIR}"

cat > "${SETTINGS}" <<'JSON'
{
  "Language": "cs", "Theme": "system", "StartWithWindows": false, "CloseToTray": false, "CheckForUpdates": false,
  "GlobalHotkeysEnabled": true, "Hotkeys": { "ancOn": "Ctrl+Alt+N" },
  "MainWindowBounds": { "Left": 150, "Top": 80, "Width": 1000, "Height": 700, "Maximized": false },
  "AppProfiles": [
    { "Id": "a", "Name": "Terminal", "Programs": "xterm", "Trigger": "foreground", "Anc": "transparency" }
  ],
  "RememberedDevices": [
    { "BluetoothAddress": "AA:BB:CC:11:22:33", "DeviceName": "Nothing Ear (Mock)", "Sku": "FEB1C7", "ModelBase": "B171", "ModelJson": "" }
  ]
}
JSON

shot() { scrot --overwrite "${SHOTS}/$1.png"; }
fail() {
  trap - ERR
  echo "FAILED: $1"
  shot failure || true
  "${APP}" --status --portable || true
  cat "${WORK}/app.log" "${WORK}"/data/Logs/* 2>/dev/null | tail -n 60
  exit 1
}
status() { "${APP}" --portable --status 2>/dev/null | jq -r "$1" 2>/dev/null || true; }
expect() { # description, jq filter, value
  for _ in $(seq 1 60); do
    if [[ "$(status "$2")" == "$3" ]]; then
      echo "ok: $1"
      return
    fi
    sleep 0.25
  done
  fail "$1 (wanted $3, got $(status "$2"))"
}
# The largest visible window of the app; GTK also keeps small helper windows.
main_window() {
  local id best=0 area=0 WINDOW X Y WIDTH=0 HEIGHT=0 SCREEN
  for id in $(xdotool search --onlyvisible --pid "${APP_PID}" 2>/dev/null || true); do
    eval "$(xdotool getwindowgeometry --shell "${id}" 2>/dev/null)"
    if [[ $((WIDTH * HEIGHT)) -gt ${area} ]]; then area=$((WIDTH * HEIGHT)); best="${id}"; fi
  done
  echo "${best}"
}
geometry() { # sets X, Y, WIDTH and HEIGHT
  X=-9999 Y=-9999 WIDTH=0 HEIGHT=0
  eval "$(xdotool getwindowgeometry --shell "$(main_window)" 2>/dev/null)"
}
start() {
  "${APP}" --portable --mock >"${WORK}/app.log" 2>&1 &
  APP_PID=$!
}
quit() {
  "${APP}" --portable --quit >/dev/null
  for _ in $(seq 1 40); do
    kill -0 "${APP_PID}" 2>/dev/null || { wait "${APP_PID}" || fail "exit code $?"; return; }
    sleep 0.25
  done
  fail "the app did not quit"
}
# Allows for the frame the window manager adds.
near() { local d=$(($1 - $2)); [[ ${d#-} -le 40 ]]; }
expect_geometry() { # description, x, y, width, height
  for _ in $(seq 1 20); do
    geometry
    if near "$X" "$2" && near "$Y" "$3" && near "$WIDTH" "$4" && near "$HEIGHT" "$5"; then
      echo "ok: $1"
      return
    fi
    sleep 0.25
  done
  fail "$1 (got ${X},${Y} ${WIDTH}x${HEIGHT})"
}

trap 'fail "line ${LINENO}: ${BASH_COMMAND}"' ERR

openbox >/dev/null 2>&1 &
sleep 1

# Sound outputs of the computer: the headphones and one that must stay as it is.
pulseaudio -n --daemonize=yes --exit-idle-time=-1 --log-target=file:"${WORK}/pulse.log" \
  -L "module-null-sink sink_name=speakers" -L "module-null-sink sink_name=bluez_output.AA_BB_CC_11_22_33.1" -L module-native-protocol-unix
SINK=bluez_output.AA_BB_CC_11_22_33.1
sink() { LC_ALL=C pactl "get-sink-$1" "${2:-${SINK}}" | grep -oE '[0-9]+%|yes|no' | head -n1; }
expect_sink() { # description, volume or mute, value
  for _ in $(seq 1 20); do
    if [[ "$(sink "$2")" == "$3" ]]; then echo "ok: $1"; return; fi
    sleep 0.25
  done
  fail "$1 (wanted $3, got $(sink "$2"))"
}
pactl set-sink-volume "${SINK}" 40%
pactl set-sink-volume speakers 25%

start
expect "remembered headphones connect by themselves" .state.isConnected true
expect "noise cancellation is read" .state.anc.mode on
# GTK counts the size without the header bar.
expect_geometry "window opens where it was" 150 80 1000 764
sleep 4
shot main

xdotool key ctrl+alt+a
expect "shortcut changes noise control" .state.anc.mode transparency
"${APP}" --portable --run cycleAnc >/dev/null
expect "command line runs the same action" .state.anc.mode off
xdotool key ctrl+alt+n
expect "changed shortcut works" .state.anc.mode on
if "${APP}" --portable --run nonsense >/dev/null 2>&1; then fail "unknown action was accepted"; fi

cp -L "$(command -v xterm)" "${WORK}/otherterm"
xterm &
XTERM_PID=$!
expect "program profile applies to the active window" .state.anc.mode transparency
"${WORK}/otherterm" &
OTHER_PID=$!
expect "previous setting returns when another program is active" .state.anc.mode on
kill "${OTHER_PID}"
expect "program profile applies again" .state.anc.mode transparency
kill "${XTERM_PID}"
expect "previous setting returns when the program is closed" .state.anc.mode on

xdotool key ctrl+alt+f
sleep 2
shot panel
# The wheel moves only the slider, so go down the panel until the volume changes.
PANEL="$(xdotool search --onlyvisible --name 'Quick Control' | tail -n1)"
eval "$(xdotool getwindowgeometry --shell "${PANEL}")"
ROW=0
for ((y = Y + 60; y < Y + HEIGHT - 40; y += 6)); do
  xdotool mousemove $((X + 120)) "$y" click 4
  sleep 0.15
  if [[ "$(sink volume)" != "40%" ]]; then ROW=$((y + 4)); break; fi
done
[[ ${ROW} -gt 0 ]] || fail "the wheel did not change the volume"
expect_sink "the slider changes the volume of the headphones in small steps" volume 42%
xdotool mousemove $((X + WIDTH - 50)) "${ROW}" click 1
expect_sink "the button mutes the headphones" mute yes
sleep 1
shot panel-muted
xdotool click 1
expect_sink "the button ends mute" mute no
[[ "$(sink volume speakers)" == "25%" ]] || fail "another sound output was changed"
pactl set-sink-volume "${SINK}" 80%
sleep 3
shot panel-volume
xdotool key ctrl+alt+f
sleep 1

WINDOW="$(main_window)"
xdotool windowactivate --sync "${WINDOW}"
"${APP}" --portable --open profiles >/dev/null
sleep 3
xdotool search --onlyvisible --name '^Profily a zkratky$' >/dev/null || fail "the profiles window did not open"
shot profiles
xdotool key alt+F4
sleep 1
"${APP}" --portable --open settings >/dev/null
sleep 2
shot settings
xdotool key Escape
sleep 1
if xdotool search --onlyvisible --name 'Nastavení$' >/dev/null; then fail "Escape did not close the settings"; fi

xdotool windowsize --sync "$(main_window)" 980 640
xdotool windowmove --sync "$(main_window)" 260 170
sleep 1
geometry
expected="${X},${Y} ${WIDTH}x${HEIGHT}"
quit
echo "window was at ${expected}, saved as $(jq -c .MainWindowBounds "${SETTINGS}")"
jq -e '.MainWindowBounds.Width >= 940 and .MainWindowBounds.Width <= 1020' "${SETTINGS}" >/dev/null || fail "size was not saved"

# This time the earbuds are out of the case.
export EARPC_MOCK_WITHOUT_CASE=1
start
expect "restarts and connects again" .state.isConnected true
expect "last level of the case is remembered" .state.battery.lastCaseLevel 75
expect_geometry "window returns after a restart" "$X" "$Y" "$WIDTH" "$HEIGHT"
quit

# A window left on a monitor that is gone must come back to a visible place.
jq '.MainWindowBounds.Left = 5000 | .Theme = "light"' "${SETTINGS}" > "${SETTINGS}.new" && mv "${SETTINGS}.new" "${SETTINGS}"
start
expect "starts without the other monitor" .state.isConnected true
geometry
[[ "$X" -ge 0 && "$X" -lt 900 ]] || fail "window is off screen at $X"
sleep 4
shot light
xdotool key ctrl+alt+f
sleep 2
shot panel-case
xdotool key ctrl+alt+f
quit

if grep -iE 'critical|warning|exception' "${WORK}/app.log"; then fail "the app reported problems"; fi
pulseaudio --kill
echo "Desktop test passed."
