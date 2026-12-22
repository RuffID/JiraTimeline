import { node } from "../shared/dom.js";
import { columnWidth, limits, type Layout, type Widths } from "../state/columns.js";

/** Захват указателя сохраняет перетаскивание за пределами узкого разделителя. */
function handle(cell: HTMLElement, min: number, reverse: boolean, apply: (width: number) => void, save: () => void) {
    const grip = node("span", reverse ? "column-grip leading" : "column-grip");
    grip.tabIndex = 0;
    grip.setAttribute("role", "separator");
    grip.setAttribute("aria-orientation", "vertical");
    grip.setAttribute("aria-label", "Ширина колонки «" + cell.textContent + "»");
    grip.setAttribute("aria-valuemin", String(min));
    grip.setAttribute("aria-valuemax", "2400");
    grip.title = "Изменить ширину · потяните или используйте стрелки";
    const size = () => cell.getBoundingClientRect().width;
    grip.setAttribute("aria-valuenow", String(Math.round(size())));
    const direction = reverse ? -1 : 1;
    function resize(raw: number) {
        const width = columnWidth(raw, min);
        apply(width);
        grip.setAttribute("aria-valuenow", String(width));
    }
    grip.onkeydown = event => {
        if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
        event.preventDefault();
        resize(size() + direction * (event.key === "ArrowRight" ? 10 : -10));
        save();
    };
    grip.onpointerdown = event => {
        if (!event.isPrimary || event.button !== 0) return;
        event.preventDefault();
        grip.setPointerCapture(event.pointerId);
        grip.classList.add("dragging");
        const start = size();
        grip.onpointermove = move => {
            if (move.pointerId === event.pointerId) resize(start + direction * (move.clientX - event.clientX));
        };
        grip.onlostpointercapture = () => {
            grip.onpointermove = null;
            grip.classList.remove("dragging");
            save();
        };
    };
    cell.append(grip);
}

/** Измеряем нативную раскладку до фиксации ширин. Соседние столбцы при перетаскивании не сдвигают границу обратно. */
export function resizeColumns(grid: HTMLElement, layout: Layout, widths: Widths, save: () => void) {
    const minimum: Widths = limits[layout];
    const headers = Array.from(grid.querySelectorAll<HTMLElement>("[data-column]"));
    const table = grid instanceof HTMLTableElement;
    const sizes = headers.map(cell => cell.getBoundingClientRect().width);
    function paint() {
        if (table) {
            grid.classList.add("fixed-columns");
            grid.style.setProperty("--key-width", sizes[0] + "px");
            grid.style.width = "max(100%, " + sizes.reduce((sum, width) => sum + width, 0) + "px)";
        }
    }
    function set(cell: HTMLElement, index: number, width: number) {
        sizes[index] = width;
        // У последней колонки таблицы ширина auto. Ей достаётся остаток без изменения сохранённого размера.
        if (table) {
            if (index !== headers.length - 1) cell.style.width = width + "px";
        } else grid.style.setProperty(cell.dataset.column === "spent" ? "--sum-width" : "--name-width", width + "px");
    }
    for (const [index, cell] of headers.entries()) {
        const field = cell.dataset.column!;
        if (table || widths[field]) set(cell, index, widths[field] ?? Math.max(minimum[field] ?? 0, sizes[index]));
    }
    paint();
    for (const [index, cell] of headers.entries()) {
        const field = cell.dataset.column!;
        if (!minimum[field]) continue;
        const rightPinned = !table && field === "spent" && getComputedStyle(cell).position === "sticky"
            && grid.clientWidth >= grid.parentElement!.clientWidth;
        handle(cell, minimum[field], rightPinned, width => {
            widths[field] = width;
            set(cell, index, width);
            paint();
        }, save);
    }
}
