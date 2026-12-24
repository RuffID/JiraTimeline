import test from "node:test";
import assert from "node:assert/strict";
import { ElementStub, installDom } from "./dom.mts";
import { chartSeries, chartStep } from "../../artifacts/frontend/state/charts.js";
import { preferences, storageKey } from "../../artifacts/frontend/state/preferences.js";
import { period } from "../../artifacts/frontend/state/range.js";
import { defaults, selectRows } from "../../artifacts/frontend/state/report.js";
import { summary } from "../../artifacts/frontend/ui/views.js";
import { reportChart } from "../../artifacts/frontend/ui/charts.js";

const date = new Date(2026, 2, 10, 12);
const iso = date.toISOString();
const earlier = new Date(2026, 1, 28, 12).toISOString();
const entry = (seconds, started = iso) => ({ id: "1", seconds, started, authorId: "a", author: "Alex" });
function issue(key, seconds) {
    return {
        key, project: key.split("-")[0], type: "Task", typeId: "1", status: "Done", priority: "High",
        summary: "Review", assigneeId: "a", assignee: "Alex", created: iso, resolved: iso,
        entries: seconds ? [entry(seconds)] : []
    };
}

test("старые настройки вида и неизвестные значения не мешают восстановлению графика", () => {
    assert.equal(preferences('{"board":true}').view, "board");
    assert.equal(preferences('{"board":false}').view, "table");
    const saved = preferences('{"view":"charts","chart":"ring","board":false}');
    assert.equal(saved.view, "charts");
    assert.equal(saved.chart, "ring");
    assert.deepEqual(preferences('{"view":"bad","chart":1}'), preferences(null));
});

test("столбцы сохраняют секунды по датам и общий итог без изменения порядка задач", () => {
    const parts = [{ start: +date, end: +date + 1000 }, { start: +date + 1000, end: +date + 2000 }];
    const next = new Date(+date + 1000).toISOString();
    const rows = [0, 1, 2, 3, 4, 5, 6, 7].map(spent => ({
        issue: issue("P-" + spent, spent), spent, logs: [entry(spent, spent % 2 ? iso : next)]
    }));
    const trend = { parts, spent: 28, values: [16, 12] };
    const series = chartSeries(trend, rows, undefined, true);
    assert.deepEqual(series.map(x => x.spent), [7, 6, 5, 4, 3, 2, 1]);
    assert.deepEqual(series[0].values, [7, 0]);
    assert.deepEqual(series[5].values, [0, 2]);
    assert.deepEqual(series[6].values, [1, 0]);
    assert.equal(series[6].key, "P-1");
    assert.deepEqual(rows.map(x => x.spent), [0, 1, 2, 3, 4, 5, 6, 7]);
    const six = chartSeries({ ...trend, spent: 21 }, rows.slice(0, 7), undefined, false);
    assert.equal(six[5].key, "P-1");
    assert.deepEqual(six[5].values, []);
    assert.deepEqual(chartSeries({ ...trend, spent: 0 }, [], undefined, false), []);
});

test("масштаб вмещает пик от секунды до тысяч часов", () => {
    assert.equal(chartStep(1), 1);
    assert.equal(chartStep(240), 60);
    assert.equal(chartStep(241), 120);
    assert.equal(chartStep(14400), 3600);
    assert.ok(chartStep(3600001) * 4 >= 3600001);
});

test("при переходе между месяцами подписи различают одинаковые числа", t => {
    installDom(t);
    const start = new Date(2026, 2, 1);
    const end = new Date(2026, 3, 2);
    const range = { start: +start, end: +end, scale: "custom" };
    const rows = selectRows([issue("P-1", 1)], range, defaults());
    const trend = summary(rows, range, "work");
    const points = reportChart("bars", trend, rows).querySelectorAll("[data-point]");
    assert.equal(points[0].textContent, "01.03");
    assert.equal(points.at(-1).textContent, "01.04");
});

