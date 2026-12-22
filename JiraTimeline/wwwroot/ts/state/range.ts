export type Scale = "day" | "week" | "month" | "custom";
export interface Period { start: number; end: number; scale: Scale }
export interface Tick { start: number; end: number; label: string; weekend: boolean; title: string }

export function localDay(time: number, shift = 0): number {
    const date = new Date(time);
    return new Date(date.getFullYear(), date.getMonth(), date.getDate() + shift).getTime();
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
        case "month": {
            const month = day.getMonth() + offset;
            return { scale, start: +new Date(day.getFullYear(), month, 1), end: +new Date(day.getFullYear(), month + 1, 1) };
        }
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
    const parts: Tick[] = [];
    let start = range.start;
    while (start < range.end) {
        const d = new Date(start);
        let end: number;
        let label: string;
        if (days <= 1) {
            end = start + 3600000;
            label = d.toLocaleTimeString("ru-RU", { hour: "2-digit", minute: "2-digit" });
        } else if (days <= 62) {
            end = localDay(start, 1);
            label = d.toLocaleDateString("ru-RU", { day: "numeric", weekday: days <= 14 ? "short" : undefined });
        } else if (days <= 730) {
            end = +new Date(d.getFullYear(), d.getMonth() + 1, 1);
            label = d.toLocaleDateString("ru-RU", { month: "short", year: "2-digit" });
        } else {
            const step = Math.ceil(days / 365 / 36);
            end = +new Date(d.getFullYear() + step, 0, 1);
            label = String(d.getFullYear());
        }
        end = Math.min(end, range.end);
        const title = days <= 1 ? d.toLocaleString("ru-RU") : caption({ start, end, scale: "custom" });
        parts.push({ start, end, label, title, weekend: days > 1 && days <= 62 && [0, 6].includes(d.getDay()) });
        start = end;
    }
    return parts;
}

export function position(range: Period, time: number): number {
    return Math.max(0, Math.min(100, 100 * (time - range.start) / (range.end - range.start)));
}
