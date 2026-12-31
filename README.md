<div align="center">

<img src="icons/transparent.png" alt="" width="84" />

# Nothing Ear (PC)

**Control your Nothing and CMF earbuds or headphones from Windows, Linux and macOS.**

[![License](https://img.shields.io/badge/license-AGPL--3.0-242428?style=flat-square)](LICENSE)

[**What this fork adds**](#what-this-fork-adds) · [Get the app](#get-the-app) · [First connection](#first-connection) · [Screenshots](#screenshots) · [Supported devices](#supported-devices) · [Changelog](CHANGELOG.md)

</div>

Check each earbud’s battery, switch to transparency mode or tune the bass without reaching for your phone. Open the tray panel to change settings while your music or game stays on screen.

> **This is a modified version** of [MR-1124/Nothing-Ear-PC](https://github.com/MR-1124/Nothing-Ear-PC) v2.0.0, changed in December 2026. The original app is the work of MR-1124. Report problems with the additions below [here](https://github.com/trelowney/Nothing-Ear-PC/issues), not to the original author.

## What this fork adds

The additions work in the Windows, Linux and macOS apps unless a point says otherwise.

> **Nobody has tried the Linux and macOS apps with real headphones yet.** They pass automated tests on real Ubuntu and macOS systems, but only with simulated headphones. See [What has been tested](#what-has-been-tested).

- **macOS app.** New in this fork, for Apple silicon and Intel. It uses the system's own window, menu bar and Bluetooth.

- **Program profiles.** Switch noise control, bass, low latency and EQ when a chosen program is in the foreground or running. Your previous settings return when no profile matches.
- **Saved EQ profiles.** Store any number of 8-band equalizer profiles, load the one held in the headphones, and import or export them as JSON. Needs a model with the advanced equalizer.
- **Custom keyboard shortcuts.** Choose your own key combinations in the Profiles window.
- **Personal sound profile guard.** Turns the personal sound profile back on when it switches off by itself. Turning it off in this app is respected. Turning it off from your phone is not recognized, so the guard turns it on again. During LDAC it tries only once and stays silent, because the headphones may refuse the profile then. You can disable the guard in Settings.
- **Headphone volume in the tray panel.** A slider and a mute button for the system volume of the headphones. Other sound outputs stay as they are.
- **Last known case battery.** Earbuds report the case only while at least one of them is inside it. At other times, the app shows the last level and how long ago it was reported.
- **Codec readout.** Shows the codec, bitrate and sampling rate on Windows. With the separate, paid [Alternative A2DP Driver](https://www.bluetoothgoodies.com/a2dp/), the values are live and include the bit depth. Without it, the app shows what Windows reports when the headphones connect; this works for administrators and for members of the Windows group Performance Log Users. SBC and AAC were tried with real headphones, aptX was not. This app does not include the driver and does not add LDAC support by itself.
- **Czech interface.** English is the default on every system. Choose Čeština in **Settings → Language** and restart the app.
- **Updates.** Windows updates itself after asking. Linux and macOS announce a new version. See [Updates](#updates).
- **All your headphones at a glance.** The connection page lists every pair you used, its model and whether it is connected right now. The app reconnects to them by itself, also from the tray.
- **Window memory.** The window reopens with its last size, position and monitor. If that monitor is gone, it opens on the primary one.
- **Portable copies** no longer start at login unless you turn that on.

### Program profiles

1. Open **Profiles** and add a profile.
2. Enter one or more programs, for example `game.exe, discord.exe` on Windows or `firefox, discord` on Linux and macOS.
3. Choose whether the program has to be in the foreground or just running.
4. Set only what should change. Everything else stays as it is.

On Linux, the foreground option and global shortcuts need an X11 session. Under Wayland, use the running option and bind `nothing-ear-pc --run <action>` to a key in your system settings.

The first matching profile in the list wins. If the app crashes while a profile is active, its settings stay on the headphones.

### Personal sound profile and LDAC

The guard turns the profile back on when it switches off by itself, up to three times per connection. During LDAC it tries once and shows no message, because the headphones may refuse the profile then. After LDAC ends, it tries again. Whether the profile is audible during LDAC has not been confirmed.

### Updates

The Windows app checks this repository at startup and once a day. When a new version exists, it asks whether to update. If you agree, it downloads the file, compares it with the checksum published by GitHub, replaces itself and starts again. Your settings stay in place.

- **Portable** needs no other confirmation. Keep it in a writable folder.
- **Installed** also asks for administrator rights, because it lives in Program Files.

The files are not code-signed, so Windows may warn about an unknown publisher. You can turn the check off in Settings. Click the version number in the title bar to check at any time. On Linux and macOS, the app announces a new version and opens its download page. You install it yourself.

### What has been tested

| Area | How |
| --- | --- |
| Saved EQ, returning to the previous EQ, personal sound guard, LDAC readout, headphone volume, reconnecting from the tray | One pair of Nothing earbuds (B171) on Windows 11 |
| Noise control, bass and low latency inside program profiles, more than one pair of headphones | Simulated only |
| SBC and AAC readout | Not tested |
| Linux app: connecting, noise control, headphone volume, program profiles, shortcuts, window memory | Automated tests on Ubuntu 24.04 and 26.04 desktops under X11, with simulated headphones. **Not tried with real headphones**, on Wayland or on other distributions. |
| macOS app: the same areas except headphone volume, which was tried only on the sound output of the test computer | Automated tests on macOS 26 on Apple silicon, the Intel version through Rosetta, with simulated headphones. **Not tried with real headphones, nor on macOS 12 to 14.** |

## Get the app

| Windows 10 / 11 · x64 | |
| --- | --- |
| **Installer** | [NothingEarPC-Setup-win-x64.msi](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Setup-win-x64.msi) |
| **Portable** | [EXE](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-win-x64.exe) · [ZIP](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-win-x64.zip) |

| **Linux** | Package |
| --- | --- |
| x64 | [Debian / Ubuntu](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-linux-amd64.deb) · [RPM](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-linux-x86_64.rpm) · [AppImage](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-x86_64.AppImage) · [tar.gz](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-linux-x64.tar.gz) |
| ARM64 | [Debian / Ubuntu](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-linux-arm64.deb) · [RPM](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-linux-aarch64.rpm) · [AppImage](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-aarch64.AppImage) · [tar.gz](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-linux-arm64.tar.gz) |

| **macOS** 12 Monterey or later | Package |
| --- | --- |
| Apple silicon (M1 and newer) | [DMG](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-macos-arm64.dmg) · [Portable ZIP](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-macos-arm64.zip) |
| Intel | [DMG](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-macos-x64.dmg) · [Portable ZIP](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-macos-x64.zip) |

The Windows installer replaces the original Nothing Ear (PC) if you have it installed and keeps its settings. The Linux packages use the original package name too. Get the original app from the [upstream releases](https://github.com/MR-1124/Nothing-Ear-PC/releases/latest).

**Windows** requires Windows 10 build 19041 or later, Bluetooth Classic and the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). The portable EXE stores settings in a `data` folder beside the executable, so keep that folder when replacing the app.

**Linux** requires BlueZ 5, GTK 3, WebKitGTK 4.1 or 4.0, ICU and xdg-utils. On GNOME, enable an AppIndicator extension for tray support or use the **Panel** button in the window. The volume slider needs `pactl` (package `pulseaudio-utils` or `libpulse`), which most distributions already have.

**macOS** blocks the app at first, because it is not signed with a paid Apple certificate. If you trust it, open it once, then choose **System Settings → Privacy & Security → Open Anyway** (on macOS 12, **System Preferences → Security & Privacy**). Or drag the app to Applications and run:

```bash
xattr -dr com.apple.quarantine /Applications/NothingEarPC.app
```

The portable ZIP explains the same step for its folder. Allow Bluetooth when macOS asks.

## First connection

1. Pair the device in your computer’s Bluetooth settings.
2. Keep both earbuds out of the charging case or turn on your headphones. Confirm the computer has connected to them.
3. Open **Nothing Ear (PC)**, select **Connect Device** and choose the paired device.
4. Select an earbud on the dashboard to customize gestures. The back arrow returns you to battery levels.

## Screenshots

Select an image for the full-size view. These captures come from the original v2.0.0 and do not show this fork's additions. They were taken with the app’s simulated Bluetooth device and sample readings.

| **Connection hub** · Search 20 models | **Dashboard** · Battery, ANC and EQ |
| :---: | :---: |
| [![Device gallery with Nothing and CMF filters](img/Screenshot_Home.png)](img/Screenshot_Home.png) | [![Connected earbuds, equalizer curve and quick settings](img/Connected_Page.png)](img/Connected_Page.png) |
| **Touch controls** · Configure each earbud | **Settings** · Light mode and diagnostics |
| [![Right earbud gesture assignments alongside audio controls](img/Gestures.png)](img/Gestures.png) | [![Windows settings and Bluetooth console](img/Settings.png)](img/Settings.png) |

## What you can control

| Task | Available controls |
| --- | --- |
| Tune your sound | Noise cancellation, transparency, bass enhancement, EQ presets, custom EQ and spatial audio |
| Customize your device | Touch gestures, in-ear detection, low latency and dual connection |
| Check your device | Earbud, headphone and case battery levels, low-battery alerts, firmware version and Find My Earbuds |
| Keep controls nearby | Tray flyout with a volume slider, launch at login, automatic reconnection and light or dark mode, by default the same as in the system |

Features depend on your model and firmware. The app communicates directly with your device using Windows WinRT, Linux BlueZ or macOS IOBluetooth.

### Shortcuts and automation

Enable global shortcuts in **Settings**. By default, **Ctrl + Alt + A** cycles noise control, **Ctrl + Alt + B** toggles bass enhancement and **Ctrl + Alt + F** opens or closes the tray panel. On macOS, use Control and Option. Change them in **Profiles**.

With the app running, use a second invocation to read status or change settings. Try these commands in the Windows portable folder.

```powershell
.\NothingEarPC-Portable-win-x64.exe --status
.\NothingEarPC-Portable-win-x64.exe --anc transparency
.\NothingEarPC-Portable-win-x64.exe --flyout
```

On Linux, use `nothing-ear-pc` for an installed package or `./NothingEarPC` in the portable folder. On macOS, use `/Applications/NothingEarPC.app/Contents/MacOS/NothingEarPC`. Run with `--help` for the full command list.

## Supported devices

| Nothing | CMF by Nothing |
|---|---|
| Nothing ear (1) | CMF Buds Pro |
| Nothing ear (stick) | CMF Buds |
| Nothing ear (2) | CMF Neckband Pro |
| Nothing Ear | CMF Buds Pro 2 |
| Nothing Ear (a) | CMF Buds 2 |
| Nothing Ear (open) | CMF Buds 2 Plus |
| Nothing Ear (3) | CMF Buds 2a |
| Nothing Ear (3a) | CMF Headphone Pro |
| Nothing Headphone (1) | CMF Clip Pro |
| Nothing Headphone (a) | |
| Nothing Headphone (1) Pro | |

## Troubleshooting

- **The picker is empty.** Check the device is paired and connected to this computer. If it is connected to a different host, disconnect that host and try again.
- **A control is missing.** Check whether your model supports it. Include the exact model and firmware when [requesting device support](https://github.com/trelowney/Nothing-Ear-PC/issues/new/choose).
- **A connection fails.** Open **Settings → Bluetooth Console**, reproduce the issue and review the relevant lines before sharing them. Include the app version and operating system in your [bug report](https://github.com/trelowney/Nothing-Ear-PC/issues/new/choose). Report security concerns [privately](SECURITY.md).

## Build from source

Install Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The first build fetches [ear-web](https://github.com/radiance-project/ear-web) at the revision in [Directory.Build.props](Directory.Build.props). Run the builds sequentially when sharing a checkout.

| Target | Run tests | Build packages |
| --- | --- | --- |
| Windows | `dotnet test src/EarPC.slnx -c Release` | `powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1` |
| Linux | `dotnet test src/linux/EarPC.Linux.slnx -c Release` | `bash scripts/build-linux-release.sh all` |
| macOS | `NothingEarPC --self-test` on the built app | `bash scripts/build-macos-release.sh osx-arm64` or `osx-x64` |

The downloads contain smaller product images. To get the same in your own packages, install [Pillow](https://pypi.org/project/pillow/) and run `python scripts/optimize-ear-web.py` once ear-web has been fetched, before you build.

Outputs go to `dist/windows/`, `dist/linux/` and `dist/macos/`. Linux packaging uses `dpkg-deb`, `rpmbuild` and `appimagetool` when available. See the [Arch recipe](packaging/linux/arch/PKGBUILD), [Flatpak manifest](packaging/linux/flatpak/io.github.mr1124.nothing_ear_pc.yml), [developer documentation](docs/README.md) and [contribution guide](CONTRIBUTING.md).

## License

This fork keeps the license of the original project, [AGPL-3.0-only](LICENSE). You may use, change and share it. If you distribute a changed version or let others use it over a network, you must offer its source code under the same license.

## Credits

Original app built by [MR-1124](https://github.com/MR-1124) with [radiance-project/ear-web](https://github.com/radiance-project/ear-web). Thanks to RapidZapper, Bendix and DerrenGoneDigital for the upstream work, and to [iampaulc](https://github.com/iampaulc) for the smaller downloads.

[AGPL-3.0-only](LICENSE) · [Changelog](CHANGELOG.md) · [Support the original author](https://buymeacoffee.com/mr1124)

*Nothing Ear (PC) is an unofficial companion app. Nothing Technology Limited does not sponsor or endorse it.*
