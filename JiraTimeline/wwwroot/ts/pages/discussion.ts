import type { CachedComment, CommentPage } from "../api/models.js";
import { changedPage } from "../state/comment.js";
import { el, node } from "../shared/dom.js";
import { play } from "../shared/motion.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import { taskDate } from "../state/task.js";
import { commentText } from "../ui/comment.js";
import { discussionRows } from "../ui/discussionRows.js";

function readComment<T>(handler: "Comment" | "Comments", query: Record<string, string>, refresh: boolean, token: () => string) {
    if (!refresh) return sendJsonRequest<CachedComment<T>>(handler, undefined, undefined, query);
    const form = new FormData();
    for (const [name, value] of Object.entries(query)) form.set(name, value);
    return sendJsonRequest<CachedComment<T>>("Refresh" + handler, token(), form);
}

function noteHeader(button: HTMLButtonElement) {
    el("note-source").textContent = button.dataset.issue + " · " + button.dataset.source;
    el("note-amount").textContent = button.dataset.amount ?? "";
}

let reloadDiscussion: (revision?: string | null) => void;
let reloadWorklog: (button: HTMLButtonElement, live?: boolean, revision?: string | null) => void;

/** После смены редакции читаем только открытый диалог через кэш новой редакции. */
export function refreshDiscussion(available: boolean, changed = false, revision?: string | null) {
    const discussion = el<HTMLDialogElement>("discussion");
    const note = el<HTMLDialogElement>("note");
    const preview = el<HTMLDialogElement>("preview");
    if (preview.open) preview.close();
    if (!available) {
        if (discussion.open) discussion.close();
        if (note.open) note.close();
        return false;
    }
    if (discussion.open && changed) reloadDiscussion(revision);
    if (!note.open) return false;
    const button = Array.from(el("details").querySelectorAll<HTMLButtonElement>("[data-log]"))
        .find(item => item.dataset.log === note.dataset.currentLog);
    if (button) {
        if (changed) reloadWorklog(button, true, revision);
        else noteHeader(button);
    } else note.close();
    return !button;
}

