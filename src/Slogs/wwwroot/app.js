const slogsUiCopy = document.body.dataset;

(() => {
    if (window.__slogsInteractivityBound) {
        return;
    }

    window.__slogsInteractivityBound = true;

    const pendingClass = "slogs-interactivity-pending";
    const restoringClass = "slogs-interactivity-restoring";
    const readyClass = "slogs-interactivity-ready";
    const guardedSelector = [
        "button",
        "form",
        "input",
        "textarea",
        "select",
        "[role='button']",
        "[contenteditable='true']"
    ].join(",");

    const getElement = (target) => target instanceof Element ? target : target?.parentElement;

    const isWaiting = () => document.body?.classList.contains(pendingClass)
        || document.body?.classList.contains(restoringClass);

    const isReconnectControl = (element) => Boolean(element?.closest("#components-reconnect-modal"));

    const findGuardedElement = (target) => getElement(target)?.closest(guardedSelector);

    const blockIfWaiting = (event) => {
        if (!isWaiting()) {
            return;
        }

        const guardedElement = findGuardedElement(event.target);
        if (!guardedElement || isReconnectControl(guardedElement)) {
            return;
        }

        event.preventDefault();
        event.stopImmediatePropagation();
    };

    document.addEventListener("pointerdown", blockIfWaiting, true);
    document.addEventListener("click", blockIfWaiting, true);
    document.addEventListener("submit", blockIfWaiting, true);
    document.addEventListener("keydown", (event) => {
        if (event.key === "Tab" || event.key === "Escape") {
            return;
        }

        blockIfWaiting(event);
    }, true);

    window.slogsInteractivity = {
        markReady: () => {
            document.body?.classList.remove(pendingClass, restoringClass);
            document.body?.classList.add(readyClass);
        },
        markConnecting: () => {
            document.body?.classList.remove(readyClass);
            document.body?.classList.add(restoringClass);
        }
    };
})();

(() => {
    if (window.slogsModalScrollLock) {
        return;
    }

    const lockedClass = "slogs-modal-scroll-locked";
    let lockDepth = 0;
    let scrollX = 0;
    let scrollY = 0;
    let bodyStyles = null;
    let htmlOverflow = "";

    const lock = () => {
        lockDepth += 1;
        if (lockDepth > 1) {
            return;
        }

        const body = document.body;
        const html = document.documentElement;
        if (!body || !html) {
            throw new Error("Modal scroll lock requires document.body and document.documentElement.");
        }

        scrollX = window.scrollX;
        scrollY = window.scrollY;
        htmlOverflow = html.style.overflow;
        bodyStyles = {
            position: body.style.position,
            top: body.style.top,
            left: body.style.left,
            right: body.style.right,
            width: body.style.width,
            overflow: body.style.overflow,
            paddingRight: body.style.paddingRight
        };

        const scrollbarWidth = Math.max(0, window.innerWidth - html.clientWidth);
        const bodyPaddingRight = Number.parseFloat(window.getComputedStyle(body).paddingRight) || 0;

        html.classList.add(lockedClass);
        body.classList.add(lockedClass);
        html.style.overflow = "hidden";
        body.style.position = "fixed";
        body.style.top = `${-scrollY}px`;
        body.style.left = `${-scrollX}px`;
        body.style.right = "0";
        body.style.width = "100%";
        body.style.overflow = "hidden";
        if (scrollbarWidth > 0) {
            body.style.paddingRight = `${bodyPaddingRight + scrollbarWidth}px`;
        }
    };

    const unlock = () => {
        if (lockDepth === 0) {
            return;
        }

        lockDepth -= 1;
        if (lockDepth > 0) {
            return;
        }

        const body = document.body;
        const html = document.documentElement;
        if (!body || !html || !bodyStyles) {
            throw new Error("Modal scroll lock state was lost before unlock.");
        }

        html.classList.remove(lockedClass);
        body.classList.remove(lockedClass);
        html.style.overflow = htmlOverflow;
        body.style.position = bodyStyles.position;
        body.style.top = bodyStyles.top;
        body.style.left = bodyStyles.left;
        body.style.right = bodyStyles.right;
        body.style.width = bodyStyles.width;
        body.style.overflow = bodyStyles.overflow;
        body.style.paddingRight = bodyStyles.paddingRight;
        bodyStyles = null;
        window.scrollTo(scrollX, scrollY);
    };

    window.slogsModalScrollLock = { lock, unlock };
})();

