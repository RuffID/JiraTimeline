export const limits = {
    boardTasks: { summary: 132, spent: 104 },
    boardProjects: { name: 132, spent: 104 },
    tableTasks: { key: 98, summary: 160, spent: 126 },
    tableProjects: { key: 98, name: 140, spent: 126, issues: 112, authors: 112 }
};
export type Layout = keyof typeof limits;
export type Widths = Record<string, number>;
export type LayoutWidths = Record<Layout, Widths>;

export function layoutKey(board: boolean, projects: boolean): Layout {
    if (board) return projects ? "boardProjects" : "boardTasks";
    return projects ? "tableProjects" : "tableTasks";
}

export function columnWidth(width: number, min: number) {
    return Math.max(min, Math.min(2400, Math.round(width)));
}

export function readWidths(raw?: Partial<LayoutWidths>): LayoutWidths {
    const result: LayoutWidths = { boardTasks: {}, boardProjects: {}, tableTasks: {}, tableProjects: {} };
    for (const layout of Object.keys(result) as Layout[]) {
        for (const [field, min] of Object.entries(limits[layout])) {
            const width = raw?.[layout]?.[field];
            if (typeof width === "number" && Number.isFinite(width) && width > 0) {
                result[layout][field] = columnWidth(width, min);
            }
        }
    }
    return result;
}
