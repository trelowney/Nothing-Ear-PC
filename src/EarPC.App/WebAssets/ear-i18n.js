// Translates visible page text using window.__earStrings (English text -> translation).
// Runs only when the host supplied a dictionary, so English pages are untouched.
(() => {
    const strings = window.__earStrings || {};
    if (Object.keys(strings).length === 0) {
        return;
    }
    const ATTRS = ["title", "placeholder", "aria-label"];

    function translate(raw) {
        const text = raw.replace(/\s+/g, " ").trim();
        if (!text) {
            return null;
        }
        if (Object.prototype.hasOwnProperty.call(strings, text)) {
            return strings[text];
        }
        // "Level 3" -> template "Level {0}"
        const m = /^(.*?)(\d+)(.*)$/.exec(text);
        const template = m && strings[`${m[1]}{0}${m[3]}`];
        return template ? template.replace("{0}", m[2]) : null;
    }

    function translateTextNode(node) {
        const parent = node.parentElement;
        if (!parent || parent.tagName === "SCRIPT" || parent.tagName === "STYLE") {
            return;
        }
        const translated = translate(node.nodeValue);
        if (translated === null) {
            return;
        }
        // Gesture menus read option.value, which falls back to the visible text. Pin the
        // original first, otherwise a translated label would select the wrong gesture.
        if (parent.tagName === "OPTION" && !parent.hasAttribute("value")) {
            parent.setAttribute("value", node.nodeValue.replace(/\s+/g, " ").trim());
        }
        const lead = /^\s*/.exec(node.nodeValue)[0];
        const trail = /\s*$/.exec(node.nodeValue)[0];
        const next = lead + translated + trail;
        if (next !== node.nodeValue) {
            node.nodeValue = next;
        }
    }

    function translateTree(root) {
        if (root.nodeType === Node.TEXT_NODE) {
            translateTextNode(root);
            return;
        }
        if (root.nodeType !== Node.ELEMENT_NODE) {
            return;
        }
        const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
        const nodes = [];
        while (walker.nextNode()) {
            nodes.push(walker.currentNode);
        }
        nodes.forEach(translateTextNode);
        [root, ...root.querySelectorAll("[title],[placeholder],[aria-label]")].forEach((el) => {
            ATTRS.forEach((name) => {
                const value = el.getAttribute(name);
                const translated = value ? translate(value) : null;
                if (translated !== null && translated !== value) {
                    el.setAttribute(name, translated);
                }
            });
        });
    }

    function start() {
        translateTree(document.body);
        new MutationObserver((records) => {
            for (const r of records) {
                if (r.type === "characterData") {
                    translateTextNode(r.target);
                } else {
                    r.addedNodes.forEach(translateTree);
                }
            }
        }).observe(document.body, { childList: true, characterData: true, subtree: true });
    }

    // Let the page's own DOMContentLoaded handlers find their English markers first.
    document.addEventListener("DOMContentLoaded", () => setTimeout(start, 0));
})();
