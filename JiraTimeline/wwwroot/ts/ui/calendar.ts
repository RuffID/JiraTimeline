import { el } from "../shared/dom.js";
import { caption, dateInput, manualPeriod, period, shiftRange, type Period, type Scale } from "../state/range.js";

/** При переходе через границу года набор пресетов следует за активным месяцем. */
export function bindCalendar(current: () => Period, apply: (range: Period) => void) {
    const from = el<HTMLInputElement>("from");
    const until = el<HTMLInputElement>("until");
    const month = el<HTMLSelectElement>("month");
    function reflect(range: Period) {
        from.value = dateInput(range.start);
        until.value = dateInput(range.end - 1);
        until.setCustomValidity("");
        const other = new Option("Другой", "");
        other.disabled = true;
        const items = [other];
        for (let offset = -24; offset <= 12; offset++) {
            const preset = period("month", range.start, offset);
            items.push(new Option(caption(preset), String(preset.start)));
        }
        month.replaceChildren(...items);
        month.value = range.scale === "month" ? String(range.start) : "";
    }
    function choose(range: Period) {
        reflect(range);
        apply(range);
    }
    from.onchange = until.onchange = () => {
        const next = manualPeriod(from.value, until.value);
        until.setCustomValidity(next ? "" : "Проверьте границы периода");
        if (next) choose(next);
        else until.reportValidity();
    };
    month.onchange = () => choose(period("month", Number(month.value)));
    el("today").onclick = () => {
        const scale = current().scale;
        choose(period(scale === "custom" ? "day" : scale, Date.now()));
    };
    el("prev").onclick = () => choose(shiftRange(current(), -1));
    el("next").onclick = () => choose(shiftRange(current(), 1));
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-period]")) {
        button.onclick = () => {
            const now = Date.now();
            const range = current();
            const anchor = now >= range.start && now < range.end ? now : range.start;
            choose(period(button.dataset.period as Scale, anchor));
        };
    }
    reflect(current());
}
