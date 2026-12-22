import { hours, node } from "../shared/dom.js";
import { chartSeries, chartStep, type ChartSeries, type Trend } from "../state/charts.js";
import type { ProjectGroup } from "../state/groups.js";
import type { ChartType } from "../state/preferences.js";
import type { Row } from "../state/report.js";

const percent = new Intl.NumberFormat("ru-RU", { style: "percent", maximumFractionDigits: 1 });

function color(index: number) {
    if (index < 6) return "var(--series-" + index + ")";
    // Золотой угол разносит соседние секторы по цветовому кругу.
    return "hsl(" + Math.round(index * 137.508 % 360) + " 64% " + (index % 2 ? 46 : 57) + "%)";
}

function shareLabel(share: number) {
    return share < .001 ? "< 0,1 %" : percent.format(share);
}

function breakdown(series: ChartSeries[], spent: number, projects: boolean) {
    const list = node("div", "chart-list");
    const heading = node("h3", "", projects ? "По проектам" : "По задачам");
    heading.append(node("span", "chart-count", String(series.length)));
    const scroll = node("div", "chart-rows");
    const rows = series.map((item, index) => {
        const row = node("button", "chart-item");
        row.dataset.series = String(index);
        if (projects) row.dataset.drill = item.key;
        else row.dataset.key = item.key;
        const label = node("span", "chart-name truncate");
        label.append(node("strong", "", item.key));
        if (item.name !== item.key) label.append(" " + item.name);
        row.title = label.textContent;
        const share = item.spent / spent;
        row.style.setProperty("--series", color(index));
        row.style.setProperty("--share", share * 100 + "%");
        row.append(label, node("strong", "chart-spent", hours(item.spent)),
            node("span", "chart-share", shareLabel(share)));
        scroll.append(row);
        return row;
    });
    list.append(heading, scroll);
    return { list, rows, scroll };
}

function arcPoint(fraction: number) {
    const angle = fraction * 2 * Math.PI;
    return (50 + 43 * Math.sin(angle)) + " " + (50 - 43 * Math.cos(angle));
}

function ring(series: ChartSeries[], spent: number, legend: ReturnType<typeof breakdown>) {
    const body = node("div", "chart-ring-wrap");
    const circle = node("div", "chart-ring");
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("viewBox", "0 0 100 100");
    svg.setAttribute("aria-hidden", "true");
    let sum = 0;
    const sectors = series.map((item, index) => {
        const start = sum / spent;
        sum += item.spent;
        const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
        // Совпадающие концы одной SVG-дуги не рисуют полную окружность.
        const arc = series.length === 1 ? "M50 7 A43 43 0 0 1 50 93 A43 43 0 0 1 50 7"
            : "M" + arcPoint(start) + " A43 43 0 " + (item.spent > spent / 2 ? 1 : 0) + " 1 " + arcPoint(sum / spent);
        path.setAttribute("d", arc);
        path.setAttribute("stroke", color(index));
        Object.assign(path.dataset, legend.rows[index].dataset);
        svg.append(path);
        return path;
    });
    const center = node("div", "chart-total");
    const total = [node("span", "muted", "Всего списано"), node("strong", "", hours(spent))];
    center.append(...total);
    circle.append(svg, center);
    body.append(circle);

    let active = -1;
    function highlight(target: EventTarget | null, reveal = false) {
        const element = target instanceof Element ? target.closest<HTMLElement | SVGPathElement>("[data-series]") : null;
        const index = element ? Number(element.dataset.series) : -1;
        if (index === active) return;
        sectors[active]?.classList.remove("selected");
        legend.rows[active]?.classList.remove("selected");
        active = index;
        circle.classList.toggle("inspecting", active >= 0);
        if (active < 0) {
            center.replaceChildren(...total);
            return;
        }
        const item = series[index];
        const row = legend.rows[index];
        sectors[index].classList.add("selected");
        row.classList.add("selected");
        const key = node("span", "chart-ring-key truncate", item.key);
        key.style.setProperty("--series", color(index));
        center.replaceChildren(key);
        if (item.name !== item.key) center.append(node("span", "chart-ring-name muted", item.name));
        center.append(node("strong", "", hours(item.spent)), node("span", "chart-percent", shareLabel(item.spent / spent)));
        if (reveal) {
            const { scroll } = legend;
            const bottom = row.offsetTop + row.offsetHeight;
            if (row.offsetTop < scroll.scrollTop) scroll.scrollTop = row.offsetTop;
            else if (bottom > scroll.scrollTop + scroll.clientHeight) scroll.scrollTop = bottom - scroll.clientHeight;
        }
    }
    svg.onpointerover = event => highlight(event.target, true);
    svg.onpointerleave = () => highlight(null);
    legend.list.onpointerover = event => highlight(event.target);
    legend.list.onpointerleave = () => highlight(null);
    legend.list.addEventListener("focusin", event => highlight(event.target));
    legend.list.addEventListener("focusout", () => highlight(null));
    return body;
}

