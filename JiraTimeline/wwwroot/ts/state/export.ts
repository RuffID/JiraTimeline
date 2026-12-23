import type { ExportQuery } from "../api/models.js";
import type { Filters, Row } from "./report.js";
import type { ProjectGroup } from "./groups.js";
import { dateInput, type Period } from "./range.js";

export interface Selection {
    version: string;
    range: Period;
    filters: Filters;
    rows: Row[];
    groups?: ProjectGroup[];
}

/** Подпись уже отобранных строк без внутренних идентификаторов пользователей и типов. */
function describe({ filters, rows }: Selection) {
    const { values, text, min, max } = filters;
    const { issue, logs } = rows[0];
    const parts: string[] = [];
    if (text.trim()) parts.push("Поиск «" + text.trim() + "»");
    if (values.project) parts.push("Проект " + values.project);
    if (values.author) parts.push("Автор " + logs[0].author);
    if (values.assignee) parts.push(issue.assigneeId ? "Исполнитель " + issue.assignee : "Без исполнителя");
    if (values.type) parts.push("Тип " + issue.type);
    if (values.status) parts.push("Статус " + issue.status);
    if (values.priority) parts.push("Приоритет " + values.priority);
    if (min !== null) parts.push("От " + min + " ч");
    if (max !== null) parts.push("До " + max + " ч");
    return parts.join("   ·   ") || null;
}

/** Передаём ключи всей выборки до пагинации. Сами данные сервер берёт из публикации. */
export function workbookRequest(selection: Selection) {
    const { version, range, filters, rows, groups } = selection;
    const name = "JiraTimeline_" + dateInput(range.start) + "_" + dateInput(range.end - 1) + ".xlsx";
    const payload: ExportQuery = {
        version, start: new Date(range.start).toISOString(), end: new Date(range.end).toISOString(),
        done: filters.mode === "done", created: filters.mode === "created",
        timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
        keys: rows.map(row => row.issue.key), author: filters.values.author || null,
        filters: describe(selection), entries: rows.reduce((count, row) => count + row.logs.length, 0),
        seconds: rows.reduce((sum, row) => sum + row.spent, 0),
        projectKeys: groups?.map(group => group.key) ?? null
    };
    return { name, payload };
}