test("решённые за месяц включают старые списания, режим списаний оставляет только выбранные даты", t => {
    installDom(t);
    const task = { ...issue("P-1", 0), created: earlier, entries: [entry(61, earlier), entry(60)] };
    const range = period("month", +date);
    const rows = selectRows([task], range, { ...defaults(), mode: "done" });
    const trend = summary(rows, range, "done");
    const plot = reportChart("bars", trend, rows).querySelectorAll("[data-point]");
    assert.equal(plot.length, 11);
    assert.equal(plot[0].children[0].children[0].title, "P-1 · 1 мин 1 с");
    assert.equal(plot.at(-1).children[0].children[0].title, "P-1 · 1 мин");
    const work = selectRows([task], range, { ...defaults(), mode: "work" });
    const month = summary(work, range, "work");
    assert.equal(month.spent, 60);
    assert.equal(month.values[9], 60);
});

test("графики используют все страницы, сохраняют выбор, открывают проект и карточку без загрузки", async t => {
    const { document, field, saved } = installDom(t);
    document.createElementNS = (_, tag) => new ElementStub(tag);
    t.mock.method(Date, "now", () => +date);
    const fetch = t.mock.method(globalThis, "fetch", async () => assert.fail("Лишний запрос"));
    for (const view of ["board", "table", "charts"]) field(view).dataset.view = view;
    for (const type of ["bars", "line", "ring"]) field(type).dataset.chart = type;
    field("projects").dataset.group = "projects";
    saved.set(storageKey, JSON.stringify({ board: false, filters: { mode: "done" } }));
    const { bindDashboard, setReport } = await import("../../artifacts/frontend/pages/dashboard.js");
    const reload = t.mock.fn();
    bindDashboard(reload, t.mock.fn());
    const issues = Array.from({ length: 50 }, (_, i) => issue("P-" + i, 60));
    issues.push(issue("Q-1", 3000), issue("Z-1", 0));
    const report = {
        site: "https://example.invalid", updated: iso, version: "v1", issues,
        projects: [{ id: "1", key: "P", name: "Portal" }, { id: "2", key: "Q", name: "Queue" }],
        index: { labels: issues, participants: [{ id: "a", name: "Alex", assigned: 52, logs: 51 }],
            tasks: 52, users: 1, entries: 51 }
    };
    setReport(report);
    const note = field("status-note");
    const tableNote = "В таблице и фильтре используется последний статус задачи из Jira.";
    assert.equal(note.textContent, tableNote);
    field("forward").onclick();
    assert.equal(field("page").textContent, "51–52 из 52");
    field("charts").onclick();
    assert.equal(note.textContent, "Для графиков задачи фильтруются по последнему статусу из Jira.");
    const pane = field("content");
    assert.equal(field("charts").attributes.get("aria-pressed"), "true");
    assert.equal(field("bars").attributes.get("aria-pressed"), "true");
    assert.equal(field("chart-types").hidden, false);
    for (const name of ["fit-group", "paging", "sorting"]) assert.equal(field(name).hidden, true);
    assert.match(pane.textContent, /1 ч 40 мин/);
    assert.doesNotMatch(pane.textContent, /Остальные/);
    assert.equal(pane.querySelectorAll("[data-key]").length, 51);
    const firstTask = pane.querySelectorAll("[data-key]")[0];
    assert.equal(firstTask.dataset.key, "Q-1");
    const [typeIcon] = firstTask.querySelectorAll("img");
    assert.equal(typeIcon.src, "?handler=TypeIcon&id=1");
    assert.equal(typeIcon.title, "Task");
    assert.equal(typeIcon.loading, "lazy");
    pane.onclick({ target: typeIcon });
    assert.equal(field("discuss").dataset.issue, "Q-1");
    field("drawer").close();
    field("table").onclick();
    assert.equal(note.textContent, tableNote);
    assert.equal(field("page").textContent, "51–52 из 52");
    assert.equal(field("paging").hidden, false);
    assert.equal(field("sorting").hidden, false);
    assert.equal(field("chart-types").hidden, true);
    field("charts").onclick();
    field("projects").onclick();
    field("ring").onclick();
    field("ring").onclick();
    const sectors = pane.querySelectorAll("path");
    assert.equal(sectors.length, 2);
    assert.equal(pane.querySelectorAll("button").length, 2);
    assert.match(sectors[0].attributes.get("d"), /^M50 7 A43 43 0 0 1 .* 93$/);
    assert.match(pane.textContent, /Portal/);
    const project = pane.querySelectorAll("button").find(item => item.dataset.drill === "Q");
    const [projectIcon] = project.querySelectorAll("img");
    assert.equal(projectIcon.src, "?handler=ProjectIcon&key=Q");
    assert.equal(projectIcon.title, "Queue");
    assert.equal(projectIcon.alt, "");
    pane.onclick({ target: projectIcon });
    assert.equal(field("return").hidden, false);
    assert.equal(field("hours").textContent, "50 мин");
    const [task] = pane.querySelectorAll("path");
    assert.match(task.attributes.get("d"), /A43 43 .* A43 43 /);
    pane.onclick({ target: task });
    assert.equal(field("drawer").open, true);
    assert.equal(field("discuss").dataset.issue, "Q-1");
    field("drawer").close();
    field("return").onclick();
    field("line").onclick();
    assert.equal(pane.querySelectorAll("polyline").length, 1);
    assert.equal(pane.querySelectorAll("[data-drill]").length, 2);
    const restored = preferences(saved.get(storageKey));
    assert.equal(restored.view, "charts");
    assert.equal(restored.chart, "line");

    const find = field("find");
    find.value = "Z-1";
    find.oninput();
    assert.match(pane.textContent, /Нет списаний/);
    find.value = "missing";
    find.oninput();
    assert.match(pane.textContent, /Нет совпадений/);
    find.value = "Q-1";
    find.oninput();
    assert.equal(field("hours").textContent, "50 мин");
    setReport({ ...report, version: "v2", issues: [issue("Q-1", 1)] });
    assert.match(pane.textContent, /1 с/);
    field("board").onclick();
    const filterNote = "Фильтр учитывает последний статус задачи из Jira.";
    assert.equal(note.textContent, filterNote);
    pane.onclick({ target: pane.querySelectorAll("[data-drill]")[0] });
    assert.equal(note.textContent, "Цвет линии показывает, как менялся статус задачи. " + filterNote);
    field("return").onclick();
    assert.equal(note.textContent, filterNote);
    field("table").onclick();
    assert.equal(note.textContent, filterNote);
    field("board").onclick();
    assert.equal(field("fit-group").hidden, false);
    assert.equal(field("chart-types").hidden, true);
    assert.equal(reload.mock.callCount(), 0);
    assert.equal(fetch.mock.callCount(), 0);
});

