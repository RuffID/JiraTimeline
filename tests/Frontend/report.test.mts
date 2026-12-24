import test from "node:test";
import assert from "node:assert/strict";
import { buckets, defaults, extent, projectOptions, selectRows } from "../../artifacts/frontend/state/report.js";
import { dateInput, localDay, manualPeriod, monthPeriod, period, position, shiftRange, ticks, trendLabels } from "../../artifacts/frontend/state/range.js";
import { authors, groupProjects, insightRows } from "../../artifacts/frontend/state/groups.js";
import { layoutKey } from "../../artifacts/frontend/state/columns.js";
import { catalogs, directory, matchesItem } from "../../artifacts/frontend/state/catalog.js";
import { commentParts } from "../../artifacts/frontend/state/comment.js";
import { preferences } from "../../artifacts/frontend/state/preferences.js";
import { lifetime, sortedEntries, tableDuration, taskDate } from "../../artifacts/frontend/state/task.js";

const start = +new Date(2026, 2, 1);
const month = period("month", start);
const iso = (time: number) => new Date(time).toISOString();
const entry = (time: number, seconds: number, authorId: string) => ({
    started: iso(time), seconds, authorId, author: authorId, id: String(time)
});
const one = {
    key: "OPS-21", summary: "Перенос", project: "OPS", type: "Task", status: "Done", priority: "High",
    assignee: "Мария", assigneeId: "m", created: iso(start - 86400000), resolved: iso(month.end + 60000),
    entries: [entry(start - 1, 200, "a"), entry(start, 600, "a"), entry(month.end - 1, 3600, "b"),
        entry(month.end, 60, "c")]
};
const two = { ...one, key: "OPS-2", resolved: iso(start), entries: [] };

test("без исполнителя идёт перед именами и не входит в число пользователей", () => {
    const report = { projects: null, issues: [
        { ...one, assigneeId: "a", assignee: "Алексей" },
        { ...two, assigneeId: "", assignee: "Без исполнителя", priority: "Без приоритета" }
    ] };
    const lookup = directory(report);
    assert.deepEqual(lookup.choices.assignee, [["-", "Без исполнителя"], ["a", "Алексей"]]);
    assert.equal(lookup.users.length, 3);
    assert.equal(lookup.authors.length, 3);
    assert.equal(lookup.assignees.length, 1);
    assert.deepEqual(lookup.assignees[0], { id: "a", name: "Алексей", assigned: 1, logs: 2 });
    const lists = catalogs(report, lookup);
    const users = lists.find(item => item.title === "Пользователи");
    assert.deepEqual(users.items().map(item => item.person.id).sort(), ["a", "b", "c"]);
    assert.deepEqual(lookup.choices.author.map(([id]) => id).sort(), ["a", "b", "c"]);
    assert.equal(lists.find(item => item.title === "Проекты")?.count, null);
    assert.equal(lists.find(item => item.title === "Приоритеты")?.count, 1);
    assert.equal(lookup.choices.priority.length, 2);
});

test("счётчики соответствуют полным спискам и учитывают проекты без задач", () => {
    const report = {
        projects: [{ key: "OPS", name: "Работа" }, { key: "OTHER", name: "Без задач" }],
        issues: [
            { ...one, typeId: "100", statusColor: "green", priorityColor: "#556677" },
            { ...two, typeId: "101", assigneeId: "another" }
        ]
    };
    const lookup = directory(report);
    const lists = catalogs(report, lookup);
    assert.deepEqual(lists.map(list => list.title), ["Задачи", "Проекты", "Типы задач", "Статусы",
        "Приоритеты", "Пользователи", "Списания"]);
    assert.deepEqual(lists.map(list => list.count), [2, 2, 2, 1, 1, 5, 4]);
    for (const list of lists) assert.equal(list.items().length, list.count);
    assert.equal(lookup.choices.assignee.length, 2);
    assert.equal(lookup.choices.type.length, 2);
    assert.equal(lookup.choices.status[0][2], "green");
    assert.equal(lookup.choices.priority[0][2], "#556677");
    assert.equal(lists[0].items().filter(item => matchesItem(item, "ops-21")).length, 1);
    assert.equal(lists[1].items().filter(item => matchesItem(item, "без задач")).length, 1);
    assert.equal(lists[5].items().filter(item => matchesItem(item, "мария")).length, 2);
});

