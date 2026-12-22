import { readWidths, type LayoutWidths } from "./columns.js";
import { defaults, facets, orders, type Filters } from "./report.js";
import type { ProjectOrder } from "./groups.js";

export const storageKey = "jira-timeline.preferences.v1";
export interface Preferences {
    widths: LayoutWidths;
    filters: Filters;
    board: boolean;
    hideInactive: boolean;
    mergeTypes: boolean;
    mergeInsightTypes?: boolean;
    fit: boolean;
    center: boolean;
    projects: boolean;
    projectOrder: ProjectOrder;
    projectDescending: boolean;
}

/** Период и открытая задача всегда принадлежат только текущей вкладке. */
export function preferences(raw: string | null): Preferences {
    const p: Preferences = { filters: defaults(), board: true, fit: false, center: false, hideInactive: false,
        mergeTypes: false, projects: false, projectOrder: "spent", projectDescending: true, widths: readWidths() };
    if (!raw) return p;
    let data: Partial<Preferences>;
    try { data = JSON.parse(raw); } catch { return p; }
    if (!data || typeof data !== "object") return p;
    p.widths = readWidths(data.widths);
    if (typeof data.mergeInsightTypes === "boolean") p.mergeInsightTypes = data.mergeInsightTypes;
    for (const key of ["board", "fit", "center", "projects", "projectDescending", "hideInactive", "mergeTypes"] as const) {
        if (typeof data[key] === "boolean") p[key] = data[key];
    }
    if (data.projectOrder && ["spent", "key", "name", "issues", "authors"].includes(data.projectOrder)) {
        p.projectOrder = data.projectOrder;
    }
    const f = data.filters;
    if (!f) return p;
    if (f.mode === "done") p.filters.mode = f.mode;
    if (orders.includes(f.order)) p.filters.order = f.order;
    if (typeof f.descending === "boolean") p.filters.descending = f.descending;
    if (typeof f.text === "string") p.filters.text = f.text;
    for (const key of facets) {
        const value = f.values?.[key];
        if (typeof value === "string" && value) p.filters.values[key] = value;
    }
    for (const key of ["min", "max"] as const) {
        const value = f[key];
        if (typeof value === "number" && Number.isFinite(value) && value >= 0) p.filters[key] = value;
    }
    return p;
}
