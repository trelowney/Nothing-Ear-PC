# Changelog

All notable changes to **Nothing Ear (PC)** are documented in this file.

If you run into any bugs, device connection failures, or UI issues, please [open an issue on GitHub](https://github.com/trelowney/Nothing-Ear-PC/issues/new) with your OS/distro, app version, audio device model, and **Settings → Diagnostics Log** output.

---

## [2.4.1] — 2026-12-31 (trelowney fork)

### Changed
- Smaller downloads. The product images are shrunk to at most 512 pixels when the app is built, which is still more than three times the size shown. The portable EXE for Windows is 85 MB instead of 173 MB. Idea and first version by [iampaulc](https://github.com/trelowney/Nothing-Ear-PC/pull/1).

---

## [2.4.0] — 2026-12-24 (trelowney fork)

### Added
- The codec is shown on Windows without the Alternative A2DP Driver too, with the bitrate and sampling rate when Windows reports them. Windows reports them when the headphones connect, so the bitrate is the agreed one and not a live measurement. Windows allows this only to administrators and to members of the group Performance Log Users; other accounts still see "Connected".

### Fixed
- When the headphones close the connection for a moment, the tray panel keeps their last known battery levels, dimmed, with "Reconnecting..." for up to 30 seconds. Before, the levels vanished at once.
- The tray panel no longer loses the battery of the earbuds while the gesture settings are open in the app window.

---

## [2.3.0] — 2026-12-24 (trelowney fork)

### Added
- The tray panel has a volume slider and a mute button. They change the system volume of the headphones only, even when another sound output is the default. The slider is hidden while the headphones are not a sound output of the computer. On Linux it needs `pactl`.
- The app remembers the battery of the case and shows how long ago it was reported, for example "80% · 2 h ago". Earbuds report the case only while at least one of them is inside it.

---

## [2.2.0] — 2026-12-23 (trelowney fork)

Nobody has tried the Linux and macOS apps with real headphones yet. They were tested automatically with simulated ones.

### Added
- macOS app for Apple silicon and Intel, macOS 12 Monterey or later, as a DMG and a portable ZIP.
- The Linux app has program profiles, saved EQ profiles, custom shortcuts, the personal sound guard, the Czech interface, window memory, the system theme and the update notice.
- `--run <action>` performs any shortcut action from the command line, and `--open profiles` or `--open settings` opens that window.

### Fixed
- A program profile stayed on after its program was closed, if only this app or an empty desktop was left.
- On Linux, quick changes could reach the headphones or the tray panel in the wrong order.
- On Linux, a command sent at the moment the app was starting could leave the app deaf to all later commands.
- On Linux, the selected theme and the save button in Settings were not readable.
- The Linux packages linked to the original project instead of this one.

---

## [2.1.1] — 2026-12-23 (trelowney fork)

### Added
- The Windows app follows the light or dark mode of Windows by default. Settings offers System, Dark and Light. A theme chosen in an earlier version stays.
- Clicking the version number in the title bar checks for updates and offers a new version.
- The title bar, tray panel, settings and connection page say that this is the trelowney edition and link to its GitHub page.

### Fixed
- "Report Issue" led to the original project instead of this one.

---

## [2.1.0] — 2026-12-23 (trelowney fork)

Modified version of MR-1124/Nothing-Ear-PC v2.0.0. The additions are in the Windows app.

### Added
- Program profiles that switch noise control, bass, low latency and EQ, then restore the previous settings.
- Saved 8-band EQ profiles with JSON import and export.
- Configurable global keyboard shortcuts.
- Guard that turns the personal sound profile back on when it switches off by itself.
- Codec, bitrate, sampling rate and bit depth readout for the Alternative A2DP Driver.
- Czech interface and a language setting.
- Automatic updates of the installed and portable Windows app, after asking.
- Overview of all remembered headphones on the connection page, with their connection state.
- The window reopens with its last size, position and monitor, or on the primary monitor when that one is gone.
- `--anc adaptive` command.

### Fixed
- After a short dropout, the app reconnects at once instead of waiting up to 20 seconds.
- The tray panel showed noise control as off, because reading the headphones slowed down while the window was hidden.
- The white marker of noise control and bass was off center in narrower windows.
- During LDAC, the personal sound guard turns the profile on once and shows no messages.
- The log file contained full Bluetooth addresses in some lines.

### Changed
- English is the default on every system. Other languages are chosen in Settings.
- Portable copies no longer start at login by default.
- The update check uses this fork's releases and reports no update when none exist.

---

## [2.0.0] — 2026-12-21

Milestone 4 major feature release: CLI/IPC control API, persistent rotating logs, update checker, low-battery alerts, global hotkeys, lightweight i18n, and optional Windows code signing.

### Fixed
- Equalizer presets now share one layout across device models. Custom keeps the same width as its neighbors, and gain labels appear only when the device page requests them.
- Touch controls open inside the device card with a fixed Back button and a label for the selected bud, case or dial. Returning immediately no longer triggers a delayed overlay. The single-page Quick Settings model also uses the desktop layout.
- Windows Settings now gives Dark and Light equal space and makes the active WRAP state visible. Bass icons retain their contrast in light mode.

### Added
- **CLI / IPC Control API (`src/EarPC.Core/IpcCommandProtocol.cs`)**:
  - Upgraded Windows Named Pipe (`SingleInstanceManager`) and Linux Unix Domain Socket (`LinuxSingleInstanceManager`) to bidirectional JSON request/response while staying backward-compatible with `ACTIVATE`.
  - Added `--help`, `--status`, `--show`/`--activate`, `--flyout`, `--anc`, `--anc-strength`, `--bass`, `--eq`, `--low-latency`, `--in-ear`, `--spatial`, `--find-buds`, and `--quit` CLI flags across both Windows and Linux hosts (ideal for scripts and Wayland/GNOME/KDE/Hyprland custom shortcuts).
- **Persistent Rotating `Logs/` (`src/EarPC.Core/ProtocolDiagnosticsLog.cs`)**:
  - Added `AttachLogDirectory` writing MAC-redacted entries to `Logs/earpc-diagnostics.log` with bounded size rotation (`512 KB`, up to `3` files) on both Windows and Linux.
- **In-App Update Checker (`src/EarPC.Core/UpdateChecker.cs`)**:
  - Added GitHub Releases API semantic-version checking with opt-out startup notification (`CheckForUpdates`) and a **Check Updates** button in both Windows and Linux Settings dialogs.
- **Low-Battery Desktop Notifications (`src/EarPC.Core/LowBatteryMonitor.cs`)**:
  - Added per-component (`Left`/`Right`/`Case`/`Headphones`) discharge tracking with `5%` hysteresis and device/disconnect reset.
  - Wired to Windows `NotifyIcon.ShowBalloonTip` and Linux `notify-send` (safe `ArgumentList` invocation).
- **Opt-In Windows Global Hotkeys (`src/EarPC.App/Services/GlobalHotkeyService.cs`)**:
  - Added `Ctrl+Alt+A` (cycle ANC), `Ctrl+Alt+B` (toggle Ultra Bass), and `Ctrl+Alt+F` (toggle Tray Flyout) via Win32 `RegisterHotKey`, disabled by default until toggled on in Settings.
- **Lightweight i18n (`src/EarPC.Core/LocalizationService.cs`)**:
  - Added `en`/`es`/`fr`/`de` localization catalog with `auto` OS UI language detection and English fallback (wired to Windows tray menu, low-battery notifications, and update status copy).
- **Optional Windows Code Signing**:
  - Added Authenticode signing hook in `scripts/build-release.ps1` gated on `EARPC_CERT_PFX` (with optional `EARPC_CERT_PASSWORD` and `EARPC_TIMESTAMP_URL`).
- **Full Desktop Layout Redesign (Nothing OS × Smoked Monochrome Glass)**:
  - **Connection Hub (`index.html`)**: Replaced the static 50/50 split with a full-width Command Center layout featuring a horizontal Hero Command Bar, inline 3-step onboarding ribbon, conditional Recent Device spotlight strip, full-width hardware showcase grid with segmented pill filter track, expanding search input, staggered entrance choreography, and cursor-tracking radial spotlight glow.
  - **Connected Device Dashboard (`desktop-shell.js`, `desktop-theme.css`, `linux-theme.css`)**: Replaced upstream `ear-web`'s narrow centered mobile column and hidden `< • • • >` carousel across all 20 `MainControl_*` pages with a widescreen **2-Zone Asymmetric Bento Workspace** (Hero Hardware Stage left; Noise Control, Ultra Bass, Equalizer Studio, and Quick Settings/Case all live & visible simultaneously right), while keeping upstream 305px `#selector`/`#selector_bass` geometry pixel-aligned and neutralizing `viewport_scale.js` zooming. Linux WebKitGTK renders the identical Bento layout with single-layer smoked-glass gradients and zero `backdrop-filter: blur()` / fixed `::before` layers to prevent VM tile seams.
  - **Settings & Diagnostics Redesign (`SettingsDialog.xaml(.cs)`, `LinuxSettingsDialog.cs`, `LinuxMainWindow.cs`, `LinuxGtkInterop.cs`)**: Upgraded to a spacious 2-column studio window (`940 × 640` Windows / `920 × 620` Linux) with custom animated pill toggle switches, segmented Dark/Light theme switcher, custom rounded dark/light `ComboBox` dropdown, custom thin ScrollBars, and a full-height filterable (`ALL`/`BT`/`WEB`/`ERR`) color-coded Bluetooth terminal console.
  - **System Tray Flyout Polish (`TrayFlyoutWindow.xaml`)**: Fixed the `v2.0.0`/Sun footer collision via separated grid columns, replaced the stock rectangular `Slider` and sharp `ProgressBar`s with rounded pill/capsule templates, and removed dotted focus outlines.
  - **Mock-BT Self-Test Alignment**: Updated `MainWindow.xaml.cs` and `LinuxMainWindow.cs` mock-BT verification checks from hidden-carousel opacity checks to live Bento visibility assertions.
- **Tests**: Added `Milestone4Tests.cs` covering IPC parsing/roundtrip, `LowBatteryMonitor` hysteresis, `UpdateChecker`, rotating redacted `ProtocolDiagnosticsLog`, and `LocalizationService` (`69` Windows tests, `57` Linux tests).

---

## [1.3.0] — 2026-12-21

Milestone 3 architecture, packaging, licensing, CI/CD, and repository hygiene release.

### Added & Changed
- **Shared Core Extraction (`src/EarPC.Core/`)**:
  - Extracted the 9 pure cross-platform C# files (`AppEnvironment`, `AppSettings`, `BluetoothProtocolConstants`, `FlyoutState`, `IBluetoothSerialTransport`, `IDevicePicker`, `MockNothingBluetoothTransport`, `ProtocolDiagnosticsLog`, `SerialBridgeHost`) out of `EarPC.Bluetooth` into `EarPC.Core` (`net10.0`), referenced directly by both `EarPC.Bluetooth` and `EarPC.Linux.Core` (eliminating source file linking).
- **Single-Source Versioning & Reproducible Upstream Fetch**:
  - Added root `Directory.Build.props` defining `<AppVersion>1.3.0</AppVersion>`, `<EarWebCommit>`, and shared package metadata inherited by all `.csproj` projects.
  - Pinned `radiance-project/ear-web` fetches to commit `108c85457722f10475873f84425964cc0414bd1f` in `.csproj` targets, build scripts, `PKGBUILD`, and GitHub Actions workflows.
  - Parameterized `Package.wxs` (`$(var.AppVersion).0`), `build-release.ps1`, `build-linux-release.ps1`, and `build-linux-release.sh` from `Directory.Build.props`.
- **Licensing & Community Docs**:
  - Added full root `LICENSE` (AGPL-3.0-only) and expanded `packaging/EarPC.Installer/License.rtf` with attribution, disclaimer, no-warranty notice, and license summary.
  - Added `CONTRIBUTING.md`, `SECURITY.md`, `.github/dependabot.yml`, `.github/PULL_REQUEST_TEMPLATE.md`, and `.github/ISSUE_TEMPLATE/{bug_report,device_support,config}.yml`.
- **Windows MSI Installer (`packaging/EarPC.Installer/`)**:
  - Added `PerMachineRegistryComponent` (`HKLM\Software\NothingEarPC\Installed`) alongside ICE43/ICE57-compliant `HKCU` KeyPath on `ShortcutsComponent`.
  - Added `WixToolset.Util.wixext` `util:CloseApplication` to gracefully close running instances on upgrade/uninstall.
  - Added `AutostartCleanupComponent` (`RemoveRegistryValue`) and WebView2 Evergreen Runtime registry searches (`WEBVIEW2_RUNTIME_SYSTEM` / `WEBVIEW2_RUNTIME_USER`).
- **Linux Packaging**:
  - Fixed hicolor icon installation path from `256x256` to the actual `512x512` PNG dimensions across `.deb`, `.rpm`, `.AppImage`, `PKGBUILD`, and Flatpak.
  - Added `$1` action guards to `deb/postinst` and `deb/prerm`, added `deb/postrm`, bundled `LICENSE` in packages and portable tarballs, and fixed `Homepage`/`URL` links to point to the repository. (Hardcoded `libicu*` SONAMEs remain omitted from `deb/control.in` because `libwebkit2gtk-4.1-0` already pulls in the distro-matched `libicu` transitively.)
  - Updated `nothing-ear-pc.spec` with openSUSE/SLE dependency conditionals, `%preun`/`%postun` guards, and `%license LICENSE`.
  - Updated `packaging/linux/arch/PKGBUILD` to be standalone AUR-ready using pinned tag/commit tarballs and `LICENSE` installation.
  - Added initial Flatpak manifest at `packaging/linux/flatpak/io.github.mr1124.nothing_ear_pc.yml`.
  - Removed hardcoded user-specific Docker path in `build-linux-release.ps1` and standardized LF allowlisted `SHA256SUMS.txt` generation across Windows and Linux scripts.
- **CI/CD (`.github/workflows/`)**:
  - Upgraded `linux-release.yml` to Node 24 actions (`actions/checkout@v7`, `actions/setup-dotnet@v5`, `actions/upload-artifact@v6`, `actions/download-artifact@v6`, `softprops/action-gh-release@v3`), added `ubuntu-26.04` (`libicu78`) alongside `ubuntu-24.04` (`libicu74`) in the test matrix, added `appimagetool` packaging, and added a tag-verified `publish-release` job.
  - Added `windows-release.yml` to test, build Portable + MSI, verify `SHA256SUMS.txt`, upload artifacts, and attach tag releases.
- **Minor Fix**: Guarded Linux tray flyout Ultra Bass `-`/`+` buttons when `!_state.Bass.Enabled`.

---

## [1.2.0] — 2026-12-21

Milestone 2 transport resilience, Linux desktop QoL, and Windows multi-monitor/power-management improvements.

### Added & Improved
- **BlueZ & RFCOMM Resilience (Linux)**:
  - Subscribed to `org.freedesktop.DBus.NameOwnerChanged` in `BlueZTransport` to clear stale `Profile1` registrations across `bluetoothd` restarts, added `Volatile`/locked `_systemConnection` management, deferred dropped-connection disposal, safe `fd` cleanup on stream construction failures, proper `UnregisterObject` cleanup on registration errors, and idempotent `DisposeAsync`.
  - Made `BlueZRfcommPort.IsOpen` volatile and synchronized `CloseAsync` vs `HandleRemoteDisconnect` so disconnect calls never race or double-fire.
  - Hardened `LinuxRfcommFdStream`: added `10s` write deadline timeout, threw `IOException` on `POLLERR`/`POLLNVAL` and hard `read()` errors instead of masking as EOF `0`, and avoided disposing `_writeLock` concurrently with active writes.
  - Merged multi-adapter `Connected` state with `||` and deduplicated ports in `BlueZDeviceParser`.
  - Cancelled losing `Task.Delay` timers per iteration and isolated transient exceptions inside `BlueZConnectionMonitor.RunLoopAsync`.
- **Linux Desktop QoL & Hardening**:
  - Extracted `GdkPixbuf` pixels on the GTK thread before async D-Bus tray setup, protected SNI state with `_stateLock`, and watched `org.kde.StatusNotifierWatcher` owner changes for automatic re-registration.
  - Added `--startup` fallback re-showing the main window when no tray host is available (stock GNOME).
  - Consolidated `openDiagnostics` into `LinuxSettingsDialog` matching Windows.
  - Updated `LinuxTrayFlyoutWindow` to respect `HasTransparency`/`HasMid`/`HasAdaptive`, hide dual-connect list when disabled, disable unconnected rows at the `2/2` device limit, and avoid false Wayland top-right snapping on negative X11 multi-monitor coordinates.
  - Wrapped `/dev/dri` enumeration in `try/catch`, narrowed Hyper-V VM detection (no longer misclassifies physical Surface devices), and honored explicit `WEBKIT_DISABLE_COMPOSITING_MODE=0` in `Program.cs`.
  - Scoped `/tmp` single-instance fallback dir by username and sent `SIGTERM` before escalating to `SIGKILL`.
  - Scoped `linux-theme.css` flat-layout rule to `body > .hub-shell` and escaped `%` as `%%` in `XdgAutostartService.EscapeDesktopExecArg`.
  - Added nested `/MainControl/MainControl_<slug>` routing in `LinuxVirtualAssetRouter`.
- **Windows Resilience & UX**:
  - Subscribed to `SystemEvents.PowerModeChanged` (`Resume`) to reset auto-connect state/cooldowns on wake, with exponential auto-connect backoff (`20s → 40s → 80s → 160s → 300s`).
  - Added explicit `WebView2RuntimeNotFoundException` handling with download link guidance.
  - Updated `TrayFlyoutWindow` to anchor on `Screen.FromPoint(cursor).WorkingArea` with per-monitor DPI handling and debounced `BassSlider_ValueChanged` (`120ms`).
- **Tests**: Added unit tests for multi-adapter `BlueZDeviceParser`, `XdgAutostartService` `%` escaping, and nested `/MainControl/MainControl_<slug>` routing (`54` Linux tests, `64` Windows tests).

---

## [1.1.6] — 2026-12-21

Milestone 1 stability, security, and correctness update addressing audit findings across Windows, Linux, and shared WebAssets.

### Fixed
- **Shared WebAssets & Model Controls (`desktop-shell.js`, `serial-polyfill.js`, `index.html`)**:
  - Fixed inverted ANC strength mapping for **Nothing ear (1)** (`B181`: `3 = Low`, `4 = High`).
  - Fixed 3-stage Bass Enhance slider range detection for **CMF Clip Pro** (`B189`) and **Nothing Headphone (a)** (`B186`) by honoring `usesThreeStageBass()`.
  - Added idempotency guard (`__earSerialPolyfillInstalled`), `serial:close` on `reader.cancel()`, bounded `_rxQueue` (`512` chunks), and `30s` request timeouts in `serial-polyfill.js`.
  - Synced `current_page` on carousel dot clicks, debounced `MutationObserver` updates (`120ms`), diffed `contextChanged` / `deviceStatus` IPC messages, paused background `400ms` polling when hidden, wrapped `VersionUtils.isInVersion` in `try/catch`, guarded `prehydrate` model-id matching, cleaned up stale `"Phase 2"` fallback copy, fixed `announcement-banner` date check (`>= 0 && <= 7`), and reset `isConnecting` on auto-connect exceptions.
- **Linux High-Severity Fixes (`src/linux/`)**:
  - Rooted active `PickerDialogSession` and `LinuxSettingsDialog` instances until closed to prevent GC from collecting native GTK signal callbacks.
  - Serialized `window.__earRememberedDevices` as camelCase (`LinuxDesktopBridgeHelpers.SerializeRememberedDevices`) so remembered-device lookup works on Linux without breaking PascalCase `settings.json`.
  - Removed duplicate `<script src="/serial-polyfill.js">` and redundant `/linux-bridge-shim.js` injection from `LinuxVirtualAssetRouter.InjectDesktopLayerIntoMainControlHtml`.
  - Tracked active panel (`Main`/`Quick`/`Eq`) in `LinuxTrayFlyoutWindow` to stop live updates stacking panels, and separated/cleared per-row delegates on `RebuildDualDevices` / `RebuildEqModes`.
  - Fixed auto-connect suppression: stopped suppressing on every `serial:close` (FastPair handshake), suppressed on explicit **Home** click, cleared suppression on manual `DeviceAuthorized`, closed open ports on navigation, and made `_activeBluetoothAddress` volatile-safe.
  - Added `_isShuttingDown` guard and `g_idle_add == 0` handle cleanup in `MarshalToGtk` + pending-TCS completion during shutdown to prevent exit hangs and leaked `GCHandle`s.
  - Replaced stale `"1.1.3"` fallback in `Program.cs --version` with `LinuxDesktopBridgeHelpers.GetAppVersion()`.
- **Windows / Shared Concurrency, Security & Persistence (`src/EarPC.Bluetooth/`, `src/EarPC.App/`)**:
  - Enforced `IsVirtualOriginUri(e.Source)` origin validation in `MainWindow.Core_WebMessageReceived`.
  - Switched auto-connect tracking collections to `ConcurrentDictionary`, synchronized `_settings` access under `_settingsLock`, and made `AppSettingsStore.Save` atomic (`.tmp` + overwrite move) with corrupt-file `.bak` backup on load.
  - Hardened `SerialBridgeHost`: `try/catch` JSON parsing + `ValueKind` checks, Bluetooth service UUID allowlist, `64 KB` write payload limit, atomic `_openCloseLock` open slot reservation, and bounded `ReadTask` wait before disposing `Cts`.
  - Fixed `SingleInstanceManager.Dispose()` race by waiting briefly for `_listenTask`, guarded `App.xaml.cs` `Dispatcher.Invoke` against shutdown, and updated `WinRtRfcommTransport` to recreate `StreamSocket` on fallback retry, observe faulted timed-out tasks, make `IsOpen` volatile, and synchronize `CloseAsync` with `_writeLock`.
  - Added `MaxSummaryLength` truncation (`500` chars) and `RedactMacAddresses()` helper in `ProtocolDiagnosticsLog`.

### Docs
- Corrected `[1.1.4]` changelog note to reflect that `packaging/linux/deb/control.in` intentionally omits explicit `libicu*` dependencies so `libwebkit2gtk` pulls each distro's matching ICU library across Ubuntu 22.04–26.04+.

---

## [1.1.5] — 2026-12-21

Hotfix addressing **Nothing Ear (a)** / Noise Control Panel UI responsiveness ([#1](https://github.com/MR-1124/Nothing-Ear-PC/issues/1)).

### Fixed
- **Noise Control Panel UI Responsiveness (`desktop-shell.js`)**:
  - Pre-hydrated `modelSpecs` from `/js/ear_config_file.json` on `MainControl_*` load (and guarded `setModelBase()` so it doesn't revert `modelSpecs` back to a raw JSON string), enabling `ancSupported()` and ANC controls immediately without blocking solely on `readFirmware()`. Multi-config models with differing `ancLevel` (`B157` ear (stick)) remain safely deferred until firmware version is known.
  - Guarded `setANC()` when `modelSpecs` is unhydrated so clicks await hydration instead of silently transmitting stale `ANC_type = 1` (Transparency), and wrapped `readANC` (`0xC01E` / `0xE003`) to replay queued ANC state once config loads.
  - Normalized inline `!important` fill styles on `#ANC_on`, `#trans_on`, and `#anc_off` for reliable Dark/Light contrast across WebKitGTK and WebView2.

### Added
- **WebView Diagnostics Forwarding (`Windows` & `Linux`)**: Forwarded JS errors, unhandled rejections, config fetch failures, and pre-hydration status (`WEB` / `WEB-WARN` / `WEB-ERR`) into **Settings → Diagnostics Log**.
- **Stricter Linux Mock-BT Verification**: `--mock-bt-test` now asserts live ANC DOM updates (`ancSupportedNow`, `#selector` offset, icon fill priority, and active strength dot height) alongside SPP command bytes.

---

## [1.1.4] — 2026-12-04

Cross-platform **Linux Edition** launch alongside Windows stability, theming, and version-visibility updates across both platforms.

### Added
- **Full Cross-Platform Linux Edition (`x64` / `amd64` & `arm64` / `aarch64`)**:
  - Native **GTK 3 + WebKitGTK 4.1** desktop host (`EarPC.Linux.App`) and headless WebKit/serial bridge core (`EarPC.Linux.Core`).
  - Unprivileged **BlueZ 5 D-Bus** Bluetooth Classic RFCOMM bridge (`EarPC.Linux.Bluetooth` using `Tmds.DBus`, `org.bluez.Device1`, `ProfileManager1`, and `Profile1` Unix FD RFCOMM sockets).
  - **StatusNotifierItem + DBusMenu** system tray integration, GTK Quick-Control Flyout (Left/Right/Case battery, Noise Control, Bass Enhance, Equalizer presets, Quick Settings), Light/Dark themes, XDG desktop autostart (`~/.config/autostart/nothing-ear-pc.desktop`), UDS single-instance lock, and native Settings & Diagnostics dialog.
  - Native Linux distribution packages: `.deb` (Ubuntu 22.04–26.04+ / Debian / Pop!_OS / Mint), `.rpm` (Fedora / RHEL / openSUSE), Portable `.tar.gz`, and Arch `PKGBUILD`.
  - GitHub Actions Linux CI & packaging workflow (`.github/workflows/linux-release.yml`).
- **In-App Version Display (`v1.1.4`) Across Windows & Linux**:
  - Displayed version badge/label across the Windows & Linux main window title bars, **Settings & Diagnostics** dialogs, System Tray flyouts (`FlyoutVersionText` / `QsAppVersionText` on Windows; firmware & footer labels on Linux), and desktop web shell footers.

### Fixed
- **Windows Dark/Light System Tray Flyout Text Visibility**:
  - Fixed WPF freezing `SolidColorBrush` resources referenced by sealed styles/templates (`FlyoutTextPrimaryBrush`, `FlyoutTextSecondaryBrush`, `FlyoutBtnBgBrush`, `FlyoutIconIdleFgBrush`) before theme animations ran, which previously left Light-mode dark text colors (`#18181B` / `#3F3F46` / `#52525B`) stuck over `#141416` Dark-mode flyout backgrounds.
  - Animated mutable brushes prior to inserting into the `ResourceDictionary`, disabled animations when the flyout is hidden (`animate && IsVisible`), replaced hardcoded Quick Settings icon backgrounds with `{DynamicResource FlyoutBtnBgBrush}`, and re-applied live state on theme switches.
- **Linux BlueZ RFCOMM, Theme & VM Compatibility Fixes**:
  - Fixed `Operation not supported for AutoConnect Connection` on BlueZ kernels/distros (including Arch / EndeavourOS and Ubuntu) by connecting with explicit RFCOMM / SDP probing rather than unsupported `AutoConnect` flags.
  - Fixed Ubuntu 25.x / 26.x `.deb` dependency compatibility by omitting hardcoded `libicu*` entries in `packaging/linux/deb/control.in` so `libwebkit2gtk-4.1-0 | libwebkit2gtk-4.0-37` pulls each distro's matching ICU package.
  - Fixed Light/Dark contrast visibility issues in the Linux desktop shell, HeaderBar pills, flyout controls, Linux Bluetooth Settings prompt wording, and WebKitGTK hardware hover / VM rendering glitches.

### Changed
- Reorganized platform build scripts and outputs into `dist/windows/` and `dist/linux/` with per-platform `SHA256SUMS.txt`.
- Organized platform architecture & milestone documentation under `docs/windows/` and `docs/linux/`.
- Expanded automated test coverage to **62 Windows tests** (`EarPC.Tests`) and **52 Linux tests** (`EarPC.Linux.Tests`).

---

## [1.1.0] — 2026-12-02

### Added
- **System Tray Quick-Control Flyout** (`NotifyIcon` left-click panel): live Left/Right/Case/Headphone battery bars, ANC/Transparency modes & intensity, Bass Enhance, Equalizer presets, and Quick Settings (In-Ear Detection, Low Latency, Spatial Audio, Dual Connection switcher, Find Buds, Firmware info).
- **Light Mode & Dark Mode** with smooth animated transitions and custom rounded-squircle dark/light/transparent icons across executable, MSI installer, title bar, Connection Hub, and tray.
- **Start with Windows** (`HKCU\...\Run`) and background **Auto-Detect & Auto-Connect** for remembered earbuds.

### Fixed
- Recovered FastPair silent timeouts automatically via Remembered Devices / device-name SPP fallback.
- Fixed Ultra Bass / Quick Settings pane overlap when paging forward via carousel arrow.
- Updated publisher/installer attribution to **MR-1124** while preserving upstream `ear-web` credits.

---

## [1.0.0] — 2026-11-29

### Added
- Initial Windows (`win-x64`) release of **Nothing Ear (PC)** (`NothingEarPC-Setup-win-x64.msi`, `NothingEarPC-Portable-win-x64.exe`, `NothingEarPC-Portable-win-x64.zip`).
- Native WinRT Bluetooth Classic RFCOMM bridge (`RfcommDeviceService` & `StreamSocket`) wrapping `radiance-project/ear-web`.
- Custom frameless title bar with live device/battery pill, searchable 20-model Connection Hub, system tray telemetry tooltip, Close/Minimize-to-Tray options, single-instance focus guard, and diagnostics packet log.