test("загруженный пустой справочник отличим от отсутствующего", () => {
    const report = { issues: [], projects: [] };
    const lists = catalogs(report, directory(report));
    assert.ok(lists.every(list => list.count === 0 && list.items().length === 0));
});

test("ширины сохраняются раздельно, даты и неверные размеры игнорируются", () => {
    const saved = preferences(null);
    for (const board of [true, false]) {
        for (const projects of [true, false]) {
            const layout = layoutKey(board, projects);
            saved.widths[layout] = { spent: 150 + Number(board) * 10 + Number(projects), created: 145, name: -1 };
        }
    }
    saved.widths.tableProjects.key = 1;
    saved.widths.tableTasks.key = 175;
    saved.widths.tableTasks.summary = 465;
    assert.deepEqual(preferences(JSON.stringify(saved)).widths, {
        tableTasks: { key: 175, spent: 150, summary: 465 }, tableProjects: { spent: 151, key: 98 },
        boardTasks: { spent: 160 }, boardProjects: { spent: 161 }
    });
});

test("тип, проект и порядок времени в расшифровке не меняют отчёт", () => {
    const rows = [one, two, { ...two, project: "DEV" }].map((issue, i) => ({
        issue: { ...issue, type: "Task", typeId: String(i) }, spent: [400, 0, 100][i], logs: [], duration: 1
    }));
    assert.deepEqual(insightRows(rows, "OPS", false).map(row => row.spent), [0, 400]);
    assert.deepEqual(insightRows(rows, "", true).map(row => row.spent), [400, 100, 0]);
    assert.deepEqual(insightRows(rows, "OPS", false, "group:Task"), [rows[1], rows[0]]);
    assert.deepEqual(insightRows(rows, "", false, "id:2"), [rows[2]]);
    assert.deepEqual(insightRows(rows, "OPS", true, "id:2"), []);
    assert.deepEqual(insightRows(rows, "", false, "group:Other"), []);
    assert.deepEqual(rows.map(row => row.spent), [400, 0, 100]);
});

test("ссылки сохраняют подпись, скобки в URL, переносы и знаки препинания", () => {
    assert.deepEqual(commentParts("[Сайт|https://example.org/]\n(https://example.org/test(a))."), [
        { text: "Сайт", href: "https://example.org/" }, { text: "\n(" },
        { text: "https://example.org/test(a)", href: "https://example.org/test(a)" }, { text: ")." }
    ]);
    assert.equal(commentParts("<b>[сайт|javascript:alert(1)]</b>").some(part => part.href), false);
});

test("вложения в тексте и Jira-разметке отделены от внешних ссылок", () => {
    const parts = commentParts("image-20261221-110211.png, !Снимок экрана.jpg! [^test.webp] https://example.org/a.png");
    assert.deepEqual(parts.filter(item => item.image).map(item => item.text),
        ["image-20261221-110211.png", "Снимок экрана.jpg", "test.webp"]);
    assert.equal(parts.at(-1)?.href, "https://example.org/a.png");
});

test("даты в таблице начинаются со времени и содержат сокращённый месяц", () => {
    const date = iso(+new Date(2026, 10, 30, 16, 33, 54));
    assert.equal(taskDate(date, "short"), "16:33, 30 нояб. 2026 г.");
    assert.equal(taskDate(date), "16:33, 30 ноября 2026 г.");
});

