(() => {
    "use strict";

    const PALETTE_SIZE = 6;
    const COOKIE_NAME = "hnh_filters";
    const COOKIE_MAX_AGE_SECONDS = 60 * 60 * 24 * 365; // 1 year
    const MAX_COOKIE_BYTES = 3800;

    /**
     * Storage abstraction for user filters.
     * V1 stores compact JSON in cookies (no account required).
     * V2 OAuth sync can implement the same { load(), save(filters) } interface backed by an API.
     */
    class CookieFilterStore {
        load() {
            const raw = this._readCookie(COOKIE_NAME);
            if (!raw) return [];
            try {
                const parsed = JSON.parse(raw);
                if (!parsed || !Array.isArray(parsed.f)) return [];
                return parsed.f
                    .filter((item) => item && typeof item.p === "string" && (item.r ? item.p.length > 0 : item.p.trim().length > 0))
                    .map((item) => ({
                        id: typeof item.i === "string" && item.i ? item.i : generateId(),
                        pattern: item.p,
                        isRegex: Boolean(item.r),
                        caseSensitive: Boolean(item.c),
                        enabled: item.e !== 0
                    }));
            } catch {
                return [];
            }
        }

        save(filters) {
            const payload = JSON.stringify({
                v: 1,
                f: filters.map((f) => ({
                    i: f.id,
                    p: f.pattern,
                    r: f.isRegex ? 1 : 0,
                    c: f.caseSensitive ? 1 : 0,
                    e: f.enabled ? 1 : 0
                }))
            });
            const encoded = encodeURIComponent(payload);
            if (encoded.length > MAX_COOKIE_BYTES) {
                return { ok: false, error: "Filter list exceeds browser cookie size limit. Remove an unused filter first." };
            }
            const secure = window.location.protocol === "https:" ? "; Secure" : "";
            document.cookie = `${COOKIE_NAME}=${encoded}; Path=/; Max-Age=${COOKIE_MAX_AGE_SECONDS}; SameSite=Lax${secure}`;
            return { ok: true };
        }

        _readCookie(name) {
            const prefix = `${name}=`;
            const parts = document.cookie ? document.cookie.split("; ") : [];
            for (const part of parts) {
                if (part.startsWith(prefix)) {
                    return decodeURIComponent(part.slice(prefix.length));
                }
            }
            return null;
        }
    }

    function generateId() {
        return Math.random().toString(36).slice(2, 10);
    }

    function escapeRegExp(text) {
        return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    }

    /**
     * Compiles a filter definition into both a match regex and a global highlight regex.
     * Supports plain text (case-insensitive substring) or regex (including optional /pattern/flags syntax).
     */
    function compileFilter(filter) {
        try {
            const caseFlag = filter.caseSensitive ? "" : "i";
            if (!filter.isRegex) {
                const escaped = escapeRegExp(filter.pattern);
                return {
                    valid: true,
                    testRegex: new RegExp(escaped, caseFlag),
                    highlightRegex: new RegExp(escaped, `${caseFlag}g`)
                };
            }

            let source = filter.pattern;
            let flags = caseFlag;

            // Allow users who naturally type /pattern/flags in regex mode.
            const slashMatch = source.match(/^\/(.+)\/([dgimsuvy]*)$/);
            if (slashMatch) {
                source = slashMatch[1];
                flags = slashMatch[2].replace(/i/g, "") + caseFlag;
            }

            const testFlags = flags.replace(/[gy]/g, "");
            const highlightFlags = testFlags.includes("g") ? testFlags : `${testFlags}g`;

            return {
                valid: true,
                testRegex: new RegExp(source, testFlags),
                highlightRegex: new RegExp(source, highlightFlags)
            };
        } catch (err) {
            return {
                valid: false,
                error: err instanceof Error ? err.message : "Invalid regular expression"
            };
        }
    }

    /**
     * Walks text nodes inside a comment body and wraps all non-overlapping matches
     * across enabled filters with <mark class="hl hl-{colorIdx}"> without altering HTML structure.
     */
    function highlightElement(bodyEl, activeCompiled) {
        const walker = document.createTreeWalker(bodyEl, NodeFilter.SHOW_TEXT);
        const textNodes = [];
        let node;
        while ((node = walker.nextNode())) {
            if (node.nodeValue && node.nodeValue.trim().length > 0) {
                textNodes.push(node);
            }
        }

        for (const textNode of textNodes) {
            const text = textNode.nodeValue;
            const spans = [];

            for (const entry of activeCompiled) {
                const rx = entry.highlightRegex;
                rx.lastIndex = 0;
                let match;
                while ((match = rx.exec(text)) !== null) {
                    const matchedText = match[0];
                    if (matchedText.length === 0) {
                        rx.lastIndex++;
                        continue;
                    }
                    spans.push({
                        start: match.index,
                        end: match.index + matchedText.length,
                        colorIdx: entry.colorIdx
                    });
                }
            }

            if (spans.length === 0) continue;

            // Sort by start offset ascending, then longer spans first, and drop overlapping inner spans.
            spans.sort((a, b) => (a.start - b.start) || (b.end - a.end));
            const merged = [];
            for (const span of spans) {
                const prev = merged[merged.length - 1];
                if (!prev || span.start >= prev.end) {
                    merged.push(span);
                } else if (span.end > prev.end) {
                    // Extend partially overlapping tail with its own mark.
                    merged.push({ start: prev.end, end: span.end, colorIdx: span.colorIdx });
                }
            }

            const frag = document.createDocumentFragment();
            let cursor = 0;
            for (const span of merged) {
                if (span.start > cursor) {
                    frag.appendChild(document.createTextNode(text.slice(cursor, span.start)));
                }
                const mark = document.createElement("mark");
                mark.className = `hl hl-${span.colorIdx}`;
                mark.textContent = text.slice(span.start, span.end);
                frag.appendChild(mark);
                cursor = span.end;
            }
            if (cursor < text.length) {
                frag.appendChild(document.createTextNode(text.slice(cursor)));
            }

            textNode.parentNode.replaceChild(frag, textNode);
        }
    }

    const localDateTimeFormatter = new Intl.DateTimeFormat(undefined, {
        year: "numeric",
        month: "short",
        day: "numeric",
        hour: "numeric",
        minute: "2-digit",
        timeZoneName: "short"
    });

    const localDateTimeTitleFormatter = new Intl.DateTimeFormat(undefined, {
        year: "numeric",
        month: "short",
        day: "numeric",
        hour: "numeric",
        minute: "2-digit",
        second: "2-digit",
        timeZoneName: "short"
    });

    function formatLocalTimes() {
        const nodes = document.querySelectorAll("time.local-time[datetime]");
        for (const el of nodes) {
            const ts = Date.parse(el.getAttribute("datetime") || "");
            if (Number.isNaN(ts)) continue;
            el.textContent = localDateTimeFormatter.format(new Date(ts));
        }
    }

    function formatRelativeTimes() {
        const now = Date.now();
        const nodes = document.querySelectorAll("time.rel-time[datetime]");
        for (const el of nodes) {
            const ts = Date.parse(el.getAttribute("datetime") || "");
            if (Number.isNaN(ts)) continue;
            const date = new Date(ts);
            el.setAttribute("title", localDateTimeTitleFormatter.format(date));
            const diffSec = Math.max(0, Math.floor((now - ts) / 1000));
            let label;
            if (diffSec < 60) label = "just now";
            else if (diffSec < 3600) label = `${Math.floor(diffSec / 60)}m ago`;
            else if (diffSec < 86400) label = `${Math.floor(diffSec / 3600)}h ago`;
            else if (diffSec < 86400 * 30) label = `${Math.floor(diffSec / 86400)}d ago`;
            else label = localDateTimeFormatter.format(date);
            el.textContent = label;
        }
    }

    function initMonthSelect() {
        const select = document.getElementById("month-select");
        if (!select) return;
        select.addEventListener("change", () => {
            if (select.value) {
                window.location.href = select.value;
            }
        });
    }

    function initFilters() {
        const addForm = document.getElementById("filter-add-form");
        const patternInput = document.getElementById("filter-pattern-input");
        const regexInput = document.getElementById("filter-regex-input");
        const caseInput = document.getElementById("filter-case-input");
        const errorBox = document.getElementById("filter-error");
        const pillsContainer = document.getElementById("filter-pills");
        const summaryEl = document.getElementById("filter-summary");
        const bulkActionsEl = document.getElementById("filter-bulk-actions");
        const disableAllBtn = document.getElementById("btn-disable-all");
        const enableAllBtn = document.getElementById("btn-enable-all");
        const noMatchesEl = document.getElementById("no-matches");

        if (!addForm || !pillsContainer) return;

        // Allow future v2 OAuth provider to override the filter store cleanly.
        const store = window.HnHiringFilterStore || new CookieFilterStore();

        // Index all comment elements once for fast client-side filtering.
        const commentEls = document.querySelectorAll("#comments-list > article.c");
        const comments = Array.from(commentEls, (el) => {
            const bodyEl = el.querySelector(".cb");
            return {
                el,
                bodyEl,
                text: bodyEl ? (bodyEl.textContent || "") : "",
                originalHtml: null,
                highlighted: false
            };
        });

        let filters = store.load();
        let editingId = null;

        function showError(msg) {
            if (!errorBox) return;
            if (!msg) {
                errorBox.hidden = true;
                errorBox.textContent = "";
            } else {
                errorBox.textContent = msg;
                errorBox.hidden = false;
            }
        }

        function persist(nextFilters) {
            const res = store.save(nextFilters);
            if (!res.ok) {
                showError(res.error);
                return false;
            }
            filters = nextFilters;
            showError("");
            return true;
        }

        function applyAndRender() {
            const compiledList = filters.map((f, idx) => ({
                filter: f,
                colorIdx: idx % PALETTE_SIZE,
                compiled: compileFilter(f),
                matchCount: 0
            }));

            const activeCompiled = [];
            for (const item of compiledList) {
                if (item.filter.enabled && item.compiled.valid) {
                    activeCompiled.push({
                        testRegex: item.compiled.testRegex,
                        highlightRegex: item.compiled.highlightRegex,
                        colorIdx: item.colorIdx
                    });
                }
            }

            let visibleCount = 0;

            for (const c of comments) {
                // Count matches per filter independently across the page.
                for (const item of compiledList) {
                    if (item.compiled.valid && item.compiled.testRegex.test(c.text)) {
                        item.matchCount++;
                    }
                }

                // Additive (AND): comment must match ALL enabled filters.
                let isVisible = true;
                for (const active of activeCompiled) {
                    if (!active.testRegex.test(c.text)) {
                        isVisible = false;
                        break;
                    }
                }

                c.el.hidden = !isVisible;
                if (isVisible) visibleCount++;

                // Copy-on-write DOM highlighting only for visible comments when active filters exist.
                if (c.bodyEl) {
                    if (c.highlighted && c.originalHtml !== null) {
                        c.bodyEl.innerHTML = c.originalHtml;
                        c.highlighted = false;
                    }

                    if (isVisible && activeCompiled.length > 0) {
                        if (c.originalHtml === null) {
                            c.originalHtml = c.bodyEl.innerHTML;
                        }
                        highlightElement(c.bodyEl, activeCompiled);
                        c.highlighted = true;
                    }
                }
            }

            renderPills(compiledList);

            if (summaryEl) {
                const total = comments.length;
                if (activeCompiled.length === 0) {
                    summaryEl.textContent = `Showing all ${total} ${total === 1 ? "comment" : "comments"}`;
                } else {
                    summaryEl.textContent = `Showing ${visibleCount} of ${total} ${total === 1 ? "comment" : "comments"} (${activeCompiled.length} active ${activeCompiled.length === 1 ? "filter" : "filters"})`;
                }
            }

            if (bulkActionsEl) {
                bulkActionsEl.hidden = filters.length === 0;
            }

            if (noMatchesEl) {
                noMatchesEl.hidden = !(comments.length > 0 && visibleCount === 0);
            }
        }

        function renderPills(compiledList) {
            pillsContainer.textContent = "";

            for (const item of compiledList) {
                const { filter, colorIdx, compiled, matchCount } = item;

                if (editingId === filter.id) {
                    pillsContainer.appendChild(buildInlineEditor(filter));
                    continue;
                }

                const pill = document.createElement("div");
                pill.className = `pill ${filter.enabled ? "is-enabled" : "is-disabled"}${compiled.valid ? "" : " is-invalid"}`;
                pill.dataset.filterId = filter.id;

                const toggleBtn = document.createElement("button");
                toggleBtn.type = "button";
                toggleBtn.className = "pill-toggle";
                toggleBtn.setAttribute("aria-pressed", String(filter.enabled));
                toggleBtn.title = filter.enabled ? "Click to disable filter" : "Click to enable filter";

                const dot = document.createElement("span");
                dot.className = `pill-dot dot-${colorIdx}`;
                toggleBtn.appendChild(dot);

                const patternSpan = document.createElement("span");
                patternSpan.className = filter.isRegex ? "pill-pattern is-regex" : "pill-pattern";
                patternSpan.textContent = filter.pattern;
                toggleBtn.appendChild(patternSpan);

                if (filter.isRegex) {
                    const rxBadge = document.createElement("span");
                    rxBadge.className = "pill-regex-badge";
                    rxBadge.textContent = ".*";
                    rxBadge.title = "Regular expression";
                    toggleBtn.appendChild(rxBadge);
                }

                if (filter.caseSensitive) {
                    const caseBadge = document.createElement("span");
                    caseBadge.className = "pill-regex-badge";
                    caseBadge.textContent = "Aa";
                    caseBadge.title = "Case-sensitive";
                    toggleBtn.appendChild(caseBadge);
                }

                const countSpan = document.createElement("span");
                countSpan.className = "pill-count";
                countSpan.textContent = compiled.valid ? String(matchCount) : "!";
                countSpan.title = compiled.valid
                    ? `${matchCount} comment(s) on this page match this filter`
                    : `Invalid regex: ${compiled.error}`;
                toggleBtn.appendChild(countSpan);

                toggleBtn.addEventListener("click", () => {
                    const next = filters.map((f) =>
                        f.id === filter.id ? { ...f, enabled: !f.enabled } : f
                    );
                    if (persist(next)) applyAndRender();
                });

                const editBtn = document.createElement("button");
                editBtn.type = "button";
                editBtn.className = "pill-action";
                editBtn.textContent = "✎";
                editBtn.title = "Edit filter";
                editBtn.setAttribute("aria-label", `Edit filter ${filter.pattern}`);
                editBtn.addEventListener("click", () => {
                    editingId = filter.id;
                    applyAndRender();
                });

                const removeBtn = document.createElement("button");
                removeBtn.type = "button";
                removeBtn.className = "pill-action pill-remove";
                removeBtn.textContent = "×";
                removeBtn.title = "Remove filter";
                removeBtn.setAttribute("aria-label", `Remove filter ${filter.pattern}`);
                removeBtn.addEventListener("click", () => {
                    const next = filters.filter((f) => f.id !== filter.id);
                    if (persist(next)) applyAndRender();
                });

                pill.appendChild(toggleBtn);
                pill.appendChild(editBtn);
                pill.appendChild(removeBtn);
                pillsContainer.appendChild(pill);
            }
        }

        function buildInlineEditor(filter) {
            const form = document.createElement("form");
            form.className = "pill-edit-form";

            const input = document.createElement("input");
            input.type = "text";
            input.className = "pill-edit-input";
            input.value = filter.pattern;
            input.spellcheck = false;
            input.setAttribute("aria-label", "Edit filter pattern");

            const rxLabel = document.createElement("label");
            rxLabel.className = "pill-edit-regex";
            rxLabel.title = "Regular expression";
            const rxCheckbox = document.createElement("input");
            rxCheckbox.type = "checkbox";
            rxCheckbox.checked = filter.isRegex;
            const rxText = document.createElement("span");
            rxText.textContent = ".*";
            rxLabel.appendChild(rxCheckbox);
            rxLabel.appendChild(rxText);

            const caseLabel = document.createElement("label");
            caseLabel.className = "pill-edit-regex";
            caseLabel.title = "Match case (case-sensitive)";
            const caseCheckbox = document.createElement("input");
            caseCheckbox.type = "checkbox";
            caseCheckbox.checked = Boolean(filter.caseSensitive);
            const caseText = document.createElement("span");
            caseText.textContent = "Aa";
            caseLabel.appendChild(caseCheckbox);
            caseLabel.appendChild(caseText);

            const saveBtn = document.createElement("button");
            saveBtn.type = "submit";
            saveBtn.className = "pill-edit-btn pill-edit-save";
            saveBtn.textContent = "Save";

            const cancelBtn = document.createElement("button");
            cancelBtn.type = "button";
            cancelBtn.className = "pill-edit-btn pill-edit-cancel";
            cancelBtn.textContent = "Cancel";

            cancelBtn.addEventListener("click", () => {
                editingId = null;
                showError("");
                applyAndRender();
            });

            input.addEventListener("keydown", (e) => {
                if (e.key === "Escape") {
                    editingId = null;
                    showError("");
                    applyAndRender();
                }
            });

            form.addEventListener("submit", (e) => {
                e.preventDefault();
                const nextIsRegex = rxCheckbox.checked;
                const nextCaseSensitive = caseCheckbox.checked;
                const nextPattern = nextIsRegex ? input.value : input.value.trim();
                if (!nextPattern) {
                    showError("Filter pattern cannot be empty.");
                    return;
                }
                const check = compileFilter({ pattern: nextPattern, isRegex: nextIsRegex, caseSensitive: nextCaseSensitive });
                if (!check.valid) {
                    showError(`Invalid regex: ${check.error}`);
                    return;
                }

                const next = filters.map((f) =>
                    f.id === filter.id
                        ? { ...f, pattern: nextPattern, isRegex: nextIsRegex, caseSensitive: nextCaseSensitive }
                        : f
                );
                if (persist(next)) {
                    editingId = null;
                    applyAndRender();
                }
            });

            form.appendChild(input);
            form.appendChild(rxLabel);
            form.appendChild(caseLabel);
            form.appendChild(saveBtn);
            form.appendChild(cancelBtn);

            queueMicrotask(() => {
                input.focus();
                input.select();
            });

            return form;
        }

        addForm.addEventListener("submit", (e) => {
            e.preventDefault();
            const isRegex = Boolean(regexInput && regexInput.checked);
            const caseSensitive = Boolean(caseInput && caseInput.checked);
            const pattern = isRegex ? patternInput.value : patternInput.value.trim();

            if (!pattern) {
                showError("Enter text or a regex pattern to filter.");
                return;
            }

            const check = compileFilter({ pattern, isRegex, caseSensitive });
            if (!check.valid) {
                showError(`Invalid regex: ${check.error}`);
                return;
            }

            const next = [
                ...filters,
                {
                    id: generateId(),
                    pattern,
                    isRegex,
                    caseSensitive,
                    enabled: true
                }
            ];

            if (persist(next)) {
                patternInput.value = "";
                if (regexInput) regexInput.checked = false;
                if (caseInput) caseInput.checked = false;
                applyAndRender();
            }
        });

        if (disableAllBtn) {
            disableAllBtn.addEventListener("click", () => {
                const next = filters.map((f) => ({ ...f, enabled: false }));
                if (persist(next)) applyAndRender();
            });
        }

        if (enableAllBtn) {
            enableAllBtn.addEventListener("click", () => {
                const next = filters.map((f) => ({ ...f, enabled: true }));
                if (persist(next)) applyAndRender();
            });
        }

        applyAndRender();
    }

    document.addEventListener("DOMContentLoaded", () => {
        formatLocalTimes();
        formatRelativeTimes();
        initMonthSelect();
        initFilters();
    });
})();
