import type { CommentPage } from "../api/models.js";
import { el, node } from "../shared/dom.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import { taskDate } from "../state/task.js";

function renderPage(page: CommentPage) {
    const body = el("comments");
    body.replaceChildren(...page.comments.map(item => {
        const row = node("tr");
        const date = node("td", "", taskDate(item.created));
        if (item.updated && Date.parse(item.updated) !== Date.parse(item.created)) {
            date.append(node("small", "muted d-block", "Изменён " + taskDate(item.updated)));
        }
        row.append(node("td", "", item.author), date, node("td", "", item.text || "Без текста"));
        return row;
    }));
    el("discussion-scroll").scrollTop = 0;
}

/** Запрос в Jira не зависит от того, успел ли пользователь закрыть карточку списания.
 * Номер открытия защищает новый диалог от запоздалого ответа предыдущего. */
function bindWorklog(token: () => string, unauthorized: () => void) {
    const note = el<HTMLDialogElement>("note");
    const content = el("note-text");
    const status = el("note-state");
    let request = 0;
    el("details").onclick = async event => {
        if (!(event.target instanceof Element)) return;
        const button = event.target.closest<HTMLButtonElement>("[data-log]");
        const key = button?.dataset.issue;
        const id = button?.dataset.log;
        if (!key || !id) return;
        const sequence = ++request;
        const active = () => sequence === request && note.open;
        el("note-source").textContent = key + " · " + button.dataset.source;
        el("note-amount").textContent = button.dataset.amount ?? "";
        content.textContent = "Загрузка…";
        status.textContent = "";
        note.showModal();
        note.scrollTop = 0;
        try {
            const cached = await sendJsonRequest<string>("Comment", undefined, undefined, { key, id });
            if (active()) {
                content.textContent = cached || "В сохранённой записи нет комментария.";
                status.textContent = "Проверяем в Jira…";
            }
        } catch (reason) {
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            if (active()) content.textContent = reason instanceof Error ? reason.message : "Ошибка чтения.";
            return;
        }
        const form = new FormData();
        form.set("key", key);
        form.set("id", id);
        try {
            const current = await sendJsonRequest<string>("RefreshComment", token(), form);
            if (!active()) return;
            content.textContent = current || "У этого списания нет комментария.";
            status.textContent = "Проверено в Jira";
        } catch (reason) {
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            if (active()) status.textContent = "Не удалось обновить. Показаны сохранённые данные.";
        }
    };
}

/** Загружаем только открытую страницу. История смещений учитывает ограничение размера ответа самой Jira. */
export function bindDiscussion(token: () => string, unauthorized: () => void) {
    bindWorklog(token, unauthorized);
    const dialog = el<HTMLDialogElement>("discussion");
    const previous = el<HTMLButtonElement>("earlier");
    const next = el<HTMLButtonElement>("later");
    const retry = el("retry");
    const status = el("discussion-status");
    const history: number[] = [];
    let request = 0;
    let key = "";

    async function show(start: number, index: number) {
        const sequence = ++request;
        previous.disabled = next.disabled = true;
        retry.hidden = true;
        status.textContent = "Загрузка из Jira…";
        try {
            const page = await sendJsonRequest<CommentPage>("Comments", undefined, undefined, { key, start: String(start) });
            if (sequence !== request || !dialog.open) return;
            history[index] = start;
            renderPage(page);
            const end = start + page.comments.length;
            status.textContent = page.comments.length ? (start + 1) + "–" + end + " из " + page.total
                : index ? "Список изменился. Вернитесь назад." : "Комментариев пока нет";
            previous.disabled = index === 0;
            next.disabled = end >= page.total;
            previous.onclick = () => show(history[index - 1], index - 1);
            next.onclick = () => show(end, index + 1);
        } catch (reason) {
            if (sequence !== request || !dialog.open) return;
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            status.textContent = reason instanceof Error ? reason.message : "Ошибка чтения.";
            retry.hidden = false;
            retry.onclick = () => show(start, index);
            previous.disabled = index === 0;
            previous.onclick = () => show(history[index - 1], index - 1);
        }
    }

    el("discuss").onclick = () => {
        const selected = el("discuss").dataset.issue;
        if (!selected) return;
        key = selected;
        history.length = 0;
        el("discussion-key").textContent = key;
        el("comments").replaceChildren();
        dialog.showModal();
        void show(0, 0);
    };
}