test("длительность в таблице показывает полные часы и минуты без секунд", () => {
    assert.equal(tableDuration(0), "0 мин");
    assert.equal(tableDuration(59999), "< 1 мин");
    assert.equal(tableDuration(119999), "1 мин");
    assert.equal(tableDuration(3600000), "1 ч");
    assert.equal(tableDuration((25 * 3600 + 34 * 60 + 59) * 1000), "25 ч 34 мин");
});

test("дата в задаче начинается со времени и содержит полное название месяца", () => {
    assert.equal(taskDate(iso(+new Date(2026, 9, 19, 16, 27))), "16:27, 19 октября 2026 г.");
});

test("календарный срок учитывает високосный февраль, годы, месяцы и остаток", () => {
    assert.equal(lifetime("2024-02-29T10:00:00", "2025-02-28T10:00:00"), "1 год");
    assert.equal(lifetime("2024-01-31T10:00:00", "2024-02-29T10:00:00"), "1 месяц");
    assert.equal(lifetime("2023-01-22T10:00:00", "2024-04-09T12:15:00"),
        "1 год 2 месяца 2 недели 4 дня 2 часа 15 мин");
    assert.equal(lifetime("2026-03-01T22:30:00", "2026-03-02T00:31:45"), "2 часа 1 мин 45 с");
    assert.equal(lifetime("2026-03-01T10:00:00", "2026-03-01T10:00:00"), "0 с");
});

test("сортировка по началу и длительности меняет только порядок копии", () => {
    const items = [entry(start, 900, "a"), entry(start + 60000, 50, "b"), entry(start + 90000, 3600, "c")];
    const order = (field: string, desc: boolean) => sortedEntries(items, field, desc).map(item => item.author).join("");
    assert.equal(order("started", true), "cba");
    assert.equal(order("started", false), "abc");
    assert.equal(order("seconds", true), "cab");
    assert.equal(order("seconds", false), "bac");
    assert.equal(items[0].author, "a");
});

test("месяц и год выбираются независимо, переход через январь и декабрь меняет год", () => {
    const december = monthPeriod(2026, -1);
    assert.equal(dateInput(december.start), "2025-12-01");
    assert.equal(dateInput(december.end), "2026-01-01");
    assert.equal(dateInput(monthPeriod(2026, 12).start), "2027-01-01");
    assert.equal(dateInput(monthPeriod(2024, 1).end - 1), "2024-02-29");
    assert.equal(dateInput(monthPeriod(2025, 1).end - 1), "2025-02-28");
    assert.equal(dateInput(monthPeriod(2025, 3).end - 1), "2025-04-30");
});

test("полный месяц распознаётся по обеим датам, включая 29 февраля и смену года", () => {
    assert.deepEqual(manualPeriod("2024-02-01", "2024-02-29"), period("month", +new Date(2024, 1, 1)));
    assert.equal(manualPeriod("2024-02-01", "2024-02-28").scale, "custom");
    assert.equal(manualPeriod("2025-02-01", "2024-02-28"), undefined);
    const december = manualPeriod("2025-12-01", "2025-12-31");
    assert.equal(dateInput(shiftRange(december, 1).start), "2026-01-01");
});

test("сводка исключает пустые проекты, использует только выбранные часы и сортируется отдельно", () => {
    const extra = { ...one, key: "APP-1", project: "APP", entries: [entry(start, 90, "a")] };
    const rows = selectRows([one, two, extra], month, { ...defaults(), mode: "work" });
    const groups = groupProjects(rows, [{ key: "EMPTY", name: "Пустой" }], "spent", true);
    assert.deepEqual(groups.map(g => [g.key, g.spent, g.authors, g.issues]), [["OPS", 4200, 2, 1], ["APP", 90, 1, 1]]);
    assert.equal(groupProjects(rows, null, "key", false)[0].key, "APP");
    assert.equal(groups[0].spent, buckets(groups[0].logs, ticks(month)).reduce((sum, n) => sum + n, 0));
});