(() => {
    if (window.__slogsCardClickBound) {
        return;
    }

    window.__slogsCardClickBound = true;

    const interactiveSelector = [
        "a",
        "button",
        "input",
        "textarea",
        "select",
        "label",
        "summary",
        "[role='button']",
        "[contenteditable='true']",
        "[data-card-click-ignore]"
    ].join(",");

    const getElement = (target) => target instanceof Element ? target : target?.parentElement;

    const isInteractiveTarget = (target) => {
        const element = getElement(target);
        return Boolean(element?.closest(interactiveSelector));
    };

    const navigateToCard = (card) => {
        const href = card?.getAttribute("data-card-click-href");
        if (!href) {
            return;
        }

        const destination = new URL(href, window.location.href);
        if (destination.origin === window.location.origin && window.Blazor?.navigateTo) {
            window.Blazor.navigateTo(`${destination.pathname}${destination.search}${destination.hash}`);
            return;
        }

        window.location.assign(destination.href);
    };

    document.addEventListener("click", (event) => {
        if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
            return;
        }

        if (window.getSelection()?.toString()) {
            return;
        }

        const element = getElement(event.target);
        const card = element?.closest(".clickable-post-card[data-card-click-href]");
        if (!card || isInteractiveTarget(event.target)) {
            return;
        }

        navigateToCard(card);
    });

    document.addEventListener("keydown", (event) => {
        if (event.defaultPrevented || (event.key !== "Enter" && event.key !== " ")) {
            return;
        }

        const element = getElement(event.target);
        const card = element?.closest(".clickable-post-card[data-card-click-href]");
        if (!card || isInteractiveTarget(event.target)) {
            return;
        }

        event.preventDefault();
        navigateToCard(card);
    });
})();

(() => {
    if (window.__slogsAccountMenuBound) {
        return;
    }

    window.__slogsAccountMenuBound = true;

    const getElement = (target) => target instanceof Element ? target : target?.parentElement;

    const closeAccountMenus = (exceptMenu) => {
        document.querySelectorAll(".slogs-account-menu[open]").forEach((menu) => {
            if (menu !== exceptMenu) {
                menu.removeAttribute("open");
            }
        });
    };

    document.addEventListener("click", (event) => {
        const element = getElement(event.target);
        const selectedMenuItem = element?.closest(".slogs-account-menu [role='menuitem']");
        if (selectedMenuItem) {
            closeAccountMenus();
            return;
        }

        const accountMenu = element?.closest(".slogs-account-menu");
        if (accountMenu) {
            closeAccountMenus(accountMenu);
            return;
        }

        closeAccountMenus();
    });

    document.addEventListener("keydown", (event) => {
        if (event.key === "Escape") {
            closeAccountMenus();
        }
    });

    window.slogsAccountMenu = {
        closeAll: () => closeAccountMenus()
    };
})();

window.slogsInfiniteScroll = (() => {
    const registrations = new WeakMap();

    const isNearViewport = (element) => {
        if (!element?.getBoundingClientRect) {
            return false;
        }

        const rect = element.getBoundingClientRect();
        return rect.top <= window.innerHeight + 900 && rect.bottom >= -900;
    };

    const unobserve = (element) => {
        const registration = registrations.get(element);
        registration?.observer?.disconnect();
        if (registration?.scrollListener) {
            window.removeEventListener("scroll", registration.scrollListener);
            window.removeEventListener("resize", registration.scrollListener);
        }

        registrations.delete(element);
    };

    const observe = (element, dotNetReference) => {
        if (!element || !dotNetReference) {
            return;
        }

        unobserve(element);

        let pending = false;
        const trigger = () => {
            if (pending || !isNearViewport(element)) {
                return;
            }

            pending = true;
            let loadedMore = false;
            dotNetReference.invokeMethodAsync("LoadMorePostsAsync")
                .then((result) => {
                    loadedMore = result === true;
                })
                .catch(() => {
                    loadedMore = false;
                })
                .finally(() => {
                    pending = false;
                    if (loadedMore && isNearViewport(element)) {
                        window.setTimeout(trigger, 120);
                    }
                });
        };

        if (window.IntersectionObserver) {
            const observer = new IntersectionObserver((entries) => {
                if (entries.some((entry) => entry.isIntersecting)) {
                    trigger();
                }
            }, {
                rootMargin: "900px 0px",
                threshold: 0
            });

            observer.observe(element);
            registrations.set(element, { observer });
            trigger();
            return;
        }

        const scrollListener = () => trigger();
        window.addEventListener("scroll", scrollListener, { passive: true });
        window.addEventListener("resize", scrollListener);
        registrations.set(element, { scrollListener });
        trigger();
    };

    return {
        observe,
        unobserve
    };
})();

