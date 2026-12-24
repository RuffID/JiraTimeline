import type { Report, Session, SyncState, ScheduleSettings } from "../api/models.js";
import { dateLabel, el } from "../shared/dom.js";
import { refreshIdentityImages, watchIdentityImages } from "../shared/identityImages.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import { bindDashboard, reportQuery, setReport } from "./dashboard.js";
import { needsReport, readPeriod } from "../state/publication.js";
import { bindDiscussion, refreshDiscussion } from "./discussion.js";
import { clearDescription } from "./description.js";
import { watchReport } from "./updates.js";
import { bindExport, setExportLoading, cancelExport } from "./export.js";

let session: Session;
let timer: number | undefined;
let epoch = 0;
let scheduleRequest = 0;
let stamp = "";
let loaded: Report | undefined;
let loading: AbortController | undefined;
let refreshingKey: string | undefined;
let stopUpdates: (() => void) | undefined;
let stopImages: (() => void) | undefined;
let pendingVersion: string | undefined;
let signedOut = false;

function notice(message = "") {
    if (message) el("error").textContent = message;
    el("error").hidden = !message;
}

function setSyncBusy(busy: boolean) {
    el("progress").hidden = !busy;
    el("app").classList.toggle("syncing", busy);
    const button = el<HTMLButtonElement>("sync");
    button.disabled = busy;
    button.classList.toggle("busy", busy);
    el<HTMLButtonElement>("full-sync").disabled = busy;
    el<HTMLButtonElement>("issue-refresh").disabled = busy;
}

/** При закрытии карточки или переходе к другой задаче результат к ней не относится. */
function finishIssueRefresh(message: string) {
    if (refreshingKey && el<HTMLDialogElement>("drawer").open && el("discuss").dataset.issue === refreshingKey) {
        el("issue-refresh-state").textContent = message;
    }
    refreshingKey = undefined;
}

async function action(work: () => Promise<void>) {
    if (signedOut) return;
    notice();
    let id = epoch;
    try {
        const task = work();
        id = epoch;
        await task;
    } catch (error) {
        if (id !== epoch) return;
        if (error instanceof RequestError && error.status === 401 && session?.authenticated) {
            clearSession();
            return;
        }
        setSyncBusy(false);
        el("stamp").textContent = stamp;
        const message = error instanceof Error ? error.message : "Ошибка запроса.";
        finishIssueRefresh(message);
        notice(message);
        // Разрыв сети не должен навсегда остановить наблюдение за плановым импортом.
        window.clearTimeout(timer);
        timer = window.setTimeout(() => action(refreshSession), 30000);
    }
}

function clearSession() {
    if (signedOut) return;
    signedOut = true;
    stopImages?.();
    stopUpdates?.();
    clearDescription();
    refreshDiscussion(false);
    scheduleRequest++;
    loading?.abort();
    cancelExport();
    epoch++;
    window.clearTimeout(timer);
    const target = el("app").dataset.loginUrl;
    if (!target) throw new Error("Не задана страница входа.");
    el("app").hidden = true;
    location.replace(target);
}

/** Уведомление только ускоряет проверку. Актуальная версия всегда определяется сервером. */
function publication(version?: string) {
    if (signedOut || (!loaded && !version)) return;
    if (version && (loaded?.version === version || pendingVersion === version)) return;
    pendingVersion = version;
    window.clearTimeout(timer);
    loading?.abort();
    const id = ++epoch;
    void action(() => status(id)).finally(() => {
        if (pendingVersion === version) pendingVersion = undefined;
    });
}

async function load(id: number) {
    loading?.abort();
    const request = loading = new AbortController();
    const query = reportQuery();
    const previous = loaded?.index ? { version: loaded.version, index: loaded.index } : undefined;
    let data: Report;
    try {
        data = await readPeriod((offset, version) =>
            sendJsonRequest<Report>("Report", undefined, undefined,
                { ...query, offset: String(offset), ...(version ? { version } : {}) }, request.signal), previous);
    } catch (error) {
        if (request.signal.aborted || id !== epoch) return;
        throw error;
    }
    if (id !== epoch || request.signal.aborted) return;
    setReport(data);
    loaded = data;
    el("app").classList.remove("loading-period");
    setExportLoading(false);
    stamp = data.updated ? "Обновлено " + dateLabel(data.updated) : "Нет загрузок";
    el("stamp").textContent = stamp;
    if (data.warning) el("warning").textContent = data.warning;
    el("warning").hidden = !data.warning;
    el("backup").hidden = !data.previousUpdated;
    el("backup-date").textContent = data.previousUpdated ? "Предыдущий отчёт от " + dateLabel(data.previousUpdated) : "";
}