test("у автора несколько списаний в задаче, места по участию и времени разные", () => {
    const changed = { ...one, entries: [...one.entries, entry(start + 1, 5, "a")] };
    const rows = selectRows([changed, { ...two, entries: [entry(start, 90, "a")] }], month, defaults());
    assert.equal(authors(rows, "spent")[0].id, "b");
    assert.deepEqual(authors(rows, "issues")[0], { id: "a", name: "a", spent: 695, issues: 2 });
});

test("без сохранённого режима выбран «Все», явный выбор сохраняется", () => {
    for (const raw of [null, "{", "{}", '{"filters":{"mode":"unknown"}}']) {
        assert.equal(preferences(raw).filters.mode, "all");
    }
    for (const mode of ["work", "created", "done", "all"]) {
        assert.equal(preferences(JSON.stringify({ filters: { mode } })).filters.mode, mode);
    }
});

test("локальные настройки восстанавливают фильтры без прошлого периода и неверных значений", () => {
    const saved = preferences(JSON.stringify({ range: month, center: true, board: false, filters: {
        mode: "done", order: "oops", min: -2, values: { author: "a", status: 30 }
    } }));
    assert.equal(saved.center, true);
    assert.equal(saved.view, "table");
    assert.equal(saved.range, undefined);
    assert.deepEqual(saved.filters, { ...defaults(), mode: "done", values: { author: "a" } });
    assert.deepEqual(preferences("{"), preferences(null));
});

test("справочник содержит проект без задач, фильтрация идёт по ключу на сайте", () => {
    const projects = [
        { id: "1", key: "OPS", name: "Поддержка" },
        { id: "2", key: "DEV", name: "Разработка" }
    ];
    const choices = projectOptions(projects);
    assert.deepEqual(choices, [["DEV", "DEV · Разработка"], ["OPS", "OPS · Поддержка"]]);
    const filter = (project: string) => ({ ...defaults(), values: { project } });
    assert.equal(selectRows([one], month, filter(choices[0][0])).length, 0);
    assert.equal(selectRows([one], month, filter(choices[1][0])).length, 1);
    assert.equal(projects[0].key, "OPS");
    assert.deepEqual(projectOptions([]), []);
});

test("границы периода по дате списания, независимо от даты решения", () => {
    const rows = selectRows([one, two], month, { ...defaults(), mode: "work" });
    assert.equal(rows.length, 1);
    assert.equal(rows[0].spent, 4200);
    assert.equal(rows[0].logs.length, 2);
    const sums = buckets(rows[0].logs, ticks(month));
    assert.equal(sums[0], 600);
    assert.equal(sums.at(-1), 3600);
    assert.equal(sums.reduce((a, b) => a + b), 4200);
});

test("«Все» объединяет события без дублей и ограничивает часы выбранным периодом", () => {
    const created = { ...two, key: "OPS-3", created: iso(start), resolved: null };
    const overlap = { ...one, key: "OPS-4", created: iso(start), resolved: iso(start + 1), entries: [one.entries[1]] };
    const outside = { ...one, key: "OPS-5", resolved: iso(month.end), entries: [one.entries[0], one.entries[3]] };
    const issues = [one, { ...two, entries: [one.entries[0]] }, created, overlap, outside];
    const filters = { ...defaults(), mode: "all", order: "key", descending: false };
    const rows = selectRows(issues, month, filters);
    assert.deepEqual(rows.map(row => [row.issue.key, row.spent]), [
        ["OPS-2", 0], ["OPS-3", 0], ["OPS-4", 600], ["OPS-21", 4200]
    ]);
    assert.deepEqual(selectRows(issues, month, { ...filters, text: "ops-3" }).map(row => row.issue.key), ["OPS-3"]);
    const author = selectRows(issues, month, { ...filters, values: { author: "b" } });
    assert.deepEqual(author.map(row => [row.issue.key, row.spent]), [["OPS-21", 3600]]);
});

