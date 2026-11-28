const refreshIntervalMs = 60_000;
const requestTimeoutMs = 45_000;
const unknown = "Неизвестно";
const root = document.documentElement;
const card = document.querySelector("main");
const refreshButton = document.querySelector("#refresh");
const refreshLabel = document.querySelector("#refresh-label");
const status = document.querySelector("#status");
const content = document.querySelector("#content");
const footer = document.querySelector("#footer");
const fetchedAt = document.querySelector("#fetched-at");
const pendingRequests = new Map();
const numberFormat = new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 6 });
const dateFormat = new Intl.DateTimeFormat("ru-RU", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });
const typeLabels = new Map([["requests", "Запросы"], ["tokens", "Токены"], ["total_tokens", "Всего токенов"], ["input_tokens", "Входные токены"], ["output_tokens", "Выходные токены"], ["credits", "Кредиты"], ["cost_usd", "Стоимость"]]);
const windowLabels = new Map([["hour", "Час"], ["hourly", "Час"], ["day", "День"], ["daily", "День"], ["week", "Неделя"], ["weekly", "Неделя"], ["month", "Месяц"], ["monthly", "Месяц"], ["total", "За всё время"]]);

let requestId = 0;
let bridgePromise = null;
let refreshTimer = null;
let busy = false;
let disposed = false;
let hasResult = false;

function createElement(tag, className, text) {
    const element = document.createElement(tag);
    element.className = className;
    if (text !== undefined) {
        element.textContent = text;
    }

    return element;
}

function percentage(value) {
    return typeof value === "number" && Number.isFinite(value) && value >= 0 && value <= 100 ? value : null;
}

function counter(value, type) {
    if (!Number.isSafeInteger(value) || value < 0) {
        return unknown;
    }

    return type === "cost_usd" ? `${numberFormat.format(value / 1_000_000)} USD` : numberFormat.format(value);
}

function dateText(value) {
    if (typeof value !== "string" || !Number.isFinite(Date.parse(value))) {
        return null;
    }

    return dateFormat.format(new Date(value)).replace(",", "");
}

function progress(value, label) {
    const bar = createElement("div", "progress");
    const amount = percentage(value);
    bar.setAttribute("role", "progressbar");
    bar.setAttribute("aria-label", label);
    bar.dataset.unknown = String(amount === null);
    if (amount === null) {
        bar.setAttribute("aria-valuetext", unknown);
    } else {
        bar.setAttribute("aria-valuemin", "0");
        bar.setAttribute("aria-valuemax", "100");
        bar.setAttribute("aria-valuenow", String(amount));
        const fill = createElement("div", "progress-fill");
        fill.style.width = `${amount}%`;
        bar.append(fill);
    }

    return bar;
}

function renderLimit(limit) {
    const type = typeof limit?.type === "string" ? limit.type : null;
    const window = typeof limit?.window === "string" ? limit.window : null;
    const heading = typeLabels.get(type) ?? type ?? "Личный лимит";
    const section = createElement("section", "limit");
    const headingRow = createElement("div", "limit-heading");
    headingRow.append(createElement("h2", "", heading), createElement("span", "window", windowLabels.get(window) ?? window ?? unknown));
    section.append(headingRow);
    if (typeof limit?.model === "string" && limit.model) {
        section.append(createElement("p", "model", limit.model));
    }

    const amount = percentage(limit?.remainingPercent);
    const remainingRow = createElement("div", "remaining-row");
    const remaining = createElement("div", "");
    remaining.append(createElement("p", "remaining", counter(limit?.remaining, type)), createElement("p", "remaining-label", `осталось из ${counter(limit?.max, type)}`));
    remainingRow.append(remaining, createElement("span", "percent", amount === null ? unknown : `${numberFormat.format(amount)}%`));
    section.append(remainingRow, progress(amount, `Остаток — ${heading}`));
    const detail = createElement("div", "limit-footer");
    detail.append(createElement("span", "detail", `Использовано ${counter(limit?.current, type)}`));
    const reset = dateText(limit?.resetAt);
    detail.append(createElement("span", "reset", reset ? `Сброс ${reset}` : "Сброс неизвестен"));
    section.append(detail);
    return section;
}

function showUnavailable(message) {
    content.replaceChildren();
    content.hidden = true;
    footer.hidden = true;
    status.hidden = false;
    status.dataset.error = "true";
    status.textContent = message;
}

function renderResult(response) {
    if (disposed) {
        return;
    }

    hasResult = true;
    const data = response?.structuredContent;
    if (data?.status === "unavailable") {
        showUnavailable(typeof data.message === "string" && data.message.trim() ? data.message : "Лимиты недоступны. Нажмите «Обновить», чтобы повторить запрос.");
        return;
    }

    if (response?.isError || data?.status !== "ok" || !Array.isArray(data.limits)) {
        showUnavailable("Не удалось получить лимиты. Нажмите «Обновить», чтобы повторить запрос.");
        return;
    }

    content.replaceChildren();
    const limits = createElement("div", "limits");
    if (data.limits.length === 0) {
        limits.append(createElement("p", "empty", "Личный остаток неизвестен — сервер не передал лимиты ключа."));
    } else {
        for (const limit of data.limits) {
            limits.append(renderLimit(limit));
        }
    }

    content.append(limits);
    content.hidden = false;
    status.hidden = true;
    status.dataset.error = "false";
    const received = dateText(data.fetchedAt);
    fetchedAt.textContent = received ? `Получено ${received}` : "Время получения неизвестно";
    if (received) {
        fetchedAt.dateTime = data.fetchedAt;
    } else {
        fetchedAt.removeAttribute("datetime");
    }

    footer.hidden = false;
}

