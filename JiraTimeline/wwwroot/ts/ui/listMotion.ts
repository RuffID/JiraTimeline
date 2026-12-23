import { node } from "../shared/dom.js";
import { motion, play, tween } from "../shared/motion.js";

/** Учитываем переносы строк, не копируем ссылки, изображения и обработчики в слой анимации. */
function paintText(row: HTMLElement, ctx: CanvasRenderingContext2D, left: number, top: number) {
    const walker = document.createTreeWalker(row, NodeFilter.SHOW_TEXT);
    const range = document.createRange();
    for (let text = walker.nextNode(); text; text = walker.nextNode()) {
        const value = text.textContent;
        if (!value?.trim() || !text.parentElement) continue;
        const style = getComputedStyle(text.parentElement);
        ctx.font = style.fontWeight + " " + style.fontSize + " " + style.fontFamily;
        ctx.fillStyle = style.color;
        ctx.textBaseline = "middle";
        range.selectNodeContents(text);
        const lines = Array.from(range.getClientRects());
        const width = lines.reduce((sum, line) => sum + line.width, 0);
        if (!width) continue;
        let used = 0;
        let offset = 0;
        for (const line of lines) {
            used += line.width;
            const end = Math.round(used * value.length / width);
            if (line.bottom > top && line.top < top + ctx.canvas.height && line.width > 0) {
                ctx.fillText(value.slice(offset, end), line.left - left, line.top - top + line.height / 2, line.width);
            }
            offset = end;
        }
    }
}

/** Один ограниченный видимой областью холст на группу удалений, внутри модального окна. */
function scatter(rows: HTMLElement[], viewport: HTMLElement, dialog: HTMLDialogElement) {
    if (!rows.length || motion() === "off" || !dialog.open) return;
    const clip = viewport.getBoundingClientRect();
    const visible = rows.filter(row => {
        const rect = row.getBoundingClientRect();
        return rect.bottom > clip.top && rect.top < clip.bottom;
    });
    if (!visible.length || !clip.width || !clip.height) return;
    const layer = node("canvas");
    layer.width = Math.ceil(clip.width);
    layer.height = Math.ceil(clip.height);
    const ctx = layer.getContext("2d");
    if (!ctx) return;
    for (const row of visible) paintText(row, ctx, clip.left, clip.top);
    layer.setAttribute("aria-hidden", "true");
    // После удаления строки центрированный dialog может поменять высоту и положение.
    Object.assign(layer.style, { position: "fixed", pointerEvents: "none", zIndex: "3",
        left: clip.left + "px", top: clip.top + "px" });
    dialog.append(layer);
    const clear = () => layer.remove();
    if (motion() === "moderate") {
        play(layer, [{ opacity: .8 }, { opacity: 0, transform: "translateY(-5px)" }], 160, clear);
        return;
    }
    const { width, height } = layer;
    const pixels = ctx.getImageData(0, 0, width, height).data;
    const points: { x: number; y: number; color: string; delay: number; dx: number; dy: number; size: number }[] = [];
    const step = Math.max(2, Math.ceil(Math.sqrt(width * height / 85000)));
    for (let y = 0; y < height; y += step) {
        for (let x = 0; x < width; x += step) {
            const i = (y * width + x) * 4;
            if (pixels[i + 3] < 48) continue;
            points.push({ x, y, color: `rgb(${pixels[i]} ${pixels[i + 1]} ${pixels[i + 2]})`,
                delay: .23 * x / width + .12 * Math.random(), dx: 12 + Math.random() * 58,
                dy: -6 - Math.random() * 32, size: 1 + Math.random() * 2 });
        }
    }
    const stride = Math.max(1, Math.ceil(points.length / 3600));
    tween(layer, 410, (_, elapsed) => {
        if (elapsed === 1 || !dialog.open) return clear();
        ctx.clearRect(0, 0, width, height);
        for (let i = 0; i < points.length; i += stride) {
            const p = points[i];
            const t = Math.max(0, (elapsed - p.delay) / (1 - p.delay));
            const size = p.size * (1 - t * .75);
            ctx.globalAlpha = (1 - t) ** 1.5;
            ctx.fillStyle = p.color;
            ctx.fillRect(p.x + p.dx * t * t, p.y + p.dy * t, size, size);
        }
    });
}

/** Обновляет только изменённые строки. Перемещения измеряются до и после синхронного изменения DOM. */
export function liveList<T extends { id: string }>(body: HTMLElement, viewport: HTMLElement, dialog: HTMLDialogElement,
    create: (item: T) => HTMLElement, update: (element: HTMLElement, item: T, previous: T) => boolean) {
    const rows = new Map<string, { element: HTMLElement; item: T }>();
    return (items: T[], live: boolean, removed?: ReadonlySet<string>) => {
        const animate = live && motion() !== "off";
        const scroll = viewport.scrollTop;
        const left = viewport.scrollLeft;
        const before = new Map<string, number>();
        const wanted = new Set(items.map(item => item.id));
        const outgoing: HTMLElement[] = [];
        for (const [id, row] of rows) {
            if (animate && wanted.has(id)) before.set(id, row.element.getBoundingClientRect().top);
            if (animate && !wanted.has(id) && (!removed || removed.has(id))) outgoing.push(row.element);
        }
        scatter(outgoing, viewport, dialog);
        for (const [id, row] of rows) {
            if (wanted.has(id)) continue;
            row.element.remove();
            rows.delete(id);
        }
        const edited = new Set<string>();
        items.forEach((item, index) => {
            const prior = rows.get(item.id);
            const element = prior?.element ?? create(item);
            if (prior && update(element, item, prior.item)) edited.add(item.id);
            rows.set(item.id, { element, item });
            const current = body.children[index];
            if (element !== current) body.insertBefore(element, current ?? null);
        });
        viewport.scrollTop = live ? scroll : 0;
        viewport.scrollLeft = live ? left : 0;
        if (!animate) return;
        const changes = items.map(({ id }) => {
            const element = rows.get(id)!.element;
            const top = before.get(id);
            return { element, added: top === undefined, edited: edited.has(id),
                dy: top === undefined ? -7 : top - element.getBoundingClientRect().top };
        });
        for (const { element, added, edited, dy } of changes) {
            if (!added && !edited && Math.abs(dy) < .5) continue;
            const glow = added || edited ? "var(--jt-tint)" : "transparent";
            play(element, [
                { opacity: added ? 0 : 1, transform: `translateY(${dy}px)`, backgroundColor: glow },
                { opacity: 1, transform: "none", backgroundColor: "transparent" }
            ], added || edited ? 380 : 270);
        }
    };
}
