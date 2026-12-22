export type Scale = "day" | "week" | "month" | "custom";
export interface Period { start: number; end: number; scale: Scale }
export interface Tick {
    start: number; end: number; label: string; weekend: boolean; title: string;
    unit: "hour" | "day" | "month" | "year";
}

export function localDay(time: number, shift = 0): number {
    const date = new Date(time);
    return new Date(date.getFullYear(), date.getMonth(), date.getDate() + shift).getTime();
}

/** Нумерация месяцев как у Date. Декабрь и январь можно перелистывать через границу года. */
export function monthPeriod(year: number, month: number): Period {
    return { scale: "month", start: +new Date(year, month, 1), end: +new Date(year, month + 1, 1) };
}

export function period(scale: Scale, time: number, offset = 0): Period {
    const day = new Date(time);
    switch (scale) {
        case "day":
            return { scale, start: localDay(time, offset), end: localDay(time, offset + 1) };
        case "week": {
            const start = localDay(time, offset * 7 - (day.getDay() + 6) % 7);
            return { scale, start, end: localDay(start, 7) };
        }
        case "month": return monthPeriod(day.getFullYear(), day.getMonth() + offset);
        default: throw new Error("Требуется диапазон дат");
    }
}

/** Обе даты в интерфейсе включительны. Внутри отчёта конец исключён. */
export function manualPeriod(from: string, until: string): Period | undefined {
    const start = Date.parse(from + "T00:00:00");
    const end = localDay(Date.parse(until + "T00:00:00"), 1);
    if (!(start < end)) return;
    const month = period("month", start);
    return month.start === start && month.end === end ? month : { start, end, scale: "custom" };
}

/** Даже при ошибке ввода обе границы в форме должны соответствовать показанным итогам. */
export function appliedPeriod(from: string, until: string, current: Period) {
    const next = manualPeriod(from, until);
    return { valid: !!next, range: next ?? current };
}

export function shiftRange(range: Period, by: number): Period {
    if (range.scale !== "custom") return period(range.scale, range.start, by);
    const days = Math.round((range.end - range.start) / 86400000);
    const start = localDay(range.start, by * days);
    const end = localDay(range.end, by * days);
    const month = period("month", start);
    return month.start === start && month.end === end ? month : { scale: "custom", start, end };
}

export function dateInput(time: number): string {
    const d = new Date(time);
    return [String(d.getFullYear()).padStart(4, "0"), String(d.getMonth() + 1).padStart(2, "0"), String(d.getDate()).padStart(2, "0")].join("-");
}

export function caption(range: Period): string {
    const format = new Intl.DateTimeFormat("ru-RU", {
        month: range.scale === "month" ? "long" : "short", year: "numeric",
        day: range.scale === "month" ? undefined : "numeric"
    });
    return format.formatRange(range.start, range.end - 1).replace(/\s*г\.$/, "");
}

// Границы считаются по календарю, а ширина — по фактической длительности, включая перевод часов.
export function ticks(range: Period): Tick[] {
    const days = Math.round((range.end - range.start) / 86400000);
    const unit = days <= 1 ? "hour" : days <= 62 ? "day" : days <= 730 ? "month" : "year";
    const parts: Tick[] = [];
    let start = range.start;
    while (start < range.end) {
        const d = new Date(start);
        let end: number;
        let label: string;
        if (unit === "hour") {
            end = start + 3600000;
            label = d.toLocaleTimeString("ru-RU", { hour: "2-digit", minute: "2-digit" });
        } else if (unit === "day") {
            end = localDay(start, 1);
            label = d.toLocaleDateString("ru-RU", { day: "numeric", weekday: days <= 14 ? "short" : undefined });
        } else if (unit === "month") {
            end = +new Date(d.getFullYear(), d.getMonth() + 1, 1);
            label = d.toLocaleDateString("ru-RU", { month: "short", year: "2-digit" });
        } else {
            const step = Math.ceil(days / 365 / 36);
            end = +new Date(d.getFullYear() + step, 0, 1);
            label = String(d.getFullYear());
        }
        end = Math.min(end, range.end);
        const title = unit === "hour" ? d.toLocaleString("ru-RU") : caption({ start, end, scale: "custom" });
        parts.push({ start, end, unit, label, title, weekend: unit === "day" && [0, 6].includes(d.getDay()) });
        start = end;
    }
    return parts;
}

const shortMonth = new Intl.DateTimeFormat("ru-RU", { month: "short" });
const weekday = new Intl.DateTimeFormat("ru-RU", { weekday: "short" });

/** Минимальный размер действует только при наличии списаний. */
export function trendHeight(value: number, peak: number) {
    return value > 0 ? Math.max(5, 100 * value / peak) : 0;
}

/** Подпись остаётся по центру своего столбика. */
export function trendLabels(parts: Tick[], widthEm: number): string[] {
    if (!parts.length) return [];
    const unit = parts[0].unit;
    const space = widthEm / parts.length;
    const minimum = unit === "year" ? 3.2 : unit === "month" ? 3.5 : 1.5;
    const step = Math.ceil(minimum / space);
    const last = parts.length - 1;
    return parts.map((part, index) => {
        if (index !== 0 && index !== last && (index % step !== 0 || last - index < step)) return "";
        const date = new Date(part.start);
        switch (unit) {
            case "hour":
                return space >= 3.5 ? part.label : String(date.getHours()).padStart(2, "0");
            case "day":
                return space >= 3.5 && parts.length <= 14
                    ? weekday.format(date) + " " + date.getDate() : String(date.getDate());
            case "month": {
                const month = shortMonth.format(date).replace(/\.$/, "");
                return space >= 5.2 ? month + " " + String(date.getFullYear()).slice(-2) : month;
            }
            case "year": return String(date.getFullYear());
        }
    });
}

export function position(range: Period, time: number): number {
    return Math.max(0, Math.min(100, 100 * (time - range.start) / (range.end - range.start)));
}
