import type { Entry } from "../api/models.js";
import { hours, node } from "../shared/dom.js";
import { tween } from "../shared/motion.js";
import { total, type Row } from "../state/report.js";
import { sortedEntries, taskDate, type LogOrder } from "../state/task.js";
import { liveList } from "./listMotion.js";
import { press } from "./segments.js";

type LogRow = Entry & { key: string; selected: boolean };
const values = new WeakMap<HTMLElement, number>();

function duration(target: HTMLElement, seconds: number, prefix = "") {
    const from = values.get(target) ?? seconds;
    target.setAttribute("aria-label", prefix + hours(seconds));
    if (!values.has(target)) {
        values.set(target, seconds);
        target.textContent = prefix + hours(seconds);
        return;
    }
    tween(target, 330, progress => {
        const current = Math.round(from + (seconds - from) * progress);
        values.set(target, current);
        const text = prefix + hours(current);
        if (target.textContent !== text) target.textContent = text;
    });
}

function update(li: HTMLElement, log: LogRow, previous?: LogRow) {
    const button = li.firstElementChild as HTMLButtonElement;
    const [identity, amount] = Array.from(button.children) as HTMLElement[];
    let changed = false;
    if (previous?.key !== log.key) button.dataset.issue = log.key;
    if (!previous || previous.author !== log.author || previous.started !== log.started || previous.selected !== log.selected) {
        li.classList.toggle("outside", !log.selected);
        button.dataset.source = log.author + " · " + taskDate(log.started);
        identity.replaceChildren(node("strong", "", log.author),
            node("small", "", taskDate(log.started) + (log.selected ? "" : " · вне выборки")));
        changed = true;
    }
    if (previous?.seconds !== log.seconds) {
        button.dataset.amount = hours(log.seconds);
        duration(amount, log.seconds);
        changed = true;
    }
    return changed;
}

function create(log: LogRow) {
    const li = node("li");
    const button = node("button", "entry");
    button.dataset.log = log.id;
    button.title = "Открыть комментарий";
    button.append(node("span"), node("strong", "entry-amount"), node("span", "entry-note", "Комментарий"));
    li.append(button);
    update(li, log);
    return li;
}

/** Пока открыта одна задача, её сортировка и узлы строк переживают смену версии отчёта. */
export function worklogs(dialog: HTMLDialogElement) {
    const list = node("ul", "entries");
    list.tabIndex = 0;
    list.setAttribute("aria-label", "Списания задачи");
    const head = node("div", "entry-head");
    const controls = node("div", "segments");
    const byDate = node("button");
    const byTime = node("button");
    controls.append(byDate, byTime);
    head.append(node("h3", "", "Списания"), controls);
    const sum = node("div", "detail-sum");
    const selectedTime = node("span");
    const allTime = node("span");
    sum.append(selectedTime, allTime);
    const empty = node("li", "muted py-3", "У задачи нет доступных списаний.");
    const render = liveList(list, list, dialog, create, update);
    let order: LogOrder = "started";
    let descending = true;
    let current: Row;
    function sort(field: LogOrder) {
        descending = field !== order || !descending;
        order = field;
        draw(current, false);
    }
    function draw(row: Row, live: boolean) {
        const arrow = descending ? " ↓" : " ↑";
        if (!live) {
            for (const [button, label, active] of [[byDate, "Дата", order === "started"],
                [byTime, "Длительность", order === "seconds"]] as const) {
                button.textContent = label + (active ? arrow : "");
                press(button, active);
                const criterion = button === byDate ? "По дате" : "По длительности списания";
                button.title = criterion + (active && descending ? " · по возрастанию" : " · по убыванию");
            }
        }
        const { entries, key } = row.issue;
        const selected = new Set(row.logs.map(log => log.id));
        if (current?.spent !== row.spent) duration(selectedTime, row.spent, "В выборке · ");
        const seconds = total(entries);
        if (!current || total(current.issue.entries) !== seconds) duration(allTime, seconds, "Всего · ");
        current = row;
        if (entries.length) empty.remove();
        render(sortedEntries(entries, order, descending).map(log => ({ ...log, key, selected: selected.has(log.id) })), live);
        if (!entries.length && !list.childElementCount) list.append(empty);
    }
    byDate.onclick = () => sort("started");
    byTime.onclick = () => sort("seconds");
    return { head, sum, list, draw };
}
