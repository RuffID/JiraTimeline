import type { ChartSeries, Trend } from "../state/charts.js";
import { hours, node } from "../shared/dom.js";
import { motion, tween } from "../shared/motion.js";

interface Slice { size: number; color: string }
type Slices = Map<string, Slice>;
interface Geometry {
    bars: Map<number, Slices>;
    line: Map<number, number>;
    ring: Slices;
    total: number;
}

// Храним геометрию последнего кадра, а не ссылки на элементы прежнего графика.
const geometry = new WeakMap<HTMLElement, Geometry>();

function interpolate(from: number, to: number, t: number) {
    return t === 1 ? to : from + (to - from) * t;
}

function arcPoint(fraction: number) {
    const angle = fraction * 2 * Math.PI;
    return (50 + 43 * Math.sin(angle)) + " " + (50 - 43 * Math.cos(angle));
}

function arc(start: number, end: number) {
    if (end <= start) return "";
    // Совпадающие концы одной SVG-дуги не рисуют полную окружность.
    if (end - start >= 1) return "M50 7 A43 43 0 0 1 50 93 A43 43 0 0 1 50 7";
    return "M" + arcPoint(start) + " A43 43 0 " + (end - start > .5 ? 1 : 0) + " 1 " + arcPoint(end);
}

/** Убывающие доли остаются между соседями, пока не сократятся до нуля. */
function order(previous: Slices | undefined, next: Slices) {
    if (!previous) return [...next.keys()];
    const before = new Map<string, string[]>();
    let removed: string[] = [];
    for (const key of previous.keys()) {
        if (!next.has(key)) removed.push(key);
        else if (removed.length) {
            before.set(key, removed);
            removed = [];
        }
    }
    const keys = [...next.keys()].flatMap(key => (before.get(key) ?? []).concat(key));
    return keys.concat(removed);
}

export class ChartMotion {
    private readonly previous?: Geometry;
    private readonly current: Geometry = { bars: new Map(), line: new Map(), ring: new Map(), total: 0 };
    private readonly steps: ((t: number) => void)[] = [];

    constructor(private readonly chart: HTMLElement, previous?: HTMLElement) {
        this.previous = previous && motion() === "full" ? geometry.get(previous) : undefined;
        geometry.set(chart, this.current);
    }

    start() {
        tween(this.chart, this.previous ? 340 : 640, (t, elapsed) => {
            const progress = this.previous ? t : elapsed * elapsed * (3 - 2 * elapsed);
            for (const step of this.steps) step(progress);
        });
    }

    ring(svg: SVGSVGElement, sectors: SVGPathElement[], series: ChartSeries[], spent: number, label: HTMLElement) {
        const before = this.previous?.ring;
        const next: Slices = new Map();
        const paths = new Map<string, SVGPathElement>();
        series.forEach((item, index) => {
            paths.set(item.key, sectors[index]);
            next.set(item.key, { size: item.spent / spent, color: sectors[index].getAttribute("stroke")! });
        });
        const arcs = order(before, next).map(key => {
            const old = before?.get(key);
            const target = next.get(key);
            const path = paths.get(key) ?? document.createElementNS("http://www.w3.org/2000/svg", "path");
            if (!target) {
                path.style.pointerEvents = "none";
                path.setAttribute("stroke", old!.color);
                svg.append(path);
            }
            const slice = { size: 0, color: (target ?? old!).color };
            this.current.ring.set(key, slice);
            return { key, path, slice, from: old?.size ?? 0, to: target?.size ?? 0 };
        });
        this.steps.push(t => {
            let start = 0;
            for (const { key, path, slice, from, to } of arcs) {
                slice.size = interpolate(from, to, t);
                path.setAttribute("d", arc(start, start + slice.size));
                start += slice.size;
                if (t === 1 && !to) {
                    path.remove();
                    this.current.ring.delete(key);
                }
            }
            this.current.total = interpolate(this.previous?.total ?? 0, spent, t);
            label.textContent = hours(Math.round(this.current.total));
        });
    }

    stack(stack: HTMLElement, trend: Trend, index: number, maximum: number, series: ChartSeries[], color: (i: number) => string) {
        const date = trend.parts[index].start;
        const before = this.previous?.bars.get(date);
        const next = new Map<string, Slice & { seconds: number }>();
        series.forEach((item, i) => {
            const value = item.values[index];
            if (value) next.set(item.key, { size: value * 100 / maximum, color: color(i), seconds: value });
        });
        const current: Slices = new Map();
        this.current.bars.set(date, current);
        const bars = order(before, next).map(key => {
            const old = before?.get(key);
            const target = next.get(key);
            const bar = node("span");
            const slice = { size: 0, color: (target ?? old!).color };
            current.set(key, slice);
            bar.style.background = slice.color;
            if (target) bar.title = key + " · " + hours(target.seconds);
            stack.append(bar);
            return { key, bar, slice, from: old?.size ?? 0, to: target?.size ?? 0 };
        });
        const delay = this.previous ? 0 : .45 * index / trend.parts.length;
        this.steps.push(t => {
            const progress = Math.max(0, (t - delay) / (1 - delay));
            for (const { key, bar, slice, from, to } of bars) {
                slice.size = interpolate(from, to, progress);
                bar.style.height = slice.size + "%";
                if (t === 1 && !to) {
                    bar.remove();
                    current.delete(key);
                }
            }
        });
    }

    line(plot: HTMLElement, trend: Trend, maximum: number, dots: HTMLElement[]) {
        const { values, parts } = trend;
        const area = node("div", "chart-area");
        const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
        svg.setAttribute("viewBox", "0 0 100 100");
        svg.setAttribute("preserveAspectRatio", "none");
        svg.setAttribute("aria-hidden", "true");
        const line = document.createElementNS("http://www.w3.org/2000/svg", "polyline");
        line.setAttribute("vector-effect", "non-scaling-stroke");
        svg.append(line);
        plot.append(area, svg);
        const points = values.map((value, i) => ({
            x: (i + .5) * 100 / values.length, date: parts[i].start, to: value * 100 / maximum,
            from: this.previous?.line.get(parts[i].start) ?? 0
        }));
        this.steps.push(t => {
            const reveal = this.previous ? 1 : Math.min(1, t * 1.15);
            svg.style.clipPath = reveal < 1 ? "inset(-5px " + (100 - reveal * 100) + "% -5px 0)" : "";
            area.style.opacity = String(this.previous ? 1 : Math.max(0, (t - .55) / .45));
            const coords: string[] = [];
            const outline: string[] = [];
            points.forEach(({ date, from, to, x }, i) => {
                const height = this.previous ? interpolate(from, to, t) : to;
                this.current.line.set(date, height);
                dots[i].style.bottom = height + "%";
                dots[i].style.opacity = x <= reveal * 100 ? "1" : "0";
                coords.push(x + "," + (100 - height));
                outline.push(x + "% " + (100 - height) + "%");
            });
            line.setAttribute("points", coords.join(" "));
            area.style.clipPath = "polygon(" + [points[0].x + "% 100%", ...outline, points.at(-1)!.x + "% 100%"].join(",") + ")";
        });
    }
}
