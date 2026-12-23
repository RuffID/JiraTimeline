import type { IssueComment } from "../api/models.js";
import { el, node } from "../shared/dom.js";
import { taskDate } from "../state/task.js";
import { commentText } from "./comment.js";
import { personLabel } from "./identity.js";
import { liveList } from "./listMotion.js";

type CommentRow = IssueComment & { key: string };

function fill(row: HTMLElement, item: CommentRow, previous?: CommentRow) {
    const [author, date, message] = Array.from(row.children) as HTMLElement[];
    let changed = false;
    if (!previous || previous.authorId !== item.authorId || previous.author !== item.author) {
        author.replaceChildren(personLabel(item.authorId, item.author));
        changed = true;
    }
    if (!previous || previous.created !== item.created || previous.updated !== item.updated) {
        date.textContent = taskDate(item.created);
        if (item.updated && Date.parse(item.updated) !== Date.parse(item.created)) {
            date.append(node("small", "muted d-block", "Изменён " + taskDate(item.updated)));
        }
        changed = true;
    }
    if (!previous || previous.key !== item.key || previous.text !== item.text) {
        commentText(message, item.key, item.text || "Без текста");
        changed = true;
    }
    return changed;
}

export function discussionRows(dialog: HTMLDialogElement) {
    const body = el("comments");
    const render = liveList<CommentRow>(body, el("discussion-scroll"), dialog, item => {
        const row = node("tr");
        row.dataset.commentId = item.id;
        row.append(node("td"), node("td"), node("td"));
        fill(row, item);
        return row;
    }, fill);
    return {
        visible: () => Array.from(body.children, row => (row as HTMLElement).dataset.commentId).join(","),
        clear: () => render([], false),
        show: (comments: IssueComment[], key: string, live: boolean, removedIds?: string[]) =>
            render(comments.map(item => ({ ...item, key })), live, new Set(removedIds))
    };
}
