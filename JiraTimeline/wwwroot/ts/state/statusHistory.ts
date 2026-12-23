import type { Issue, StatusValue } from "../api/models.js";
import type { Period } from "./range.js";

export interface StatusInterval {
    status: StatusValue | null;
    from: number;
    to: number;
    left: number;
    width: number;
}

/** У точечного обновления может быть более свежая дата, чем у общего снимка. */
export function issueEnd(issue: Issue, snapshot: number) {
    if (issue.resolved) return Date.parse(issue.resolved);
    const observed = issue.history ? Date.parse(issue.history.observedAt) : snapshot;
    return Math.max(Date.parse(issue.created), snapshot, observed);
}

/** Координаты внутри видимой части полосы. Для подсказок остаются полные границы интервала. */
export function statusIntervals(issue: Issue, range: Period, end: number) {
    const created = Date.parse(issue.created);
    const start = Math.max(created, range.start);
    const stop = Math.min(end, range.end);
    const result: StatusInterval[] = [];
    if (stop <= start) return result;

    function add(from: number, to: number, status: StatusValue | null) {
        const left = Math.max(from, start);
        const right = Math.min(to, stop);
        if (right <= left) return;
        result.push({ from, to, status, left: 100 * (left - start) / (stop - start),
            width: 100 * (right - left) / (stop - start) });
    }

    const changes = issue.history?.changes;
    if (!changes) {
        add(created, end, null);
        return result;
    }
    if (!changes.length) {
        add(created, end, { id: issue.statusId, name: issue.status, color: issue.statusColor });
        return result;
    }

    let from = created;
    let status: StatusValue | null = changes[0].from;
    for (const [index, change] of changes.entries()) {
        const at = Date.parse(change.at);
        // Если концы соседних переходов не совпадают, состояние между ними неизвестно.
        if (index > 0 && (!status?.id || status.id !== change.from.id)) status = null;
        add(from, Math.min(end, at), status);
        if (at >= end) return result;
        from = at;
        status = change.to;
    }
    add(from, end, status);
    return result;
}
