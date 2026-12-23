import { personLabel, priorityTone, projectLabel, statusTone, typeLabel } from "./identity.js";
import { lifetime, sortedEntries, tableDuration, taskDate, type LogOrder } from "../state/task.js";
import type { ProjectGroup, ProjectOrder } from "../state/groups.js";
import type { Issue, JiraProject } from "../api/models.js";
import { el, hours, node } from "../shared/dom.js";
import { countTo, play, tween } from "../shared/motion.js";
import { press } from "./segments.js";
import { buckets, extent, facets, total, type Filters, type Order, type Row } from "../state/report.js";
import type { Directory } from "../state/catalog.js";
import { choiceOption } from "./choices.js";
import { caption, ticks, trendHeight, trendLabels, type Period, type Tick } from "../state/range.js";

let trendResize: ResizeObserver | undefined;
const trendHeights = new WeakMap<HTMLElement, Map<number, number>>();

function renderTrend(parts: Tick[], values: number[]) {
    const chart = el("trend");
    const peak = Math.max(1, ...values);
    const labels: HTMLElement[] = [];
    const heights = trendHeights.get(chart) ?? new Map<number, number>();
    const next = new Map<number, number>();
    const bars: { bar: HTMLElement; from: number; to: number; start: number }[] = [];
    trendResize?.disconnect();
    chart.replaceChildren(...values.map((value, i) => {
        const part = parts[i];
        const column = node("div", "trend-column");
        column.classList.toggle("peak", value === peak);
        column.classList.toggle("weekend", part.weekend);
        column.title = part.title + " · " + hours(value);
        column.setAttribute("role", "img");
        column.setAttribute("aria-label", column.title);
        const bar = node("span", "trend-bar");
        bars.push({ bar, from: heights.get(part.start) ?? 0, to: trendHeight(value, peak), start: part.start });
        const label = node("span", "trend-date");
        labels.push(label);
        column.append(bar, label);
        return column;
    }));
    trendHeights.set(chart, next);
    tween(chart, 320, t => {
        for (const { bar, from, to, start } of bars) {
            const height = from + (to - from) * t;
            bar.style.height = height + "%";
            next.set(start, height);
        }
    });
    trendResize = new ResizeObserver(([entry]) => {
        const widthEm = entry.contentRect.width / parseFloat(getComputedStyle(chart).fontSize);
        const dates = trendLabels(parts, widthEm);
        labels.forEach((label, index) => { label.textContent = dates[index]; });
    });
    trendResize.observe(chart);
}

export function summary(rows: Row[], range: Period, mode: Filters["mode"]) {
    const entries = rows.flatMap(row => row.logs);
    const spent = total(entries);
    countTo(el("hours"), spent, hours);
    countTo(el("issues"), rows.length);
    countTo(el("people"), new Set(entries.map(entry => entry.authorId)).size);

    // Для отбора по задаче включаем списания из предыдущих периодов.
    const axis = mode !== "work" ? extent(rows, range) : range;
    const parts = ticks(axis);
    el("trend-label").textContent = "Списания · " + caption(axis);
    const values = buckets(entries, parts);
    renderTrend(parts, values);
    return { parts, values, spent };
}

const columns: [Order, string][] = [
    ["key", "Ключ"], ["summary", "Задача"], ["spent", "Списано"], ["project", "Проект"],
    ["assignee", "Исполнитель"], ["created", "Создана"], ["resolved", "Решена"],
    ["duration", "Длительность"], ["status", "Статус"], ["type", "Тип"], ["priority", "Приоритет"]
];

export const projectColumns: [ProjectOrder, string][] = [
    ["key", "Ключ"], ["name", "Проект"], ["spent", "Списано"], ["issues", "Задачи"], ["authors", "Авторы"]
];

function gridHeader(fields: [string, string][], order: string, descending: boolean) {
    const grid = node("table", "tasks");
    const head = grid.createTHead().insertRow();
    for (const [field, label] of fields) {
        const th = node("th");
        th.scope = "col";
        th.dataset.column = field;
        const button = node("button", "", label);
        button.dataset.sort = field;
        if (order === field) {
            th.setAttribute("aria-sort", descending ? "descending" : "ascending");
            button.append(descending ? " ↓" : " ↑");
        }
        th.append(button);
        head.append(th);
    }
    return grid;
}

export function projectTable(groups: ProjectGroup[], order: ProjectOrder, descending: boolean) {
    const grid = gridHeader(projectColumns, order, descending);
    const body = grid.createTBody();
    for (const group of groups) {
        const tr = body.insertRow();
        tr.dataset.drill = group.key;
        tr.insertCell().append(node("button", "ticket", group.key));
        tr.insertCell().append(projectLabel(group.key, group.name));
        for (const value of [hours(group.spent), group.issues, group.authors]) {
            tr.insertCell().textContent = String(value);
        }
    }
    return grid;
}

/** Палитра токенов statusCategory.colorName. Произвольные значения остаются нейтральными. */
export function badge(issue: Pick<Issue, "status" | "statusColor">) {
    const status = node("span", "status-tag", issue.status);
    statusTone(status, issue.statusColor);
    return status;
}

export function priorityBadge(issue: Pick<Issue, "priority" | "priorityColor">) {
    const tag = node("span", "priority-tag", issue.priority);
    priorityTone(tag, issue.priorityColor);
    return tag;
}