/** Номер открытия защищает новый диалог от запоздалого ответа предыдущего. */
function bindWorklog(token: () => string, unauthorized: () => void) {
    const note = el<HTMLDialogElement>("note");
    const content = el("note-text");
    const status = el("note-state");
    const loaded = el("note-loaded");
    const update = el<HTMLButtonElement>("note-refresh");
    let request = 0;
    let displayed: { key: string; text: string } | undefined;
    el("details").onclick = event => {
        if (!(event.target instanceof Element)) return;
        const button = event.target.closest<HTMLButtonElement>("[data-log]");
        if (button) reloadWorklog(button);
    };
    reloadWorklog = (button, live = false, revision) => {
        const key = button.dataset.issue;
        const id = button.dataset.log;
        if (!key || !id) return;
        noteHeader(button);
        note.dataset.currentLog = id;
        if (!live) {
            displayed = undefined;
            content.textContent = "Загрузка…";
            loaded.textContent = "";
            note.scrollTop = 0;
        }
        if (!note.open) note.showModal();
        update.onclick = () => show(key, id, true);
        void show(key, id, false, revision);
    };

    async function show(key: string, id: string, refresh: boolean, revision?: string | null) {
        const sequence = ++request;
        const active = () => sequence === request && note.open;
        update.disabled = true;
        status.textContent = refresh ? "Обновление…" : "";
        try {
            const query: Record<string, string> = { key, id };
            if (revision) query.revision = revision;
            const result = await readComment<string>("Comment", query, refresh, token);
            if (!active()) return;
            if (displayed?.key !== key || displayed.text !== result.value) {
                const scroll = content.scrollTop;
                commentText(content, key, result.value || "У этого списания нет комментария.");
                if (displayed) {
                    content.scrollTop = scroll;
                    play(content, [{ backgroundColor: "var(--jt-tint)" }, { backgroundColor: "transparent" }], 350);
                }
                displayed = { key, text: result.value };
            }
            loaded.textContent = "Получено из Jira · " + taskDate(result.loadedAt, "short");
            status.textContent = "";
        } catch (reason) {
            if (!active()) return;
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            if (loaded.textContent) status.textContent = "Не удалось обновить. Показаны сохранённые данные.";
            else {
                status.textContent = "";
                content.textContent = reason instanceof Error ? reason.message : "Ошибка чтения.";
            }
        } finally {
            if (active()) update.disabled = false;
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
    const rows = discussionRows(dialog);
    const previous = el<HTMLButtonElement>("earlier");
    const next = el<HTMLButtonElement>("later");
    const retry = el("retry");
    const status = el("discussion-status");
    const loaded = el("discussion-loaded");
    const update = el<HTMLButtonElement>("discussion-refresh");
    const history: number[] = [];
    const pages: string[][] = [];
    let expected: number | undefined;
    const sort = el<HTMLButtonElement>("comment-sort");
    let descending = true;
    let request = 0;
    let key = "";
    let activePage = 0;
    let activeStart = 0;
    let hasNext = false;

    reloadDiscussion = revision => {
        const selected = el("discuss").dataset.issue;
        if (!selected) return;
        key = selected;
        el("discussion-key").textContent = key;
        void show(activeStart, activePage, false, true, revision);
    };

    async function show(start: number, index: number, refresh = false, live = false, revision?: string | null) {
        activeStart = start;
        activePage = index;
        const sequence = ++request;
        const keep = (live || refresh) && !!loaded.textContent;
        previous.disabled = next.disabled = update.disabled = true;
        if (!keep) {
            rows.clear();
            loaded.textContent = "";
        }
        retry.hidden = true;
        if (!live || !keep) status.textContent = refresh ? "Обновление…" : "Загрузка…";
        try {
            const query: Record<string, string> = { key, start: String(start), descending: String(descending) };
            if (live && revision) {
                query.revision = revision;
                query.visible = rows.visible();
            }
            const result = await readComment<CommentPage>("Comments", query, refresh, token);
            if (sequence !== request || !dialog.open) return;
            const page = result.value;
            if (live) {
                pages.length = 0;
                expected = undefined;
            }
            if (live && page.start < start) {
                start = activeStart = page.start;
                index = activePage = Math.max(0, history.lastIndexOf(start));
                history.length = index;
            }
            if (index && !page.comments.length && start >= page.total) {
                firstPage();
                return;
            }
            if (refresh) {
                if (index === 0) resetPages();
                else pages.length = history.length = index;
            }
            const ids = page.comments.map(item => item.id);
            if (changedPage(pages, index, ids, page.total, expected)) {
                rows.clear();
                loaded.textContent = "";
                status.textContent = "Обсуждение изменилось. Обновите эту страницу или нажмите «Повторить» для загрузки первой из Jira.";
                retry.hidden = false;
                retry.onclick = () => show(0, 0, true);
                return;
            }
            expected = page.total;
            pages[index] = ids;
            history[index] = start;
            rows.show(page.comments, key, keep, page.removedIds);
            loaded.textContent = "Получено из Jira · " + taskDate(result.loadedAt, "short");
            const end = start + page.comments.length;
            status.textContent = page.comments.length ? (start + 1) + "–" + end + " из " + page.total
                : index ? "Список изменился. Вернитесь назад." : "Комментариев пока нет";
            previous.disabled = index === 0;
            hasNext = end < page.total;
            next.disabled = !hasNext;
            previous.onclick = () => show(history[index - 1], index - 1);
            next.onclick = () => show(end, index + 1);
        } catch (reason) {
            if (sequence !== request || !dialog.open) return;
            if (reason instanceof RequestError && reason.status === 401) return unauthorized();
            if (keep) {
                status.textContent = "Не удалось обновить. Показаны сохранённые данные.";
                previous.disabled = index === 0;
                next.disabled = !hasNext;
                return;
            }
            status.textContent = reason instanceof Error ? reason.message : "Ошибка чтения.";
            retry.hidden = false;
            retry.onclick = () => show(start, index, refresh);
            previous.disabled = index === 0;
            previous.onclick = () => show(history[index - 1], index - 1);
        } finally {
            if (sequence === request && dialog.open) {
                update.disabled = false;
                update.onclick = () => show(start, index, true);
            }
        }
    }

    function resetPages() {
        history.length = pages.length = 0;
        expected = undefined;
    }

    function firstPage() {
        resetPages();
        el("comment-order").setAttribute("aria-sort", descending ? "descending" : "ascending");
        sort.textContent = descending ? "Дата ↓" : "Дата ↑";
        sort.title = descending ? "Сначала старые" : "Сначала новые";
        void show(0, 0);
    }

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
