(() => {
    const preference = "slogs-theme";
    const choices = new Set(["system", "light", "dark"]);
    // Keep an open menu usable if Blazor replaces its prerendered element.
    let openMenu;
    function fitLanguageMenu(menu) {
        if (!menu) return;
        const options = menu.querySelector(".slogs-language-picker__options");
        options.style.removeProperty("translate");
        const { left, right } = options.getBoundingClientRect();
        const shift = left < 8 ? 8 - left : Math.min(0, document.documentElement.clientWidth - right - 8);
        if (shift) options.style.translate = shift + "px";
    }
    window.addEventListener("resize", () => fitLanguageMenu(openMenu?.element));
    const menuReplacement = new MutationObserver(() => {
        if (!openMenu) return;
        if (location.href !== openMenu.url) return closeLanguageMenu();
        const menu = openMenu.element.isConnected ? openMenu.element : document.querySelector(openMenu.selector);
        if (menu && (!menu.open || menu !== openMenu.element)) {
            openMenu.element = menu;
            menu.open = true;
            fitLanguageMenu(menu);
        }
    });
    function closeLanguageMenu() {
        menuReplacement.disconnect();
        if (openMenu) openMenu.element.open = false;
        openMenu = undefined;
    }
    document.addEventListener("click", event => {
        const summary = event.target.closest?.("details.slogs-language-picker > summary");
        if (!summary) return;
        event.preventDefault();
        const menu = summary.parentElement;
        const wasOpen = menu.open;
        closeLanguageMenu();
        if (wasOpen) return;
        menu.open = true;
        openMenu = { element: menu, url: location.href, selector: menu.matches(".post-language-picker")
            ? "details.post-language-picker" : ".slogs-app-header details.slogs-language-picker" };
        menuReplacement.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ["open"] });
        fitLanguageMenu(menu);
    });
    document.addEventListener("pointerdown", event => {
        if (openMenu && !openMenu.element.contains(event.target)) closeLanguageMenu();
    });
    document.addEventListener("keydown", event => {
        if (openMenu && event.key === "Escape") {
            openMenu.element.querySelector("summary").focus();
            closeLanguageMenu();
        }
    });
    const brandedDomain = location.protocol === "https:" &&
        (location.hostname === "slogs.dev" || location.hostname === "space.slogs.dev");

    function setAttribute(mode) {
        if (mode === "system") {
            delete document.documentElement.dataset.slogsTheme;
        } else {
            document.documentElement.dataset.slogsTheme = mode;
        }
    }

    function readTheme() {
        const cookie = document.cookie.split("; ").find(value => value.startsWith(preference + "="));
        if (brandedDomain && cookie) {
            const mode = cookie.slice(preference.length + 1);
            if (choices.has(mode)) return mode;
        }

        const saved = localStorage.getItem(preference);
        return choices.has(saved) ? saved : "system";
    }

    window.slogsTheme = {
        get: readTheme,
        set(mode) {
            if (!choices.has(mode)) return;
            localStorage.setItem(preference, mode);
            if (brandedDomain) {
                document.cookie = preference + "=" + mode +
                    "; Domain=slogs.dev; Path=/; Max-Age=31536000; SameSite=Lax; Secure";
            }
            setAttribute(mode);
        }
    };
    setAttribute(readTheme());

    window.slogsQuickStart = {
        claimFirstVisit() {
            const seen = "slogs-start-seen=1";
            if (document.cookie.split("; ").includes(seen)) return false;
            document.cookie = seen + "; Path=/; Max-Age=34560000; SameSite=Lax" +
                (brandedDomain ? "; Domain=slogs.dev; Secure" : "");
            return true;
        }
    };
    window.addEventListener("pageshow", event => {
        if (event.persisted) document.querySelector(".slogs-start-callout")?.setAttribute("hidden", "");
    });

    window.slogsTranslationAdmin = async changes => {
        const path = "/api/admin/translations";
        if (changes !== null) {
            const saved = await fetch(path, { method: "PUT", headers: { "Content-Type": "application/json" }, body: changes });
            if (!saved.ok) throw new Error("Translation settings update: " + saved.status);
        }
        const state = await fetch(path, { cache: "no-store" });
        if (!state.ok) throw new Error("Translation settings read: " + state.status);
        return state.text();
    };
    window.slogsForum = {
        focus(id) {
            const target = document.getElementById(id);
            (target?.querySelector(".vditor-ir [contenteditable=true]") ?? target)?.focus();
        },
        async send(path, content) {
            let response;
            try {
                response = await fetch("/" + path, {
                    method: "POST",
                    credentials: "same-origin",
                    headers: { "Content-Type": "application/json" },
                    body: content
                });
            } catch {
                return JSON.stringify({ id: null, error: "requestFailed" });
            }

            if (response.headers.get("content-type")?.includes("application/json")) {
                return await response.text();
            }

            const errors = { 401: "unauthenticated", 403: "forbidden", 404: "missing", 409: "closed" };
            return JSON.stringify({ id: null, error: errors[response.status] ?? "requestFailed" });
        }
    };
})();
