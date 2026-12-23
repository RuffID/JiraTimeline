import { addProjectIcon, addTypeIcon, statusTone } from "./identity.js";
import type { ProjectGroup } from "../state/groups.js";
import { dateLabel, hours, node } from "../shared/dom.js";
import { position, ticks, type Period, type Tick } from "../state/range.js";
import { buckets, total, type Row } from "../state/report.js";
import { issueEnd, statusIntervals, type StatusInterval } from "../state/statusHistory.js";

function place(item: HTMLElement, range: Period, from: number, to?: number) {
    const start = position(range, from);
    item.style.left = start + "%";
    if (to !== undefined) item.style.width = position(range, to) - start + "%";
}

function scale(range: Period, parts: Tick[]) {
    const band = node("div", "axis");
    const now = Date.now();
    for (const tick of parts) {
        const cell = node("span", "tick", tick.label);
        cell.classList.toggle("weekend", tick.weekend);
        cell.classList.toggle("today", now >= tick.start && now < tick.end);
        cell.title = tick.title;
        place(cell, range, tick.start, tick.end);
        band.append(cell);
    }
    return band;
}

const moment = new Intl.DateTimeFormat("ru-RU", {
    day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit"
});

function intervalTitle(part: StatusInterval) {
    const name = part.status?.name || (part.status?.id ? "Статус " + part.status.id : "Статус неизвестен");
    const elapsed = part.to - part.from;
    const seconds = Math.floor(elapsed / 1000);
    const duration = [seconds && hours(seconds), elapsed % 1000 && elapsed % 1000 + " мс"].filter(Boolean).join(" ");
    return name + " · " + moment.format(part.from) + " → " + moment.format(part.to) + " · " + duration;
}

function paintHistory(bar: HTMLElement, parts: StatusInterval[]) {
    const titles = parts.map(intervalTitle);
    const slices: HTMLElement[] = [];
    for (const [index, part] of parts.entries()) {
        const slice = node("span", "status-slice");
        statusTone(slice, part.status?.color);
        slice.title = titles[index];
        slices.push(slice);
        slice.style.left = part.left + "%";
        slice.style.width = part.width + "%";
        bar.append(slice);
        const next = parts[index + 1];
        if (next && next.status?.color !== part.status?.color) {
            const blend = node("span", "status-blend");
            statusTone(blend, next.status?.color);
            // С каждой стороны переход занимает максимум пятую часть меньшего интервала.
            blend.style.width = "min(10px, " + 40 * Math.min(1, next.width / part.width) + "%)";
            slice.append(blend);
        }
    }
    if (parts.length < 2) return;
    // У слишком узких для наведения участков сохраняем точную ширину и дублируем даты у соседей.
    bar.onpointerenter = () => {
        const pixels = bar.getBoundingClientRect().width / 100;
        const short = parts.map(part => part.width * pixels < 2);
        for (const [index, slice] of slices.entries()) {
            if (short[index]) {
                slice.title = titles[index];
                continue;
            }
            let first = index;
            let last = index;
            while (short[first - 1]) first--;
            while (short[last + 1]) last++;
            slice.title = titles.slice(first, last + 1).join("\n");
        }
    };
}

function track(row: Row, range: Period, parts: Tick[], lines: HTMLElement, values: number[], peak: number, snapshot: number): HTMLElement {
    const lane = node("div", "lane");
    lane.append(lines.cloneNode(true));
    const from = Date.parse(row.issue.created);
    const to = issueEnd(row.issue, snapshot);
    if (to >= range.start && from < range.end) {
        const bar = node("span", "interval");
        paintHistory(bar, statusIntervals(row.issue, range, to));
        bar.classList.toggle("past", from < range.start);
        bar.classList.toggle("future", !row.issue.resolved || to >= range.end);
        place(bar, range, from, to);
        lane.append(bar);
        if (row.issue.resolved && to < range.end) {
            const end = node("span", "finish");
            end.title = (row.issue.byStatus ? "Переход в «Готово» " : "Решение ") + dateLabel(row.issue.resolved);
            place(end, range, to);
            end.classList.toggle("reverse", position(range, to) > 95);
            lane.append(end);
        }
    }

    // У всех видимых задач одна шкала высот, включая длинные периоды с крупными суммами.
    values.forEach((value, i) => {
        if (!value) return;
        const tick = parts[i];
        const marker = node("span", "logged");
        marker.title = tick.title + " · " + hours(value);
        marker.style.setProperty("--bar-height", 4 + 20 * Math.sqrt(value / peak) + "px");
        place(marker, range, (tick.start + tick.end) / 2);
        lane.append(marker);
    });
    return lane;
}

function projectTrack(key: string, values: number[], range: Period, parts: Tick[], lines: HTMLElement, peak: number) {
    const lane = node("div", "lane");
    lane.append(lines.cloneNode(true));
    values.forEach((value, i) => {
        if (!value) return;
        const tick = parts[i];
        const cell = node("span", "heat");
        cell.title = key + " · " + tick.title + " · " + hours(value);
        cell.style.setProperty("--intensity", String(0.18 + 0.82 * Math.sqrt(value / peak)));
        place(cell, range, tick.start, tick.end);
        lane.append(cell);
    });
    return lane;
}

export function timeline(rows: Row[], range: Period, groups?: ProjectGroup[], snapshot = range.end): HTMLElement {
    const parts = ticks(range);
    const board = node("div", "board");
    const width = parts.length <= 14 ? 82 : 42;
    board.style.setProperty("--axis-min", parts.length * width + "px");
    const header = node("div", "board-row board-head");
    const title = node("span", "pin", groups ? "Проект" : "Задача");
    title.dataset.column = groups ? "name" : "summary";
    const spent = node("span", "amount", "Списано");
    spent.dataset.column = "spent";
    header.append(title, scale(range, parts), spent);
    board.append(header);

    const lines = node("div", "grid-lines");
    for (const tick of parts) {
        const line = node("span", tick.weekend ? "tick weekend" : "tick");
        place(line, range, tick.start, tick.end);
        lines.append(line);
    }

    if (groups) {
        const cells = groups.map(group => buckets(group.logs, parts));
        const peak = Math.max(1, ...cells.flat());
        for (const [index, group] of groups.entries()) {
            const item = node("button", "board-row board-item");
            item.dataset.drill = group.key;
            const title = node("span", "pin");
            title.title = group.name + " · задач " + group.issues;
            const key = node("span", "ticket project-label", group.key);
            addProjectIcon(key, group.key, group.name);
            title.append(key, node("span", "truncate", group.name));
            item.append(title, projectTrack(group.key, cells[index], range, parts, lines, peak),
                node("span", "amount", hours(group.spent)));
            board.append(item);
        }
        return board;
    }
    const amounts = rows.map(row => buckets(row.logs, parts));
    const peak = Math.max(3600, ...amounts.flat());
    for (const [index, row] of rows.entries()) {
        const task = row.issue;
        const item = node("button", "board-row board-item");
        item.dataset.key = task.key;
        const title = node("span", "pin");
        title.title = task.key + " · " + task.summary;
        const key = node("span", "ticket type-label", task.key);
        addTypeIcon(key, task.typeId, task.type);
        title.append(key, node("span", "truncate", task.summary));
        const amount = node("span", "amount", hours(row.spent));
        amount.title = "За всё время · " + hours(total(task.entries));
        item.append(title, track(row, range, parts, lines, amounts[index], peak, snapshot), amount);
        board.append(item);
    }
    return board;
}
