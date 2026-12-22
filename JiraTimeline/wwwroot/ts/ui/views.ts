import { lifetime, sortedEntries, taskDate, type LogOrder } from "../state/task.js";
import type { ProjectGroup, ProjectOrder } from "../state/groups.js";
import type { Issue, JiraProject } from "../api/models.js";
import { dateLabel, el, hours, node } from "../shared/dom.js";
import { buckets, extent, facets, projectOptions, total, type Facet, type Filters, type Order, type Row } from "../state/report.js";
import { caption, ticks, type Period } from "../state/range.js";

export function summary(rows: Row[], range: Period, mode: Filters["mode"]) {
    const entries = rows.flatMap(row => row.logs);
    el("hours").textContent = hours(total(entries));
    el("issues").textContent = String(rows.length);
    el("people").textContent = String(new Set(entries.map(entry => entry.authorId)).size);

    // Для режима решения включаем списания из предыдущих периодов.
    const axis = mode === "done" ? extent(rows, range) : range;
    const parts = ticks(axis);
    const values = buckets(entries, parts);
    const peak = Math.max(1, ...values);
    el("trend-label").textContent = "Списания · " + caption(axis);
    el("trend").replaceChildren(...values.map((value, i) => {
        const column = node("span", value === peak ? "peak" : "");
        column.style.height = Math.max(5, 100 * value / peak) + "%";
        column.title = parts[i].title + " · " + hours(value);
        return column;
    }));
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
        for (const value of [group.name, hours(group.spent), group.issues, group.authors]) {
            tr.insertCell().textContent = String(value);
        }
    }
    return grid;
}

/** Палитра токенов statusCategory.colorName. Произвольные значения остаются нейтральными. */
export function badge(issue: Issue) {
    const status = node("span", "status-tag", issue.status);
    const token = issue.statusColor;
    if (token && ["green", "yellow", "blue", "blue-gray", "red"].includes(token)) status.classList.add("tone-" + token);
    return status;
}

function priorityBadge(issue: Issue) {
    const tag = node("span", "priority-tag", issue.priority);
    if (issue.priorityColor && /^#[0-9a-f]{6}$/i.test(issue.priorityColor)) {
        tag.style.setProperty("--priority", issue.priorityColor);
    }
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
        const resolved = dateLabel(issue.resolved) + (issue.byStatus ? " *" : "");
        for (const text of [issue.summary, hours(spent), issue.project, issue.assignee,
            dateLabel(issue.created), resolved, hours(Math.floor(duration / 1000)), issue.status, issue.type, issue.priority]) {
            tr.insertCell().textContent = text;
        }
        tr.cells[8].replaceChildren(badge(issue));
        tr.cells[10].replaceChildren(priorityBadge(issue));
        if (issue.byStatus) tr.cells[6].title = "По дате перехода в категорию «Готово»";
    }
    return grid;
}

function choices(issues: Issue[], facet: Exclude<Facet, "project">) {
    const values = new Map<string, string>();
    for (const issue of issues) {
        if (facet === "author") {
            for (const log of issue.entries) values.set(log.authorId, log.author);
        } else if (facet === "assignee") values.set(issue.assigneeId || "-", issue.assignee);
        else values.set(issue[facet], issue[facet]);
    }
    return Array.from(values).sort((a, b) => a[1].localeCompare(b[1], "ru"));
}

export function options(issues: Issue[], projects: JiraProject[] | null, filters: Filters) {
    for (const key of facets) {
        const select = el<HTMLSelectElement>(key);
        const values = key === "project" ? projectOptions(projects ?? []) : choices(issues, key);
        const items = values.map(([id, name]) => new Option(name, id));
        select.disabled = key === "project" && projects === null;
        select.replaceChildren(new Option(select.disabled ? "Нет справочника" : "Все", ""), ...items);
        const selected = filters.values[key];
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
    const info = node("div", "task-info");
    const meta = node("dl", "meta");
    const fields: [string, string | HTMLElement][] = [
        ["Проект", item.project], ["Исполнитель", item.assignee], ["Тип", item.type],
        ["Статус", badge(item)], ["Приоритет", priorityBadge(item)],
        ["Создана", taskDate(item.created)], [item.byStatus ? "Переход в «Готово»" : "Решена", taskDate(item.resolved)],
        ["Длительность", lifetime(item.created, item.resolved)]
    ];
    for (const [label, value] of fields) {
        const field = node("dd");
        field.append(value);
        meta.append(node("dt", "", label), field);
    }
    info.append(node("h2", "", item.summary), meta);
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
            button.setAttribute("aria-pressed", String(active));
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
    el("details").replaceChildren(info, head, sum, list);
    const dialog = el<HTMLDialogElement>("drawer");
    dialog.showModal();
    dialog.scrollTop = 0;
}

export function empty(message: string, text: string) {
    const placeholder = node("div", "blank");
    placeholder.append(node("h2", "", message), node("p", "muted", text));
    return placeholder;
}