window.slogsVditorRuntime = (() => {
    const version = "3.11.2";
    const cdn = `https://unpkg.com/vditor@${version}`;
    let loadPromise;
    const localizedCodeCopyControls = new WeakSet();
    const inferredCode = new WeakMap();
    const commonCodeLanguages = ["csharp", "javascript", "typescript", "java", "cpp", "python", "bash", "powershell"];
    const chromeTranslations = new Map([
        ["复制到公众号", slogsUiCopy.copyWechat],
        ["复制到知乎", slogsUiCopy.copyZhihu]
    ]);

    const ensureStylesheet = () => {
        const stylesheetId = "slogs-vditor-css";
        if (document.getElementById(stylesheetId)) {
            return;
        }

        const link = document.createElement("link");
        link.id = stylesheetId;
        link.rel = "stylesheet";
        link.href = `${cdn}/dist/index.css`;
        document.head.appendChild(link);
    };

    const load = () => {
        ensureStylesheet();

        if (window.Vditor) {
            return Promise.resolve();
        }

        if (loadPromise) {
            return loadPromise;
        }

        loadPromise = new Promise((resolve, reject) => {
            const script = document.createElement("script");
            script.src = `${cdn}/dist/index.min.js`;
            script.async = true;
            script.onload = () => resolve();
            script.onerror = () => reject(new Error("Vditor failed to load"));
            document.head.appendChild(script);
        });

        return loadPromise;
    };

    const getCopyText = (copy) => {
        const textarea = copy.querySelector("textarea");
        if (textarea?.value) {
            return textarea.value;
        }

        const code = copy.closest("pre")?.querySelector("code")
            ?? copy.parentElement?.querySelector("code");

        return code?.textContent ?? "";
    };

    const writeClipboardText = async (text) => {
        if (navigator.clipboard?.writeText) {
            await navigator.clipboard.writeText(text);
            return;
        }

        const fallback = document.createElement("textarea");
        fallback.value = text;
        fallback.setAttribute("readonly", "");
        fallback.style.position = "fixed";
        fallback.style.left = "-9999px";
        fallback.style.top = "0";
        document.body.appendChild(fallback);

        try {
            fallback.select();
            if (!document.execCommand("copy")) {
                throw new Error("copy command failed");
            }
        } finally {
            fallback.remove();
        }
    };

    const localizeVditorChrome = (host) => {
        if (!host?.querySelectorAll) {
            return;
        }

        for (const element of host.querySelectorAll(":is(.vditor-toolbar, .vditor-panel) :is([aria-label], [title])")) {
            const ariaLabel = element.getAttribute("aria-label");
            const title = element.getAttribute("title");

            if (chromeTranslations.has(ariaLabel)) {
                element.setAttribute("aria-label", chromeTranslations.get(ariaLabel));
            }

            if (chromeTranslations.has(title)) {
                element.setAttribute("title", chromeTranslations.get(title));
            }
        }
    };

    const localizeCodeCopyControls = (host) => {
        if (!host?.querySelectorAll) {
            return;
        }

        localizeVditorChrome(host);

        for (const copy of host.querySelectorAll(".vditor-copy")) {
            const control = copy.querySelector("span");
            if (!control) {
                continue;
            }

            control.removeAttribute("onmouseover");
            control.removeAttribute("onclick");

            if (localizedCodeCopyControls.has(control)) {
                continue;
            }

            localizedCodeCopyControls.add(control);
            control.setAttribute("aria-label", slogsUiCopy.copy);

            const resetLabel = () => control.setAttribute("aria-label", slogsUiCopy.copy);
            control.addEventListener("mouseover", resetLabel);
            control.addEventListener("focus", resetLabel);
            control.addEventListener("click", async (event) => {
                event.preventDefault();
                event.stopPropagation();

                try {
                    await writeClipboardText(getCopyText(copy));
                    control.setAttribute("aria-label", slogsUiCopy.copied);
                } catch {
                    control.setAttribute("aria-label", slogsUiCopy.copyFailed);
                }
            });
        }
    };

    const highlightUnspecifiedCode = (host) => {
        const highlighter = window.hljs;
        if (!highlighter) return;

        for (const code of host.querySelectorAll("pre > code.hljs")) {
            const language = [...code.classList].find(name => name.startsWith("language-"))?.slice(9);
            if (language && highlighter.getLanguage(language)) continue;

            const source = code.textContent;
            const previous = inferredCode.get(code);
            if (previous?.source === source && previous.html === code.innerHTML) continue;

            const result = highlighter.highlightAuto(source, commonCodeLanguages);
            if (result.language && result.relevance >= 2 && result.value !== code.innerHTML) {
                code.innerHTML = result.value;
            }
            inferredCode.set(code, { source, html: code.innerHTML });
        }
    };

    const observeCodePresentation = (host) => {
        const update = () => {
            localizeCodeCopyControls(host);
            highlightUnspecifiedCode(host);
        };
        const observer = new MutationObserver(update);
        observer.observe(host, {
            childList: true,
            subtree: true,
            attributes: true,
            attributeFilter: ["aria-label", "onclick", "onmouseover"]
        });

        update();
        return observer;
    };

    return {
        cdn,
        load,
        localizeCodeCopyControls,
        localizeVditorChrome,
        observeCodePresentation
    };
})();

