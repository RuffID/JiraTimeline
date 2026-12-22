import { node } from "../shared/dom.js";
import { motion, play, stopFrames } from "../shared/motion.js";

type Positions = Map<string, { row: HTMLElement; top: number }>;

function positions(grid: Element) {
    const rows: Positions = new Map();
    for (const row of grid.querySelectorAll<HTMLElement>("[data-key], [data-drill]")) {
        const key = row.dataset.key ?? row.dataset.drill!;
        rows.set(key, { row, top: row.getBoundingClientRect().top });
    }
    return rows;
}

/** Сохраняем видимые позиции до замены DOM, включая незаконченные сдвиги. */
export function captureReport(pane: HTMLElement, layout: string, charts: boolean) {
    const previous = pane.firstElementChild as HTMLElement | null;
    if (previous) stopFrames(previous);
    // При загрузке периода старые строки уже скрыты. Не возвращаем их в кадр после ответа.
    const old = pane.closest("[data-app]")?.classList.contains("loading-period") ? null : previous;
    const same = old?.dataset.presentation === layout;
    const flip = same && !charts && motion() === "full";
    const before: Positions = flip ? positions(old) : new Map();
    const scrollTop = pane.scrollTop;
    const scrollLeft = pane.scrollLeft;

    function finish() {
        const grid = pane.firstElementChild as HTMLElement;
        grid.dataset.presentation = layout;
        if (motion() === "off") return;
        const after: Positions = flip ? positions(grid) : new Map();
        const swap = !same || old?.tagName !== grid.tagName;
        if (swap) {
            grid.classList.add("enter-board");
            play(grid, [{ opacity: 0, scale: ".987" }, { opacity: 1, scale: "1" }], 230);
        }
        let removed = false;
        for (const [key, { row }] of before) {
            if (after.has(key)) continue;
            row.classList.add("leaving-row");
            removed = true;
        }
        for (const [key, { row, top }] of after) {
            const previous = before.get(key);
            const offset = previous ? previous.top - top : 9;
            if (!offset) continue;
            play(row, [
                { opacity: previous ? 1 : 0, transform: "translateY(" + offset + "px)" },
                { opacity: 1, transform: "none" }
            ], 250);
        }
        if (!old || !(swap || removed)) return;
        const layer = node("div", "departing");
        layer.inert = true;
        layer.setAttribute("aria-hidden", "true");
        layer.classList.toggle("rows-only", !swap);
        layer.append(old);
        pane.append(layer);
        layer.scrollTop = scrollTop;
        layer.scrollLeft = scrollLeft;
        play(layer, [{ opacity: 1 }, { opacity: 0, scale: swap ? ".98" : "1" }], 155, () => layer.remove());
    }
    return { previous: same ? old : undefined, finish };
}