test("легенда сохраняет тип после сортировки и подпись при отсутствии иконки", t => {
    const { document } = installDom(t);
    document.createElementNS = (_, tag) => new ElementStub(tag);
    const tasks = [
        { ...issue("P-1", 60), type: "Задача", typeId: null },
        { ...issue("P-2", 120), type: "Ошибка", typeId: "7" }
    ];
    const rows = selectRows(tasks, period("day", +date), { ...defaults(), order: "key", descending: false });
    const chart = reportChart("ring", { spent: 180, values: [], parts: [] }, rows);
    const [first, second] = chart.querySelectorAll("button");
    const [icon] = first.querySelectorAll("img");
    assert.equal(icon.src, "?handler=TypeIcon&id=7");
    assert.equal(first.dataset.key, "P-2");
    assert.equal(first.children[0].dataset.initial, "О");
    const title = first.textContent;
    icon.onerror();
    assert.equal(first.children[0].children.length, 0);
    assert.equal(first.textContent, title);
    assert.equal(second.children[0].dataset.initial, "З");
    assert.equal(second.querySelectorAll("img").length, 0);
    assert.equal(second.dataset.key, "P-1");
});

test("кольцо показывает все проекты, связывает сектор со строкой и восстанавливает итог", t => {
    const { document } = installDom(t);
    document.createElementNS = (_, tag) => new ElementStub(tag);
    const groups = Array.from({ length: 41 }, (_, i) => ({
        key: "P" + i, name: "Проект " + i, spent: i === 0 ? 3600 : 60
    }));
    const chart = reportChart("ring", { spent: 6000, values: [], parts: [] }, [], groups);
    const [svg] = chart.querySelectorAll("svg");
    const sectors = svg.querySelectorAll("path");
    const rows = chart.querySelectorAll("button");
    assert.equal(rows.length, 41);
    assert.equal(sectors.length, 41);
    assert.match(sectors[0].attributes.get("d"), /A43 43 0 1 1/);
    const scroll = rows[0].parentElement;
    const list = scroll.parentElement;
    const center = svg.parentElement.children[1];
    assert.equal(center.textContent, "Всего списано1 ч 40 мин");
    Object.assign(scroll, { clientHeight: 200, scrollTop: 0 });
    rows.forEach((row, i) => Object.assign(row, { offsetTop: i * 50, offsetHeight: 50 }));
    svg.onpointerover({ target: sectors[40] });
    assert.equal(scroll.scrollTop, 1850);
    assert.equal(rows[40].classList.contains("selected"), true);
    assert.equal(sectors[40].classList.contains("selected"), true);
    assert.equal(sectors[40].attributes.get("stroke"), rows[40].style["--series"]);
    assert.match(center.textContent, /P40Проект 401 мин1\s%/);
    svg.onpointerover({ target: sectors[0] });
    assert.equal(scroll.scrollTop, 0);
    assert.equal(rows[40].classList.contains("selected"), false);
    assert.match(center.textContent, /P0Проект 01 ч60\s%/);
    svg.onpointerleave();
    assert.equal(center.textContent, "Всего списано1 ч 40 мин");
    assert.equal(rows[0].classList.contains("selected"), false);
    list.onpointerover({ target: rows[3].querySelectorAll("img")[0] });
    assert.equal(sectors[3].classList.contains("selected"), true);
    assert.equal(scroll.scrollTop, 0);
    list.onpointerleave();
    assert.equal(sectors[3].classList.contains("selected"), false);
    const focus = new Event("focusin");
    Object.defineProperty(focus, "target", { value: rows[6] });
    list.dispatchEvent(focus);
    assert.equal(sectors[6].classList.contains("selected"), true);
    list.dispatchEvent(new Event("focusout"));
    assert.equal(center.textContent, "Всего списано1 ч 40 мин");
});

