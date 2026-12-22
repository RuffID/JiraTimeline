import type { Report, Session, SyncState, ScheduleSettings } from "../api/models.js";
import { dateLabel, el } from "../shared/dom.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import { bindDashboard, setReport } from "./dashboard.js";
import { bindDiscussion } from "./discussion.js";

let session: Session;
let timer: number | undefined;
let epoch = 0;
let scheduleRequest = 0;
let stamp = "";

function notice(message = "") {
    el("error").textContent = message;
    el("error").hidden = !message;
}

async function action(work: () => Promise<void>) {
    notice();
    try {
        await work();
    } catch (error) {
        if (error instanceof RequestError && (error.status === 401 || error.status === 400) && session?.authenticated) {
            clearSession();
            return;
        }
        el<HTMLButtonElement>("sync").disabled = false;
        el("sync").classList.remove("busy");
        el("stamp").textContent = stamp;
        notice(error instanceof Error ? error.message : "Ошибка запроса.");
        // Разрыв сети не должен навсегда остановить наблюдение за плановым импортом.
        window.clearTimeout(timer);
        timer = window.setTimeout(() => action(refreshSession), 30000);
    }
}

function clearSession() {
    epoch++;
    window.clearTimeout(timer);
    const target = el("app").dataset.loginUrl;
    if (!target) throw new Error("Не задана страница входа.");
    el("app").hidden = true;
    location.replace(target);
}

async function load(id: number) {
    const data = await sendJsonRequest<Report>("Report");
    if (id !== epoch) return;
    stamp = data.updated ? "Обновлено " + dateLabel(data.updated) : "Нет загрузок";
    el("stamp").textContent = stamp;
    setReport(data);
}

async function status(id: number, previousRevision: number | null) {
    const state = await sendJsonRequest<SyncState>("Status");
    if (id !== epoch) return;
    const button = el<HTMLButtonElement>("sync");
    button.disabled = state.running;
    button.classList.toggle("busy", state.running);
    if (state.running) {
        const prefix = state.scheduled ? "По расписанию · " : "";
        el("stamp").textContent = prefix + (state.projectsOnly ? "Загрузка справочника проектов…"
            : state.projects ? "Проектов " + state.projects + " · загружено задач " + state.count : "Обновление проектов…");
        timer = window.setTimeout(() => action(() => status(id, null)), 1800);
        return;
    }
    el("stamp").textContent = stamp;
    if (state.error) notice(state.error);
    else if (previousRevision !== state.revision) await load(id);
    if (id === epoch) timer = window.setTimeout(() => action(() => status(id, state.revision)), 30000);
}

async function refreshSession() {
    window.clearTimeout(timer);
    const id = ++epoch;
    const current = await sendJsonRequest<Session>("Session");
    if (id !== epoch) return;
    session = current;
    if (!session.authenticated) {
        clearSession();
        return;
    }
    el("app").hidden = false;
    el<HTMLButtonElement>("sync").disabled = true;
    const before = await sendJsonRequest<SyncState>("Status");
    if (id !== epoch) return;
    await load(id);
    if (id !== epoch) return;
    await status(id, before.revision);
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

async function sync() {
    const id = ++epoch;
    window.clearTimeout(timer);
    el<HTMLButtonElement>("sync").disabled = true;
    try {
        await sendJsonRequest<SyncState>("Sync", session.token);
    } catch (error) {
        if (!(error instanceof RequestError && error.status === 409)) throw error;
    }
    await status(id, null);
}

function init() {
    bindDashboard();
    bindDiscussion(() => session.token, clearSession);
    el("settings").onclick = () => schedule(false);
    el("schedule").onsubmit = event => {
        event.preventDefault();
        void schedule(true);
    };
    el("logout").onclick = () => action(async () => {
        await sendJsonRequest("Logout", session.token);
        clearSession();
    });
    el("sync").onclick = () => action(sync);
    void action(refreshSession);
}

document.addEventListener("DOMContentLoaded", init);
