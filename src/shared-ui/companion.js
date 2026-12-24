// Profiles, settings and tray panel pages shared by the Linux and macOS apps. The host opens companion.html#<view>.
(() => {
    "use strict";
    const $ = (id) => document.getElementById(id);
    const view = (location.hash || "#profiles").slice(1);
    const post = (action, extra) => window.chrome.webview.postMessage({ type: "companion", view, action, ...extra });
    const strings = window.__earStrings || {};
    const t = (text, value) => (strings[text] || text).replace("{0}", value ?? "");
    const RANGES = [55, 110, 220, 440, 1320, 3300, 6600, 13200];
    const id = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, "0")).join("");

    function applyTheme(theme) { document.documentElement.dataset.theme = theme === "light" ? "light" : "dark"; }
    applyTheme(window.__earInitialTheme);
    window.earDesktop = { applyTheme };
    $(view)?.classList.add("active");

    // Everything created later is translated where it is made, so names typed by the user stay as they are.
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    while (walker.nextNode()) {
        const node = walker.currentNode, text = node.nodeValue.trim();
        if (strings[text]) node.nodeValue = node.nodeValue.replace(text, () => strings[text]);
    }
    document.querySelectorAll("[title]").forEach((el) => { el.title = t(el.title); });

    function options(select, items, value) {
        select.replaceChildren(...items.map(([v, label]) => {
            const o = document.createElement("option");
            o.value = v;
            o.textContent = label;
            return o;
        }));
        if (value !== undefined) {
            select.value = value;
            if (select.selectedIndex < 0) select.selectedIndex = 0;
        }
    }
    function uniqueName(wanted, list) {
        const taken = new Set(list.map((x) => x.name.toLocaleLowerCase()));
        let name = wanted;
        for (let n = 2; taken.has(name.toLocaleLowerCase()); n++) name = `${wanted} ${n}`;
        return name;
    }

    // ---- Profiles, saved EQ and shortcuts ----
    let d = null, profile = null, eq = null, tab = "programs";
    const status = (text) => { $("status").textContent = text || ""; };

    function showTab(name) {
        tab = name;
        document.querySelectorAll("[data-tab]").forEach((b) => b.classList.toggle("on", b.dataset.tab === name));
        document.querySelectorAll("[data-page]").forEach((p) => { p.hidden = p.dataset.page !== name; });
        status("");
        showProfile();
    }
    function drawList(ul, items, current, pick) {
        ul.replaceChildren(...items.map((item) => {
            const li = document.createElement("li");
            li.textContent = item.name;
            li.tabIndex = 0;
            li.classList.toggle("on", item === current);
            li.onclick = () => pick(item);
            li.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); pick(item); } };
            return li;
        }));
    }
    function showProfile() {
        const list = d.profiles, i = list.indexOf(profile);
        drawList($("profileList"), list, profile, (p) => { profile = p; showProfile(); });
        $("profileEditor").hidden = !profile;
        $("noProfile").hidden = !!profile;
        $("deleteProfile").disabled = !profile;
        $("up").disabled = i <= 0;
        $("down").disabled = !profile || i >= list.length - 1;
        if (!profile) return;
        const keep = ["", t("Don't change")], p = profile;
        $("pEnabled").checked = p.enabled;
        $("pName").value = p.name;
        $("pPrograms").value = p.programs;
        options($("pTrigger"), [["foreground", t("Its window is active")], ["running", t("The program is running")]], p.trigger);
        options($("pAnc"), [keep, ["off", t("Off")], ["transparency", t("Transparency")], ["low", t("Low")], ["mid", t("Mid")], ["high", t("High")], ["adaptive", t("Adaptive")]], p.anc || "");
        options($("pBass"), [keep, ["0", t("Off")], ...[1, 2, 3, 4, 5].map((n) => [String(n), t("Level {0}", n)])], p.bass == null ? "" : String(p.bass));
        options($("pLatency"), [keep, ["true", t("On")], ["false", t("Off")]], p.lowLatency == null ? "" : String(p.lowLatency));
        options($("pEq"), [keep, ...d.presets.map((m) => [`preset:${m.index}`, t(m.name)]), ...d.eqProfiles.map((q) => [`saved:${q.id}`, t("Saved: {0}", q.name)])],
            p.eqProfileId ? `saved:${p.eqProfileId}` : p.eqPreset != null ? `preset:${p.eqPreset}` : "");
    }
    function editProfile() {
        if (!profile) return;
        const p = profile, e = $("pEq").value;
        p.enabled = $("pEnabled").checked;
        p.name = $("pName").value.trim() || t("New profile");
        p.programs = $("pPrograms").value.trim();
        p.trigger = $("pTrigger").value;
        p.anc = $("pAnc").value || null;
        p.bass = $("pBass").value === "" ? null : Number($("pBass").value);
        p.lowLatency = $("pLatency").value === "" ? null : $("pLatency").value === "true";
        p.eqProfileId = e.startsWith("saved:") ? e.slice(6) : null;
        p.eqPreset = e.startsWith("preset:") ? Number(e.slice(7)) : null;
        drawList($("profileList"), d.profiles, profile, (x) => { profile = x; showProfile(); });
    }
    function removeFrom(list, item) {
        const i = list.indexOf(item);
        list.splice(i, 1);
        return list[Math.min(i, list.length - 1)] || null;
    }
    function moveProfile(delta) {
        const list = d.profiles, i = list.indexOf(profile);
        if (list[i + delta]) {
            [list[i], list[i + delta]] = [list[i + delta], list[i]];
            showProfile();
        }
    }

    const knobs = [];
    function buildBands() {
        $("bands").replaceChildren(...RANGES.map((_, i) => {
            const box = document.createElement("div");
            box.className = "band";
            box.innerHTML = '<b></b><div class="track" tabindex="0" role="slider" aria-valuemin="-6" aria-valuemax="6"><div class="knob"></div></div><span></span>';
            const [value, track, label] = box.children;
            const set = (gain) => {
                eq.bands[i].gain = Math.max(-6, Math.min(6, Math.round(gain * 2) / 2));
                draw();
            };
            const draw = () => {
                const g = eq.bands[i].gain, hz = eq.bands[i].frequency;
                value.textContent = g > 0 ? `+${g.toFixed(1)}` : g < 0 ? g.toFixed(1) : "0";
                track.firstChild.style.top = `${(6 - g) / 12 * 100}%`;
                track.setAttribute("aria-valuenow", g);
                track.title = `${Math.round(hz)} Hz · Q ${eq.bands[i].quality}`;
                label.textContent = hz >= 1000 ? `${Math.round(hz / 100) / 10} kHz` : `${Math.round(hz)} Hz`;
            };
            const drag = (e) => {
                const r = track.getBoundingClientRect();
                set(6 - (e.clientY - r.top) / r.height * 12);
            };
            track.onpointerdown = (e) => { track.setPointerCapture(e.pointerId); drag(e); track.onpointermove = drag; };
            track.onpointerup = track.onpointercancel = () => { track.onpointermove = null; };
            track.ondblclick = () => set(0);
            track.onkeydown = (e) => {
                const step = { ArrowUp: .5, ArrowRight: .5, ArrowDown: -.5, ArrowLeft: -.5 }[e.key];
                if (step) { e.preventDefault(); set(eq.bands[i].gain + step); }
            };
            knobs[i] = draw;
            return box;
        }));
    }
    function showEq() {
        drawList($("eqList"), d.eqProfiles, eq, (q) => { eq = q; showEq(); });
        $("eqEditor").hidden = !eq;
        $("noEq").hidden = !!eq;
        $("deleteEq").disabled = !eq;
        $("exportEq").disabled = d.eqProfiles.length === 0;
        if (eq) {
            $("eqName").value = eq.name;
            knobs.forEach((draw) => draw());
        }
    }

    // Shortcuts are stored with Windows names; the Mac shows its own.
    const shown = (text) => d.platform === "macos" ? text.replace("Win", "Cmd").replace("Alt", "Option") : text;
    const NAMED = { Space: "Space", PageUp: "PageUp", PageDown: "PageDown", End: "End", Home: "Home", ArrowLeft: "Left", ArrowUp: "Up", ArrowRight: "Right", ArrowDown: "Down", Insert: "Insert" };
    function keyName(e) {
        // The typed letter counts, so AZERTY and QWERTZ work; the key position covers the rest.
        if (/^Key[A-Z]$/.test(e.code) && /^[a-z]$/i.test(e.key)) return e.key.toUpperCase();
        const m = /^(?:Key|Digit)(.)$/.exec(e.code);
        if (m) return m[1];
        const n = /^Numpad(\d)$/.exec(e.code);
        if (n) return `Num${n[1]}`;
        return /^F([1-9]|1\d|2[0-4])$/.test(e.code) ? e.code : NAMED[e.code];
    }
    function buildShortcuts() {
        $("shortcutRows").replaceChildren(...d.actions.map((a) => {
            const row = document.createElement("div");
            row.className = "shortcut";
            const name = document.createElement("span");
            name.textContent = t(a.label);
            row.append(name);
            if (!d.shortcutsSupported) {
                const code = document.createElement("code");
                code.textContent = `${d.command} --run ${a.id}`;
                row.append(code);
                return row;
            }
            const box = document.createElement("input");
            box.type = "text";
            box.readOnly = true;
            box.value = shown(d.hotkeys[a.id] ?? a.default);
            box.dataset.action = a.id;
            box.onkeydown = (e) => {
                const plain = !e.ctrlKey && !e.altKey && !e.metaKey;
                if (plain && (e.key === "Tab" || e.key === "Escape")) return;
                e.preventDefault();
                if (e.key === "Delete" || e.key === "Backspace") {
                    d.hotkeys[a.id] = box.value = "";
                    return;
                }
                const key = keyName(e);
                if (!key || (plain && !/^F\d+$/.test(key))) return;
                const text = [e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift", e.metaKey && "Win", key].filter(Boolean).join("+");
                d.hotkeys[a.id] = text;
                box.value = shown(text);
            };
            row.append(box);
            return row;
        }));
    }
    function saveProfiles() {
        const bad = d.profiles.find((p) => p.enabled && !p.programs.replace(/[,;\s]/g, ""));
        if (bad) {
            profile = bad;
            showTab("programs");
            return status(t("Every profile needs at least one program: {0}", bad.name));
        }
        const seen = new Set();
        for (const a of d.actions) {
            const key = d.hotkeys[a.id] ?? a.default;
            if (key && seen.has(key)) {
                showTab("shortcuts");
                return status(t("Shortcut {0} is used twice.", shown(key)));
            }
            seen.add(key);
        }
        post("saveProfiles", { data: { appProfilesEnabled: $("profilesEnabled").checked, globalHotkeysEnabled: $("hotkeysEnabled").checked, appProfiles: d.profiles, eqProfiles: d.eqProfiles, hotkeys: d.hotkeys } });
    }
    function loadProfiles(data) {
        d = data;
        profile = d.profiles[0] || null;
        eq = d.eqProfiles[0] || null;
        $("profilesEnabled").checked = d.appProfilesEnabled;
        $("hotkeysEnabled").checked = d.globalHotkeysEnabled;
        $("windowHint").hidden = d.activeWindowKnown;
        $("noShortcuts").hidden = d.shortcutsSupported;
        for (const x of ["shortcutHint", "restoreShortcuts"]) $(x).hidden = !d.shortcutsSupported;
        $("hotkeysEnabled").closest("label").hidden = !d.shortcutsSupported;
        options($("pRunning"), [["", "—"], ...d.programs.map((n) => [n, n])], "");
        buildBands();
        buildShortcuts();
        showTab(tab);
        showEq();
    }
    if (view === "profiles") {
        document.querySelectorAll("[data-tab]").forEach((b) => { b.onclick = () => showTab(b.dataset.tab); });
        $("profileEditor").addEventListener("input", (e) => { if (e.target.id !== "pRunning") editProfile(); });
        $("pRunning").onchange = (e) => {
            const name = e.target.value;
            if (name) {
                const now = $("pPrograms").value.trim().replace(/[,;]$/, "");
                $("pPrograms").value = now ? `${now}, ${name}` : name;
                e.target.value = "";
                editProfile();
            }
        };
        $("newProfile").onclick = () => {
            profile = { id: id(), name: uniqueName(t("New profile"), d.profiles), enabled: true, programs: "", trigger: "foreground", anc: null, bass: null, lowLatency: null, eqPreset: null, eqProfileId: null };
            d.profiles.push(profile);
            showProfile();
            $("pName").select();
        };
        $("deleteProfile").onclick = () => { profile = removeFrom(d.profiles, profile); showProfile(); };
        $("up").onclick = () => moveProfile(-1);
        $("down").onclick = () => moveProfile(1);
        $("newEq").onclick = () => {
            eq = { id: id(), name: uniqueName(t("New EQ"), d.eqProfiles), bands: RANGES.map((f) => ({ frequency: f, gain: 0, quality: 1 })) };
            d.eqProfiles.push(eq);
            showEq();
            $("eqName").select();
        };
        $("deleteEq").onclick = () => { eq = removeFrom(d.eqProfiles, eq); showEq(); };
        $("eqName").oninput = () => {
            eq.name = $("eqName").value.trim() || t("New EQ");
            drawList($("eqList"), d.eqProfiles, eq, (q) => { eq = q; showEq(); });
        };
        $("tryEq").onclick = () => post("tryEq", { bands: eq.bands });
        $("readEq").onclick = () => post("readEq");
        $("importEq").onclick = () => post("importEq");
        $("exportEq").onclick = () => post("exportEq", { profiles: d.eqProfiles });
        $("restoreShortcuts").onclick = () => { d.actions.forEach((a) => { d.hotkeys[a.id] = a.default; }); buildShortcuts(); };
        $("saveProfiles").onclick = saveProfiles;
    }

    // ---- Settings ----
    let theme = "system";
    function pickTheme(value, tell) {
        theme = value;
        document.querySelectorAll("[data-theme-choice]").forEach((b) => b.classList.toggle("on", b.dataset.themeChoice === value));
        if (tell) post("previewTheme", { theme });
    }
    function loadSettings(s) {
        pickTheme(s.theme, false);
        options($("language"), s.languages, s.language);
        document.querySelectorAll("[data-set]").forEach((c) => { c.checked = !!s[c.dataset.set]; });
        $("about").textContent = s.about;
        $("forget").disabled = !s.hasDevices;
        $("log").textContent = s.log;
    }
    if (view === "settings") {
        document.querySelectorAll("[data-theme-choice]").forEach((b) => { b.onclick = () => pickTheme(b.dataset.themeChoice, true); });
        $("saveSettings").onclick = () => {
            const data = { theme, language: $("language").value };
            document.querySelectorAll("[data-set]").forEach((c) => { data[c.dataset.set] = c.checked; });
            post("saveSettings", { data });
        };
    }

    // ---- Tray panel ----
    function segments(box, items) {
        box.replaceChildren(...items.map(([label, on, command]) => {
            const b = document.createElement("button");
            b.textContent = t(label);
            b.classList.toggle("on", !!on);
            b.onclick = () => post("command", { command });
            return b;
        }));
    }
    // The same as CaseBatteryMemory.Age.
    function age(seen) {
        const minutes = Math.max(0, Math.floor((Date.now() - seen) / 60000));
        return minutes < 1 ? t("just now") : minutes < 60 ? t("{0} min ago", minutes) : minutes < 1440 ? t("{0} h ago", Math.floor(minutes / 60))
            : minutes < 2880 ? t("1 day ago") : t("{0} days ago", Math.floor(minutes / 1440));
    }
    let caseSeen = null;
    const showCaseAge = () => {
        const title = document.querySelector("#pnBat .case .hint");
        if (title && caseSeen) title.textContent = `${t("Case")} · ${age(caseSeen)}`;
    };
    setInterval(showCaseAge, 5000);
    function loadPanel(s) {
        $("pnEdition").textContent = `trelowney edition · v${s.version}`;
        // After a short drop only the last known battery stays, dimmed.
        const st = s.state, back = st.isReconnecting, on = st.isConnected || back;
        $("pnSub").textContent = back ? `${st.deviceName} · ${t("Reconnecting...")}` : on ? st.deviceName : t("Disconnected");
        $("pnOff").hidden = on;
        $("pnOn").hidden = !on;
        if (!on) return;
        const b = st.battery, cells = b.isStereo ? [["Battery", b.stereo]] : [["Left", b.left], ["Case", b.caseLevel ?? b.lastCaseLevel], ["Right", b.right]];
        $("pnBat").replaceChildren(...cells.filter(([n, v]) => n !== "Case" || v != null).map(([n, v]) => {
            const c = document.createElement("div");
            c.className = back || (n === "Case" && b.caseLevel == null) ? "bat last" : "bat";
            c.classList.toggle("case", n === "Case");
            c.innerHTML = '<span class="hint"></span><b></b><i></i>';
            c.children[0].textContent = t(n);
            c.children[1].textContent = v == null ? "--%" : `${v}%`;
            c.children[2].style.setProperty("--p", `${v || 0}%`);
            return c;
        }));
        caseSeen = b.lastCaseSeen;
        showCaseAge();
        const a = st.anc, mode = (m) => ({ action: "setAncMode", mode: m }), str = (x) => ({ action: "setAncStrength", strength: x });
        $("pnAncCard").hidden = !a.supported;
        segments($("pnAnc"), [["On", a.mode === "on", mode("on")], ...(a.hasTransparency ? [["Transparency", a.mode === "transparency", mode("transparency")]] : []), ["Off", a.mode === "off", mode("off")]]);
        $("pnStrength").hidden = !(a.mode === "on" && a.hasStrength);
        segments($("pnStrength"), [["Low", "low", true], ["Mid", "mid", a.hasMid], ["High", "high", true], ["Adaptive", "adaptive", a.hasAdaptive]].filter((x) => x[2]).map(([n, v]) => [n, a.strength === v, str(v)]));
        const bass = st.bass, levels = [];
        for (let n = bass.minLevel; n <= bass.maxLevel; n++) levels.push([String(n), bass.enabled && bass.level === n, { action: "setBass", level: n }]);
        $("pnBassCard").hidden = !bass.supported;
        segments($("pnBass"), [["Off", !bass.enabled, { action: "setBass", level: 0 }], ...levels]);
        $("pnEqCard").hidden = !st.equalizer.supported;
        const active = st.equalizer.modes.find((m) => m.isActive);
        options($("pnEq"), st.equalizer.modes.map((m) => [String(m.index), t(m.name)]), active ? String(active.index) : undefined);
        const q = st.quickSettings;
        const quick = [["In-Ear Detection", q.inEarSupported, q.inEarEnabled, "toggleInEar"], ["Low Latency", q.lowLatencySupported, q.lowLatencyEnabled, "toggleLowLatency"],
            ["Spatial Audio", q.spatialAudioSupported, q.spatialAudioIndex > 0, "cycleSpatialAudio"], ["Dual Connection", q.dualConnectSupported, q.dualConnectEnabled, "toggleDualConnect"],
            ["Find Buds", q.findBudsSupported, q.isRinging, "toggleFindBuds"]].filter((x) => x[1]);
        $("pnQuick").hidden = !quick.length;
        $("pnQuick").replaceChildren($("pnQuick").firstElementChild, ...quick.map(([label, , value, action]) => {
            const l = document.createElement("label");
            l.className = "switch";
            l.innerHTML = '<input type="checkbox"><span></span>';
            l.firstChild.checked = value;
            l.firstChild.onchange = () => post("command", { command: { action } });
            l.lastChild.textContent = t(label);
            return l;
        }));
    }
    $("pnEq").onchange = (e) => post("command", { command: { action: "selectEqMode", index: Number(e.target.value) } });

    // ---- Volume in the tray panel ----
    let volume = null, volumeTouchedAt = -700;
    function showVolume(v) {
        volume = v.available ? v : null;
        $("pnVolCard").hidden = !volume;
        if (!volume) return;
        $("pnVol").value = v.percent;
        $("pnVol").style.setProperty("--p", `${v.percent}%`);
        $("pnVolText").textContent = v.muted ? t("Muted") : `${v.percent}%`;
        $("pnMute").classList.toggle("on", v.muted);
        $("pnMute").setAttribute("aria-pressed", v.muted);
    }
    function changeVolume(change, action, data) {
        volumeTouchedAt = performance.now();
        showVolume({ ...volume, ...change });
        post(action, data);
    }
    $("pnVol").oninput = (e) => {
        const percent = Number(e.target.value);
        changeVolume({ percent, muted: volume.muted && percent === 0 }, "volume", { percent });
    };
    $("pnMute").onclick = () => changeVolume({ muted: !volume.muted }, "mute", { muted: !volume.muted });

    document.querySelectorAll("[data-act]").forEach((b) => { b.onclick = () => post(b.dataset.act); });
    document.querySelectorAll("[data-close]").forEach((b) => { b.onclick = () => post("close"); });
    document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !e.defaultPrevented) post("close"); });

    window.companion = {
        load(data) { ({ profiles: loadProfiles, settings: loadSettings, panel: loadPanel })[view](data); },
        // The slider is ahead of the system while the user moves it.
        volume(v) { if (!v.available || performance.now() - volumeTouchedAt >= 700) showVolume(v); },
        status(text) { (view === "settings" ? $("settingsStatus") : $("status")).textContent = text; },
        log(text) { $("log").textContent = text; },
        bands(bands, text) { if (eq) { eq.bands = bands; showEq(); } status(text); },
        imported(profiles, text) {
            for (const p of profiles) {
                p.name = uniqueName(p.name, d.eqProfiles);
                d.eqProfiles.push(p);
            }
            eq = profiles[0];
            showEq();
            status(text);
        }
    };
    post("ready");
})();