window.slogsMarkdownEditor = (() => {
    const editors = new Map();
    const maxImageBytes = 5 * 1024 * 1024;
    const imageTypes = new Set(["image/png", "image/jpeg", "image/gif", "image/webp"]);

    const isSupportedImage = (file) => file && imageTypes.has(file.type) && file.size > 0 && file.size <= maxImageBytes;

    const getImageFiles = (itemsOrFiles) => Array.from(itemsOrFiles ?? [])
        .map((item) => typeof item.getAsFile === "function" ? item.getAsFile() : item)
        .filter(isSupportedImage);

    const markdownEscape = (value) => (value ?? "image")
        .replace(/[[\]\\]/g, "\\$&")
        .replace(/\r?\n/g, " ")
        .trim() || "image";

    const uploadImage = async (file, path) => {
        const formData = new FormData();
        formData.append("image", file, file.name || "pasted-image.png");

        const response = await fetch(path, {
            method: "POST",
            body: formData,
            credentials: "same-origin"
        });

        if (!response.ok) {
            let error = slogsUiCopy.imageInsertFailed;
            try {
                const body = await response.json();
                error = body.error || error;
            } catch {
            }

            throw new Error(error);
        }

        return await response.json();
    };

    const makeImageMarkdown = (uploadResult, file) => {
        const altText = markdownEscape(uploadResult.altText || file.name?.replace(/\.[^.]+$/, "") || "image");
        return `![${altText}](${uploadResult.url})`;
    };

    const setStatus = (host, message, kind = "info") => {
        let status = host.querySelector("[data-editor-image-status]");
        if (!status) {
            status = document.createElement("div");
            status.setAttribute("data-editor-image-status", "");
            status.setAttribute("aria-live", "polite");
            status.className = "slogs-markdown-editor__image-status";
            host.appendChild(status);
        }

        status.textContent = message;
        status.dataset.kind = kind;
        window.clearTimeout(status.__slogsStatusTimer);
        status.__slogsStatusTimer = window.setTimeout(() => {
            status.textContent = "";
            delete status.dataset.kind;
        }, kind === "error" ? 2600 : 1400);
    };

    const setDropActive = (host, active) => {
        host.classList.toggle("is-image-dragging", active);
    };

    const placeCaretFromPoint = (container, clientX, clientY) => {
        if (!Number.isFinite(clientX) || !Number.isFinite(clientY)) {
            return;
        }

        const range = document.caretRangeFromPoint
            ? document.caretRangeFromPoint(clientX, clientY)
            : document.caretPositionFromPoint
                ? (() => {
                    const position = document.caretPositionFromPoint(clientX, clientY);
                    if (!position) {
                        return null;
                    }

                    const nextRange = document.createRange();
                    nextRange.setStart(position.offsetNode, position.offset);
                    return nextRange;
                })()
                : null;

        if (!range || !container.contains(range.startContainer)) {
            return;
        }

        const selection = window.getSelection();
        selection?.removeAllRanges();
        selection?.addRange(range);
    };

    const insertIntoEditor = (editor, eventTarget, markdown, pointerEvent) => {
        if (pointerEvent) {
            placeCaretFromPoint(eventTarget, pointerEvent.clientX, pointerEvent.clientY);
        }

        editor.focus();
        const formatted = `\n\n${markdown}\n\n`;
        editor.insertValue(formatted);
    };

    const createImageInsertionHandlers = (host, eventTarget, editor, notifyChanged, options = {}) => {
        const { uploadPath = "/editor/images", fileInput } = options;
        const controller = new AbortController();
        let dragDepth = 0;
        let isUploading = false;

        const insertFiles = async (files, sourceEvent) => {
            if (isUploading || files.length === 0) {
                return;
            }

            if (files.some(file => !isSupportedImage(file))) {
                setStatus(host, slogsUiCopy.imageSizeError, "error");
                return;
            }

            isUploading = true;
            setStatus(host, slogsUiCopy.imageInserting);

            try {
                for (const file of files) {
                    const uploadResult = await uploadImage(file, uploadPath);
                    const markdown = makeImageMarkdown(uploadResult, file);
                    if (controller.signal.aborted) return;
                    insertIntoEditor(editor, eventTarget, markdown, sourceEvent);
                }

                notifyChanged();
                setStatus(host, slogsUiCopy.imageInserted);
            } catch (error) {
                setStatus(host, error.message || slogsUiCopy.imageInsertFailed, "error");
            } finally {
                isUploading = false;
                dragDepth = 0;
                setDropActive(host, false);
            }
        };

        const paste = (event) => {
            const files = Array.from(event.clipboardData?.items ?? [])
                .filter(item => item.kind === "file" && item.type.startsWith("image/"))
                .map(item => item.getAsFile())
                .filter(Boolean);
            if (files.length === 0) {
                return;
            }

            event.preventDefault();
            event.stopPropagation();
            void insertFiles(files, event);
        };

        const dragEnter = (event) => {
            if (getImageFiles(event.dataTransfer?.items).length === 0) {
                return;
            }

            dragDepth += 1;
            setDropActive(host, true);
        };

        const dragOver = (event) => {
            if (getImageFiles(event.dataTransfer?.items).length === 0) {
                return;
            }

            event.preventDefault();
            event.dataTransfer.dropEffect = "copy";
            setDropActive(host, true);
        };

        const dragLeave = () => {
            dragDepth = Math.max(0, dragDepth - 1);
            if (dragDepth === 0) {
                setDropActive(host, false);
            }
        };

        const drop = (event) => {
            const files = getImageFiles(event.dataTransfer?.files);
            if (files.length === 0) {
                setDropActive(host, false);
                dragDepth = 0;
                return;
            }

            event.preventDefault();
            event.stopPropagation();
            void insertFiles(files, event);
        };

        const listeners = [
            { eventName: "paste", listener: paste },
            { eventName: "dragenter", listener: dragEnter },
            { eventName: "dragover", listener: dragOver },
            { eventName: "dragleave", listener: dragLeave },
            { eventName: "drop", listener: drop }
        ];

        for (const { eventName, listener } of listeners) {
            eventTarget.addEventListener(eventName, listener, { capture: true, signal: controller.signal });
        }

        if (fileInput) {
            fileInput.addEventListener("change", async () => {
                await insertFiles(Array.from(fileInput.files ?? []));
                fileInput.value = "";
            }, { signal: controller.signal });
        }

        return { dispose: () => controller.abort(), isUploading: () => isUploading };
    };

    const createChangeNotifier = (id, editor, dotNetReference, initialValue, content) => {
        let original = initialValue;
        let editorOriginal = editor.getValue();
        let lastValue = initialValue;
        let timer;
        let composing = false;
        const controller = new AbortController();

        const read = () => {
            const markdown = editor.getValue();
            return markdown === editorOriginal ? original : markdown;
        };
        const notify = () => {
            if (composing) return;
            const nextValue = read();
            if (nextValue === lastValue) {
                return;
            }

            lastValue = nextValue;
            window.clearTimeout(timer);
            timer = window.setTimeout(() => {
                const liveInstance = editors.get(id);
                if (liveInstance?.editor !== editor) {
                    return;
                }

                dotNetReference.invokeMethodAsync("OnMarkdownChanged", nextValue).catch(() => {
                    // The Blazor circuit can be gone during navigation.
                });
            }, 20);
        };

        content.addEventListener("compositionstart", () => { composing = true; }, { signal: controller.signal });
        content.addEventListener("compositionend", () => {
            composing = false;
            requestAnimationFrame(() => { if (!controller.signal.aborted) notify(); });
        }, { signal: controller.signal });

        return {
            read, notify,
            isComposing: () => composing,
            setValue(value) {
                if (read() === value) return;
                window.clearTimeout(timer);
                editor.setValue(value);
                original = lastValue = value;
                editorOriginal = editor.getValue();
            },
            dispose() { controller.abort(); window.clearTimeout(timer); }
        };
    };

    const init = async (id, dotNetReference, value, options, fileInput) => {
        const host = document.getElementById(id);
        if (!host) {
            return;
        }

        dispose(id);

        await window.slogsVditorRuntime.load();
        if (!host.isConnected) return;

        let editor;
        let changeNotifier;
        let afterInit;
        const ready = new Promise(resolve => { afterInit = resolve; });
        editor = new window.Vditor(id, {
            mode: "ir",
            value: value ?? "",
            cdn: window.slogsVditorRuntime.cdn,
            lang: slogsUiCopy.editorLocale,
            theme: "classic",
            icon: "material",
            minHeight: options.minHeight ?? 360,
            cache: {
                enable: false
            },
            counter: {
                enable: true,
                type: "markdown"
            },
            placeholder: options.placeholder,
            toolbar: [
                "headings",
                "bold",
                "italic",
                "strike",
                "|",
                "quote",
                "list",
                "ordered-list",
                "check",
                "|",
                "code",
                "inline-code",
                "link",
                "table",
                "|",
                "undo",
                "redo"
            ],
            input: () => {
                changeNotifier?.notify();
                window.setTimeout(() => window.slogsVditorRuntime.localizeCodeCopyControls(host), 0);
            },
            after: afterInit
        });

        editors.set(id, { editor });
        let timeout;
        try {
            await Promise.race([ready, new Promise((_, reject) => {
                timeout = window.setTimeout(() => reject(new Error("Markdown editor did not load")), 20000);
            })]);
        } finally {
            window.clearTimeout(timeout);
        }
        if (editors.get(id)?.editor !== editor) return;
        const eventTarget = host.querySelector(".vditor-ir .vditor-reset");
        if (!eventTarget) throw new Error("Markdown editing surface is missing");
        eventTarget.setAttribute("role", "textbox");
        eventTarget.setAttribute("aria-multiline", "true");
        eventTarget.setAttribute("aria-placeholder", options.placeholder);
        if (options.labelId) eventTarget.setAttribute("aria-labelledby", options.labelId);
        const codeObserver = window.slogsVditorRuntime.observeCodePresentation(host);
        changeNotifier = createChangeNotifier(id, editor, dotNetReference, value ?? "", eventTarget);
        const images = createImageInsertionHandlers(host, eventTarget, editor, changeNotifier.notify, {
            uploadPath: options.uploadPath,
            fileInput
        });
        editors.set(id, { editor, host, changeNotifier, images, codeObserver });
        if (document.activeElement === host.parentElement) eventTarget.focus();
    };

    const setValue = (id, value) => {
        editors.get(id)?.changeNotifier?.setValue(value ?? "");
    };

    const getValue = (id) => {
        const instance = editors.get(id);
        if (!instance?.changeNotifier) return null;
        if (instance.images.isUploading() || instance.changeNotifier.isComposing()) {
            setStatus(instance.host, slogsUiCopy.waitForInput, "error");
            return null;
        }

        return instance.changeNotifier.read();
    };

    const dispose = (id) => {
        const instance = editors.get(id);
        instance?.changeNotifier?.dispose();
        instance?.images?.dispose();
        instance?.codeObserver?.disconnect();

        if (instance?.editor) {
            instance.editor.destroy();
        }
        editors.delete(id);
    };

    return {
        init,
        setValue,
        getValue,
        dispose
    };
})();

