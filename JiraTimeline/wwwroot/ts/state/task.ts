import type { Entry } from "../api/models.js";

const timeFormat = new Intl.DateTimeFormat("ru-RU", { hour: "2-digit", minute: "2-digit" });
const dayFormat = new Intl.DateTimeFormat("ru-RU", { day: "numeric", month: "long", year: "numeric" });
const shortDayFormat = new Intl.DateTimeFormat("ru-RU", { day: "numeric", month: "short", year: "numeric" });
const plurals = new Intl.PluralRules("ru");

export function taskDate(iso: string, month: "long" | "short" = "long") {
    const date = new Date(iso);
    const format = month === "short" ? shortDayFormat : dayFormat;
    return timeFormat.format(date) + ", " + format.format(date).replace(/\s/g, " ");
}

export function tableDuration(milliseconds: number) {
    const minutes = Math.floor(milliseconds / 60000);
    if (milliseconds > 0 && !minutes) return "< 1 мин";
    if (minutes < 60) return minutes + " мин";
    const rest = minutes % 60;
    return Math.floor(minutes / 60) + " ч" + (rest ? " " + rest + " мин" : "");
}

function quantity(value: number, one: string, few: string, many: string) {
    const form = plurals.select(value);
    return value + " " + (form === "one" ? one : form === "few" ? few : many);
}

/** Считаем от исходного дня. 31 января + месяц приходится на последний день февраля. */
function addMonths(date: Date, count: number) {
    const result = new Date(date);
    result.setDate(1);
    result.setMonth(result.getMonth() + count);
    const last = new Date(result.getFullYear(), result.getMonth() + 1, 0).getDate();
    result.setDate(Math.min(last, date.getDate()));
    return result;
}

/** Полные календарные месяцы и дни определяются в часовом поясе отчёта, остаток — по часам. */
export function lifetime(created: string, resolved: string) {
    const start = new Date(created);
    const end = new Date(resolved);
    let months = (end.getFullYear() - start.getFullYear()) * 12 + end.getMonth() - start.getMonth();
    if (addMonths(start, months) > end) months--;
    const cursor = addMonths(start, months);
    let days = 0;
    for (;;) {
        const next = new Date(cursor);
        next.setDate(next.getDate() + 1);
        if (next > end || !(next > cursor)) break;
        cursor.setTime(+next);
        days++;
    }
    const seconds = Math.floor((+end - +cursor) / 1000);
    const years = Math.floor(months / 12);
    const weeks = Math.floor(days / 7);
    const hours = Math.floor(seconds / 3600);
    const minutes = Math.floor(seconds / 60) % 60;
    const parts = [
        years && quantity(years, "год", "года", "лет"),
        months % 12 && quantity(months % 12, "месяц", "месяца", "месяцев"),
        weeks && quantity(weeks, "неделя", "недели", "недель"),
        days % 7 && quantity(days % 7, "день", "дня", "дней"),
        hours && quantity(hours, "час", "часа", "часов"),
        minutes && minutes + " мин",
        seconds % 60 && seconds % 60 + " с"
    ];
    return parts.filter(Boolean).join(" ") || "0 с";
}

export type LogOrder = "started" | "seconds";

export function sortedEntries(entries: Entry[], order: LogOrder, descending: boolean) {
    return [...entries].sort((a, b) => {
        const date = Date.parse(a.started) - Date.parse(b.started);
        const delta = order === "started" ? date : a.seconds - b.seconds;
        return delta * (descending ? -1 : 1) || -date || a.id.localeCompare(b.id);
    });
}