async function status(id: number) {
    const state = await sendJsonRequest<SyncState>("Status");
    if (id !== epoch) return;
    refreshIdentityImages();
    if (state.running) {
        setSyncBusy(true);
        const prefix = state.scheduled ? "По расписанию · " : "";
        let progress = "Проверка изменений…";
        if (state.restoring) progress = "Восстановление отчёта…";
        else if (state.refreshingIssue) progress = "Обновление задачи и списаний…";
        else if (state.projectsOnly) progress = "Загрузка справочника проектов…";
        else if (state.incremental) progress = "Загрузка изменений…";
        else if (state.full || state.projects) progress = "Полное обновление · загружено задач " + state.count;
        el("stamp").textContent = prefix + progress;
        timer = window.setTimeout(() => action(() => status(id)), 1800);
        return;
    }
    if (state.checkedAt && !state.error) stamp = "Обновлено " + dateLabel(state.checkedAt);
    el("stamp").textContent = stamp;
    if (needsReport(loaded?.version, state) || el("app").classList.contains("loading-period")) {
        setSyncBusy(true);
        await load(id);
    }
    if (id !== epoch) return;
    setSyncBusy(false);
    finishIssueRefresh(state.error ?? "Задача и списания обновлены.");
    if (state.error) notice(state.error);
    timer = window.setTimeout(() => action(() => status(id)), 30000);
}

async function refreshSession() {
    window.clearTimeout(timer);
    const id = ++epoch;
    const current = await sendJsonRequest<Session>("Session");
    if (id !== epoch) return;
    if (session && session.imageScope !== current.imageScope) {
        clearSession();
        return;
    }
    session = current;
    if (!session.authenticated) {
        clearSession();
        return;
    }
    stopImages ??= watchIdentityImages(session.imageScope, clearSession);
    el("app").hidden = false;
    const url = el("app").dataset.hubUrl;
    if (url && !stopUpdates) stopUpdates = watchReport(url, publication);
    await reload(id);
}

async function reload(id: number) {
    window.clearTimeout(timer);
    el("app").classList.add("loading-period");
    setExportLoading(true);
    el("stamp").textContent = "Загрузка отчёта…";
    setSyncBusy(true);
    await load(id);
    if (id === epoch) await status(id);
}

async function schedule(save: boolean) {
    const request = ++scheduleRequest;
    const dialog = el<HTMLDialogElement>("preferences");
    const error = el("schedule-error");
    const button = el<HTMLButtonElement>("save");
    const enabled = el<HTMLInputElement>("enabled");
    const time = el<HTMLInputElement>("time");
    button.disabled = true;
    error.hidden = true;
    if (!save) {
        dialog.showModal();
        time.disabled = enabled.disabled = true;
        time.value = "";
        enabled.checked = false;
        el("server-time").textContent = "Получение настроек…";
    }
    try {
        const form = new FormData();
        form.set("enabled", String(enabled.checked));
        form.set("time", time.value);
        const data = save ? await sendJsonRequest<ScheduleSettings>("Schedule", session.token, form)
            : await sendJsonRequest<ScheduleSettings>("Schedule");
        if (request !== scheduleRequest || !dialog.open) return;
        time.value = data.time;
        enabled.checked = data.enabled;
        el("server-time").textContent = "Сейчас на сервере " + data.serverTime + " · " + data.zone;
        time.disabled = enabled.disabled = button.disabled = false;
        if (save) dialog.close();
    } catch (reason) {
        if (request !== scheduleRequest || !dialog.open) return;
        if (reason instanceof RequestError && reason.status === 401) return clearSession();
        error.textContent = reason instanceof Error ? reason.message : "Ошибка настроек.";
        error.hidden = false;
        button.disabled = !save;
    }
}

async function sync(handler: "Sync" | "Restore" | "RefreshIssue" = "Sync", form?: FormData) {
    const id = ++epoch;
    window.clearTimeout(timer);
    setSyncBusy(true);
    try {
        await sendJsonRequest<SyncState>(handler, session.token, form);
    } catch (error) {
        if (handler !== "Sync" || form || !(error instanceof RequestError && error.status === 409)) throw error;
    }
    if (id === epoch) await status(id);
}

function init() {
    bindExport(() => session.token, notice, clearSession);
    bindDashboard(() => void action(() => reload(++epoch)), clearSession);
    el("issue-refresh").onclick = () => {
        const key = el("discuss").dataset.issue;
        if (!key || !loaded || !el<HTMLDialogElement>("drawer").open) return;
        const form = new FormData();
        form.set("key", key);
        form.set("version", loaded.version);
        refreshingKey = key;
        el("issue-refresh-state").textContent = "Обновление задачи и списаний…";
        return action(() => sync("RefreshIssue", form));
    };
    el("restore").onclick = () => {
        if (!loaded?.previousUpdated) return;
        const date = dateLabel(loaded.previousUpdated);
        if (!window.confirm("Вернуть отчёт от " + date + "? Текущий отчёт займёт его место в резервной копии. Данные в Jira не изменятся.")) return;
        const form = new FormData();
        form.set("version", loaded.version);
        el<HTMLDialogElement>("preferences").close();
        void action(() => sync("Restore", form));
    };
    bindDiscussion(() => session.token, clearSession);
    el("settings").onclick = () => schedule(false);
    el("schedule").onsubmit = event => {
        event.preventDefault();
        void schedule(true);
    };
    el("logout").onclick = () => action(async () => {
        ++epoch;
        loading?.abort();
        clearDescription();
        window.clearTimeout(timer);
        stopUpdates?.();
        stopUpdates = undefined;
        await sendJsonRequest("Logout", session.token);
        clearSession();
    });
    el("sync").onclick = () => action(sync);
    el("full-sync").onclick = () => {
        el<HTMLDialogElement>("preferences").close();
        const form = new FormData();
        form.set("full", "true");
        return action(() => sync("Sync", form));
    };
    void action(refreshSession);
}

document.addEventListener("DOMContentLoaded", init);
