(() => {
    function postToHost(payload) {
        if (window.chrome && window.chrome.webview) {
            window.chrome.webview.postMessage(payload);
        }
    }

    function isElementShown(el) {
        let cur = el;
        while (cur && cur.nodeType === 1) {
            const style = window.getComputedStyle(cur);
            const opacity = parseFloat(style.opacity || "1");
            if (style.display === "none" || style.visibility === "hidden" || opacity < 0.85) {
                return false;
            }
            cur = cur.parentElement;
        }
        return true;
    }

    function readVisibleText(id) {
        const el = document.getElementById(id);
        if (!el || !isElementShown(el)) {
            return "";
        }
        return (el.textContent || "").replace(/\s+/g, " ").trim();
    }

    function isDeviceSessionReady() {
        const prodEl = document.getElementById("prod_name");
        if (!prodEl) {
            return false;
        }
        const overlay = document.getElementById("device_loading_overlay");
        if (overlay && window.getComputedStyle(overlay).display !== "none") {
            return false;
        }
        return typeof SPPsocket !== "undefined" && SPPsocket !== null;
    }

    // Asks again when the noise control reply got lost, and holds the state back for a moment meanwhile.
    const ANC_RETRY_MS = 1500;
    const ANC_MAX_RETRIES = 4;
    let ancRetries = 0;
    let ancAskedAt = 0;
    function isAncReadingPending() {
        if (typeof lastAncMode === "undefined" || lastAncMode || typeof sendANCread !== "function" ||
            typeof ancSupported !== "function" || !ancSupported()) {
            return false;
        }
        const now = Date.now();
        if (ancAskedAt === 0) {
            ancAskedAt = now;
        } else if (now - ancAskedAt >= ANC_RETRY_MS) {
            if (ancRetries >= ANC_MAX_RETRIES) {
                return false;
            }
            ancRetries++;
            ancAskedAt = now;
            sendANCread();
        }
        return true;
    }

    function parsePercent(text) {
        if (!text || /DISCONNECTED/i.test(text)) {
            return null;
        }
        const m = /(\d{1,3})\s*%/.exec(text);
        if (!m) {
            return null;
        }
        const val = parseInt(m[1], 10);
        return Number.isFinite(val) ? Math.max(0, Math.min(100, val)) : null;
    }

    const t = (text, value) => ((window.__earStrings || {})[text] || text).replace("{0}", value ?? "");
    // The same as CaseBatteryMemory.Age.
    function age(seen) {
        const minutes = Math.max(0, Math.floor((Date.now() - seen) / 60000));
        return minutes < 1 ? t("just now") : minutes < 60 ? t("{0} min ago", minutes) : minutes < 1440 ? t("{0} h ago", Math.floor(minutes / 60))
            : minutes < 2880 ? t("1 day ago") : t("{0} days ago", Math.floor(minutes / 1440));
    }

    // The earbuds report the case only while one of them is inside it. Meanwhile its last known level stays on the page.
    let lastCase = null;
    let lastCaseText = "";
    function readCasePercent() {
        const text = readVisibleText("battery-c");
        return text && text === lastCaseText ? null : parsePercent(text);
    }
    function showLastCase() {
        const el = document.getElementById("battery-c");
        if (!el || !lastCase) {
            return;
        }
        const shown = (el.textContent || "").trim();
        if (shown !== "DISCONNECTED" && shown !== t("DISCONNECTED") && shown !== lastCaseText) {
            return;
        }
        lastCaseText = `${lastCase.level}% · ${age(lastCase.seen)}`;
        if (shown !== lastCaseText) {
            el.textContent = lastCaseText;
        }
    }

    function isButtonActiveWhite(btn) {
        if (!btn) {
            return false;
        }
        const bg = (btn.style.backgroundColor || "").replace(/\s+/g, "").toLowerCase();
        return bg === "white" || bg === "#ffffff" || bg === "#fff" || bg === "rgb(255,255,255)";
    }

    function collectAncState() {
        const supported = typeof ancSupported === "function"
            ? !!ancSupported()
            : !!document.getElementById("anc_widget_container");
        const hasTransparency = typeof ancHasTransparency === "function" ? !!ancHasTransparency() : true;
        const hasStrength = typeof ancHasStrengthControl === "function" ? !!ancHasStrengthControl() : true;
        const hasMid = typeof ancHasMidStrength === "function" ? !!ancHasMidStrength() : true;
        const hasAdaptive = typeof ancHasAdaptiveStrength === "function" ? !!ancHasAdaptiveStrength() : true;

        let mode = "off";
        if (typeof lastAncMode !== "undefined") {
            // Never present a value the headphones have not reported yet as "off".
            mode = lastAncMode || "unknown";
        } else if (typeof ANC_type !== "undefined") {
            mode = ANC_type === 0 ? "on" : ANC_type === 2 ? "transparency" : "off";
        }

        let strength = "high";
        if (typeof ANC_strength !== "undefined") {
            strength = ({ 0: "high", 1: "low", 2: "mid", 3: "adaptive" }[ANC_strength]) || "high";
        } else if (typeof lastAncStrength !== "undefined" && lastAncStrength) {
            strength = ({ 1: "high", 2: "mid", 3: "low", 4: "adaptive" }[lastAncStrength]) || "high";
        }

        return {
            supported,
            hasTransparency,
            hasStrength,
            hasMid,
            hasAdaptive,
            mode,
            strength
        };
    }

    function collectBassState() {
        const hasWidget = !!(document.getElementById("bass_enhance_container") || document.getElementById("selector_bass"));
        const threeStage = (typeof usesThreeStageBass === "function" && !!usesThreeStageBass())
            || (typeof sharedPageUsesThreeStageBass === "function" && !!sharedPageUsesThreeStageBass());
        const enabled = typeof bassEnhanceEnabled !== "undefined"
            ? !!bassEnhanceEnabled
            : (typeof bass_enhance !== "undefined" && Array.isArray(bass_enhance) && bass_enhance[0] === 1);

        let level = threeStage ? 0 : 1;
        if (typeof bass_enhance !== "undefined" && Array.isArray(bass_enhance) && typeof bass_enhance[1] === "number") {
            level = bass_enhance[1];
        } else if (typeof window.level === "number") {
            level = window.level;
        }

        const minLevel = threeStage ? 0 : 1;
        const maxLevel = threeStage ? 2 : 5;
        level = Math.max(minLevel, Math.min(maxLevel, level));

        return {
            supported: hasWidget,
            enabled,
            threeStage,
            level,
            minLevel,
            maxLevel
        };
    }

    function collectQuickSettingsState() {
        const inEarEl = document.getElementById("in_ear");
        const lowLatEl = document.getElementById("low_latency");

        const spatialSupported = typeof SPATIAL_AUDIO_MODES !== "undefined" &&
            typeof availableSpatialAudioIndexes === "function" &&
            typeof modelSpecs !== "undefined" &&
            !!(modelSpecs && modelSpecs.spatialAudio);

        let spatialIndex = 0;
        let spatialName = "Off";
        let spatialOptions = [];
        if (spatialSupported) {
            spatialIndex = typeof currentSpatialAudioMode === "number" ? currentSpatialAudioMode : 0;
            const entry = SPATIAL_AUDIO_MODES[spatialIndex] || SPATIAL_AUDIO_MODES[0];
            spatialName = entry ? entry.name : "Off";
            spatialOptions = availableSpatialAudioIndexes().map(idx => ({
                index: idx,
                name: (SPATIAL_AUDIO_MODES[idx] && SPATIAL_AUDIO_MODES[idx].name) || String(idx)
            }));
        }

        const dualSupported = typeof modelSpecs !== "undefined" && !!(modelSpecs && modelSpecs.dualConnection);
        const dualEnabled = typeof dualConnectEnabled !== "undefined" ? !!dualConnectEnabled : false;
        const dualDevices = (typeof dualConnectList !== "undefined" && Array.isArray(dualConnectList))
            ? dualConnectList.map(d => ({
                mac: d.mac || "",
                name: d.isSelf ? "This PC" : (d.name || d.mac || "Unknown device"),
                isConnected: !!d.isConnected,
                isSelf: !!d.isSelf
            }))
            : [];

        const ringC = document.getElementById("ring_button-c");
        const ringL = document.getElementById("ring_button-l");
        const ringR = document.getElementById("ring_button-r");
        const findBudsSupported = !!(ringC || ringL || ringR);
        const isRinging = !!(
            (ringC && ringC.classList.contains("ringing")) ||
            (ringL && ringL.classList.contains("ringing-l")) ||
            (ringR && ringR.classList.contains("ringing-r"))
        );

        return {
            inEarSupported: !!inEarEl,
            inEarEnabled: !!(inEarEl && inEarEl.checked),
            lowLatencySupported: !!lowLatEl,
            lowLatencyEnabled: !!(lowLatEl && lowLatEl.checked),
            spatialAudioSupported: spatialSupported,
            spatialAudioIndex: spatialIndex,
            spatialAudioName: spatialName,
            spatialAudioOptions: spatialOptions,
            dualConnectSupported: dualSupported,
            dualConnectEnabled: dualEnabled,
            dualConnectDevices: dualDevices,
            findBudsSupported,
            isRinging
        };
    }

    // Position of the "Advanced" (8-band) button, or null when the model has no such equalizer.
    // Models with the flexible layout (supportMiddleEq) use a different band format.
    function findAdvancedEqIndex(buttons) {
        if (typeof currentAdvancedEQBands === "undefined" || typeof setAdvancedEQValue_BT !== "function" ||
            (typeof supportsThirdDriverEQ === "function" && supportsThirdDriverEQ())) {
            return null;
        }
        const idx = Array.from(buttons).findIndex((b) => (b.getAttribute("onclick") || "").includes("EQButtonPress(6)"));
        return idx >= 0 ? idx : null;
    }

    // ear-web reads the stored bands only while Advanced is selected. Program profiles need them up
    // front so the user's own curve can be put back after a profile replaced it.
    let advancedBandsRequested = false;
    function requestAdvancedBandsOnce() {
        if (advancedBandsRequested || !isDeviceSessionReady() || typeof getAdvancedEQValue !== "function" ||
            findAdvancedEqIndex(document.getElementsByClassName("eq-button")) === null) {
            return;
        }
        advancedBandsRequested = true;
        getAdvancedEQValue();
    }

    function collectEqualizerState() {
        const buttons = document.getElementsByClassName("eq-button");
        const modes = [];
        for (let i = 0; i < buttons.length; i++) {
            const btn = buttons[i];
            const name = (btn.textContent || "").replace(/\s+/g, " ").trim();
            if (!name) {
                continue;
            }
            modes.push({
                index: i,
                name,
                isActive: isButtonActiveWhite(btn)
            });
        }
        const advancedIndex = findAdvancedEqIndex(buttons);
        return {
            supported: modes.length > 0,
            modes,
            advancedIndex,
            advancedBands: advancedIndex !== null && Array.isArray(currentAdvancedEQBands)
                ? currentAdvancedEQBands.map((b) => ({ frequency: b.frequency, gain: b.gain, quality: b.quality }))
                : null
        };
    }

    function collectFlyoutState() {
        const prodEl = document.getElementById("prod_name");
        const isDevicePage = !!prodEl;
        const ready = isDeviceSessionReady() && !isAncReadingPending();

        if (!isDevicePage || !ready) {
            return {
                isConnected: false,
                deviceName: "Nothing Ear (PC)",
                modelBase: "",
                firmware: "",
                battery: { isStereo: false, left: null, right: null, caseLevel: null, stereo: null },
                anc: { supported: false, hasTransparency: false, hasStrength: false, hasMid: false, hasAdaptive: false, mode: "off", strength: "high" },
                bass: { supported: false, enabled: false, threeStage: false, level: 1, minLevel: 1, maxLevel: 5 },
                quickSettings: {
                    inEarSupported: false, inEarEnabled: false,
                    lowLatencySupported: false, lowLatencyEnabled: false,
                    spatialAudioSupported: false, spatialAudioIndex: 0, spatialAudioName: "Off", spatialAudioOptions: [],
                    dualConnectSupported: false, dualConnectEnabled: false, dualConnectDevices: [],
                    findBudsSupported: false, isRinging: false
                },
                equalizer: { supported: false, modes: [] }
            };
        }

        let storedModelName = "";
        try {
            const parsed = JSON.parse(localStorage.getItem("model") || "{}");
            storedModelName = parsed.name || "";
        } catch (_) { }

        const deviceName = storedModelName || (prodEl.textContent || "").replace(/\s+/g, " ").trim() || "Nothing Device";
        const fwEl = document.getElementById("settings_subtitle_firmware");
        const firmware = (typeof firmwareVersion !== "undefined" && firmwareVersion)
            ? firmwareVersion
            : (fwEl ? (fwEl.textContent || "").trim() : "");

        const stereoVal = parsePercent(readVisibleText("battery-s"));
        const leftVal = parsePercent(readVisibleText("battery-l"));
        const rightVal = parsePercent(readVisibleText("battery-r"));
        const caseVal = readCasePercent();
        const isStereo = stereoVal !== null && leftVal === null && rightVal === null;

        return {
            isConnected: true,
            deviceName,
            modelBase: typeof modelBase !== "undefined" ? (modelBase || "") : "",
            firmware: firmware || "",
            battery: {
                isStereo,
                left: leftVal,
                right: rightVal,
                caseLevel: caseVal,
                stereo: stereoVal
            },
            anc: collectAncState(),
            bass: collectBassState(),
            quickSettings: collectQuickSettingsState(),
            equalizer: collectEqualizerState()
        };
    }

    let lastFlyoutJson = "";
    let lastContextSent = "";
    let lastDeviceStatusJson = "";
    let sessionRecognizedReported = false;

    function maybeReportRecognizedDevice(prodName) {
        if (sessionRecognizedReported || !isDeviceSessionReady()) {
            return;
        }
        try {
            const sku = localStorage.getItem("sku") || "";
            const modelJson = localStorage.getItem("model") || "";
            const btAddress = localStorage.getItem("btAddress") || "";
            const btName = localStorage.getItem("btDeviceName") || prodName || "";
            if (!sku || !modelJson) {
                return;
            }
            sessionRecognizedReported = true;
            postToHost({
                type: "deviceRecognized",
                bluetoothAddress: btAddress,
                deviceName: btName,
                sku,
                modelBase: typeof modelBase !== "undefined" ? (modelBase || "") : "",
                modelJson
            });
        } catch (_) { }
    }

    function emitLiveStatus() {
        showLastCase();
        const prodEl = document.getElementById("prod_name");
        const model = prodEl ? (prodEl.textContent || "").replace(/\s+/g, " ").trim() : "";

        let batterySummary = "";
        if (isDeviceSessionReady()) {
            maybeReportRecognizedDevice(model);
            requestAdvancedBandsOnce();
            const stereo = parsePercent(readVisibleText("battery-s"));
            const left = parsePercent(readVisibleText("battery-l"));
            const right = parsePercent(readVisibleText("battery-r"));
            const caseBat = readCasePercent();

            const batteryParts = [];
            if (stereo !== null) {
                batteryParts.push(`${stereo}%`);
            } else {
                if (left !== null) batteryParts.push(`${left}% L`);
                if (right !== null) batteryParts.push(`${right}% R`);
                if (caseBat !== null) batteryParts.push(`${caseBat}% CASE`);
            }
            batterySummary = batteryParts.join(" · ");
        }

        if (model && model !== lastContextSent) {
            lastContextSent = model;
            window.earDesktop.setContext(model);
        }
        const statusPayload = {
            type: "deviceStatus",
            model,
            batterySummary
        };
        const statusJson = JSON.stringify(statusPayload);
        if (statusJson !== lastDeviceStatusJson) {
            lastDeviceStatusJson = statusJson;
            postToHost(statusPayload);
        }

        const state = collectFlyoutState();
        const json = JSON.stringify(state);
        if (json !== lastFlyoutJson) {
            lastFlyoutJson = json;
            postToHost({ type: "flyoutState", state });
        }
    }

    // Reports personal sound profile readings and user changes to the host, which guards the setting.
    // Installed on the first host request, when the ear-web scripts are loaded.
    let personalSoundHooked = false;
    let settingPersonalSoundFromHost = false;
    function hookPersonalSound() {
        if (personalSoundHooked || typeof setPersonalSoundProfile_BT !== "function" ||
            typeof setPersonalSoundProfileCheckbox !== "function") {
            return;
        }
        personalSoundHooked = true;
        const showValue = window.setPersonalSoundProfileCheckbox;
        window.setPersonalSoundProfileCheckbox = function (enabled) {
            showValue(enabled);
            postToHost({ type: "personalSound", source: "device", enabled: !!enabled });
        };
        const setValue = window.setPersonalSoundProfile_BT;
        window.setPersonalSoundProfile_BT = function (enabled) {
            setValue(enabled);
            if (!settingPersonalSoundFromHost) {
                postToHost({ type: "personalSound", source: "user", enabled: !!enabled });
            }
        };
    }

    function executeFlyoutCommand(cmd) {
        if (!cmd || !cmd.action) {
            return;
        }
        try {
            switch (cmd.action) {
                case "setAncMode":
                    if (typeof setANC === "function") {
                        const code = cmd.mode === "on" ? 0 : cmd.mode === "transparency" ? 1 : 2;
                        if (typeof lastAncMode !== "undefined") {
                            lastAncMode = cmd.mode;
                        }
                        setANC(code);
                    }
                    break;

                case "setAncStrength":
                    if (typeof setANC === "function") {
                        const isEarOne = typeof modelBase !== "undefined" && modelBase === "B181";
                        const code = isEarOne
                            ? ({ low: 3, high: 4 }[cmd.strength])
                            : ({ high: 3, mid: 4, low: 5, adaptive: 6 }[cmd.strength]);
                        if (code !== undefined) {
                            if (typeof lastAncStrength !== "undefined") {
                                lastAncStrength = ({ high: 1, mid: 2, low: 3, adaptive: 4 }[cmd.strength]);
                            }
                            setANC(code);
                        }
                    }
                    break;

                // Absolute (non-toggling) variants used by program profiles and shortcuts.
                case "setAnc":
                    if (typeof setANC === "function") {
                        const strengthCode = typeof modelBase !== "undefined" && modelBase === "B181"
                            ? ({ low: 3, high: 4 }[cmd.value])
                            : ({ high: 3, mid: 4, low: 5, adaptive: 6 }[cmd.value]);
                        if (strengthCode !== undefined) {
                            if (typeof lastAncMode !== "undefined") lastAncMode = "on";
                            if (typeof lastAncStrength !== "undefined") {
                                lastAncStrength = ({ high: 1, mid: 2, low: 3, adaptive: 4 }[cmd.value]);
                            }
                            if (typeof setAncToNC === "function") setAncToNC();
                            setANC(strengthCode);
                        } else if (cmd.value === "off" || cmd.value === "transparency") {
                            if (typeof lastAncMode !== "undefined") lastAncMode = cmd.value;
                            setANC(cmd.value === "transparency" ? 1 : 2);
                        }
                    }
                    break;

                case "setBass":
                    if (typeof setBassEnhance === "function" && typeof cmd.level === "number") {
                        if (cmd.level > 0) {
                            setBassLevel(cmd.level);
                            setBassEnhance(1, 1);
                        } else {
                            setBassEnhance(0, 1);
                        }
                    }
                    break;

                case "readPersonalSound":
                    hookPersonalSound();
                    if (personalSoundHooked && personalSoundProfileBackend()) {
                        getPersonalSoundProfile();
                    }
                    break;

                case "setPersonalSound":
                    hookPersonalSound();
                    if (personalSoundHooked && personalSoundProfileBackend()) {
                        settingPersonalSoundFromHost = true;
                        try {
                            setPersonalSoundProfile_BT(!!cmd.enabled);
                        } finally {
                            settingPersonalSoundFromHost = false;
                        }
                        getPersonalSoundProfile();
                    }
                    break;

                case "setLowLatency": {
                    const el = document.getElementById("low_latency");
                    if (el && el.checked !== !!cmd.enabled) el.click();
                    break;
                }

                case "applyEq": {
                    const buttons = document.getElementsByClassName("eq-button");
                    if (Array.isArray(cmd.bands) && findAdvancedEqIndex(buttons) !== null) {
                        setAdvancedEQValue_BT(cmd.bands);
                    }
                    if (typeof cmd.preset === "number" && buttons[cmd.preset]) {
                        buttons[cmd.preset].click();
                    }
                    break;
                }

                case "toggleBassEnhance":
                    if (typeof setBassEnhance === "function") {
                        const currentlyOn = typeof bassEnhanceEnabled !== "undefined"
                            ? !!bassEnhanceEnabled
                            : (typeof bass_enhance !== "undefined" && bass_enhance[0] === 1);
                        setBassEnhance(currentlyOn ? 0 : 1, 1);
                    }
                    break;

                case "setBassLevel":
                    if (typeof setBassLevel === "function" && typeof cmd.level === "number") {
                        setBassLevel(cmd.level, 1);
                    }
                    break;

                case "toggleInEar": {
                    const el = document.getElementById("in_ear");
                    if (el) el.click();
                    break;
                }

                case "toggleLowLatency": {
                    const el = document.getElementById("low_latency");
                    if (el) el.click();
                    break;
                }

                case "cycleSpatialAudio":
                    if (typeof availableSpatialAudioIndexes === "function" && typeof selectSpatialAudioMode === "function") {
                        const options = availableSpatialAudioIndexes();
                        const current = typeof currentSpatialAudioMode === "number" ? currentSpatialAudioMode : 0;
                        const pos = options.indexOf(current);
                        const next = options[(pos + 1) % options.length];
                        selectSpatialAudioMode(next);
                    }
                    break;

                case "toggleDualConnect": {
                    const el = document.getElementById("dual_connect_enable");
                    if (el) {
                        el.click();
                        if (typeof modelSpecs !== "undefined" && modelSpecs && modelSpecs.dualConnectionReboot) {
                            postToHost({ type: "showMainWindow" });
                        }
                    }
                    break;
                }

                case "toggleDualDevice":
                    if (typeof toggleDualDeviceConnect === "function" && cmd.mac) {
                        toggleDualDeviceConnect(cmd.mac, !!cmd.connect);
                    }
                    break;

                case "refreshDualDevices":
                    if (typeof getDualList === "function") {
                        getDualList();
                    }
                    break;

                case "toggleFindBuds": {
                    const ringC = document.getElementById("ring_button-c");
                    if (ringC) {
                        ringC.click();
                    } else if (typeof ringBuds_UI === "function") {
                        ringBuds_UI();
                    } else if (typeof ringBudLeft === "function") {
                        ringBudLeft();
                    }
                    break;
                }

                case "setEqMode": // name sent by the --eq command line option
                case "selectEqMode": {
                    const buttons = document.getElementsByClassName("eq-button");
                    const idx = typeof cmd.index === "number" ? cmd.index : -1;
                    if (idx >= 0 && idx < buttons.length) {
                        buttons[idx].click();
                    }
                    break;
                }
            }
        } finally {
            setTimeout(emitLiveStatus, 60);
        }
    }

    const seenDiagnostics = new Set();
    let prehydratePromise = null;
    let lastAncConfigLogKey = "";

    function reportWebDiagnostic(level, source, message) {
        const cleanMsg = String(message || "").replace(/\s+/g, " ").trim().slice(0, 400);
        if (!cleanMsg) {
            return;
        }
        const key = `${level}|${source}|${cleanMsg}`;
        if (seenDiagnostics.has(key) || seenDiagnostics.size >= 64) {
            return;
        }
        seenDiagnostics.add(key);
        postToHost({
            type: "webDiagnostic",
            level: level || "info",
            source: source || "web",
            message: cleanMsg
        });
    }

    function installGlobalErrorDiagnostics() {
        if (window.__earErrorDiagInstalled) {
            return;
        }
        window.__earErrorDiagInstalled = true;
        window.addEventListener("error", (event) => {
            const loc = event.filename ? ` @${event.filename}:${event.lineno || 0}` : "";
            reportWebDiagnostic("error", "js-error", `${event.message || "Unhandled script error"}${loc}`);
        });
        window.addEventListener("unhandledrejection", (event) => {
            const reason = event.reason && (event.reason.message || String(event.reason)) || "Unhandled promise rejection";
            reportWebDiagnostic("error", "js-reject", reason);
        });
    }

    function normalizeAncIconInlineStyles() {
        const ids = ["ANC_on", "trans_on", "anc_off"];
        ids.forEach((id) => {
            const el = document.getElementById(id);
            if (!el) {
                return;
            }
            if (el.style.getPropertyPriority("fill") === "important") {
                const currentFill = el.style.getPropertyValue("fill").trim() || "white";
                el.style.setProperty("fill", currentFill, "");
            }
        });
    }

    function replayLastAncState() {
        if (typeof ancSupported !== "function" || !ancSupported() || typeof setANCStatus !== "function") {
            return;
        }
        const mode = typeof lastAncMode !== "undefined" ? lastAncMode : null;
        if (!mode) {
            return;
        }
        const strength = typeof lastAncStrength !== "undefined" ? lastAncStrength : 1;
        if (mode === "off") {
            setANCStatus(1);
        } else if (mode === "transparency") {
            setANCStatus(2);
        } else if (mode === "on") {
            const code = ({ 1: 4, 2: 5, 3: 3, 4: 6 }[strength]) || 4;
            setANCStatus(code);
        }
        normalizeAncIconInlineStyles();
    }

    function isModelSpecsUnhydrated() {
        if (typeof modelSpecs === "undefined" || modelSpecs === null || typeof modelSpecs === "string") {
            return true;
        }
        return typeof modelSpecs === "object" && Object.keys(modelSpecs).length === 0;
    }

    function parseStoredModel() {
        try {
            const raw = localStorage.getItem("model");
            if (!raw) {
                return null;
            }
            const parsed = JSON.parse(raw);
            return parsed && typeof parsed === "object" ? parsed : null;
        } catch (err) {
            reportWebDiagnostic("warn", "config", `Failed to parse stored model: ${err.message || err}`);
            return null;
        }
    }

    function prehydrateModelSpecs() {
        if (!document.getElementById("prod_name")) {
            return Promise.resolve(false);
        }
        if (!isModelSpecsUnhydrated()) {
            return Promise.resolve(true);
        }
        if (prehydratePromise) {
            return prehydratePromise;
        }

        const stored = parseStoredModel();
        if (!stored || !stored.base) {
            return Promise.resolve(false);
        }

        const baseId = String(stored.base).trim();
        const configId = String(stored.altBase || stored.base).trim();

        prehydratePromise = (async () => {
            try {
                let jsonData = window.__earCachedConfigJson;
                if (!Array.isArray(jsonData)) {
                    const response = await fetch("/js/ear_config_file.json");
                    if (!response.ok) {
                        reportWebDiagnostic("error", "config", `ear_config_file.json HTTP ${response.status}`);
                        return false;
                    }
                    jsonData = await response.json();
                    if (!Array.isArray(jsonData)) {
                        reportWebDiagnostic("error", "config", "ear_config_file.json invalid format (expected array)");
                        return false;
                    }
                    window.__earCachedConfigJson = jsonData;
                }

                let entry = jsonData.find((c) => c && c.id === configId);
                let matchedId = configId;
                if (!entry && configId !== baseId) {
                    entry = jsonData.find((c) => c && c.id === baseId);
                    matchedId = baseId;
                }
                if (!entry || !Array.isArray(entry.configs) || entry.configs.length === 0) {
                    reportWebDiagnostic("warn", "config", `No config entry for ${configId} / ${baseId}`);
                    return false;
                }

                const configs = entry.configs;
                let selectedConfig = null;
                if (configs.length === 1) {
                    selectedConfig = configs[0];
                } else {
                    const firstAnc = configs[0] ? configs[0].ancLevel : undefined;
                    const allSameAnc = configs.every((c) => (c ? c.ancLevel : undefined) === firstAnc);
                    if (allSameAnc) {
                        selectedConfig = configs[0];
                    } else if (typeof firmwareVersion !== "undefined" && firmwareVersion && typeof VersionUtils !== "undefined") {
                        selectedConfig = configs.find((c) => {
                            try {
                                return VersionUtils.isInVersion(firmwareVersion, c.minFirmware, c.maxFirmware);
                            } catch (_) {
                                return false;
                            }
                        }) || null;
                    }
                }

                if (!selectedConfig) {
                    reportWebDiagnostic("info", "config", `Deferred multi-config hydration for ${matchedId} until firmware arrives`);
                    return false;
                }

                if (isModelSpecsUnhydrated() && typeof modelSpecs !== "undefined") {
                    window.__earPrehydratedSpecs = selectedConfig;
                    window.__earPrehydratedId = matchedId;
                    modelSpecs = selectedConfig;
                    const logKey = `${matchedId}:${selectedConfig.ancLevel}`;
                    if (lastAncConfigLogKey !== logKey) {
                        lastAncConfigLogKey = logKey;
                        reportWebDiagnostic("info", "config", `Pre-hydrated ${matchedId} (ancLevel=${selectedConfig.ancLevel})`);
                    }
                }
                replayLastAncState();
                return true;
            } catch (err) {
                reportWebDiagnostic("error", "config", `Pre-hydrate failed for ${configId}: ${err.message || err}`);
                return false;
            } finally {
                prehydratePromise = null;
            }
        })();

        return prehydratePromise;
    }

    function installAncGuards() {
        if (!document.getElementById("anc_widget_container")) {
            return;
        }
        normalizeAncIconInlineStyles();

        if (typeof window.setModelBase === "function" && !window.setModelBase.__earWrapped) {
            const origSetModelBase = window.setModelBase;
            const wrappedSetModelBase = function () {
                const result = origSetModelBase.apply(this, arguments);
                if (isModelSpecsUnhydrated()) {
                    const stored = parseStoredModel();
                    const curId = stored ? String(stored.altBase || stored.base || "").trim() : "";
                    if (window.__earPrehydratedSpecs && window.__earPrehydratedId &&
                        (window.__earPrehydratedId === curId || (stored && window.__earPrehydratedId === String(stored.base || "").trim())) &&
                        typeof modelSpecs !== "undefined") {
                        modelSpecs = window.__earPrehydratedSpecs;
                        replayLastAncState();
                    } else {
                        prehydrateModelSpecs();
                    }
                }
                return result;
            };
            wrappedSetModelBase.__earWrapped = true;
            window.setModelBase = wrappedSetModelBase;
        }

        if (typeof window.setANC === "function" && !window.setANC.__earWrapped) {
            const origSetANC = window.setANC;
            const wrappedSetANC = function (typeANC) {
                const supported = typeof ancSupported === "function" && ancSupported();
                if (!supported) {
                    reportWebDiagnostic("warn", "anc", `setANC(${typeANC}) waited: modelSpecs type=${typeof modelSpecs}`);
                    prehydrateModelSpecs().then((ok) => {
                        if (ok && typeof ancSupported === "function" && ancSupported()) {
                            origSetANC.call(this, typeANC);
                            normalizeAncIconInlineStyles();
                            emitLiveStatus();
                        } else {
                            reportWebDiagnostic("warn", "anc", `setANC(${typeANC}) ignored: ANC unsupported or config missing`);
                        }
                    });
                    return;
                }
                const result = origSetANC.apply(this, arguments);
                normalizeAncIconInlineStyles();
                emitLiveStatus();
                return result;
            };
            wrappedSetANC.__earWrapped = true;
            window.setANC = wrappedSetANC;
        }

        if (typeof window.readANC === "function" && !window.readANC.__earWrapped) {
            const origReadANC = window.readANC;
            const wrappedReadANC = function (payload) {
                const result = origReadANC.apply(this, arguments);
                if (typeof ancSupported === "function" && ancSupported()) {
                    normalizeAncIconInlineStyles();
                } else {
                    prehydrateModelSpecs().then((ok) => {
                        if (ok) {
                            replayLastAncState();
                            emitLiveStatus();
                        }
                    });
                }
                return result;
            };
            wrappedReadANC.__earWrapped = true;
            window.readANC = wrappedReadANC;
            if (typeof FRAME_HANDLERS === "object" && FRAME_HANDLERS) {
                FRAME_HANDLERS[0xC01E] = wrappedReadANC;
                FRAME_HANDLERS[0xE003] = wrappedReadANC;
            }
        }

        if (typeof window.setANCStatus === "function" && !window.setANCStatus.__earWrapped) {
            const origSetANCStatus = window.setANCStatus;
            const wrappedSetANCStatus = function () {
                const result = origSetANCStatus.apply(this, arguments);
                normalizeAncIconInlineStyles();
                return result;
            };
            wrappedSetANCStatus.__earWrapped = true;
            window.setANCStatus = wrappedSetANCStatus;
        }
    }

    function applyTheme(theme) {
        const normalized = theme === "light" ? "light" : "dark";
        window.__earInitialTheme = normalized;
        document.documentElement.dataset.theme = normalized;
        normalizeAncIconInlineStyles();

        // Sync active carousel selector dot color with active theme
        const activeDotColor = normalized === "light" ? "#18181b" : "#ffffff";
        const dots = [
            document.getElementById("stage_one_selector_button"),
            document.getElementById("stage_two_selector_button"),
            document.getElementById("stage_three_selector_button")
        ];
        const activeIdx = typeof window.__earCurrentCarouselPage === "number" ? window.__earCurrentCarouselPage : 0;
        dots.forEach((dot, i) => {
            if (dot) {
                dot.style.backgroundColor = i === activeIdx ? activeDotColor : "#6B7280";
            }
        });

        // Update Chart.js EQ graph colors when present
        try {
            if (typeof myChart !== "undefined" && myChart && myChart.data && myChart.data.datasets && myChart.data.datasets[0]) {
                const lineCol = normalized === "light" ? "#18181b" : "#ffffff";
                const tickCol = normalized === "light" ? "#52525b" : "#a1a1aa";
                const gridCol = normalized === "light" ? "rgba(0,0,0,0.08)" : "rgba(255,255,255,0.08)";
                const ds = myChart.data.datasets[0];
                ds.borderColor = lineCol;
                ds.pointBackgroundColor = lineCol;
                ds.pointBorderColor = lineCol;
                if (myChart.options && myChart.options.scales) {
                    const xAxes = myChart.options.scales.xAxes || [];
                    const yAxes = myChart.options.scales.yAxes || [];
                    [...xAxes, ...yAxes].forEach(ax => {
                        if (ax.ticks) ax.ticks.fontColor = tickCol;
                        if (ax.gridLines) ax.gridLines.color = gridCol;
                    });
                }
                myChart.update(0);
            }
        } catch (_) { }
    }

    // Apply initial theme immediately so document paints in correct theme with zero flash
    if (window.__earInitialTheme) {
        applyTheme(window.__earInitialTheme);
    }

    function installFixedCarouselSwitchPage() {
        const page1 = document.getElementById("page_1_container");
        const page2 = document.getElementById("page_2_container");
        if (!page1 || !page2) {
            return;
        }
        const page3 = document.getElementById("page_3_container");

        let fadeOutTimer = null;
        let fadeInTimer = null;
        window.__earCurrentCarouselPage = 0;

        function setPaneVisibility(activeIdx) {
            const pages = page3 ? [page1, page2, page3] : [page1, page2];
            const isLight = document.documentElement.dataset.theme === "light";
            const activeDot = isLight ? "#18181b" : "#ffffff";

            const dots = [
                document.getElementById("stage_one_selector_button"),
                document.getElementById("stage_two_selector_button"),
                document.getElementById("stage_three_selector_button")
            ];
            dots.forEach((dot, i) => {
                if (dot) {
                    dot.style.backgroundColor = i === activeIdx ? activeDot : "#6B7280";
                }
            });

            if (fadeOutTimer) clearTimeout(fadeOutTimer);
            if (fadeInTimer) clearTimeout(fadeInTimer);

            pages.forEach((p, idx) => {
                if (idx !== activeIdx) {
                    p.style.opacity = "0";
                    p.style.pointerEvents = "none";
                }
            });

            fadeOutTimer = setTimeout(() => {
                pages.forEach((p, idx) => {
                    if (idx !== activeIdx) {
                        p.style.zIndex = "-1";
                        p.style.pointerEvents = "none";
                        p.style.opacity = "0";
                    }
                });
                const target = pages[activeIdx];
                if (target) {
                    target.style.zIndex = "1";
                    target.style.pointerEvents = "auto";
                    fadeInTimer = setTimeout(() => {
                        target.style.opacity = "1";
                    }, 35);
                }
            }, 90);
        }

        if (document.documentElement.classList.contains("ear-bento-mode")) {
            [page1, page2, page3].filter(Boolean).forEach((p) => {
                p.style.marginTop = "0px";
                p.style.position = "relative";
                p.style.zIndex = "1";
                p.style.pointerEvents = "auto";
                p.style.opacity = "1";
            });
            window.switchPage = function (page, force = false, legacy = true) {
                const pageCount = page3 ? 3 : 2;
                let current = window.__earCurrentCarouselPage || 0;
                if (legacy) {
                    if (current === 1 && page === 1 && !force) page = 0;
                    else if (current === 0 && page === 0 && !force) page = 1;
                    current = Math.max(0, Math.min(pageCount - 1, Number(page) || 0));
                } else {
                    current += (page === "next" ? 1 : -1);
                    if (current >= pageCount) current = 0;
                    if (current < 0) current = pageCount - 1;
                }
                window.__earCurrentCarouselPage = current;
                if (typeof current_page !== "undefined") {
                    try { current_page = current; } catch (_) { }
                }
                const target = [page1, page2, page3][current];
                if (target) {
                    target.classList.remove("ear-bento-pulse");
                    void target.offsetWidth;
                    target.classList.add("ear-bento-pulse");
                }
            };
            return;
        }

        // Ensure hidden panes cannot leak clicks or overlap initially
        page1.style.pointerEvents = "auto";
        page1.style.opacity = "1";
        page2.style.pointerEvents = "none";
        page2.style.opacity = "0";
        page2.style.zIndex = "-1";
        if (page3) {
            page3.style.pointerEvents = "none";
            page3.style.opacity = "0";
            page3.style.zIndex = "-1";
        }

        window.switchPage = function (page, force = false, legacy = true) {
            const pageCount = page3 ? 3 : 2;
            let current = window.__earCurrentCarouselPage || 0;

            if (legacy) {
                if (current === 1 && page === 1 && !force) {
                    page = 0;
                } else if (current === 0 && page === 0 && !force) {
                    page = 1;
                }
                current = Math.max(0, Math.min(pageCount - 1, Number(page) || 0));
            } else {
                current += (page === "next" ? 1 : -1);
                if (current >= pageCount) current = 0;
                if (current < 0) current = pageCount - 1;
            }

            window.__earCurrentCarouselPage = current;
            if (typeof current_page !== "undefined") {
                try { current_page = current; } catch (_) { }
            }
            setPaneVisibility(current);
        };

        // Allow direct dot navigation too
        const dotMap = [
            ["stage_one_selector", 0],
            ["stage_two_selector", 1],
            ["stage_three_selector", 2]
        ];
        dotMap.forEach(([id, idx]) => {
            const el = document.getElementById(id);
            if (el && (idx < 2 || page3)) {
                el.onclick = () => {
                    window.__earCurrentCarouselPage = idx;
                    if (typeof current_page !== "undefined") {
                        try { current_page = idx; } catch (_) { }
                    }
                    setPaneVisibility(idx);
                };
            }
        });
    }

    function installBentoGestureHook() {
        const hero = document.querySelector(".ear-bento-hero");
        const panel = document.getElementById("test");
        const back = document.getElementById("back");
        if (!hero || !panel || !back || hero.contains(panel)) return;

        const badge = document.createElement("div");
        badge.className = "ear-gesture-side-badge";
        hero.append(panel, back, badge);
        back.setAttribute("role", "button");
        back.setAttribute("aria-label", "Back to device");
        back.tabIndex = 0;
        back.addEventListener("keydown", (event) => {
            if (event.key === "Enter" || event.key === " ") {
                event.preventDefault();
                back.click();
            }
        });

        // The upstream transition hides both cards, moves artwork and schedules a
        // delayed reveal. Keep its side selection, leaving loadCurrentGestures to
        // the model's click handler so even a quick Back is synchronous.
        function open(side) {
            window.current_side = side;
            const labels = { l: "LEFT BUD", r: "RIGHT BUD", case: "CASE", dial: "DIAL" };
            badge.textContent = side === "l" && !document.getElementById("right_ear_peace")
                ? "CONTROLS" : labels[side];
            hero.classList.add("ear-gesture-open");
            panel.scrollTop = 0;
            back.focus({ preventScroll: true });
        }

        window.transToLeftGest = open;
        if (typeof window.transToCaseGest === "function") window.transToCaseGest = () => open("case");
        if (typeof window.transToDialGest === "function") window.transToDialGest = () => open("dial");
        window.transBackToLeft = () => hero.classList.remove("ear-gesture-open");
        hero.addEventListener("keydown", (event) => {
            if (event.key === "Escape" && event.target === back) window.transBackToLeft();
        });
    }

    function applyBrandingFooter() {
        document.title = "Nothing Ear (PC)";
        // Multiple elements share id="settings_subtitle" in upstream ear-web (including Quick Settings / case battery).
        // Target the bottom disclaimer element specifically so the credit line sits in the footer.
        const candidates = Array.from(document.querySelectorAll('[id="settings_subtitle"]'));
        const sub = candidates.find((el) => (el.textContent || "").toLowerCase().includes("unofficial app"))
            || candidates[candidates.length - 1];
        if (sub && !document.getElementById("mr1124_credit_line")) {
            const credit = document.createElement("div");
            credit.id = "mr1124_credit_line";
            const ver = window.__earAppVersion ? ` · v${window.__earAppVersion}` : "";
            credit.innerHTML = `<strong>trelowney edition</strong> · <span>based on the app by MR-1124</span>${ver}`;
            sub.appendChild(credit);
        }
    }

    window.earDesktop = {
        isDesktopHost: true,
        openBluetoothSettings() {
            postToHost({ type: "openBluetoothSettings" });
        },
        openDiagnostics() {
            postToHost({ type: "openDiagnostics" });
        },
        setContext(label) {
            postToHost({ type: "contextChanged", label });
        },
        getFlyoutState() {
            return collectFlyoutState();
        },
        executeFlyoutCommand,
        setLastCase(level, seen) {
            lastCase = level == null || seen == null ? null : { level, seen };
            showLastCase();
        },
        applyTheme
    };

    function installBentoDesktopLayout() {
        const containerTwo = document.getElementById("container_two");
        const pagesContainer = document.getElementById("pages_container");
        if (!containerTwo || !pagesContainer) {
            return;
        }

        const eqContainer = document.getElementById("eq_container");
        const page1 = document.getElementById("page_1_container");
        const page2 = document.getElementById("page_2_container");
        const page3 = document.getElementById("page_3_container");
        const eqPanel = document.getElementById("pages_container_two");
        const controlsGrid = pagesContainer.parentElement;
        const hero = containerTwo.querySelector('[name="logo"]');
        const stage = hero ? hero.parentElement : null;

        if (!controlsGrid || !hero || !stage || !page1) {
            return;
        }

        document.documentElement.classList.add("ear-bento-mode");
        if (page3) {
            document.documentElement.classList.add("ear-bento-has-p3");
        }

        stage.classList.add("ear-bento-stage");
        hero.classList.add("ear-bento-hero");
        controlsGrid.classList.add("ear-bento-controls");
        pagesContainer.classList.add("ear-bento-dissolve");
        if (eqContainer) {
            eqContainer.classList.add("ear-bento-dissolve");
        }
        if (page1.parentElement && page1.parentElement !== controlsGrid) {
            page1.parentElement.classList.add("ear-bento-dissolve");
        }

        page1.classList.add("ear-bento-tile", page2 ? "ear-bento-anc" : "ear-bento-quick");
        page2?.classList.add("ear-bento-tile", "ear-bento-bass");
        if (page3) {
            page3.classList.add("ear-bento-tile", "ear-bento-quick");
        }
        if (eqPanel) {
            eqPanel.classList.add("ear-bento-tile", "ear-bento-eq");
        }

        // Some models put Custom after the grid. Move the original buttons in
        // document order to preserve ear-web's indexed EQ handlers and selection.
        const presets = eqPanel?.querySelectorAll(".eq-button");
        if (presets?.length) {
            const group = presets[0].parentElement;
            group.classList.add("ear-eq-presets");
            group.append(...presets);
        }

        // Clear upstream inline negative margins/z-index/opacity so every tile renders live in CSS Grid.
        [page1, page2, page3].filter(Boolean).forEach((p) => {
            p.style.marginTop = "0px";
            p.style.position = "relative";
            p.style.zIndex = "1";
            p.style.opacity = "1";
            p.style.pointerEvents = "auto";
        });

        // Remove upstream viewport transform scaling so desktop renders crisp 1:1 native pixels.
        const c1 = document.getElementById("container_one");
        if (c1) {
            c1.style.transform = "none";
        }
    }

    function attachDeviceObservers() {
        // The page starts with an example level, which must not be taken for a report.
        const caseText = document.getElementById("battery-c");
        if (caseText) {
            caseText.textContent = "DISCONNECTED";
        }
        installGlobalErrorDiagnostics();
        if (window.__earInitialTheme) {
            applyTheme(window.__earInitialTheme);
        }
        installBentoDesktopLayout();
        installBentoGestureHook();
        installFixedCarouselSwitchPage();
        installAncGuards();
        applyBrandingFooter();
        prehydrateModelSpecs().then((ok) => {
            if (ok) {
                emitLiveStatus();
            }
        });
        emitLiveStatus();

        const prodEl = document.getElementById("prod_name");
        if (!prodEl) {
            return;
        }

        let liveEmitTimer = null;
        function scheduleEmitLiveStatus() {
            if (liveEmitTimer !== null) {
                return;
            }
            liveEmitTimer = setTimeout(() => {
                liveEmitTimer = null;
                emitLiveStatus();
            }, 120);
        }

        if (typeof MutationObserver !== "undefined") {
            const observer = new MutationObserver(scheduleEmitLiveStatus);
            observer.observe(document.body, {
                childList: true,
                characterData: true,
                subtree: true,
                attributes: true
            });
        }

        // Catch pure JS-variable updates (like ANC/Bass/Spatial/DualConnect) promptly
        // The tray panel and program profiles need them while the window is hidden too, only less often.
        let lastTick = 0;
        setInterval(() => {
            if (!document.hidden || Date.now() - lastTick >= 1500) {
                lastTick = Date.now();
                emitLiveStatus();
            }
        }, 400);
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", attachDeviceObservers);
    } else {
        attachDeviceObservers();
    }
})();