test("суббота и воскресенье отмечены в сводке и обоих графиках даже без списаний", t => {
    const { document, field } = installDom(t);
    document.createElementNS = (_, tag) => new ElementStub(tag);
    const range = period("week", +date);
    const rows = selectRows([issue("P-1", 1)], range, defaults());
    const trend = summary(rows, range, "work");
    const weekend = points => points.map(p => p.classList.contains("weekend"));
    const expected = [false, false, false, false, false, true, true];
    assert.deepEqual(weekend(field("trend").children), expected);
    for (const type of ["bars", "line"]) {
        const chart = reportChart(type, trend, rows);
        const points = chart.querySelectorAll("[data-point]");
        assert.deepEqual(weekend(points), expected);
        const plot = points[0].parentElement;
        plot.onpointerover({ target: points[5] });
        assert.match(plot.attributes.get("aria-valuetext"), /суббота.*0 ч/);
        plot.onpointerover({ target: points[6] });
        assert.match(plot.attributes.get("aria-valuetext"), /воскресенье.*0 ч/);
    }
});

test("по линии можно пройти мышью и клавишами, не выходя за границы", t => {
    const { document } = installDom(t);
    document.createElementNS = (_, tag) => new ElementStub(tag);
    const parts = ["пн", "вт", "ср"].map(title => ({ title, label: title, unit: "day" }));
    const chart = reportChart("line", { parts, spent: 61, values: [1, 60, 0] },
        [{ issue: issue("P-1", 61), spent: 61 }]);
    const points = chart.querySelectorAll("[data-point]");
    const plot = points[0].parentElement;
    const key = name => plot.onkeydown({ key: name, preventDefault() {} });
    assert.equal(plot.attributes.get("aria-valuetext"), "вт · 1 мин");
    key("ArrowRight");
    key("ArrowRight");
    assert.equal(plot.attributes.get("aria-valuetext"), "ср · 0 ч");
    key("Home");
    key("ArrowLeft");
    assert.equal(plot.attributes.get("aria-valuetext"), "пн · 1 с");
    key("End");
    assert.equal(plot.attributes.get("aria-valuenow"), "3");
    plot.onpointerover({ target: points[1].children[0] });
    assert.equal(plot.attributes.get("aria-valuenow"), "2");
    assert.equal(points[1].classList.contains("current"), true);
    assert.equal(points[2].classList.contains("current"), false);
});
