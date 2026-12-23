import type { Report, ReportIndex } from "../api/models.js";
import type { Row } from "./report.js";

/** Ищем строку заново, чтобы карточка не удерживала исчезнувшие списания. */
export function refreshedTask(rows: Row[], key: string, jiraId?: string | null) {
    return rows.find(item => jiraId ? item.issue.jiraId === jiraId : item.issue.key === key);
}

/** Сервер фиксирует версию после транзакции. Ошибка следующей попытки на сравнение не влияет. */
export function needsReport(loaded: string | undefined, state: { version: string; error: string | null }) {
    return loaded !== state.version;
}

/** Публикуем страницы выбранного периода только целиком и с согласованным справочником. */
export async function readPeriod(read: (offset: number, version?: string) => Promise<Report>,
    previous?: { version: string; index: ReportIndex }) {
    const report = await read(0, previous?.version);
    if (!report.index && previous?.version === report.version) report.index = previous.index;
    if (!report.index) throw new Error("Справочники отчёта недоступны.");
    while (report.more) {
        const next = await read(report.issues.length, report.version);
        if (next.version !== report.version || !next.issues.length)
            throw new Error("При загрузке изменился отчёт. Повторите запрос.");
        report.issues.push(...next.issues);
        report.more = next.more;
    }
    return report;
}