function drawLine(plot: HTMLElement, values: number[], maximum: number) {
    const points = values.map((value, i) => ({
        x: (i + .5) * 100 / values.length, y: 100 - value * 100 / maximum
    }));
    const area = node("div", "chart-area");
    const outline = points.map(p => p.x + "% " + p.y + "%");
    area.style.clipPath = "polygon(" + [points[0].x + "% 100%", ...outline, points.at(-1)!.x + "% 100%"].join(",") + ")";
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("viewBox", "0 0 100 100");
    svg.setAttribute("preserveAspectRatio", "none");
    svg.setAttribute("aria-hidden", "true");
    const line = document.createElementNS("http://www.w3.org/2000/svg", "polyline");
    line.setAttribute("points", points.map(p => p.x + "," + p.y).join(" "));
    line.setAttribute("vector-effect", "non-scaling-stroke");
    svg.append(line);
    plot.append(area, svg);
}

function bindCursor(plot: HTMLElement, columns: HTMLElement[], trend: Trend, readout: HTMLElement) {
    const peak = Math.max(...trend.values);
    let active = -1;
    function select(index: number) {
        if (index === active || index < 0 || index >= columns.length) return;
        columns[active]?.classList.remove("current");
        active = index;
        columns[index].classList.add("current");
        const value = trend.values[index];
        const part = trend.parts[index];
        const date = part.weekend ? new Date(part.start).toLocaleDateString("ru-RU", { weekday: "long" }) + " · " + part.title : part.title;
        readout.replaceChildren(node("span", "muted", date), node("strong", "", hours(value)));
        if (value === peak) readout.prepend(node("span", "chart-peak", "Пик"));
        plot.setAttribute("aria-valuenow", String(index + 1));
        plot.setAttribute("aria-valuetext", date + " · " + hours(value));
    }
    plot.tabIndex = 0;
    plot.setAttribute("role", "slider");
    plot.setAttribute("aria-label", "Списания по датам");
    plot.setAttribute("aria-valuemin", "1");
    plot.setAttribute("aria-valuemax", String(columns.length));
    plot.onkeydown = event => {
        switch (event.key) {
            case "Home": select(0); break;
            case "End": select(columns.length - 1); break;
            case "ArrowUp": case "ArrowRight": select(active + 1); break;
            case "ArrowDown": case "ArrowLeft": select(active - 1); break;
            default: return;
        }
        event.preventDefault();
    };
    plot.onpointerover = event => {
        if (!(event.target instanceof Element)) return;
        const point = event.target.closest<HTMLElement>("[data-point]");
        if (point) select(Number(point.dataset.point));
    };
    select(trend.values.indexOf(peak));
}

function dynamics(trend: Trend, series: ChartSeries[], line: boolean) {
    const { parts, values } = trend;
    const step = chartStep(Math.max(...values));
    const maximum = step * 4;
    const card = node("div", "chart-dynamics");
    const header = node("div", "chart-heading");
    const readout = node("div", "chart-readout");
    header.append(node("h3", "", "Динамика списаний"), readout);
    const frame = node("div", "chart-frame");
    const scale = node("div", "chart-scale");
    const plot = node("div", line ? "chart-plot chart-line" : "chart-plot");
    for (let i = 4; i >= 0; i--) {
        scale.append(node("span", "", i ? hours(i * step) : "0"));
        const rule = node("div", "chart-rule");
        rule.style.bottom = i * 25 + "%";
        plot.append(rule);
    }
    if (line) drawLine(plot, values, maximum);
    const days = parts[0].unit === "day" && parts.length > 14;
    const showMonth = days && new Date(parts[0].start).getMonth() !== new Date(parts.at(-1)!.start).getMonth();
    const short = days && !showMonth;
    const columns = parts.map((part, i) => {
        const column = node("div", "chart-point");
        column.classList.toggle("weekend", part.weekend);
        column.dataset.point = String(i);
        if (line) {
            const dot = node("span", "chart-dot");
            dot.style.bottom = values[i] / maximum * 100 + "%";
            column.append(dot);
        } else {
            const stack = node("div", "chart-stack");
            series.forEach((item, index) => {
                if (!item.values[i]) return;
                const bar = node("span");
                bar.style.height = item.values[i] / maximum * 100 + "%";
                bar.style.background = color(index);
                bar.title = item.key + " · " + hours(item.values[i]);
                stack.append(bar);
            });
            column.append(stack);
        }
        const label = node("span", "chart-tick", showMonth
            ? new Date(part.start).toLocaleDateString("ru-RU", { day: "2-digit", month: "2-digit" }) : part.label);
        if (i % Math.ceil(parts.length / (short ? 20 : 9))) label.classList.add("sparse");
        if (i % Math.ceil(parts.length / (short ? 8 : 3))) label.classList.add("compact");
        column.append(label);
        plot.append(column);
        return column;
    });
    bindCursor(plot, columns, trend, readout);
    frame.append(scale, plot);
    card.append(header, frame);
    return card;
}

export function reportChart(type: ChartType, trend: Trend, rows: Row[], groups?: ProjectGroup[]) {
    const series = chartSeries(trend, rows, groups, type === "bars");
    const chart = node("div", "report-chart");
    const legend = breakdown(series, trend.spent, !!groups);
    chart.append(type === "ring" ? ring(series, trend.spent, legend) : dynamics(trend, series, type === "line"),
        legend.list);
    return chart;
}
