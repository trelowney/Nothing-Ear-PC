# Nothing Ear (PC) Documentation

See [Desktop layout checks](./desktop-layout.md) for cross-platform dashboard and Windows Settings regression checks.

## Platform documentation

- **[Windows Documentation](./windows/IMPLEMENTATION_PLAN.md)** — Implementation plan, phase architecture notes, and release/verification reports for the Windows (`net10.0-windows` / WebView2 / WinRT) edition under [`docs/windows/`](./windows/).
- **[Linux Documentation](./linux/IMPLEMENTATION_PLAN.md)** — Implementation plan and phased milestone reports for the cross-distro Linux (`net10.0` / GTK3 + WebKitGTK / BlueZ D-Bus) edition under [`docs/linux/`](./linux/).
- **macOS** — The app in `src/mac` calls AppKit, WebKit and IOBluetooth through the Objective-C runtime, so it also compiles on Windows and Linux. `scripts/build-macos-release.sh` packages it and `scripts/test-macos-desktop.sh` tests it, both on a Mac.
