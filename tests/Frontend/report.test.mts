import test from "node:test";
import assert from "node:assert/strict";
import { buckets, defaults, extent, projectOptions, selectRows } from "../../JiraTimeline/wwwroot/dist/state/report.js";
import { dateInput, localDay, manualPeriod, period, position, shiftRange, ticks } from "../../JiraTimeline/wwwroot/dist/state/range.js";
import { authors, groupProjects } from "../../JiraTimeline/wwwroot/dist/state/groups.js";
import { preferences } from "../../JiraTimeline/wwwroot/dist/state/preferences.js";
import { lifetime, sortedEntries, taskDate } from "../../JiraTimeline/wwwroot/dist/state/task.js";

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

test("дата в задаче начинается со времени и содержит полное название месяца", () => {
    assert.equal(taskDate(iso(+new Date(2026, 9, 19, 16, 27))), "16:27 19 октября 2026 г.");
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

test("полный месяц распознаётся по обеим датам, включая 29 февраля и смену года", () => {
    assert.deepEqual(manualPeriod("2024-02-01", "2024-02-29"), period("month", +new Date(2024, 1, 1)));
    assert.equal(manualPeriod("2024-02-01", "2024-02-28").scale, "custom");
    assert.equal(manualPeriod("2025-02-01", "2024-02-28"), undefined);
    const december = manualPeriod("2025-12-01", "2025-12-31");
    assert.equal(dateInput(shiftRange(december, 1).start), "2026-01-01");
});

test("сводка исключает пустые проекты, использует только выбранные часы и сортируется отдельно", () => {
    const extra = { ...one, key: "APP-1", project: "APP", entries: [entry(start, 90, "a")] };
    const rows = selectRows([one, two, extra], month, defaults());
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

test("локальные настройки восстанавливают фильтры без прошлого периода и неверных значений", () => {
    const saved = preferences(JSON.stringify({ range: month, center: true, board: false, filters: {
        mode: "done", order: "oops", min: -2, values: { author: "a", status: 30 }
    } }));
    assert.equal(saved.center, true);
    assert.equal(saved.board, false);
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
    const rows = selectRows([one, two], month, defaults());
    assert.equal(rows.length, 1);
    assert.equal(rows[0].spent, 4200);
    assert.equal(rows[0].logs.length, 2);
    const sums = buckets(rows[0].logs, ticks(month));
    assert.equal(sums[0], 600);
    assert.equal(sums.at(-1), 3600);
    assert.equal(sums.reduce((a, b) => a + b), 4200);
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
