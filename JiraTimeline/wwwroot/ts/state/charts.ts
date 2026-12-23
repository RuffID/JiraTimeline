import type { ProjectGroup } from "./groups.js";
import type { Tick } from "./range.js";
import { buckets, type Row } from "./report.js";

export interface Trend {
    parts: Tick[];
    values: number[];
    spent: number;
}

export interface ChartSeries {
    key: string;
    name: string;
    issueType: { id: string | null; name: string } | null;
    spent: number;
    values: number[];
}

export function chartSeries(trend: Trend, rows: Row[], groups: ProjectGroup[] | undefined, stacked: boolean): ChartSeries[] {
    const items = (groups ?? rows).filter(item => item.spent > 0).sort((a, b) => b.spent - a.spent);
    return items.map(item => ({
        key: "issue" in item ? item.issue.key : item.key,
        name: "issue" in item ? item.issue.summary : item.name,
        issueType: "issue" in item ? { id: item.issue.typeId, name: item.issue.type } : null,
        spent: item.spent,
        values: stacked ? buckets(item.logs, trend.parts) : []
    }));
}

/** Четыре равных интервала с целым шагом в секундах, минутах или часах. */
export function chartStep(peak: number): number {
    const steps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 14400, 21600];
    return steps.find(step => step * 4 >= peak) ?? Math.ceil(peak / (4 * 36000)) * 36000;
}
