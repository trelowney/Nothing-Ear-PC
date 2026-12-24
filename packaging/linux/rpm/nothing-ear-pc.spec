%global debug_package %{nil}
%global _build_id_links none
%global __strip /bin/true

Name:           nothing-ear-pc
Version:        %{?_version:%{_version}}%{!?_version:2.3.0}
Release:        1%{?dist}
Summary:        Native desktop companion for Nothing and CMF audio devices
License:        AGPL-3.0-only
URL:            https://github.com/trelowney/Nothing-Ear-PC

%if 0%{?suse_version}
Requires:       libgtk-3-0
Requires:       libwebkit2gtk-4_1-0
Requires:       bluez
Requires:       xdg-utils
Requires:       libicu
%else
Requires:       gtk3
Requires:       webkit2gtk4.1
Requires:       bluez
Requires:       xdg-utils
Requires:       libicu
%endif

Recommends:     pulseaudio-utils

%description
Desktop companion for Nothing and CMF earbuds and headphones on Linux.
Supports ANC/Transparency, Equalizer presets, Ultra Bass, Low Latency,
Dual Connection, StatusNotifierItem tray flyout, and background auto-connect
via BlueZ D-Bus RFCOMM.

%install
rm -rf %{buildroot}
mkdir -p %{buildroot}/opt/nothing-ear-pc
mkdir -p %{buildroot}/usr/bin
mkdir -p %{buildroot}/usr/share/applications
mkdir -p %{buildroot}/usr/share/metainfo
mkdir -p %{buildroot}/usr/share/icons/hicolor/512x512/apps

cp -a %{_sourcedir}/payload/* %{buildroot}/opt/nothing-ear-pc/
chmod 0755 %{buildroot}/opt/nothing-ear-pc/NothingEarPC
ln -s ../../opt/nothing-ear-pc/NothingEarPC %{buildroot}/usr/bin/nothing-ear-pc
install -m 0644 %{_sourcedir}/nothing-ear-pc.desktop %{buildroot}/usr/share/applications/nothing-ear-pc.desktop
install -m 0644 %{_sourcedir}/io.github.mr1124.nothing_ear_pc.metainfo.xml %{buildroot}/usr/share/metainfo/io.github.mr1124.nothing_ear_pc.metainfo.xml
install -m 0644 %{_sourcedir}/nothing-ear-pc.png %{buildroot}/usr/share/icons/hicolor/512x512/apps/nothing-ear-pc.png
cp -p %{_sourcedir}/LICENSE LICENSE

%pre
pkill -x NothingEarPC >/dev/null 2>&1 || true

%post
pkill -x NothingEarPC >/dev/null 2>&1 || true
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications >/dev/null 2>&1 || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor >/dev/null 2>&1 || true
fi

%preun
if [ "$1" -eq 0 ]; then
  pkill -x NothingEarPC >/dev/null 2>&1 || true
fi

%postun
if [ "$1" -eq 0 ]; then
  if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications >/dev/null 2>&1 || true
  fi
  if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor >/dev/null 2>&1 || true
  fi
fi

%files
%license LICENSE
/opt/nothing-ear-pc
/usr/bin/nothing-ear-pc
/usr/share/applications/nothing-ear-pc.desktop
/usr/share/metainfo/io.github.mr1124.nothing_ear_pc.metainfo.xml
/usr/share/icons/hicolor/512x512/apps/nothing-ear-pc.png
