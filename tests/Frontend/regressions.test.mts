import test from "node:test";
import assert from "node:assert/strict";
import { defaults, selectRows } from "../../artifacts/frontend/state/report.js";
import { directory, typeSelection, visiblePeople, catalogs } from "../../artifacts/frontend/state/catalog.js";
import { changedPage } from "../../artifacts/frontend/state/comment.js";
import { preferences } from "../../artifacts/frontend/state/preferences.js";
import { appliedPeriod, trendHeight } from "../../artifacts/frontend/state/range.js";
import { needsReport, readPeriod, refreshedTask } from "../../artifacts/frontend/state/publication.js";

const range = { start: 0, end: 10000, scale: "custom" };
const issue = { key: "P-1", type: "Task", typeId: "10", entries: [], created: new Date(0).toISOString(),
    resolved: new Date(100).toISOString(), status: "Done", priority: "High", assigneeId: "", assignee: "" };
const issues = [issue, { ...issue, typeId: "11", key: "P-2" }];

test("одноимённые типы выбираются раздельно по ID", () => {
    const choices = directory({ issues, projects: [] }).choices.type;
    assert.equal(choices.length, 2);
    assert.notEqual(choices[0][1], choices[1][1]);
    const filters = { ...defaults(), mode: "done", values: { type: choices.find(item => item[2] === "11")[0] } };
    assert.deepEqual(selectRows(issues, range, filters).map(row => row.issue.key), ["P-2"]);
});

test("объединение одноимённых типов учитывает все ID и строки без ID только в фильтре", () => {
    const source = [...issues, { ...issue, key: "P-3", typeId: null },
        { ...issue, key: "P-4", typeId: "20", type: "Task review" }];
    const report = { issues: source, projects: [] };
    const separate = directory(report);
    const grouped = directory(report, true);
    assert.deepEqual(grouped.choices.type.map(item => item[1]), ["Task", "Task review"]);
    assert.equal(grouped.types.size, 4);
    assert.equal(catalogs(report, grouped).find(item => item.title === "Типы задач").items().length, 4);
    const group = typeSelection(grouped, "id:11");
    const filters = { ...defaults(), mode: "done", values: { type: group } };
    assert.deepEqual(selectRows(source, range, filters).map(row => row.issue.key), ["P-1", "P-2", "P-3"]);
    assert.equal(typeSelection(separate, group, "id:11"), "id:11");
    assert.equal(typeSelection(separate, group, "id:20"), undefined);
    assert.equal(typeSelection(grouped, "id:20"), "id:20");
    assert.equal(typeSelection(directory({ issues: [issue] }, true), group), "id:10");
    assert.equal(typeSelection(directory({ issues: [] }, true), group), undefined);
});

test("при первом входе типы и статусы объединены по названию, сохранённый выбор независим", () => {
    const report = { issues: issues.map((item, i) => ({ ...item, statusId: String(i + 1) })) };
    for (const raw of [null, "{}", "{", '{"mergeTypes":"false","mergeStatuses":0}']) {
        const prefs = preferences(raw);
        const { choices } = directory(report, prefs.mergeTypes, prefs.mergeStatuses);
        assert.deepEqual(choices.type.map(([id]) => id), ["group:Task"]);
        assert.deepEqual(choices.status.map(([id]) => id), ["group:Done"]);
    }
    const separateTypes = preferences('{"mergeTypes":false}');
    assert.equal(separateTypes.mergeTypes, false);
    assert.equal(separateTypes.mergeStatuses, true);
    const separateStatuses = preferences('{"mergeStatuses":false}');
    assert.equal(separateStatuses.mergeTypes, true);
    assert.equal(separateStatuses.mergeStatuses, false);
    const previous = preferences('{"filters":{"values":{"type":"id:11"}}}');
    assert.equal(previous.mergeTypes, false);
    assert.equal(previous.filters.values.type, "id:11");
});