window.slogsAuthApi = (() => {
    const sendJson = async (url, payload = {}, method = "POST") => {
        const response = await fetch(url, {
            method,
            headers: {
                "Content-Type": "application/json"
            },
            credentials: "same-origin",
            body: JSON.stringify(payload)
        });

        let body = null;
        try {
            body = await response.json();
        } catch {
        }

        return {
            Ok: response.ok,
            Status: response.status,
            Error: body?.error ?? null,
            ReturnUrl: body?.returnUrl ?? null,
            User: body?.user ?? null
        };
    };

    return {
        login: (request) => sendJson("/api/auth/login", request),
        register: (request) => sendJson("/api/auth/register", request),
        profile: (request) => sendJson("/api/auth/profile", request, "PUT"),
        enterAdminMode: () => sendJson("/api/auth/admin-mode/enter"),
        exitAdminMode: () => sendJson("/api/auth/admin-mode/exit"),
        logout: () => sendJson("/api/auth/logout")
    };
})();

// One read per public article, including its replies. Editors and private previews have no source.
const bindContentLinks = (() => {
    const pages = new WeakMap();
    const numbers = new Intl.NumberFormat(document.documentElement.lang);
    const request = async (url, options) => {
        const response = await fetch(url, { credentials: "omit", referrerPolicy: "no-referrer", ...options });
        if (!response.ok) throw new Error("Link count request failed (" + response.status + ")");
        return response.json();
    };

    const destination = (href, data) => {
        if (!href || href.trimStart().startsWith("#") || !URL.canParse(href, document.baseURI)) return null;
        const url = new URL(href, document.baseURI);
        if (!["https:", "http:"].includes(url.protocol) || url.username || url.password) return null;
        if (data.linkTopic && ["space.slogs.dev", "slogs.dev", location.hostname].includes(url.hostname) &&
            url.pathname.startsWith("/@") && url.search === "?lang=" + data.linkLanguage) url.search = "";
        return url.href;
    };

    const show = (link, count) => {
        if (!count) return;
        let badge = link.nextElementSibling;
        if (!badge?.classList.contains("slogs-link-count")) {
            badge = document.createElement("span");
            badge.className = "slogs-link-count";
            badge.setAttribute("role", "img");
            link.after(badge);
        }
        badge.textContent = numbers.format(count);
        badge.title = slogsUiCopy.linkClicks + " · " + badge.textContent;
        badge.setAttribute("aria-label", badge.title);
    };

    const connect = (root, endpoint) => {
        const links = new Map();
        const counts = new Map();
        const update = (key, count) => {
            // An earlier response can arrive after a more recent click.
            if (count <= (counts.get(key) ?? 0)) return;
            counts.set(key, count);
            const group = links.get(key);
            group?.forEach(link => link.isConnected ? show(link, count) : group.delete(link));
        };
        request(endpoint).then(rows => {
            for (const row of rows) update((row.replyId ?? "") + "|" + destination(row.href, root.dataset), row.count);
        }).catch(error => console.warn(error.message));
        return { endpoint, links, counts, update };
    };

    return host => {
        const root = host.closest("[data-link-topic], [data-link-post]");
        if (!root) return;
        const data = root.dataset;
        const replyId = host.closest("[data-link-reply]")?.dataset.linkReply;
        const source = data.linkTopic ? "topic/" + data.linkTopic : "post/" + data.linkPost;
        const query = new URLSearchParams({ lang: data.linkLanguage });
        if (data.linkRevision) query.set("revision", data.linkRevision);
        const endpoint = "/api/link-clicks/" + source + "?" + query;
        let page = pages.get(root);
        for (const link of host.querySelectorAll("a[href]:not([download])")) {
            const href = link.getAttribute("href");
            const target = destination(href, data);
            if (!target || link.closest("pre, .vditor-copy")) continue;
            if (page?.endpoint !== endpoint) {
                page = connect(root, endpoint);
                pages.set(root, page);
            }
            const key = (replyId ?? "") + "|" + target;
            if (!page.links.has(key)) page.links.set(key, new Set());
            const group = page.links.get(key);
            if (group.has(link)) continue;
            group.add(link);
            show(link, page.counts.get(key));
            const record = event => {
                if (!event.isTrusted || event.defaultPrevented || event.altKey ||
                    event.button !== (event.type === "click" ? 0 : 1)) return;
                request(endpoint, {
                    method: "POST", keepalive: true,
                    headers: { "Content-Type": "application/json" },
                    body: JSON.stringify({ href, replyId })
                }).then(count => page.update(key, count)).catch(error => console.warn(error.message));
            };
            link.addEventListener("click", record);
            link.addEventListener("auxclick", record);
        }
    };
})();

