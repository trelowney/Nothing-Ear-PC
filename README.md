<div align="center">

<img src="icons/transparent.png" alt="" width="84" />

# Nothing Ear (PC)

**Control your Nothing and CMF earbuds or headphones from Windows and Linux.**

[![License](https://img.shields.io/badge/license-AGPL--3.0-242428?style=flat-square)](LICENSE)

[**What this fork adds**](#what-this-fork-adds) · [Get the app](#get-the-app) · [First connection](#first-connection) · [Screenshots](#screenshots) · [Supported devices](#supported-devices) · [Changelog](CHANGELOG.md)

</div>

Check each earbud’s battery, switch to transparency mode or tune the bass without reaching for your phone. Open the tray panel to change settings while your music or game stays on screen.

> **This is a modified version** of [MR-1124/Nothing-Ear-PC](https://github.com/MR-1124/Nothing-Ear-PC) v2.0.0, changed in December 2026. The original app is the work of MR-1124. Report problems with the additions below [here](https://github.com/trelowney/Nothing-Ear-PC/issues), not to the original author.

## What this fork adds

These additions are in the **Windows** app. The Linux app is unchanged apart from code it shares with the Windows version.

- **Program profiles.** Switch noise control, bass, low latency and EQ when a chosen program is in the foreground or running. Your previous settings return when no profile matches.
- **Saved EQ profiles.** Store any number of 8-band equalizer profiles, load the one held in the headphones, and import or export them as JSON. Needs a model with the advanced equalizer.
- **Custom keyboard shortcuts.** Choose your own key combinations in the Profiles window.
- **Personal sound profile guard.** Turns the personal sound profile back on when it switches off by itself. Turning it off in this app is respected. Turning it off from your phone is not recognized, so the guard turns it on again. During LDAC it tries only once and stays silent, because the headphones may refuse the profile then. You can disable the guard in Settings.
- **Live codec readout.** Shows the codec, bitrate, sampling rate and bit depth when the separate, paid [Alternative A2DP Driver](https://www.bluetoothgoodies.com/a2dp/) is installed. This app does not include the driver and does not add LDAC support by itself.
- **Czech interface.** English is the default. Change the language in Settings.
- **Automatic updates.** The Windows app checks this repository at startup and once a day. When a new version exists, it asks whether to update. If you agree, it downloads the file, compares it with the checksum published by GitHub, replaces itself and starts again. Your settings stay in place. The installed edition also needs you to confirm administrator rights. The files are not code-signed, so Windows may warn about an unknown publisher.
- **Portable copies** no longer start at login unless you turn that on.

### What has been tested

Tested on Windows 11 with one pair of Nothing earbuds (B171): saved EQ, restoring the previous EQ, the personal sound profile guard and the LDAC readout. Noise control, bass and low latency inside program profiles were tested only with the simulated device. The SBC and AAC readout and the Linux build have not been tested.

If the app crashes while a program profile is active, the settings from that profile stay on the headphones.

## Get the app

| Windows 10 / 11 · x64 | |
| --- | --- |
| **Installer** | [NothingEarPC-Setup-win-x64.msi](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Setup-win-x64.msi) |
| **Portable** | [EXE](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-win-x64.exe) · [ZIP](https://github.com/trelowney/Nothing-Ear-PC/releases/latest/download/NothingEarPC-Portable-win-x64.zip) |

The installer replaces the original Nothing Ear (PC) if you have it installed and keeps its settings. For the original app, including Linux packages, use the [upstream releases](https://github.com/MR-1124/Nothing-Ear-PC/releases/latest).

**Windows** requires Windows 10 build 19041 or later, Bluetooth Classic and the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). Keep the portable EXE in a writable folder. It stores settings in a `data` folder beside the executable, so keep that folder when replacing the app.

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
| Keep controls nearby | Tray flyout, launch at login, automatic reconnection and light or dark mode |

Features depend on your model and firmware. The app communicates directly with your device using Windows WinRT or Linux BlueZ.

### Shortcuts and automation

In the Windows app, enable global shortcuts in **Settings**. By default, **Ctrl + Alt + A** cycles noise control, **Ctrl + Alt + B** toggles bass enhancement and **Ctrl + Alt + F** opens or closes the tray panel. Change them in **Profiles**.

With the app running, use a second invocation to read status or change settings. Try these commands in the Windows portable folder.

```powershell
.\NothingEarPC-Portable-win-x64.exe --status
.\NothingEarPC-Portable-win-x64.exe --anc transparency
.\NothingEarPC-Portable-win-x64.exe --flyout
```

On Linux, use `nothing-ear-pc` for an installed package or `./NothingEarPC` in the portable folder. Run with `--help` for the full command list.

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

Outputs go to `dist/windows/` and `dist/linux/`. Linux packaging uses `dpkg-deb`, `rpmbuild` and `appimagetool` when available. See the [Arch recipe](packaging/linux/arch/PKGBUILD), [Flatpak manifest](packaging/linux/flatpak/io.github.mr1124.nothing_ear_pc.yml), [developer documentation](docs/README.md) and [contribution guide](CONTRIBUTING.md).

## Credits

Original app built by [MR-1124](https://github.com/MR-1124) with [radiance-project/ear-web](https://github.com/radiance-project/ear-web). Thanks to RapidZapper, Bendix and DerrenGoneDigital for the upstream work.

[AGPL-3.0-only](LICENSE) · [Changelog](CHANGELOG.md) · [Support the original author](https://buymeacoffee.com/mr1124)

*Nothing Ear (PC) is an unofficial companion app. Nothing Technology Limited does not sponsor or endorse it.*
