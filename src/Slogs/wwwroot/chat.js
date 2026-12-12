(() => {
    const widget = document.getElementById("slogs-chat");
    if (!widget || widget.dataset.initialized) return;
    widget.dataset.initialized = "true";

    const launcher = widget.querySelector(".chat-launcher");
    const launcherPresence = widget.querySelector(".chat-launcher-presence");
    const badge = widget.querySelector(".chat-unread");
    const panel = widget.querySelector(".chat-panel");
    const close = widget.querySelector(".chat-close");
    const identity = widget.querySelector(".chat-identity");
    const presence = widget.querySelector(".chat-presence");
    const messages = widget.querySelector(".chat-messages");
    const status = widget.querySelector(".chat-status");
    const form = widget.querySelector(".chat-composer");
    const input = form.querySelector("textarea");
    const fileInput = form.querySelector("input[type=file]");
    const send = form.querySelector(".chat-send");
    const attachment = form.querySelector(".chat-attachment");
    const preview = attachment.querySelector("img");
    const remove = attachment.querySelector("button");

    const sharedSite = location.hostname === "slogs.dev" || location.hostname === "space.slogs.dev";
    const secure = location.protocol === "https:" ? "; Secure" : "";
    const domain = sharedSite ? "; Domain=slogs.dev" : "";
    const timeFormat = new Intl.DateTimeFormat(document.documentElement.lang, { hour: "numeric", minute: "2-digit" });
    const dateFormat = new Intl.DateTimeFormat(document.documentElement.lang, { dateStyle: "long" });
    const imageTypes = new Set(["image/png", "image/jpeg", "image/gif", "image/webp"]);
    const historyLength = 50;
    const maxImageBytes = 5 * 1024 * 1024;

    let stream;
    let retry;
    let cursor = 0;
    let unread = 0;
    let historyLoaded = false;
    let session;
    let actorKey;
    let file;
    let previewUrl;
    let pendingId;
    let presenceId;
    let presenceRevision = 0;
    let presenceTimer;
    let pageActive = true;
    let launcherPresenceLabel = "";
    let translationTimer;
    let fetchingTranslations = false;

    function scheduleTranslations(delay = 0) {
        if (translationTimer !== undefined || fetchingTranslations || panel.hidden || document.hidden ||
            !messages.querySelector("[data-await-translation]")) return;
        translationTimer = setTimeout(refreshTranslations, delay);
    }

    async function refreshTranslations() {
        translationTimer = undefined;
        if (panel.hidden || document.hidden) return;
        const pending = [...messages.querySelectorAll("[data-await-translation]")];
        if (!pending.length) return;
        fetchingTranslations = true;
        let retryDelay = 1500;
        try {
            const query = new URLSearchParams({ lang: document.documentElement.lang });
            for (const item of pending) query.append("id", item.dataset.messageId);
            const response = await fetch("/api/chat/translations?" + query, { cache: "no-store" });
            if (!response.ok) throw new Error("Chat translation request failed: " + response.status);
            const result = new Map((await response.json()).map(row => [String(row.id), row]));
            const followLatest = viewingLatest();
            for (const item of pending) {
                const row = result.get(item.dataset.messageId);
                if (row?.pending) continue;
                const body = item.querySelector(".chat-message-text");
                if (row?.text && body.textContent !== row.text) {
                    body.title = body.textContent;
                    body.textContent = row.text;
                }
                delete item.dataset.awaitTranslation;
            }
            if (followLatest) scrollToLatest();
        } catch (error) {
            console.error(error);
            retryDelay = 10000;
        } finally {
            fetchingTranslations = false;
            scheduleTranslations(retryDelay);
        }
    }
    document.addEventListener("visibilitychange", () => scheduleTranslations());

    const readCookie = name => document.cookie.split("; ").find(item => item.startsWith(name + "="))?.slice(name.length + 1);
    const writeCookie = (name, value) => {
        document.cookie = `${name}=${value}; Max-Age=15552000; Path=/; SameSite=Lax${domain}${secure}`;
    };
    const storedSeen = () => {
        const value = readCookie("slogs.chat.seen");
        return /^\d+$/.test(value ?? "") ? Number(value) : null;
    };

    function setStatus(text, error = false) {
        const followLatest = viewingLatest();
        status.textContent = text;
        status.hidden = !text;
        status.toggleAttribute("data-error", error);
        if (followLatest) scrollToLatest();
    }

    function updateBadge() {
        badge.hidden = unread === 0;
        badge.textContent = unread > 99 ? "99+" : String(unread);
        updateLauncherLabel();
    }

    function updateLauncherLabel() {
        const label = unread ? widget.dataset.unreadLabel.replace("{0}", String(unread)) : widget.dataset.openLabel;
        launcher.setAttribute("aria-label", launcherPresenceLabel ? `${label}, ${launcherPresenceLabel}` : label);
    }

    function updatePresence(count) {
        const number = count?.toLocaleString(document.documentElement.lang);
        const label = number === undefined ? "" : widget.dataset.presenceLabel.replace("{0}", number);
        presence.textContent = label;
        presence.hidden = count === undefined;

        launcherPresenceLabel = count > 0 ? label : "";
        const compact = count > 9;
        launcherPresence.textContent = compact ? "…" : launcherPresenceLabel ? number : "";
        launcherPresence.toggleAttribute("data-overflow", compact);
        launcherPresence.hidden = !launcherPresenceLabel;
        launcher.title = launcherPresenceLabel;
        updateLauncherLabel();
    }

    function markRead() {
        if (!historyLoaded) return;
        if (cursor > (storedSeen() ?? -1)) writeCookie("slogs.chat.seen", cursor);
        unread = 0;
        updateBadge();
    }

    function nearLatest() {
        return messages.scrollHeight - messages.scrollTop - messages.clientHeight < 48;
    }

    function viewingLatest() {
        return !panel.hidden && !document.hidden && nearLatest();
    }

    function scrollToLatest() {
        messages.scrollTop = messages.scrollHeight;
    }
    messages.addEventListener("scroll", () => { if (viewingLatest()) markRead(); }, { passive: true });
    window.cookieStore?.addEventListener("change", event => {
        if (event.changed.some(cookie => cookie.name === "slogs.chat.seen") && (storedSeen() ?? -1) >= cursor) {
            unread = 0;
            updateBadge();
        }
    });

    function accountName(actor) {
        return actor.userName ? `${actor.displayName} (@${actor.userName})` : actor.displayName;
    }

    function senderKey(actor) {
        return actor.userName ? `user:${actor.userName}` : `guest:${actor.displayName}`;
    }

    function updateIdentity(actor) {
        identity.textContent = accountName(actor);
        const currentKey = senderKey(actor);
        if (actorKey === currentKey) return;
        actorKey = currentKey;
        for (const item of messages.children) {
            item.classList.toggle("chat-message-self", item.dataset.sender === actorKey);
        }
    }

    function openSession() {
        return session ??= fetch("/api/chat/session", { method: "POST" }).then(async response => {
            if (!response.ok) throw new Error(widget.dataset.connectError);
            return await response.json();
        }).catch(error => {
            session = undefined;
            throw error;
        });
    }

    function renewPresence() {
        if (!pageActive || panel.hidden || document.hidden || !presenceId || stream?.readyState !== EventSource.OPEN) return;
        void fetch(`/api/chat/presence/${presenceId}?revision=${++presenceRevision}`, { method: "PUT" })
            .catch(error => console.debug("Chat presence renewal interrupted", error));
    }

    function stopPresence() {
        if (presenceTimer === undefined) return;
        clearInterval(presenceTimer);
        presenceTimer = undefined;
        if (presenceId) void fetch(`/api/chat/presence/${presenceId}?revision=${++presenceRevision}`, { method: "DELETE", keepalive: true })
            .catch(error => console.debug("Chat presence leave interrupted", error));
    }

    function syncPresence() {
        if (!pageActive || panel.hidden || document.hidden) {
            stopPresence();
        } else if (actorKey && presenceId && stream?.readyState === EventSource.OPEN && presenceTimer === undefined) {
            renewPresence();
            presenceTimer = setInterval(renewPresence, 15000);
        }
    }

    async function identify() {
        identity.textContent = widget.dataset.connecting;
        try {
            updateIdentity(await openSession());
            syncPresence();
        } catch (error) {
            identity.textContent = "";
            setStatus(error.message, true);
        }
    }

    function show(open, userAction = false) {
        panel.hidden = !open;
        if (open) scheduleTranslations();
        launcher.hidden = open;
        launcher.setAttribute("aria-expanded", String(open));
        if (userAction) writeCookie("slogs.chat.open", open ? "1" : "0");
        if (open) {
            void identify();
            if (!document.hidden) markRead();
            scrollToLatest();
            if (userAction) (matchMedia("(pointer: fine)").matches ? input : close).focus({ preventScroll: true });
        } else if (userAction) {
            launcher.focus({ preventScroll: true });
        }
        if (!open) stopPresence();
    }

    function showMessageDate(item, sentAt) {
        const date = document.createElement("time");
        date.className = "chat-message-date";
        date.dateTime = item.dataset.day;
        date.textContent = dateFormat.format(sentAt);
        item.prepend(date);
    }

    function renderMessage(message, previous) {
        const sentAt = new Date(message.sentAt);
        const month = String(sentAt.getMonth() + 1).padStart(2, "0");
        const day = String(sentAt.getDate()).padStart(2, "0");
        const item = document.createElement("li");
        item.className = "chat-message";
        item.dataset.messageId = message.id;
        item.dataset.sender = senderKey(message);
        item.dataset.day = `${sentAt.getFullYear()}-${month}-${day}`;
        const sameDay = item.dataset.day === previous?.dataset.day;
        item.classList.toggle("chat-message-self", item.dataset.sender === actorKey);
        item.classList.toggle("chat-message-continuation", sameDay && item.dataset.sender === previous.dataset.sender);
        const author = document.createElement("strong");
        author.className = "chat-message-author";
        author.textContent = accountName(message);
        const row = document.createElement("div");
        row.className = "chat-message-row";
        const bubble = document.createElement("div");
        bubble.className = "chat-message-bubble";
        const time = document.createElement("time");
        time.className = "chat-message-time";
        time.dateTime = message.sentAt;
        time.textContent = timeFormat.format(sentAt);
        if (message.text) {
            item.dataset.awaitTranslation = "";
            const body = document.createElement("p");
            body.className = "chat-message-text";
            body.textContent = message.text;
            bubble.append(body);
        }
        if (message.hasImage) {
            const href = `/api/chat/images/${message.id}`;
            const anchor = document.createElement("a");
            anchor.href = href;
            anchor.target = "_blank";
            anchor.rel = "noopener";
            const image = document.createElement("img");
            image.className = "chat-message-image";
            image.src = href;
            image.loading = "lazy";
            image.alt = widget.dataset.imageLabel;
            anchor.append(image);
            bubble.append(anchor);
        }
        row.append(bubble, time);
        item.append(author, row);
        if (!sameDay) showMessageDate(item, sentAt);
        return item;
    }

    function addMessage(message) {
        if (message.id <= cursor) return;
        cursor = message.id;
        const scrollToEnd = nearLatest();
        messages.querySelector(".chat-empty")?.remove();
        messages.append(renderMessage(message, messages.lastElementChild));
        scheduleTranslations();
        if (messages.childElementCount > historyLength) {
            messages.firstElementChild.remove();
            const first = messages.firstElementChild;
            first.classList.remove("chat-message-continuation");
            if (!first.querySelector(".chat-message-date")) {
                const sentAt = new Date(first.querySelector(".chat-message-time").dateTime);
                showMessageDate(first, sentAt);
            }
        }
        if (!panel.hidden && scrollToEnd) scrollToLatest();
        if (viewingLatest()) markRead();
        else if (cursor > (storedSeen() ?? -1)) { unread++; updateBadge(); }
    }

    function connect() {
        if (!pageActive || stream) return;
        const source = new EventSource(`/api/chat/events?after=${cursor}&trackPresence=true`);
        stream = source;
        source.onopen = () => {
            if (source !== stream) return;
            if (status.dataset.connection) { delete status.dataset.connection; setStatus(""); }
        };
        source.addEventListener("presence-session", event => {
            if (source !== stream || !pageActive) return;
            clearInterval(presenceTimer);
            presenceTimer = undefined;
            presenceId = event.data;
            presenceRevision = 0;
            syncPresence();
        });
        source.addEventListener("presence", event => {
            if (source === stream) updatePresence(Number(event.data));
        });
        source.onmessage = event => { if (source === stream) addMessage(JSON.parse(event.data)); };
        source.onerror = () => {
            if (source !== stream || !pageActive) return;
            stopPresence();
            presenceId = undefined;
            updatePresence();
            status.dataset.connection = "true";
            setStatus(widget.dataset.reconnecting);
            if (stream.readyState === EventSource.CLOSED) {
                stream = undefined;
                retry = setTimeout(connect, 4000);
            }
        };
    }

    async function loadHistory() {
        const seen = storedSeen();
        try {
            const response = await fetch(`/api/chat/state${seen === null ? "" : `?seen=${seen}`}`, { cache: "no-store" });
            if (!response.ok) throw new Error("Could not open chat history");
            const state = await response.json();
            cursor = state.cursor;
            unread = state.unread;
            historyLoaded = true;
            const history = document.createDocumentFragment();
            for (const message of state.messages) history.append(renderMessage(message, history.lastElementChild));
            messages.replaceChildren(history);
            scheduleTranslations();
            if (!messages.childElementCount) {
                const empty = document.createElement("li");
                empty.className = "chat-empty";
                empty.textContent = widget.dataset.empty;
                messages.append(empty);
            }
            if (!panel.hidden && !document.hidden) markRead();
            else updateBadge();
            if (!panel.hidden) scrollToLatest();
            setStatus("");
            connect();
        } catch {
            setStatus(widget.dataset.reconnecting);
            retry = setTimeout(loadHistory, 4000);
        }
    }

    function setAttachment(chosen) {
        if (chosen && (!imageTypes.has(chosen.type) || chosen.size > maxImageBytes || chosen.size === 0)) {
            setStatus(widget.dataset.attachmentError, true);
            return;
        }
        if (previewUrl) URL.revokeObjectURL(previewUrl);
        file = chosen;
        pendingId = undefined;
        previewUrl = chosen ? URL.createObjectURL(chosen) : undefined;
        if (previewUrl) preview.src = previewUrl;
        else preview.removeAttribute("src");
        attachment.hidden = !chosen;
        input.required = !chosen;
        fileInput.value = "";
        setStatus("");
    }

    launcher.addEventListener("click", () => show(true, true));
    close.addEventListener("click", () => show(false, true));
    panel.addEventListener("keydown", event => {
        if (event.key === "Escape" && !event.isComposing) show(false, true);
    });
    document.addEventListener("visibilitychange", () => {
        syncPresence();
        if (viewingLatest() || (!document.hidden && (storedSeen() ?? -1) >= cursor)) markRead();
    });
    fileInput.addEventListener("change", () => setAttachment(fileInput.files[0]));
    remove.addEventListener("click", () => setAttachment(undefined));
    input.addEventListener("input", () => { pendingId = undefined; });
    input.addEventListener("paste", event => {
        const image = [...event.clipboardData.items].find(item => item.kind === "file" && item.type.startsWith("image/"));
        const pasted = image?.getAsFile();
        if (!pasted) return;
        event.preventDefault();
        if (!send.disabled) setAttachment(pasted);
    });
    input.addEventListener("keydown", event => {
        if (event.key === "Enter" && !event.shiftKey && !event.isComposing && !send.disabled) {
            event.preventDefault();
            form.requestSubmit();
        }
    });
    form.addEventListener("submit", async event => {
        event.preventDefault();
        const text = input.value.trim();
        if (send.disabled || (!text && !file)) return;
        const data = new FormData();
        pendingId ??= crypto.randomUUID();
        data.append("clientId", pendingId);
        data.append("text", text);
        if (file) data.append("image", file, file.name || "clipboard.png");
        send.disabled = fileInput.disabled = remove.disabled = input.readOnly = true;
        try {
            updateIdentity(await openSession());
            const response = await fetch("/api/chat/messages", { method: "POST", body: data });
            if (!response.ok) {
                const problem = response.headers.get("content-type")?.includes("application/json") ? await response.json() : null;
                throw new Error(problem?.error || widget.dataset.sendError);
            }
            input.value = "";
            setAttachment(undefined);
            scrollToLatest();
        } catch (error) {
            setStatus(error.message, true);
        } finally {
            send.disabled = fileInput.disabled = remove.disabled = input.readOnly = false;
        }
    });

    const viewport = window.visualViewport;
    const sizeToViewport = () => {
        if (!viewport || viewport.scale !== 1) return;
        const followLatest = viewingLatest();
        widget.style.setProperty("--chat-viewport-height", viewport.height + "px");
        widget.style.setProperty("--chat-viewport-bottom", Math.max(0, window.innerHeight - viewport.height - viewport.offsetTop) + "px");
        if (followLatest) scrollToLatest();
    };
    viewport?.addEventListener("resize", sizeToViewport);
    viewport?.addEventListener("scroll", sizeToViewport);
    window.addEventListener("pagehide", () => {
        pageActive = false;
        stopPresence();
        presenceId = undefined;
        clearTimeout(retry);
        stream?.close();
        stream = undefined;
    });
    window.addEventListener("pageshow", event => {
        if (!event.persisted) return;
        pageActive = true;
        session = undefined;
        show(readCookie("slogs.chat.open") === "1");
        void loadHistory();
    });
    sizeToViewport();
    show(readCookie("slogs.chat.open") === "1");
    void loadHistory();
})();
