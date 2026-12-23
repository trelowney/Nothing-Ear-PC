[CmdletBinding()]
param(
    [switch]$SkipTests,
    [string]$Version = "",
    [string[]]$Rids = @("linux-x64", "linux-arm64")
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

function Get-PropsValue([string]$Name, [string]$Default) {
    $propsPath = Join-Path $RepoRoot "Directory.Build.props"
    if (Test-Path $propsPath) {
        [xml]$xml = Get-Content $propsPath -Raw
        $node = $xml.Project.PropertyGroup.$Name | Where-Object { $_ } | Select-Object -First 1
        if ($node) { return $node.Trim() }
    }
    return $Default
}

function Resolve-DockerExe {
    $cmd = Get-Command docker -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @()
    if ($env:LOCALAPPDATA) { $candidates += (Join-Path $env:LOCALAPPDATA "Programs\DockerDesktop\resources\bin\docker.exe") }
    if ($env:ProgramFiles) { $candidates += (Join-Path $env:ProgramFiles "Docker\Docker\resources\bin\docker.exe") }
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            $binDir = Split-Path -Parent $candidate
            $env:PATH = "$binDir;$env:PATH"
            return $candidate
        }
    }
    return $null
}

try {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = Get-PropsValue "AppVersion" "2.0.0"
    }
    $EarWebCommit = Get-PropsValue "EarWebCommit" "108c85457722f10475873f84425964cc0414bd1f"

    $EarWebDir = Join-Path $RepoRoot "ear-web"
    $EarWebIndex = Join-Path $EarWebDir "res\index.html"
    if (-not (Test-Path $EarWebIndex)) {
        Write-Host "==> Fetching upstream radiance-project/ear-web ($EarWebCommit) assets..." -ForegroundColor Cyan
        New-Item -ItemType Directory -Force -Path $EarWebDir | Out-Null
        git init $EarWebDir | Out-Null
        git -C $EarWebDir remote add origin https://github.com/radiance-project/ear-web.git
        git -C $EarWebDir fetch --depth 1 origin $EarWebCommit
        if ($LASTEXITCODE -ne 0) { throw "Failed to fetch radiance-project/ear-web at $EarWebCommit" }
        git -C $EarWebDir checkout FETCH_HEAD
        if ($LASTEXITCODE -ne 0) { throw "Failed to checkout radiance-project/ear-web at $EarWebCommit" }
    }

    if (-not $SkipTests) {
        Write-Host "==> Running Linux unit test suite (Release)..." -ForegroundColor Cyan
        dotnet test "src\linux\EarPC.Linux.slnx" -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "Linux dotnet test failed with exit code $LASTEXITCODE" }
    }

    $DistDir = Join-Path $RepoRoot "dist\linux"
    $StageRoot = Join-Path $DistDir "_stage"
    if (Test-Path $StageRoot) { Remove-Item -Recurse -Force $StageRoot }
    New-Item -ItemType Directory -Force -Path $DistDir, $StageRoot | Out-Null

    $DockerExe = Resolve-DockerExe

    foreach ($rid in $Rids) {
        $debArch = if ($rid -eq "linux-arm64") { "arm64" } else { "amd64" }
        $rpmArch = if ($rid -eq "linux-arm64") { "aarch64" } else { "x86_64" }

        $portableStage = Join-Path $StageRoot "portable-$rid\NothingEarPC-Portable-$rid"
        $installedStage = Join-Path $StageRoot "installed-$rid"
        New-Item -ItemType Directory -Force -Path $portableStage, $installedStage | Out-Null

        Write-Host "==> Cross-publishing Portable $rid (v$Version)..." -ForegroundColor Cyan
        dotnet publish "src\linux\EarPC.Linux.App\EarPC.Linux.App.csproj" `
            -c Release `
            -r $rid `
            --self-contained true `
            -p:PortableBuild=true `
            -p:PublishSingleFile=true `
            -p:EnableCompressionInSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -o $portableStage
        if ($LASTEXITCODE -ne 0) { throw "Portable publish failed for $rid" }

        $portableMarker = "Portable mode enabled. Settings and WebKit cache are stored in ./data/ beside NothingEarPC.`n"
        [System.IO.File]::WriteAllText((Join-Path $portableStage "portable.mode"), $portableMarker, (New-Object System.Text.UTF8Encoding $false))
        Copy-Item (Join-Path $RepoRoot "icons\dark_mode.png") (Join-Path $portableStage "nothing-ear-pc.png") -Force
        Copy-Item (Join-Path $RepoRoot "packaging\linux\desktop\nothing-ear-pc.desktop") (Join-Path $portableStage "nothing-ear-pc.desktop") -Force
        Copy-Item (Join-Path $RepoRoot "LICENSE") (Join-Path $portableStage "LICENSE") -Force
        $readmeText = @"
Nothing Ear (PC) v$Version for Linux - Portable Edition ($rid)
================================================================
Run ./NothingEarPC directly (executable bit 0755 is preserved when extracted on Linux).
Settings, remembered Bluetooth devices, and WebKit data are stored in ./data/.

Runtime Dependencies:
- GTK 3 (libgtk-3-0 / gtk3)
- WebKitGTK 4.1 (libwebkit2gtk-4.1-0 / webkit2gtk4.1 / webkit2gtk-4.1; fallback 4.0)
- BlueZ 5 (bluez) + xdg-utils + libicu
"@ -replace "`r`n", "`n"
        [System.IO.File]::WriteAllText((Join-Path $portableStage "README.txt"), $readmeText, (New-Object System.Text.UTF8Encoding $false))

        Write-Host "==> Cross-publishing Desktop/Installed $rid (v$Version)..." -ForegroundColor Cyan
        dotnet publish "src\linux\EarPC.Linux.App\EarPC.Linux.App.csproj" `
            -c Release `
            -r $rid `
            --self-contained true `
            -p:PublishSingleFile=true `
            -p:EnableCompressionInSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -o $installedStage
        if ($LASTEXITCODE -ne 0) { throw "Installed publish failed for $rid" }

        $tarName = "NothingEarPC-Portable-$rid.tar.gz"
        $debName = "NothingEarPC-linux-$debArch.deb"
        $rpmName = "NothingEarPC-linux-$rpmArch.rpm"

        if ($DockerExe) {
            Write-Host "==> Packaging $tarName, $debName, and $rpmName via Docker Linux toolchain..." -ForegroundColor Cyan
            $dockerCmdTemplate = @'
set -euo pipefail
mkdir -p /tmp/pkg-tar /work-out
cp -r '/stage/portable-__RID__/NothingEarPC-Portable-__RID__' /tmp/pkg-tar/
chmod 0755 '/tmp/pkg-tar/NothingEarPC-Portable-__RID__/NothingEarPC'
tar -C /tmp/pkg-tar -czf '/work-out/__TAR_NAME__' 'NothingEarPC-Portable-__RID__'

DEB_ROOT='/tmp/deb-__DEB_ARCH__'
mkdir -p "$DEB_ROOT/DEBIAN" "$DEB_ROOT/opt/nothing-ear-pc" "$DEB_ROOT/usr/bin" \
         "$DEB_ROOT/usr/share/applications" "$DEB_ROOT/usr/share/metainfo" \
         "$DEB_ROOT/usr/share/icons/hicolor/512x512/apps" \
         "$DEB_ROOT/usr/share/doc/nothing-ear-pc"
cp -a '/stage/installed-__RID__/.' "$DEB_ROOT/opt/nothing-ear-pc/"
chmod 0755 "$DEB_ROOT/opt/nothing-ear-pc/NothingEarPC"
ln -s ../../opt/nothing-ear-pc/NothingEarPC "$DEB_ROOT/usr/bin/nothing-ear-pc"
install -m 0644 /repo/packaging/linux/desktop/nothing-ear-pc.desktop "$DEB_ROOT/usr/share/applications/nothing-ear-pc.desktop"
install -m 0644 /repo/packaging/linux/desktop/io.github.mr1124.nothing_ear_pc.metainfo.xml "$DEB_ROOT/usr/share/metainfo/io.github.mr1124.nothing_ear_pc.metainfo.xml"
install -m 0644 /repo/icons/dark_mode.png "$DEB_ROOT/usr/share/icons/hicolor/512x512/apps/nothing-ear-pc.png"
install -m 0644 /repo/LICENSE "$DEB_ROOT/usr/share/doc/nothing-ear-pc/LICENSE"

INSTALLED_SIZE=$(du -sk "$DEB_ROOT/opt" | awk '{print $1}')
awk -v v='__VERSION__' -v a='__DEB_ARCH__' -v s="$INSTALLED_SIZE" \
    '{ gsub(/\$\{VERSION\}/, v); gsub(/\$\{DEB_ARCH\}/, a); gsub(/\$\{INSTALLED_SIZE\}/, s); print }' \
    /repo/packaging/linux/deb/control.in > "$DEB_ROOT/DEBIAN/control"
chmod 0644 "$DEB_ROOT/DEBIAN/control"
install -m 0755 /repo/packaging/linux/deb/prerm "$DEB_ROOT/DEBIAN/prerm"
install -m 0755 /repo/packaging/linux/deb/postinst "$DEB_ROOT/DEBIAN/postinst"
install -m 0755 /repo/packaging/linux/deb/postrm "$DEB_ROOT/DEBIAN/postrm"
dpkg-deb --root-owner-group --build "$DEB_ROOT" '/work-out/__DEB_NAME__'

if command -v rpmbuild >/dev/null 2>&1; then
  RPM_TOP='/tmp/rpmbuild-__RPM_ARCH__'
  mkdir -p "$RPM_TOP"/{BUILD,RPMS,SOURCES,SPECS,SRPMS,SOURCES/payload}
  cp -a '/stage/installed-__RID__/.' "$RPM_TOP/SOURCES/payload/"
  cp /repo/packaging/linux/desktop/nothing-ear-pc.desktop "$RPM_TOP/SOURCES/nothing-ear-pc.desktop"
  cp /repo/packaging/linux/desktop/io.github.mr1124.nothing_ear_pc.metainfo.xml "$RPM_TOP/SOURCES/io.github.mr1124.nothing_ear_pc.metainfo.xml"
  cp /repo/icons/dark_mode.png "$RPM_TOP/SOURCES/nothing-ear-pc.png"
  cp /repo/LICENSE "$RPM_TOP/SOURCES/LICENSE"
  cp /repo/packaging/linux/rpm/nothing-ear-pc.spec "$RPM_TOP/SPECS/nothing-ear-pc.spec"
  rpmbuild --define "_topdir $RPM_TOP" --define "_version __VERSION__" --target '__RPM_ARCH__' -bb "$RPM_TOP/SPECS/nothing-ear-pc.spec"
  BUILT_RPM=$(find "$RPM_TOP/RPMS" -name '*.rpm' | head -n 1)
  if [ -n "$BUILT_RPM" ]; then
    cp "$BUILT_RPM" '/work-out/__RPM_NAME__'
  fi
fi
'@
            $dockerCmd = $dockerCmdTemplate.Replace("__RID__", $rid).Replace("__DEB_ARCH__", $debArch).Replace("__RPM_ARCH__", $rpmArch).Replace("__TAR_NAME__", $tarName).Replace("__DEB_NAME__", $debName).Replace("__RPM_NAME__", $rpmName).Replace("__VERSION__", $Version).Replace("`r`n", "`n")

            $scriptPath = Join-Path $StageRoot "package-$rid.sh"
            [System.IO.File]::WriteAllText($scriptPath, $dockerCmd, (New-Object System.Text.UTF8Encoding $false))

            $img = if (& $DockerExe images -q earpc-ubuntu-smoke:24.04) { "earpc-ubuntu-smoke:24.04" } else { "ubuntu:24.04" }
            & $DockerExe run --rm `
                -v "${RepoRoot}:/repo:ro" `
                -v "${StageRoot}:/stage:ro" `
                -v "${DistDir}:/work-out" `
                $img bash "/stage/package-$rid.sh"
            if ($LASTEXITCODE -ne 0) { throw "Docker packaging failed for $rid" }
        }
        else {
            Write-Host "==> Docker not detected; packaging $tarName natively with tar.exe..." -ForegroundColor Yellow
            $tarParent = Join-Path $StageRoot "portable-$rid"
            & tar.exe -C $tarParent -czf (Join-Path $DistDir $tarName) "NothingEarPC-Portable-$rid"
            if ($LASTEXITCODE -ne 0) { throw "tar packaging failed for $rid" }
        }
    }

    Remove-Item -Recurse -Force $StageRoot

    Write-Host "==> Writing dist\linux\SHA256SUMS.txt (LF)..." -ForegroundColor Cyan
    $Allowlist = @(
        "NothingEarPC-Portable-linux-x64.tar.gz",
        "NothingEarPC-Portable-linux-arm64.tar.gz",
        "NothingEarPC-linux-amd64.deb",
        "NothingEarPC-linux-arm64.deb",
        "NothingEarPC-linux-x86_64.rpm",
        "NothingEarPC-linux-aarch64.rpm",
        "NothingEarPC-x86_64.AppImage",
        "NothingEarPC-aarch64.AppImage"
    )
    $Files = $Allowlist | ForEach-Object { Join-Path $DistDir $_ } | Where-Object { Test-Path $_ } | ForEach-Object { Get-Item $_ }
    $HashLines = foreach ($f in $Files) {
        $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($f.Name)"
    }
    $HashText = ($HashLines -join "`n") + "`n"
    [System.IO.File]::WriteAllText((Join-Path $DistDir "SHA256SUMS.txt"), $HashText, [System.Text.Encoding]::ASCII)

    Write-Host "==> Linux release build complete in dist\linux\:" -ForegroundColor Green
    $Files | Format-Table Name, Length
}
finally {
    Pop-Location
}
