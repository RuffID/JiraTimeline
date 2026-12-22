import { el } from "../shared/dom.js";
import { appliedPeriod, dateInput, monthPeriod, period, shiftRange, type Period, type Scale } from "../state/range.js";

/** Для неполных месяцев селекторы показывают начало периода, стрелки у масштаба листают сам период. */
export function bindCalendar(current: () => Period, apply: (range: Period) => void) {
    const from = el<HTMLInputElement>("from");
    const until = el<HTMLInputElement>("until");
    const month = el<HTMLSelectElement>("month");
    const year = el<HTMLSelectElement>("year");
    const previous = el<HTMLButtonElement>("prev");
    const next = el<HTMLButtonElement>("next");
    const formatter = new Intl.DateTimeFormat("ru-RU", { month: "long" });
    const firstYear = new Date(current().start).getFullYear();
    for (let index = 0; index < 12; index++) {
        const name = formatter.format(new Date(firstYear, index, 1));
        month.add(new Option(name[0].toUpperCase() + name.slice(1), String(index)));
    }

    function reflect(range: Period) {
        from.value = dateInput(range.start);
        until.value = dateInput(range.end - 1);
        until.setCustomValidity("");
        previous.hidden = next.hidden = range.scale === "month";
        const start = new Date(range.start);
        const activeYear = start.getFullYear();
        month.value = String(start.getMonth());
        if (year.value !== String(activeYear) || year.options[10]?.value !== String(activeYear)) {
            year.replaceChildren(...Array.from({ length: 21 }, (_, index) => {
                const value = String(activeYear + index - 10);
                return new Option(value, value);
            }));
            year.value = String(activeYear);
        }
    }
    function choose(range: Period) {
        reflect(range);
        apply(range);
    }
    from.onchange = until.onchange = () => {
        const result = appliedPeriod(from.value, until.value, current());
        if (result.valid) choose(result.range);
        else {
            reflect(result.range);
            until.setCustomValidity("Неверные границы. Восстановлен прежний период.");
            until.reportValidity();
            until.setCustomValidity("");
        }
    };
    function chooseMonth(monthOffset = 0, yearOffset = 0) {
        choose(monthPeriod(Number(year.value) + yearOffset, Number(month.value) + monthOffset));
    }
    month.onchange = year.onchange = () => chooseMonth();
    el("prev-month").onclick = () => chooseMonth(-1);
    el("next-month").onclick = () => chooseMonth(1);
    el("prev-year").onclick = () => chooseMonth(0, -1);
    el("next-year").onclick = () => chooseMonth(0, 1);
    el("today").onclick = () => {
        const scale = current().scale;
        choose(period(scale === "custom" ? "day" : scale, Date.now()));
    };
    previous.onclick = () => choose(shiftRange(current(), -1));
    next.onclick = () => choose(shiftRange(current(), 1));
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
