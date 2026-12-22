import type { CommentPage } from "../api/models.js";
import { changedPage } from "../state/comment.js";
import { el, node } from "../shared/dom.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import { taskDate } from "../state/task.js";
import { commentText } from "../ui/comment.js";
import { personLabel } from "../ui/identity.js";

let refreshNote: (() => boolean) | undefined;
let refreshComments: (() => void) | undefined;

/** Повторно читаем открытые детали только для оставшейся в снимке задачи. */
export function refreshDiscussion(available: boolean) {
    const discussion = el<HTMLDialogElement>("discussion");
    const note = el<HTMLDialogElement>("note");
    const preview = el<HTMLDialogElement>("preview");
    if (preview.open) preview.close();
    if (!available) {
        if (discussion.open) discussion.close();
        if (note.open) note.close();
        return false;
    }
    if (discussion.open) refreshComments?.();
    return note.open && !!refreshNote?.();
}

function renderPage(page: CommentPage, key: string) {
    const body = el("comments");
    body.replaceChildren(...page.comments.map(item => {
        const row = node("tr");
        const date = node("td", "", taskDate(item.created));
        if (item.updated && Date.parse(item.updated) !== Date.parse(item.created)) {
            date.append(node("small", "muted d-block", "Изменён " + taskDate(item.updated)));
        }
        const comment = node("td");
        commentText(comment, key, item.text || "Без текста");
        const author = node("td");
        author.append(personLabel(item.authorId, item.author));
        row.append(author, date, comment);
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
    el("details").onclick = event => {
        if (!(event.target instanceof Element)) return;
        const button = event.target.closest<HTMLButtonElement>("[data-log]");
        if (button) void showNote(button);
    };
    refreshNote = () => {
        const button = Array.from(el("details").querySelectorAll<HTMLButtonElement>("[data-log]"))
            .find(item => item.dataset.log === note.dataset.currentLog);
        if (button) void showNote(button);
        else note.close();
        return !button;
    };
    async function showNote(button: HTMLButtonElement) {
        const key = button.dataset.issue;
        const id = button.dataset.log;
        if (!key || !id) return;
        const sequence = ++request;
        const active = () => sequence === request && note.open;
        el("note-source").textContent = key + " · " + button.dataset.source;
        el("note-amount").textContent = button.dataset.amount ?? "";
        content.textContent = "Загрузка…";
        status.textContent = "";
        note.dataset.currentLog = id;
        if (!note.open) note.showModal();
        note.scrollTop = 0;
        try {
            const cached = await sendJsonRequest<string>("Comment", undefined, undefined, { key, id });
            if (active()) {
                commentText(content, key, cached || "В сохранённой записи нет комментария.");
                status.textContent = "Проверяем в Jira…";
            }
        } catch (reason) {
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            if (active()) content.textContent = reason instanceof Error ? reason.message : "Ошибка чтения.";
            return;
        }
        if (!active()) return;
        const form = new FormData();
        form.set("key", key);
        form.set("id", id);
        try {
            const current = await sendJsonRequest<string>("RefreshComment", token(), form);
            if (!active()) return;
            commentText(content, key, current || "У этого списания нет комментария.");
            status.textContent = "Проверено в Jira";
        } catch (reason) {
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            if (active()) status.textContent = "Не удалось обновить. Показаны сохранённые данные.";
        }
    }
}

function bindPreview() {
    const dialog = el<HTMLDialogElement>("preview");
    const frame = el("preview-frame");
    const status = el("preview-status");
    const original = el<HTMLAnchorElement>("preview-original");
    function show(event: MouseEvent) {
        if (!(event.target instanceof Element)) return;
        const button = event.target.closest<HTMLElement>("[data-attachment]");
        const name = button?.dataset.attachment;
        const key = button?.dataset.issue;
        if (!name || !key) return;
        const image = node("img");
        image.alt = name;
        image.hidden = true;
        frame.replaceChildren(image);
        el("preview-title").textContent = name;
        original.href = el<HTMLAnchorElement>("external").href;
        status.textContent = "Загрузка изображения…";
        dialog.showModal();
        image.onload = () => {
            if (!dialog.open || !frame.contains(image)) return;
            status.textContent = "";
            image.hidden = false;
        };
        image.onerror = () => {
            if (!dialog.open || !frame.contains(image)) return;
            status.textContent = "Не удалось открыть файл. Проверьте вложения задачи в Jira.";
        };
        image.src = "?" + new URLSearchParams({ handler: "Attachment", key, name });
    }
    dialog.onclose = () => { if (!dialog.open) frame.replaceChildren(); };
    el("comments").addEventListener("click", show);
    el("note-text").addEventListener("click", show);
}

/** Загружаем только открытую страницу. История смещений учитывает ограничение размера ответа самой Jira. */
export function bindDiscussion(token: () => string, unauthorized: () => void) {
    bindWorklog(token, unauthorized);
    bindPreview();
    const dialog = el<HTMLDialogElement>("discussion");
    const previous = el<HTMLButtonElement>("earlier");
    const next = el<HTMLButtonElement>("later");
    const retry = el("retry");
    const status = el("discussion-status");
    const history: number[] = [];
    const pages: string[][] = [];
    let expected: number | undefined;
    const sort = el<HTMLButtonElement>("comment-sort");
    let descending = true;
    let request = 0;
    let key = "";

    async function show(start: number, index: number) {
        const sequence = ++request;
        previous.disabled = next.disabled = true;
        retry.hidden = true;
        status.textContent = "Загрузка из Jira…";
        try {
            const page = await sendJsonRequest<CommentPage>("Comments", undefined, undefined,
                { key, start: String(start), descending: String(descending) });
            if (sequence !== request || !dialog.open) return;
            const ids = page.comments.map(item => item.id);
            if (changedPage(pages, index, ids, page.total, expected)) {
                el("comments").replaceChildren();
                status.textContent = "Обсуждение изменилось. Нажмите «Повторить», чтобы начать с первой страницы.";
                retry.hidden = false;
                retry.onclick = firstPage;
                return;
            }
            expected = page.total;
            pages[index] = ids;
            history[index] = start;
            renderPage(page, key);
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

    function firstPage() {
        history.length = pages.length = 0;
        expected = undefined;
        el("comments").replaceChildren();
        el("comment-order").setAttribute("aria-sort", descending ? "descending" : "ascending");
        sort.textContent = descending ? "Дата ↓" : "Дата ↑";
        sort.title = descending ? "Сначала старые" : "Сначала новые";
        void show(0, 0);
    }

    refreshComments = firstPage;
    sort.onclick = () => {
        descending = !descending;
        firstPage();
    };
    el("discuss").onclick = () => {
        const selected = el("discuss").dataset.issue;
        if (!selected) return;
        key = selected;
        descending = true;
        el("discussion-key").textContent = key;
        dialog.showModal();
        firstPage();
    };
}