test("нулевые списания не рисуются, малые положительные значения различимы", () => {
    assert.equal(trendHeight(0, 3600), 0);
    assert.equal(trendHeight(1, 3600), 5);
    assert.equal(trendHeight(3600, 3600), 100);
});

test("ошибочные даты возвращаются к действующему интервалу", () => {
    assert.deepEqual(appliedPeriod("2026-03-10", "2026-03-01", range), { valid: false, range });
    assert.equal(appliedPeriod("", "2026-03-01", range).range, range);
    assert.equal(appliedPeriod("2026-03-01", "2026-03-01", range).valid, true);
});

test("сдвиг страниц обсуждения обнаруживается без ложного срабатывания при возврате", () => {
    const pages = [["a", "b"], ["c"]];
    assert.equal(changedPage(pages, 0, ["a", "b"], 3, 3), false);
    assert.equal(changedPage(pages, 1, ["b"], 3, 3), true);
    assert.equal(changedPage(pages, 2, ["a"], 3, 3), true);
    assert.equal(changedPage(pages, 1, ["c"], 4, 3), true);
    assert.equal(changedPage(pages, 0, ["a", "new"], 3, 3), true);
});

test("успешная публикация видна даже после следующей ошибки или рестарта", () => {
    assert.equal(needsReport("first", { version: "second", error: "ошибка" }), true);
    assert.equal(needsReport("first", { version: "first", error: null }), false);
    assert.equal(needsReport(undefined, { version: "first", error: null }), true);
});

test("карточка получает новое содержимое по ключу и закрывается при исчезновении", () => {
    const rows = [{ issue: { ...issue, summary: "Новое название" }, spent: 120 }];
    assert.equal(refreshedTask(rows, "P-1")?.spent, 120);
    assert.equal(refreshedTask(rows, "P-1")?.issue.summary, "Новое название");
    assert.equal(refreshedTask(rows, "P-2"), undefined);
});

test("получение страниц не смешивает две разные версии", async () => {
    const index = { tasks: 2 };
    const calls: unknown[] = [];
    const result = await readPeriod(async (offset, version) => {
        calls.push([offset, version]);
        return { version: "one", index: null, issues: [issues[offset]], more: offset === 0 };
    }, { version: "one", index });
    assert.deepEqual(calls, [[0, "one"], [1, "one"]]);
    assert.deepEqual(result.issues, issues);
    assert.equal(result.index, index);
    await assert.rejects(readPeriod(async offset => ({
        version: String(offset), index, issues: [issue], more: offset === 0
    })), /изменился/);
    await assert.rejects(readPeriod(async offset => ({
        version: "same", index, issues: offset ? [] : [issue], more: true
    })), /изменился/);
});

test("неактивные скрываются только без участия, полная история не меняется", () => {
    const participants = ["inactive", "present", "active", "unknown", "assigned"].map(id => ({
        id, name: id, logs: 1, assigned: 1, active: id === "unknown" ? null : id === "active"
    }));
    const data = { projects: [], issues: [], index: { participants, labels: [], users: 10, tasks: 2000, entries: 5000 } };
    const lookup = directory(data);
    const filtered = visiblePeople(lookup, [{ issue: { assigneeId: "assigned" }, logs: [{ authorId: "present" }] }]);
    for (const role of ["author", "assignee"]) {
        assert.deepEqual(filtered.choices[role].map(([id]) => id).sort(), ["active", "assigned", "present", "unknown"]);
        assert.equal(lookup.choices[role].length, 5);
    }
    const lists = catalogs(data, lookup);
    assert.equal(lists.find(list => list.remote === "user").count, 10);
    assert.equal(lists.find(list => list.remote === "issue").count, 2000);
    assert.equal(lists.find(list => list.remote === "log").count, 5000);
    assert.equal(preferences(null).hideInactive, false);
    assert.equal(preferences('{"hideInactive":true}').hideInactive, true);
});