export function table(rows: Row[], filters: Filters) {
    const grid = gridHeader(columns, filters.order, filters.descending);
    const body = grid.createTBody();
    for (const { issue, spent, duration } of rows) {
        const tr = body.insertRow();
        tr.dataset.key = issue.key;
        const button = node("button", "ticket", issue.key);
        tr.insertCell().append(button);
        const created = node("strong", "", taskDate(issue.created, "short"));
        const date = issue.resolved ? taskDate(issue.resolved, "short") + (issue.byStatus ? " *" : "") : "—";
        const resolved = node("strong", "", date);
        if (issue.byStatus) resolved.title = "По дате перехода в категорию «Готово»";
        for (const value of [issue.summary, hours(spent), projectLabel(issue.project), issue.assignee,
            created, resolved, duration === null ? "—" : tableDuration(duration), badge(issue), typeLabel(issue.typeId, issue.type), priorityBadge(issue)]) {
            tr.insertCell().append(value);
        }
    }
    return grid;
}

export function options(data: Directory, projects: JiraProject[] | null, filters: Filters) {
    for (const key of facets) {
        const select = el<HTMLSelectElement>(key);
        const items = data.choices[key].map(choiceOption);
        select.disabled = key === "project" && projects === null;
        select.replaceChildren(new Option(select.disabled ? "Нет справочника" : "Все", ""), ...items);
        let selected = filters.values[key];
        if ((key === "type" || key === "status") && selected && !items.some(option => option.value === selected)) {
            const matching = items.filter(option => option.text === selected);
            if (matching.length === 1) selected = filters.values[key] = matching[0].value;
        }
        if (selected && items.some(option => option.value === selected)) select.value = selected;
        else delete filters.values[key];
    }
}

export function details(row: Row, site: string) {
    const item = row.issue;
    const link = el<HTMLAnchorElement>("link");
    link.href = site + "/browse/" + encodeURIComponent(item.key);
    el<HTMLAnchorElement>("external").href = link.href;
    link.textContent = item.key + " ↗";
    el("discuss").dataset.issue = item.key;
    el("issue-refresh-state").textContent = "";
    const info = node("div", "task-info");
    const meta = node("dl", "meta");
    const fields: [string, string | HTMLElement][] = [
        ["Проект", projectLabel(item.project)],
        ["Исполнитель", personLabel(item.assigneeId, item.assignee)],
        ["Тип", typeLabel(item.typeId, item.type)],
        ["Статус", badge(item)], ["Приоритет", priorityBadge(item)],
        ["Создана", taskDate(item.created)],
        [item.byStatus ? "Переход в «Готово»" : "Решена", item.resolved ? taskDate(item.resolved) : "—"],
        ["Длительность", item.resolved ? lifetime(item.created, item.resolved) : "—"]
    ];
    for (const [label, value] of fields) {
        const field = node("dd");
        field.append(value);
        meta.append(node("dt", "", label), field);
    }
    const description = node("div", "issue-description");
    description.setAttribute("aria-live", "polite");
    info.append(node("h2", "", item.summary), meta, node("h3", "description-title", "Описание"), description);
    const list = node("ul", "entries");
    list.tabIndex = 0;
    list.setAttribute("aria-label", "Списания задачи");
    const head = node("div", "entry-head");
    const controls = node("div", "segments");
    const byDate = node("button");
    const byTime = node("button");
    controls.append(byDate, byTime);
    head.append(node("h3", "", "Списания"), controls);
    const selected = new Set(row.logs.map(log => log.id));
    let order: LogOrder = "started";
    let descending = true;
    function sort(field: LogOrder) {
        descending = field !== order || !descending;
        order = field;
        draw();
    }
    function draw() {
        const arrow = descending ? " ↓" : " ↑";
        for (const [button, label, active] of [[byDate, "Дата", order === "started"],
            [byTime, "Длительность", order === "seconds"]] as const) {
            button.textContent = label + (active ? arrow : "");
            press(button, active);
            const criterion = button === byDate ? "По дате" : "По длительности списания";
            button.title = criterion + (active && descending ? " · по возрастанию" : " · по убыванию");
        }
        list.replaceChildren();
        for (const log of sortedEntries(item.entries, order, descending)) {
            const active = selected.has(log.id);
            const li = node("li", active ? "" : "outside");
            const button = node("button", "entry");
            button.dataset.log = log.id;
            button.dataset.issue = item.key;
            button.dataset.source = log.author + " · " + taskDate(log.started);
            button.dataset.amount = hours(log.seconds);
            button.title = "Открыть комментарий";
            const identity = node("span");
            identity.append(node("strong", "", log.author),
                node("small", "", taskDate(log.started) + (active ? "" : " · вне выборки")));
            button.append(identity, node("strong", "entry-amount", button.dataset.amount), node("span", "entry-note", "Комментарий"));
            li.append(button);
            list.append(li);
        }
        if (!item.entries.length) list.append(node("li", "muted py-3", "У задачи нет доступных списаний."));
        list.scrollTop = 0;
    }
    byDate.onclick = () => sort("started");
    byTime.onclick = () => sort("seconds");
    draw();
    const sum = node("div", "detail-sum");
    sum.append(node("span", "", "В выборке · " + hours(row.spent)), node("span", "", "Всего · " + hours(total(item.entries))));
    const content = el("details");
    content.replaceChildren(info, head, sum, list);
    const dialog = el<HTMLDialogElement>("drawer");
    if (!dialog.open) dialog.showModal();
    else play(content, [{ opacity: .35, transform: "translateY(6px)" }, { opacity: 1, transform: "none" }], 190);
    dialog.scrollTop = 0;
    return description;
}

export function empty(message: string, text: string) {
    const placeholder = node("div", "blank");
    placeholder.append(node("h2", "", message), node("p", "muted", text));
    return placeholder;
}
