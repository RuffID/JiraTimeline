import type { Entry, Issue, Labels, Participant, Report } from "../api/models.js";
import { filterValue, projectOptions, selectedValues, typeGroup, labelKey, type Facet, type FilterValue, type Row } from "./report.js";
export type Choice = [id: string, name: string, hint?: string | null];
const collator = new Intl.Collator("ru", { numeric: true });

function personChoice(user: Participant): Choice {
    return user.hasAvatar === false ? [user.id, user.name, "initials"] : [user.id, user.name];
}

/** Справочники и фильтры строятся из одного снимка до применения периода и отбора. */
export function directory(report: Report, mergeTypes = false, mergeStatuses = false) {
    const people = new Map<string, Participant>(report.index?.participants.map(person => [person.id, person]));
    const priorities = new Map<string, Labels>();
    let unassigned = report.index?.unassigned ?? false;
    let logs = report.index?.entries ?? 0;
    function person(id: string, name: string) {
        let value = people.get(id);
        if (!value) {
            value = { id, name, assigned: 0, logs: 0 };
            people.set(id, value);
        }
        return value;
    }
    if (!report.index) {
        for (const issue of report.issues) {
            if (issue.assigneeId) person(issue.assigneeId, issue.assignee).assigned++;
            else unassigned = true;
            for (const entry of issue.entries) person(entry.authorId, entry.author).logs++;
            logs += issue.entries.length;
        }
    }
    const labels = report.index?.labels ?? report.issues;
    const { types, choices: typeOptions } = typeDirectory(labels, mergeTypes);
    const { items: statuses, options: statusOptions } = labelDirectory(labels, "status", mergeStatuses);
    for (const issue of labels) {
        if (!priorities.has(issue.priority) || issue.priorityColor) priorities.set(issue.priority, issue);
    }
    const users = [...people.values()].sort((a, b) => collator.compare(a.name, b.name));
    const assignees = users.filter(user => user.assigned);
    const authors = users.filter(user => user.logs);
    const byName = (map: Map<string, Labels>) => [...map.keys()].sort(collator.compare);
    const choices: Record<Facet, Choice[]> = {
        project: projectOptions(report.projects ?? []),
        assignee: assignees.map(personChoice),
        author: authors.map(personChoice),
        type: typeOptions.type,
        priority: byName(priorities).map(name => [name, name, priorities.get(name)?.priorityColor]),
        status: statusOptions
    };
    if (unassigned) choices.assignee.unshift(["-", "Без исполнителя"]);
    return { choices, users, assignees, authors, types, statuses, priorities, logs };
}

export type Directory = ReturnType<typeof directory>;

/** Для таблицы берём сводку отчёта, для окна «Задачи» — только типы из открытой выборки. */
export function typeDirectory(labels: Labels[], mergeTypes: boolean) {
    const { items, options } = labelDirectory(labels, "type", mergeTypes);
    return { types: items, choices: { type: options } };
}

function labelDirectory(labels: Labels[], field: "type" | "status", merge: boolean) {
    const items = new Map<string, Labels>();
    const idField = field === "type" ? "typeId" : "statusId";
    for (const item of labels) {
        const key = labelKey(item[field], item[idField]);
        if (field === "type" || !items.has(key) || item.statusColor) items.set(key, item);
    }
    const names = new Map<string, number>();
    for (const item of items.values()) names.set(item[field], (names.get(item[field]) ?? 0) + 1);
    const choices = new Map<string, Choice>();
    for (const [id, item] of items) {
        const name = item[field];
        const duplicate = names.get(name)! > 1;
        const hint = field === "type" ? item.typeId : item.statusColor;
        if (merge && duplicate) {
            const group = typeGroup(name);
            if (!choices.get(group)?.[2]) choices.set(group, [group, name, hint]);
        } else {
            const suffix = duplicate ? " · " + (item[idField] ?? "без ID") : "";
            choices.set(id, [id, name + suffix, hint]);
        }
    }
    const options = [...choices.values()].sort((a, b) => collator.compare(a[1], b[1]));
    return { items, options };
}

/** В расшифровке задач остаётся одиночный выбор. */
export function typeSelection(data: ReturnType<typeof typeDirectory>, selected?: string, previous?: string) {
    if (!selected || data.choices.type.some(([key]) => key === selected)) return selected;
    const item = data.types.get(selected);
    if (item) return typeGroup(item.type);
    if (!selected.startsWith("group:")) return selected;
    const matches = [...data.types].filter(([, label]) => typeGroup(label.type) === selected);
    if (matches.length === 1) return matches[0][0];
    return matches.find(([key]) => key === previous)?.[0];
}

