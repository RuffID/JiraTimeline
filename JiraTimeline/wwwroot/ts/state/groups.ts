import type { Entry, JiraProject } from "../api/models.js";
import { matchesType, type Row } from "./report.js";

export type ProjectOrder = "spent" | "key" | "name" | "issues" | "authors";
export interface ProjectGroup {
    key: string;
    name: string;
    spent: number;
    logs: Entry[];
    issues: number;
    authors: number;
}
export interface Author { id: string; name: string; spent: number; issues: number }

/** Выбор в расшифровке не меняет порядок строк основного отчёта. */
export function insightRows(rows: Row[], project: string, descending: boolean, type?: string) {
    return rows.filter(row => (!project || row.issue.project === project) && matchesType(row.issue, type))
        .sort((a, b) => (a.spent - b.spent) * (descending ? -1 : 1));
}

/** Справочник даёт названия. Состав и суммы зависят только от прошедших фильтр задач. */
export function groupProjects(rows: Row[], projects: JiraProject[] | null, field: ProjectOrder, descending: boolean) {
    const names = new Map(projects?.map(item => [item.key, item.name]));
    const groups = new Map<string, ProjectGroup>();
    for (const row of rows) {
        const key = row.issue.project;
        const group: ProjectGroup = groups.get(key) ?? {
            key, name: names.get(key) ?? key, spent: 0, logs: [], issues: 0, authors: 0
        };
        group.spent += row.spent;
        group.issues++;
        for (const log of row.logs) group.logs.push(log);
        groups.set(key, group);
    }
    const result = Array.from(groups.values());
    for (const group of result) group.authors = new Set(group.logs.map(log => log.authorId)).size;
    const collator = new Intl.Collator("ru", { numeric: true });
    return result.sort((a, b) => {
        const cmp = field === "key" || field === "name" ? collator.compare(a[field], b[field]) : a[field] - b[field];
        return cmp * (descending ? -1 : 1) || collator.compare(a.key, b.key);
    });
}

/** Несколько списаний одного автора в одной задаче дают одно участие. */
export function authors(rows: Row[], field: "spent" | "issues") {
    const people = new Map<string, Author>();
    for (const row of rows) {
        const participants = new Set<string>();
        for (const log of row.logs) {
            const id = log.authorId;
            const person = people.get(id) ?? { id, name: log.author, spent: 0, issues: 0 };
            person.spent += log.seconds;
            if (!participants.has(id)) person.issues++;
            participants.add(id);
            people.set(id, person);
        }
    }
    return Array.from(people.values()).sort((a, b) => b[field] - a[field] || a.name.localeCompare(b.name, "ru"));
}
