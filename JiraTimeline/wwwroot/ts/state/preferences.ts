import { readWidths, type LayoutWidths } from "./columns.js";
import { defaults, facets, filterValue, orders, type Filters } from "./report.js";
import type { ProjectOrder } from "./groups.js";

export const storageKey = "jira-timeline.preferences.v1";
export type ReportView = "board" | "table" | "charts";
export type ChartType = "bars" | "line" | "ring";
export const themes = ["classic", "midnight", "aurora", "blueprint", "mesh", "graphite", "porcelain", "sage"] as const;
export type Theme = typeof themes[number];
export const motionLevels = ["off", "moderate", "full"] as const;
export type MotionLevel = typeof motionLevels[number];

export function isView(value: unknown): value is ReportView {
    return value === "board" || value === "table" || value === "charts";
}

export function isChart(value: unknown): value is ChartType {
    return value === "bars" || value === "line" || value === "ring";
}

export interface Preferences {
    widths: LayoutWidths;
    filters: Filters;
    view: ReportView;
    chart: ChartType;
    theme: Theme;
    motion: MotionLevel;
    hideInactive: boolean;
    mergeTypes: boolean;
    mergeStatuses: boolean;
    mergeInsightTypes?: boolean;
    fit: boolean;
    center: boolean;
    projects: boolean;
    projectOrder: ProjectOrder;
    projectDescending: boolean;
}

export function loadPreferences(): Preferences {
    let raw: string | null;
    try { raw = localStorage.getItem(storageKey); }
    catch { return preferences(null); }
    return preferences(raw);
}

/** Период и открытая задача всегда принадлежат только текущей вкладке. */
export function preferences(raw: string | null): Preferences {
    const p: Preferences = { filters: defaults(), view: "board", chart: "bars", theme: "classic", motion: "full",
        fit: false, center: false, hideInactive: false,
        mergeTypes: true, mergeStatuses: true, projects: false, projectOrder: "spent", projectDescending: true, widths: readWidths() };
    if (!raw) return p;
    let data: Partial<Preferences> & { board?: boolean };
    try { data = JSON.parse(raw); } catch { return p; }
    if (!data || typeof data !== "object") return p;
    p.widths = readWidths(data.widths);
    if (isView(data.view)) p.view = data.view;
    else if (data.board === false) p.view = "table";
    if (isChart(data.chart)) p.chart = data.chart;
    if (data.theme && themes.includes(data.theme)) p.theme = data.theme;
    if (data.motion && motionLevels.includes(data.motion)) p.motion = data.motion;
    if (typeof data.mergeInsightTypes === "boolean") p.mergeInsightTypes = data.mergeInsightTypes;
    for (const key of ["fit", "center", "projects", "projectDescending", "hideInactive", "mergeTypes", "mergeStatuses"] as const) {
        if (typeof data[key] === "boolean") p[key] = data[key];
    }
    if (data.projectOrder && ["spent", "key", "name", "issues", "authors"].includes(data.projectOrder)) {
        p.projectOrder = data.projectOrder;
    }
    const f = data.filters;
    if (!f) return p;
    if (f.mode === "work" || f.mode === "done" || f.mode === "created" || f.mode === "all") p.filters.mode = f.mode;
    if (orders.includes(f.order)) p.filters.order = f.order;
    if (typeof f.descending === "boolean") p.filters.descending = f.descending;
    if (typeof f.text === "string") p.filters.text = f.text;
    for (const key of facets) {
        const value = f.values?.[key];
        if (Array.isArray(value)) {
            const selected = filterValue(value.filter(item => typeof item === "string"));
            if (selected) p.filters.values[key] = selected;
            continue;
        }
        if (typeof value !== "string" || !value) continue;
        // До появления переключателя выбранный тип ограничивал выборку одним вариантом.
        if (key === "type" && data.mergeTypes === undefined && (value.startsWith("id:") || value.startsWith("name:"))) {
            p.mergeTypes = false;
        }
        // Прежняя версия сохраняла название и выбирала все статусы с таким именем.
        if (key === "status" && data.mergeStatuses === undefined) {
            p.filters.values.status = "group:" + value;
        } else p.filters.values[key] = value;
    }
    for (const key of ["min", "max"] as const) {
        const value = f[key];
        if (typeof value === "number" && Number.isFinite(value) && value >= 0) p.filters[key] = value;
    }
    return p;
}
