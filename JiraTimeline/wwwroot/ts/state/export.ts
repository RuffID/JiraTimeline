import type { ExportQuery } from "../api/models.js";
import { selectedValues, type Filters, type Row } from "./report.js";
import type { Directory } from "./catalog.js";
import type { ProjectGroup } from "./groups.js";
import { dateInput, type Period } from "./range.js";

export interface Selection {
    version: string;
    range: Period;
    filters: Filters;
    rows: Row[];
    groups?: ProjectGroup[];
    choices?: Directory["choices"];
}

/** Подпись уже отобранных строк без внутренних идентификаторов пользователей и типов. */
function describe({ filters, rows, choices }: Selection) {
    const { values, text, min, max } = filters;
    function labels(key: "author" | "assignee" | "type" | "status") {
        const ids = new Set(selectedValues(values[key]));
        if (choices) return choices[key].filter(([id]) => ids.has(id)).map(([, name]) => name).join(", ");
        const names = new Set<string>();
        for (const { issue, logs } of rows) {
            if (key === "author") for (const log of logs) names.add(log.author);
            else names.add(issue[key] || "Без исполнителя");
        }
        return [...names].join(", ");
    }
    const parts: string[] = [];
    if (text.trim()) parts.push("Поиск «" + text.trim() + "»");
    if (values.project) parts.push("Проект " + selectedValues(values.project).join(", "));
    if (values.author) parts.push("Автор " + labels("author"));
    if (values.assignee) parts.push(values.assignee === "-" ? "Без исполнителя" : "Исполнитель " + labels("assignee"));
    if (values.type) parts.push("Тип " + labels("type"));
    if (values.status) parts.push("Статус " + labels("status"));
    if (values.priority) parts.push("Приоритет " + selectedValues(values.priority).join(", "));
    if (min !== null) parts.push("От " + min + " ч");
    if (max !== null) parts.push("До " + max + " ч");
    const description = parts.join("   ·   ");
    return description.length > 32767 ? description.slice(0, 32766) + "…" : description || null;
}

/** Передаём ключи всей выборки до пагинации. Сами данные сервер берёт из публикации. */
export function workbookRequest(selection: Selection) {
    const { version, range, filters, rows, groups } = selection;
    const authors = selectedValues(filters.values.author);
    const name = "JiraTimeline_" + dateInput(range.start) + "_" + dateInput(range.end - 1) + ".xlsx";
    const payload: ExportQuery = {
        version, start: new Date(range.start).toISOString(), end: new Date(range.end).toISOString(),
        done: filters.mode === "done", created: filters.mode === "created", all: filters.mode === "all",
        timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
        keys: rows.map(row => row.issue.key), author: authors.length === 1 ? authors[0] : null,
        authors: authors.length > 1 ? authors : null,
        filters: describe(selection), entries: rows.reduce((count, row) => count + row.logs.length, 0),
        seconds: rows.reduce((sum, row) => sum + row.spent, 0),
        projectKeys: groups?.map(group => group.key) ?? null
    };
    return { name, payload };
}
