import { personLabel, priorityTone, projectLabel, statusTone, typeLabel } from "./identity.js";
import { lifetime, tableDuration, taskDate } from "../state/task.js";
import type { ProjectGroup, ProjectOrder } from "../state/groups.js";
import type { Issue, JiraProject } from "../api/models.js";
import { el, hours, node } from "../shared/dom.js";
import { countTo, play, tween } from "../shared/motion.js";
import { worklogs } from "./worklogs.js";
import { buckets, extent, facets, filterValue, includesLifetimeHours, selectedValues, total, type Filters, type Order, type Row } from "../state/report.js";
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
    const axis = includesLifetimeHours(mode) ? extent(rows, range) : range;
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
        const choices = data.choices[key];
        select.disabled = key === "project" && projects === null;
        const title = select.disabled ? "Нет справочника" : "Все";
        const previous = select.options;
        if (previous.length !== choices.length + 1 || previous[0]?.text !== title
            || choices.some(([id, name, hint], i) => {
                const option = previous[i + 1];
                return option.value !== id || option.text !== name || option.dataset.hint !== (hint || undefined);
            })) {
            select.replaceChildren(new Option(title, ""), ...choices.map(choiceOption));
        }
        const available = new Set(choices.map(([id]) => id));
        const selected = filterValue(selectedValues(filters.values[key]).flatMap(value => {
            if (available.has(value)) return [value];
            if (key !== "type" && key !== "status") return [];
            const matching = choices.filter(([, name]) => name === value);
            return matching.length === 1 ? [matching[0][0]] : [];
        }));
        if (selected) filters.values[key] = selected;
        else delete filters.values[key];
    }
}

const opened = new WeakMap<HTMLElement, {
    id: string; info: HTMLElement; title: HTMLElement; description: HTMLElement; meta: HTMLElement;
    logs: ReturnType<typeof worklogs>; issue: Issue;
}>();

export function details(row: Row, site: string, live = false) {
    const item = row.issue;
    const dialog = el<HTMLDialogElement>("drawer");
    const content = el("details");
    const id = item.jiraId ?? item.key;
    const current = opened.get(content);
    const link = el<HTMLAnchorElement>("link");
    link.href = site + "/browse/" + encodeURIComponent(item.key);
    el<HTMLAnchorElement>("external").href = link.href;
    link.textContent = item.key + " ↗";
    el("discuss").dataset.issue = item.key;
    el("issue-refresh-state").textContent = "";
    if (live && dialog.open && current?.id === id) {
        const old = current.issue;
        if (old.summary !== item.summary) current.title.textContent = item.summary;
        const fields = ["project", "assigneeId", "assignee", "typeId", "type", "status", "statusColor",
            "priority", "priorityColor", "created", "resolved", "byStatus"] as const;
        if (fields.some(field => old[field] !== item[field])) {
            const meta = taskMeta(item);
            current.info.replaceChild(meta, current.meta);
            current.meta = meta;
        }
        current.issue = item;
        current.logs.draw(row, true);
        return current.description;
    }

    const info = node("div", "task-info");
    const title = node("h2", "", item.summary);
    const meta = taskMeta(item);
    const description = node("div", "issue-description");
    description.setAttribute("aria-live", "polite");
    info.append(title, meta, node("h3", "description-title", "Описание"), description);
    const logs = worklogs(dialog);
    logs.draw(row, false);
    opened.set(content, { id, info, title, description, meta, logs, issue: item });
    content.replaceChildren(info, logs.head, logs.sum, logs.list);
    if (!dialog.open) dialog.showModal();
    else play(content, [{ opacity: .35, transform: "translateY(6px)" }, { opacity: 1, transform: "none" }], 190);
    dialog.scrollTop = 0;
    return description;
}

function taskMeta(item: Issue) {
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
    return meta;
}

export function empty(message: string, text: string) {
    const placeholder = node("div", "blank");
    placeholder.append(node("h2", "", message), node("p", "muted", text));
    return placeholder;
}
