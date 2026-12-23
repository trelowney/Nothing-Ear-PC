# Contributing to Nothing Ear (PC)

Thank you for helping improve **Nothing Ear (PC)**!

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/) (with the Windows Desktop workload when building the Windows host)
- `git` in `PATH` (builds automatically fetch the pinned [`radiance-project/ear-web`](https://github.com/radiance-project/ear-web) commit into `ear-web/` if absent)
- On Linux: GTK 3, WebKitGTK 4.1, BlueZ 5, `libicu`, and `xdg-utils`
- On macOS: macOS 14 or later (the built app runs on macOS 12) and the Xcode command line tools

## Versioning

The single source of truth for the application version and pinned `ear-web` commit SHA is [`Directory.Build.props`](Directory.Build.props). When bumping a release version, also update:

- `CHANGELOG.md`
- `packaging/linux/desktop/io.github.mr1124.nothing_ear_pc.metainfo.xml`
- `packaging/linux/rpm/nothing-ear-pc.spec` (default fallback `%_version`)
- `packaging/linux/arch/PKGBUILD` (`pkgver`)
- `README.md`

## Running Tests

```bash
# Linux / cross-platform suite
dotnet test src/linux/EarPC.Linux.slnx -c Release

# Windows suite (on Windows)
dotnet test src/EarPC.slnx -c Release
```

## Pull Request Guidelines

- Keep changes focused and minimal.
- Add or update unit tests when changing protocol parsing, bridge helpers, settings persistence, or packaging logic.
- Avoid committing generated build artifacts (`dist/`, `bin/`, `obj/`, `ear-web/`).
- All contributions are licensed under **AGPL-3.0-only** (see [LICENSE](LICENSE)).

## Publishing a release

Run the platform tests sequentially and confirm the version in `Directory.Build.props` matches the intended tag. Push the release commit to `main`, then push the matching `vX.Y.Z` tag. The three tag workflows share one draft and attach separate `SHA256SUMS-windows.txt`, `SHA256SUMS-linux.txt` and `SHA256SUMS-macos.txt` manifests. A rerun can replace draft assets only.

Before publishing, confirm all three tag workflows succeeded, check the uploaded files against their platform manifests and replace the generated draft notes with user-facing highlights and upgrade instructions. Publish the draft as the latest stable release. Check every README download link against the release filenames.
