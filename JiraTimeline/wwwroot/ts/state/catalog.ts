import type { Entry, Issue, Report } from "../api/models.js";
import { projectOptions, type Facet } from "./report.js";

type Person = { id: string; name: string; assigned: number; logs: number };
type Choice = [id: string, name: string, hint?: string | null];
const collator = new Intl.Collator("ru", { numeric: true });

/** Справочники и фильтры строятся из одного снимка до применения периода и отбора. */
export function directory(report: Report) {
    const people = new Map<string, Person>();
    const types = new Map<string, Issue>();
    const statuses = new Map<string, Issue>();
    const priorities = new Map<string, Issue>();
    let unassigned = false;
    let logs = 0;
    function person(id: string, name: string) {
        let value = people.get(id);
        if (!value) {
            value = { id, name, assigned: 0, logs: 0 };
            people.set(id, value);
        }
        return value;
    }
    for (const issue of report.issues) {
        if (issue.assigneeId) person(issue.assigneeId, issue.assignee).assigned++;
        else unassigned = true;
        for (const entry of issue.entries) person(entry.authorId, entry.author).logs++;
        logs += issue.entries.length;
        types.set(issue.typeId || issue.type, issue);
        if (!statuses.has(issue.status) || issue.statusColor) statuses.set(issue.status, issue);
        if (!priorities.has(issue.priority) || issue.priorityColor) priorities.set(issue.priority, issue);
    }
    const users = [...people.values()].sort((a, b) => collator.compare(a.name, b.name));
    const assignees = users.filter(user => user.assigned);
    const authors = users.filter(user => user.logs);
    const byName = (map: Map<string, Issue>) => [...map.keys()].sort(collator.compare);
    const typeOptions = new Map<string, string | null>();
    for (const issue of types.values()) {
        if (!typeOptions.has(issue.type) || issue.typeId) typeOptions.set(issue.type, issue.typeId);
    }
    const choices: Record<Facet, Choice[]> = {
        project: projectOptions(report.projects ?? []),
        assignee: assignees.map(user => [user.id, user.name]),
        author: authors.map(user => [user.id, user.name]),
        type: [...typeOptions.keys()].sort(collator.compare).map(name => [name, name, typeOptions.get(name)]),
        priority: byName(priorities).map(name => [name, name, priorities.get(name)?.priorityColor]),
        status: byName(statuses).map(name => [name, name, statuses.get(name)?.statusColor])
    };
    if (unassigned) choices.assignee.unshift(["-", "Без исполнителя"]);
    return { choices, users, assignees, authors, types, statuses, priorities, logs };
}

export type Directory = ReturnType<typeof directory>;
export type CatalogItem =
    | { kind: "project"; key: string; name: string }
    | { kind: "user"; person: Person }
    | { kind: "issue" | "type" | "status" | "priority"; issue: Issue }
    | { kind: "log"; issue: Issue; entry: Entry };

export interface Catalog {
    label: string;
    title: string;
    count: number | null;
    items: () => CatalogItem[];
}

/** Большие списки разворачиваем только при открытии нужной карточки. */
export function catalogs(report: Report, data: Directory): Catalog[] {
    const priorities = data.choices.priority.filter(([name]) => name !== "Без приоритета");
    return [
        { label: "Задач", title: "Задачи", count: report.issues.length,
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
        { label: "Пользователей", title: "Пользователи", count: data.users.length,
            items: () => data.users.map(person => ({ kind: "user", person })) },
        { label: "Списаний", title: "Списания", count: data.logs,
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