window.slogsMarkdownPreview = (() => {
    const renderCounters = new WeakMap();
    const codeObservers = new WeakMap();

    const render = async (id, value, fallbackHtml) => {
        const host = document.getElementById(id);
        if (!host) {
            return;
        }

        const markdown = value ?? "";
        const shell = host.closest("[data-markdown-preview-shell]");
        const token = (renderCounters.get(host) ?? 0) + 1;
        renderCounters.set(host, token);
        host.setAttribute("data-card-click-ignore", "");

        if (!markdown.trim()) {
            host.classList.remove("vditor-reset");
            const empty = document.createElement("p");
            empty.className = "text-slate-500";
            empty.textContent = slogsUiCopy.emptyContent;
            host.replaceChildren(empty);
            shell?.classList.add("is-rendered");
            return;
        }

        try {
            await window.slogsVditorRuntime.load();
            if (renderCounters.get(host) !== token) {
                return;
            }

            host.innerHTML = "";
            host.classList.add("vditor-reset");
            if (!codeObservers.has(host)) {
                codeObservers.set(host, window.slogsVditorRuntime.observeCodePresentation(host));
            }
            await window.Vditor.preview(host, markdown, {
                cdn: window.slogsVditorRuntime.cdn,
                lang: slogsUiCopy.editorLocale,
                mode: "light",
                anchor: 0,
                speech: {
                    enable: false
                },
                hljs: {
                    enable: true,
                    lineNumber: false,
                    style: "github"
                },
                theme: {
                    current: "light"
                }
            });
            shell?.classList.add("is-rendered");
        } catch {
            host.classList.remove("vditor-reset");
            host.innerHTML = typeof fallbackHtml === "string" ? fallbackHtml : "";
            shell?.classList.add("is-rendered");
        }
        if (renderCounters.get(host) === token) bindContentLinks(host);
    };

    return {
        render
    };
})();

