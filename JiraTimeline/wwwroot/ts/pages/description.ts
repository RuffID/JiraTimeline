import type { IssueDescription } from "../api/models.js";
import { el } from "../shared/dom.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import type { Row } from "../state/report.js";
import { renderDescription } from "../ui/description.js";
import { details } from "../ui/views.js";

let active: AbortController | undefined;
let displayed: HTMLElement | undefined;
let onUnauthorized: () => void;

export function clearDescription() {
    active?.abort();
    active = undefined;
    displayed?.replaceChildren();
    displayed = undefined;
}

export function bindDescription(unauthorized: () => void) {
    onUnauthorized = unauthorized;
    const drawer = el<HTMLDialogElement>("drawer");
    drawer.addEventListener("close", () => {
        if (!drawer.open) clearDescription();
    });
}

export async function showDetails(row: Row, site: string) {
    clearDescription();
    const target = details(row, site);
    displayed = target;
    const { key, contentRevision: revision } = row.issue;
    if (!revision) {
        target.textContent = "Описание ещё не загружено. Обновите задачу.";
        return;
    }
    const request = new AbortController();
    active = request;
    const current = () => active === request && el<HTMLDialogElement>("drawer").open
        && el("discuss").dataset.issue === key && el("details").contains(target);
    target.textContent = "Загрузка описания…";
    try {
        const data = await sendJsonRequest<IssueDescription>("Description", undefined, undefined,
            { key, revision }, request.signal);
        if (current()) renderDescription(target, data);
    } catch (error) {
        if (!current()) return;
        if (error instanceof RequestError && error.status === 401) return onUnauthorized();
        target.textContent = error instanceof RequestError && error.status === 409
            ? "Задача изменилась. Дождитесь обновления отчёта."
            : "Не удалось получить описание. Откройте карточку повторно.";
    } finally {
        if (active === request) active = undefined;
    }
}