/** При разделении новой группы выбираем все её ID, для ранее объединённых восстанавливаем прежнее подмножество. */
export function labelSelection(data: Directory, field: "type" | "status", selected?: FilterValue, previous?: FilterValue) {
    if (!selected) return;
    const items = field === "type" ? data.types : data.statuses;
    const available = new Set(data.choices[field].map(([key]) => key));
    const old = new Set(selectedValues(previous));
    const groups = new Map<string, string[]>();
    for (const [id, label] of items) {
        const group = typeGroup(label[field]);
        const ids = groups.get(group) ?? [];
        ids.push(id);
        groups.set(group, ids);
    }
    return filterValue(selectedValues(selected).flatMap(key => {
        if (available.has(key)) return [key];
        const item = items.get(key);
        if (item) return [typeGroup(item[field])];
        const ids = groups.get(key);
        if (!ids) return [key];
        const restored = ids.filter(id => old.has(id));
        return restored.length ? restored : ids;
    }));
}

/** Исключаем только подтверждённо неактивных. Участие сверяем до прочих фильтров. */
export function visiblePeople(data: Directory, period: Row[]): Directory {
    const present = new Set<string>();
    for (const row of period) {
        present.add(row.issue.assigneeId);
        for (const log of row.logs) present.add(log.authorId);
    }
    const hidden = new Set(data.users.filter(person => person.active === false && !present.has(person.id)).map(p => p.id));
    const visible = ([id]: Choice) => !hidden.has(id);
    return { ...data, choices: { ...data.choices,
        author: data.choices.author.filter(visible), assignee: data.choices.assignee.filter(visible) } };
}

export type CatalogItem =
    | { kind: "project"; key: string; name: string }
    | { kind: "user"; person: Participant }
    | { kind: "issue"; issue: Pick<Issue, "key" | "summary" | "typeId" | "status" | "statusColor"> }
    | { kind: "type" | "status" | "priority"; issue: Labels }
    | { kind: "log"; issue: Pick<Issue, "key">; entry: Omit<Entry, "id"> };

export interface Catalog {
    label: string;
    title: string;
    count: number | null;
    items: () => CatalogItem[];
    remote?: "issue" | "log" | "user";
}

/** Большие списки разворачиваем только при открытии нужной карточки. */
export function catalogs(report: Report, data: Directory): Catalog[] {
    const priorities = data.choices.priority.filter(([name]) => name !== "Без приоритета");
    return [
        { label: "Задач", title: "Задачи", count: report.index?.tasks ?? report.issues.length, remote: "issue",
            items: () => [...report.issues].sort((a, b) => collator.compare(a.key, b.key)).map(issue => ({ kind: "issue", issue })) },
        { label: "Проектов", title: "Проекты", count: report.projects?.length ?? null,
            items: () => [...(report.projects ?? [])].sort((a, b) => collator.compare(a.key, b.key))
                .map(p => ({ kind: "project", key: p.key, name: p.name })) },
        { label: "Типов задач", title: "Типы задач", count: data.types.size,
            items: () => [...data.types.values()].sort((a, b) => collator.compare(a.type, b.type)).map(issue => ({ kind: "type", issue })) },
        { label: "Статусов", title: "Статусы", count: data.statuses.size,
            items: () => [...data.statuses.values()].sort((a, b) => collator.compare(a.status, b.status))
                .map(issue => ({ kind: "status", issue })) },
        { label: "Приоритетов", title: "Приоритеты", count: priorities.length,
            items: () => priorities.map(([name]) => ({ kind: "priority", issue: data.priorities.get(name)! })) },
        { label: "Пользователей", title: "Пользователи", count: report.index?.users ?? data.users.length, remote: "user",
            items: () => data.users.map(person => ({ kind: "user", person })) },
        { label: "Списаний", title: "Списания", count: data.logs, remote: "log",
            items: () => report.issues.flatMap(issue => issue.entries.map(entry => ({ kind: "log" as const, issue, entry })))
                .sort((a, b) => Date.parse(b.entry.started) - Date.parse(a.entry.started)) }
    ];
}

export function matchesItem(item: CatalogItem, query: string): boolean {
    if (!query) return true;
    const contains = (text: string) => text.toLocaleLowerCase("ru").includes(query);
    switch (item.kind) {
        case "user": return contains(item.person.name);
        case "project": return contains(item.key) || contains(item.name);
        case "issue": return contains(item.issue.key) || contains(item.issue.summary);
        case "log": return contains(item.issue.key) || contains(item.entry.author);
        default: return contains(item.issue[item.kind]);
    }
}