(() => {
    if (window.__slogsImageLightboxBound) {
        return;
    }

    window.__slogsImageLightboxBound = true;

    const STYLE_ID = "slogs-image-lightbox-style";
    const contentSelector = "[data-markdown-preview], .markdown-body, .vditor-reset";
    const MIN_SCALE = 0.1;
    const MAX_SCALE = 8;
    const ZOOM_STEP = 1.25;

    let overlay = null;
    let stage = null;
    let image = null;
    let scaleLabel = null;
    let scale = 1;
    let fitScale = 1;
    let translateX = 0;
    let translateY = 0;
    let naturalWidth = 0;
    let naturalHeight = 0;
    let dragging = false;
    let dragMoved = false;
    let lastPointerX = 0;
    let lastPointerY = 0;

    const ensureStyle = () => {
        if (document.getElementById(STYLE_ID)) {
            return;
        }

        const style = document.createElement("style");
        style.id = STYLE_ID;
        style.textContent = `
#slogs-image-lightbox { position: fixed; inset: 0; z-index: 9999; display: none; }
#slogs-image-lightbox.is-open { display: block; }
.slogs-lightbox-backdrop { position: absolute; inset: 0; background: rgba(15, 23, 42, 0.92); }
.slogs-lightbox-stage { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; overflow: hidden; touch-action: none; cursor: grab; }
.slogs-lightbox-stage.is-dragging { cursor: grabbing; }
.slogs-lightbox-img { max-width: none; max-height: none; transform-origin: center center; will-change: transform; user-select: none; -webkit-user-drag: none; }
.slogs-lightbox-toolbar { position: absolute; top: 16px; right: 16px; display: flex; flex-wrap: wrap; gap: 8px; align-items: center; z-index: 2; }
.slogs-lightbox-scale { min-width: 56px; padding: 0 6px; text-align: center; font-size: 13px; font-weight: 600; color: #e2e8f0; }
.slogs-lightbox-btn { display: inline-flex; align-items: center; justify-content: center; min-width: 36px; height: 36px; padding: 0 12px; border-radius: 9999px; border: 1px solid rgba(226, 232, 240, 0.5); background: rgba(15, 23, 42, 0.55); color: #f8fafc; font-size: 13px; font-weight: 600; cursor: pointer; transition: background 0.15s ease; }
.slogs-lightbox-btn:hover { background: rgba(51, 65, 85, 0.85); }
.slogs-lightbox-btn--close { font-size: 18px; }
body.slogs-lightbox-open { overflow: hidden; }
.slogs-markdown-preview img, .markdown-body img, .vditor-reset img { cursor: zoom-in; }
`;
        document.head.appendChild(style);
    };

    const clampScale = (value) => Math.min(MAX_SCALE, Math.max(MIN_SCALE, value));

    const applyTransform = () => {
        scale = clampScale(scale);
        image.style.transform = `translate(${translateX}px, ${translateY}px) scale(${scale})`;
        if (scaleLabel) {
            scaleLabel.textContent = `${Math.round(scale * 100)}%`;
        }
    };

    const computeFitScale = () => {
        if (!naturalWidth || !naturalHeight) {
            return 1;
        }

        const margin = 0.92;
        return Math.min(
            (window.innerWidth * margin) / naturalWidth,
            (window.innerHeight * margin) / naturalHeight,
            1);
    };

    const fitToScreen = () => {
        fitScale = computeFitScale();
        scale = fitScale;
        translateX = 0;
        translateY = 0;
        applyTransform();
    };

    const showOriginalSize = () => {
        scale = 1;
        translateX = 0;
        translateY = 0;
        applyTransform();
    };

    const zoomAt = (pointerX, pointerY, factor) => {
        const centerX = window.innerWidth / 2;
        const centerY = window.innerHeight / 2;
        const newScale = clampScale(scale * factor);
        const ratio = newScale / scale;
        if (ratio === 1) {
            return;
        }

        translateX += (pointerX - (centerX + translateX)) * (1 - ratio);
        translateY += (pointerY - (centerY + translateY)) * (1 - ratio);
        scale = newScale;
        applyTransform();
    };

    const close = () => {
        if (overlay) {
            overlay.classList.remove("is-open");
        }

        document.body.classList.remove("slogs-lightbox-open");
    };

    const makeButton = (label, title, extraClass, onClick) => {
        const button = document.createElement("button");
        button.type = "button";
        button.className = extraClass ? `slogs-lightbox-btn ${extraClass}` : "slogs-lightbox-btn";
        button.textContent = label;
        button.title = title;
        button.setAttribute("aria-label", title);
        button.addEventListener("click", (event) => {
            event.stopPropagation();
            onClick();
        });
        return button;
    };

    const build = () => {
        overlay = document.createElement("div");
        overlay.id = "slogs-image-lightbox";

        const backdrop = document.createElement("div");
        backdrop.className = "slogs-lightbox-backdrop";
        backdrop.addEventListener("click", close);

        stage = document.createElement("div");
        stage.className = "slogs-lightbox-stage";

        image = document.createElement("img");
        image.className = "slogs-lightbox-img";
        image.draggable = false;
        stage.appendChild(image);

        const toolbar = document.createElement("div");
        toolbar.className = "slogs-lightbox-toolbar";

        scaleLabel = document.createElement("span");
        scaleLabel.className = "slogs-lightbox-scale";
        scaleLabel.textContent = "100%";

        toolbar.appendChild(makeButton("\u2212", slogsUiCopy.zoomOut, null, () => zoomAt(window.innerWidth / 2, window.innerHeight / 2, 1 / ZOOM_STEP)));
        toolbar.appendChild(scaleLabel);
        toolbar.appendChild(makeButton("+", slogsUiCopy.zoomIn, null, () => zoomAt(window.innerWidth / 2, window.innerHeight / 2, ZOOM_STEP)));
        toolbar.appendChild(makeButton(slogsUiCopy.original, slogsUiCopy.originalSize, null, showOriginalSize));
        toolbar.appendChild(makeButton(slogsUiCopy.fit, slogsUiCopy.fitScreen, null, fitToScreen));
        toolbar.appendChild(makeButton("\u00D7", slogsUiCopy.close, "slogs-lightbox-btn--close", close));

        overlay.appendChild(backdrop);
        overlay.appendChild(stage);
        overlay.appendChild(toolbar);
        document.body.appendChild(overlay);

        stage.addEventListener("wheel", (event) => {
            event.preventDefault();
            const factor = event.deltaY < 0 ? ZOOM_STEP : 1 / ZOOM_STEP;
            zoomAt(event.clientX, event.clientY, factor);
        }, { passive: false });

        stage.addEventListener("pointerdown", (event) => {
            dragging = true;
            dragMoved = false;
            lastPointerX = event.clientX;
            lastPointerY = event.clientY;
            stage.classList.add("is-dragging");
            stage.setPointerCapture(event.pointerId);
        });

        stage.addEventListener("pointermove", (event) => {
            if (!dragging) {
                return;
            }

            const deltaX = event.clientX - lastPointerX;
            const deltaY = event.clientY - lastPointerY;
            if (Math.abs(deltaX) > 2 || Math.abs(deltaY) > 2) {
                dragMoved = true;
            }

            translateX += deltaX;
            translateY += deltaY;
            lastPointerX = event.clientX;
            lastPointerY = event.clientY;
            applyTransform();
        });

        const endDrag = (event) => {
            if (!dragging) {
                return;
            }

            dragging = false;
            stage.classList.remove("is-dragging");
            if (stage.hasPointerCapture?.(event.pointerId)) {
                stage.releasePointerCapture(event.pointerId);
            }
        };

        stage.addEventListener("pointerup", endDrag);
        stage.addEventListener("pointercancel", endDrag);

        stage.addEventListener("click", (event) => {
            if (event.target === image || dragMoved) {
                return;
            }

            close();
        });
    };

    const open = (src, alt) => {
        if (!src) {
            return;
        }

        ensureStyle();
        if (!overlay) {
            build();
        }

        image.src = src;
        image.alt = alt || "";
        overlay.classList.add("is-open");
        document.body.classList.add("slogs-lightbox-open");

        const onReady = () => {
            naturalWidth = image.naturalWidth;
            naturalHeight = image.naturalHeight;
            fitToScreen();
        };

        if (image.complete && image.naturalWidth) {
            onReady();
        } else {
            image.onload = onReady;
        }
    };

    document.addEventListener("click", (event) => {
        const target = event.target;
        if (!(target instanceof HTMLImageElement)) {
            return;
        }

        if (overlay && overlay.contains(target)) {
            return;
        }

        if (target.closest("a")) {
            return;
        }

        if (!target.closest(contentSelector)) {
            return;
        }

        event.preventDefault();
        open(target.currentSrc || target.src, target.alt);
    });

    document.addEventListener("keydown", (event) => {
        if (!overlay || !overlay.classList.contains("is-open")) {
            return;
        }

        switch (event.key) {
            case "Escape":
                close();
                break;
            case "+":
            case "=":
                zoomAt(window.innerWidth / 2, window.innerHeight / 2, ZOOM_STEP);
                break;
            case "-":
                zoomAt(window.innerWidth / 2, window.innerHeight / 2, 1 / ZOOM_STEP);
                break;
            case "0":
                fitToScreen();
                break;
            case "1":
                showOriginalSize();
                break;
            default:
                break;
        }
    });

    window.addEventListener("resize", () => {
        if (overlay && overlay.classList.contains("is-open")) {
            fitToScreen();
        }
    });
})();
