import type { Entry, Issue, JiraProject } from "../api/models.js";
import { localDay, type Period, type Tick } from "./range.js";
import { issueEnd } from "./statusHistory.js";

export const facets = ["project", "author", "assignee", "type", "priority", "status"] as const;
export type Facet = typeof facets[number];
export type FilterValue = string | string[];

/** Одиночный выбор совместим с сохранёнными фильтрами. Пустой набор означает «Все». */
export function selectedValues(value?: FilterValue): string[] {
    return Array.isArray(value) ? value : value ? [value] : [];
}

export function filterValue(values: string[]): FilterValue | undefined {
    const distinct = [...new Set(values.filter(Boolean))];
    return distinct.length > 1 ? distinct : distinct[0];
}

export const orders = ["spent", "resolved", "created", "key", "summary", "project", "assignee", "duration", "type", "priority", "status"] as const;
export type Order = typeof orders[number];
export interface Filters {
    mode: "work" | "done" | "created" | "all";
    text: string;
    values: Partial<Record<Facet, FilterValue>>;
    min: number | null;
    max: number | null;
    order: Order;
    descending: boolean;
}
export interface Row { issue: Issue; logs: Entry[]; spent: number; duration: number | null }

// Справочник не зависит от периода, результатов поиска и наличия решённых задач.
export function projectOptions(projects: JiraProject[]): [string, string][] {
    const collator = new Intl.Collator("ru", { numeric: true });
    return [...projects].sort((a, b) => collator.compare(a.key, b.key))
        .map(project => [project.key, project.key + " · " + project.name]);
}

export function defaults(): Filters {
    return { mode: "work", text: "", values: {}, min: null, max: null, order: "spent", descending: true };
}

export function total(logs: Entry[]): number {
    return logs.reduce((sum, item) => sum + item.seconds, 0);
}

function inside(range: Period, date: string): boolean {
    const time = Date.parse(date);
    return time >= range.start && time < range.end;
}

export function typeKey(issue: Pick<Issue, "typeId" | "type">): string {
    return labelKey(issue.type, issue.typeId);
}

export function labelKey(name: string, id: string | null): string {
    return id ? "id:" + id : "name:" + name;
}

/** Группа по названию отличается от отдельного типа без ID. */
export function typeGroup(name: string): string {
    return "group:" + name;
}

export function matchesType(issue: Pick<Issue, "typeId" | "type">, selected?: string): boolean {
    return !selected || typeKey(issue) === selected || typeGroup(issue.type) === selected;
}

export function includesLifetimeHours(mode: Filters["mode"]): boolean {
    return mode === "created" || mode === "done";
}

export function selectRows(issues: Issue[], range: Period, filters: Filters): Row[] {
    const rows: Row[] = [];
    const lifetime = includesLifetimeHours(filters.mode);
    const query = filters.text.trim().toLowerCase();
    const selected = (key: Facet) => new Set(selectedValues(filters.values[key]));
    const projects = selected("project"), types = selected("type"), statuses = selected("status");
    const assignees = selected("assignee"), priorities = selected("priority"), authors = selected("author");
    for (const issue of issues) {
        if (query && !(issue.key + " " + issue.summary).toLowerCase().includes(query)) continue;
        if (projects.size && !projects.has(issue.project)) continue;
        if (types.size && !types.has(typeKey(issue)) && !types.has(typeGroup(issue.type))) continue;
        if (assignees.size && !assignees.has(issue.assigneeId || "-")) continue;
        if (priorities.size && !priorities.has(issue.priority)) continue;
        if (statuses.size && !statuses.has(labelKey(issue.status, issue.statusId)) && !statuses.has(typeGroup(issue.status))) continue;
        if (filters.mode === "done" && (!issue.resolved || !inside(range, issue.resolved))) continue;
        if (filters.mode === "created" && !inside(range, issue.created)) continue;

        // Автор относится к записи, а исполнитель — к задаче. Чужие часы в итог не попадают.
        const logs = issue.entries.filter(log => (!authors.size || authors.has(log.authorId))
            && (lifetime || inside(range, log.started)));
        if (!logs.length) {
            if (filters.mode === "work" || authors.size) continue;
            if (filters.mode === "all" && !inside(range, issue.created)
                && (!issue.resolved || !inside(range, issue.resolved))) continue;
        }
        const spent = total(logs);
        if (filters.min !== null && spent < filters.min * 3600) continue;
        if (filters.max !== null && spent > filters.max * 3600) continue;
        const duration = issue.resolved ? Date.parse(issue.resolved) - Date.parse(issue.created) : null;
        rows.push({ issue, logs, spent, duration });
    }
    const collator = new Intl.Collator("ru", { numeric: true });
    const field = filters.order;
    return rows.sort((a, b) => {
        let cmp: number;
        if (field === "duration" || field === "resolved") {
            if (a.duration === null || b.duration === null) {
                return Number(a.duration === null) - Number(b.duration === null) || collator.compare(a.issue.key, b.issue.key);
            }
            cmp = field === "duration" ? a.duration - b.duration : Date.parse(a.issue.resolved!) - Date.parse(b.issue.resolved!);
        }
        else if (field === "spent") cmp = a.spent - b.spent;
        else if (field === "created") cmp = Date.parse(a.issue.created) - Date.parse(b.issue.created);
        else cmp = collator.compare(a.issue[field], b.issue[field]);
        return cmp * (filters.descending ? -1 : 1) || collator.compare(a.issue.key, b.issue.key);
    });
}

export function extent(rows: Row[], fallback: Period, snapshot?: number): Period {
    if (!rows.length) return fallback;
    let start = Infinity;
    let end = -Infinity;
    for (const row of rows) {
        start = Math.min(start, Date.parse(row.issue.created));
        const finish = snapshot === undefined ? Date.parse(row.issue.resolved ?? row.issue.created)
            : issueEnd(row.issue, snapshot);
        end = Math.max(end, finish);
        for (const log of row.logs) {
            start = Math.min(start, Date.parse(log.started));
            end = Math.max(end, Date.parse(log.started));
        }
    }
    return { scale: "custom", start: localDay(start), end: localDay(end, 1) };
}

export function buckets(logs: Entry[], parts: Tick[]): number[] {
    const sums: number[] = parts.map(() => 0);
    for (const log of logs) {
        const time = Date.parse(log.started);
        let low = 0;
        let high = parts.length;
        while (low < high) {
            const middle = Math.floor((low + high) / 2);
            if (parts[middle].end <= time) low = middle + 1;
            else high = middle;
        }
        if (low < parts.length && time >= parts[low].start && time < parts[low].end) sums[low] += log.seconds;
    }
    return sums;
}