test("дата решения включает задачу без списаний и часы до периода", () => {
    const third = { ...one, key: "OPS-3", resolved: iso(start + 1), entries: [one.entries[0]] };
    const rows = selectRows([one, two, third], month, { ...defaults(), mode: "done" });
    assert.deepEqual(rows.map(row => row.spent), [200, 0]);
    assert.equal(rows[1].issue.key, "OPS-2");
});

test("автор и исполнитель фильтруются независимо, границы часов включены", () => {
    const f = { ...defaults(), values: { assignee: "m", author: "b" }, min: 1, max: 1, text: "перенос" };
    assert.equal(selectRows([one], month, f)[0].spent, 3600);
    assert.equal(selectRows([one], month, { ...f, values: { assignee: "b" } }).length, 0);
    assert.equal(selectRows([one], month, { ...f, max: 0.9 }).length, 0);
});

test("числовой порядок ключей не меняет исходный массив", () => {
    const source = [one, { ...one, key: "OPS-2" }];
    const rows = selectRows(source, month, { ...defaults(), order: "key", descending: false });
    assert.deepEqual(rows.map(r => r.issue.key), ["OPS-2", "OPS-21"]);
    assert.equal(source[0].key, "OPS-21");
});

test("растяжение шкалы включает обе границы жизни задачи без пересчёта часов", () => {
    const rows = selectRows([one], month, defaults());
    const axis = extent(rows, month);
    assert.equal(axis.start, localDay(Date.parse(one.created)));
    assert.ok(axis.end > Date.parse(one.resolved));
    assert.equal(position(month, Date.parse(one.created)), 0);
    assert.equal(position(month, Date.parse(one.resolved)), 100);
    assert.equal(rows[0].spent, 4200);
});

test("даты под столбиками декабря остаются на месте при сужении графика", () => {
    const days = ticks(monthPeriod(2026, 11));
    const wide = trendLabels(days, 52);
    assert.deepEqual(wide, Array.from({ length: 31 }, (_, i) => String(i + 1)));
    const narrow = trendLabels(days, 14);
    assert.equal(narrow[0], "1");
    assert.equal(narrow.at(-1), "31");
    assert.ok(narrow.includes(""));
    narrow.forEach((label, i) => { if (label) assert.equal(label, wide[i]); });
});

test("подписи графика соответствуют шагу шкалы и местной дате", () => {
    const day = ticks(period("day", +new Date(2026, 11, 1)));
    assert.deepEqual(trendLabels(day, 50).slice(0, 3), ["00", "01", "02"]);
    const week = ticks(period("week", +new Date(2026, 11, 1)));
    assert.deepEqual(trendLabels(week, 50).slice(0, 2), ["пн 30", "вт 1"]);
    const months = ticks(manualPeriod("2026-12-01", "2027-02-28"));
    assert.deepEqual(trendLabels(months, 50), ["дек 26", "янв 27", "февр 27"]);
    const years = ticks(manualPeriod("2023-01-01", "2026-12-31"));
    assert.deepEqual(trendLabels(years, 50), ["2023", "2024", "2025", "2026"]);
});

test("февраль високосного года и неделя с понедельника", () => {
    const feb = period("month", +new Date(2024, 0, 31), 1);
    assert.equal(ticks(feb).length, 29);
    assert.equal(dateInput(shiftRange(feb, 1).start), "2024-03-01");
    assert.equal(dateInput(period("week", +new Date(2024, 2, 3)).start), "2024-02-26");
});

test("переходы по произвольному интервалу не создают дыр", () => {
    const range = { scale: "custom", start, end: localDay(start, 97) };
    const next = shiftRange(range, 1);
    assert.equal(next.start, range.end);
    assert.deepEqual(shiftRange(next, -1), range);
    const parts = ticks(range);
    assert.equal(parts[0].start, start);
    assert.equal(parts.at(-1).end, range.end);
    assert.ok(parts.every((part, i) => !i || parts[i-1].end === part.start));
});
