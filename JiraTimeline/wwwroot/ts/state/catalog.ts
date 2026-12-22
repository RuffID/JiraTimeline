import type { Entry, Issue, Labels, Participant, Report } from "../api/models.js";
import { projectOptions, typeKey, type Facet, type Row } from "./report.js";
type Choice = [id: string, name: string, hint?: string | null];
const collator = new Intl.Collator("ru", { numeric: true });

/** Справочники и фильтры строятся из одного снимка до применения периода и отбора. */
export function directory(report: Report) {
    const people = new Map<string, Participant>(report.index?.participants.map(person => [person.id, person]));
    const types = new Map<string, Labels>();
    const statuses = new Map<string, Labels>();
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
    for (const issue of report.index?.labels ?? report.issues) {
        types.set(typeKey(issue), issue);
        if (!statuses.has(issue.status) || issue.statusColor) statuses.set(issue.status, issue);
        if (!priorities.has(issue.priority) || issue.priorityColor) priorities.set(issue.priority, issue);
    }
    const users = [...people.values()].sort((a, b) => collator.compare(a.name, b.name));
    const assignees = users.filter(user => user.assigned);
    const authors = users.filter(user => user.logs);
    const byName = (map: Map<string, Labels>) => [...map.keys()].sort(collator.compare);
    const names = new Map<string, number>();
    for (const issue of types.values()) names.set(issue.type, (names.get(issue.type) ?? 0) + 1);
    const typeOptions = [...types.values()].map((item): Choice => {
        const suffix = names.get(item.type)! > 1 ? " · " + (item.typeId ?? "без ID") : "";
        return [typeKey(item), item.type + suffix, item.typeId];
    }).sort((a, b) => collator.compare(a[1], b[1]));
    const choices: Record<Facet, Choice[]> = {
        project: projectOptions(report.projects ?? []),
        assignee: assignees.map(user => [user.id, user.name]),
        author: authors.map(user => [user.id, user.name]),
        type: typeOptions,
        priority: byName(priorities).map(name => [name, name, priorities.get(name)?.priorityColor]),
        status: byName(statuses).map(name => [name, name, statuses.get(name)?.statusColor])
    };
    if (unassigned) choices.assignee.unshift(["-", "Без исполнителя"]);
    return { choices, users, assignees, authors, types, statuses, priorities, logs };
}

export type Directory = ReturnType<typeof directory>;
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
            items: () => data.choices.status.map(([name]) => ({ kind: "status", issue: data.statuses.get(name)! })) },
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