function applyHostContext(context) {
    if (context?.theme === "light" || context?.theme === "dark") {
        root.dataset.theme = context.theme;
    }

    const variables = context?.styles?.variables;
    if (variables && typeof variables === "object") {
        for (const [name, value] of Object.entries(variables)) {
            if (name.startsWith("--") && typeof value === "string") {
                root.style.setProperty(name, value);
            }
        }
    }
}

function notify(method, params) {
    window.parent.postMessage({ jsonrpc: "2.0", method, params }, "*");
}

function request(method, params) {
    return new Promise((resolve, reject) => {
        const id = ++requestId;
        const timer = window.setTimeout(() => {
            pendingRequests.delete(id);
            reject(new Error("Bridge request timed out."));
        }, requestTimeoutMs);
        pendingRequests.set(id, { resolve, reject, timer });
        window.parent.postMessage({ jsonrpc: "2.0", id, method, params }, "*");
    });
}

function initializeBridge() {
    if (!bridgePromise) {
        bridgePromise = request("ui/initialize", { appInfo: { name: "custom-provider-limits", version: "0.4.5" }, appCapabilities: {}, protocolVersion: "2026-01-26" }).then(result => {
            applyHostContext(result?.hostContext);
            notify("ui/notifications/initialized", {});
        }).catch(error => {
            bridgePromise = null;
            throw error;
        });
    }

    return bridgePromise;
}

function scheduleRefresh() {
    window.clearTimeout(refreshTimer);
    if (!disposed && document.visibilityState === "visible") {
        refreshTimer = window.setTimeout(() => refresh(false), refreshIntervalMs);
    }
}

async function refresh(initial) {
    if (busy || disposed) {
        return;
    }

    busy = true;
    card.setAttribute("aria-busy", "true");
    refreshButton.disabled = true;
    refreshLabel.textContent = "Обновление…";
    window.clearTimeout(refreshTimer);
    try {
        if (window.parent === window) {
            showUnavailable("Откройте «Custom Provider Limits» через плагин и нажмите «Обновить».");
            return;
        }

        await initializeBridge();
        if (!disposed && (!initial || !hasResult)) {
            renderResult(await request("tools/call", { name: "custom_provider_usage", arguments: {} }));
        }
    } catch {
        if (!disposed) {
            showUnavailable("Нет связи с плагином. Проверьте подключение и нажмите «Обновить».");
        }
    } finally {
        busy = false;
        if (!disposed) {
            card.setAttribute("aria-busy", "false");
            refreshButton.disabled = false;
            refreshLabel.textContent = "Обновить";
            scheduleRefresh();
        }
    }
}

function onMessage(event) {
    if (event.source !== window.parent || disposed) {
        return;
    }

    const message = event.data;
    if (!message || message.jsonrpc !== "2.0") {
        return;
    }

    if (message.method === "ui/resource-teardown") {
        if (typeof message.id === "number" || typeof message.id === "string") {
            window.parent.postMessage({ jsonrpc: "2.0", id: message.id, result: {} }, "*");
        }

        dispose();
        return;
    }

    if (message.method === "ui/notifications/tool-result") {
        renderResult(message.params);
        return;
    }

    if (message.method === "ui/notifications/host-context-changed") {
        applyHostContext(message.params?.hostContext ?? message.params);
        return;
    }

    const pending = pendingRequests.get(message.id);
    if (pending && !message.method) {
        window.clearTimeout(pending.timer);
        pendingRequests.delete(message.id);
        if (message.error) {
            pending.reject(new Error("Bridge request failed."));
        } else {
            pending.resolve(message.result);
        }
    }
}

function onVisibilityChange() {
    window.clearTimeout(refreshTimer);
    if (document.visibilityState === "visible") {
        refresh(false);
    }
}

function onRefreshClick() {
    refresh(false);
}

function dispose() {
    disposed = true;
    window.clearTimeout(refreshTimer);
    window.removeEventListener("message", onMessage);
    window.removeEventListener("pagehide", dispose);
    document.removeEventListener("visibilitychange", onVisibilityChange);
    refreshButton.removeEventListener("click", onRefreshClick);
    for (const pending of pendingRequests.values()) {
        window.clearTimeout(pending.timer);
        pending.reject(new Error("View closed."));
    }

    pendingRequests.clear();
}

window.addEventListener("message", onMessage);
window.addEventListener("pagehide", dispose);
document.addEventListener("visibilitychange", onVisibilityChange);
refreshButton.addEventListener("click", onRefreshClick);
refresh(true);
