import test from "node:test";
import assert from "node:assert/strict";
import { installTypeFilter } from "./dom.mts";
import { defaults, facets, selectRows } from "../../artifacts/frontend/state/report.js";
import { directory, labelSelection } from "../../artifacts/frontend/state/catalog.js";
import { preferences, storageKey } from "../../artifacts/frontend/state/preferences.js";

const range = { start: 0, end: 10000, scale: "custom" };
const date = new Date(0).toISOString();
const issue = {
    key: "P-1", project: "P", type: "Баг", typeId: "1", status: "Открыта", statusId: "7",
    priority: "Средний", assigneeId: "", assignee: "", summary: "Пример", created: date, resolved: date,
    entries: ["a", "b", "c"].map((authorId, index) => ({
        id: authorId, started: date, authorId, author: "Автор " + authorId, seconds: (index + 1) * 60
    }))
};
const other = { ...issue, key: "Q-1", project: "Q", type: "Задача", typeId: "2",
    status: "Решена", statusId: "8", priority: "Высокий", assigneeId: "u", assignee: "Участник" };

test("шесть фильтров объединяют значения внутри поля и пересекают поля, время считается по авторам", () => {
    const values = { project: ["P", "Q"], type: ["group:Баг", "id:2"], status: ["id:7", "group:Решена"],
        priority: ["Средний", "Высокий"], assignee: ["-", "u"], author: ["a", "c"] };
    const filters = { ...defaults(), values, min: 4 / 60, max: 4 / 60 };
    const issues = [issue, other, { ...issue, key: "R-1", project: "R" }, { ...other, key: "P-3", status: "Отказ", statusId: "9" },
        { ...other, key: "P-4", priority: "Низкий" }, { ...other, key: "P-5", assigneeId: "z" },
        { ...issue, key: "P-6", typeId: "4", type: "Идея" }, { ...other, key: "P-7", entries: [issue.entries[1]] }];
    for (const mode of ["work", "created", "done"]) {
        const rows = selectRows(issues, range, { ...filters, mode });
        assert.deepEqual(rows.map(row => row.issue.key), ["P-1", "Q-1"]);
        for (const row of rows) {
            assert.deepEqual(row.logs.map(log => log.id), ["a", "c"]);
            assert.equal(row.spent, 240);
        }
    }
    assert.equal(issue.entries.length, 3);
    assert.deepEqual(preferences(JSON.stringify({ filters, mergeStatuses: true })).filters.values, values);
    const dirty = preferences(JSON.stringify({ filters: { values: {
        type: ["id:1", "id:1", 1, null, ""], project: [], author: "b", priority: {} } } }));
    assert.deepEqual(dirty.filters.values, { type: "id:1", author: "b" });
});

test("при разделении восстанавливаются прежние ID и все варианты новой группы", () => {
    const report = { issues: [issue, { ...issue, typeId: "3", statusId: "9" }, { ...issue, typeId: null, statusId: null },
        other, { ...other, typeId: "4", statusId: "10" }] };
    const merged = directory(report, true, true);
    const split = directory(report, false, false);
    for (const [field, ids, names, added] of [
        ["type", ["id:1", "name:Баг"], ["group:Баг", "group:Задача"], ["id:2", "id:4"]],
        ["status", ["id:7", "name:Открыта"], ["group:Открыта", "group:Решена"], ["id:8", "id:10"]]
    ]) {
        assert.equal(labelSelection(merged, field, ids), names[0]);
        assert.deepEqual(labelSelection(split, field, names, ids), [...ids, ...added]);
        assert.deepEqual(labelSelection(split, field, names[1]), added);
    }
});

test("поиск добавляет все совпадения, сохраняет другие отметки, иконки и позицию списка", async t => {
    const { field, saved, select, showTypes } = installTypeFilter(t, "type");
    const { bindDashboard, setReport, reportQuery } = await import("../../artifacts/frontend/pages/dashboard.js");
    saved.set(storageKey, JSON.stringify({ view: "table", filters: { mode: "created" } }));
    const load = t.mock.fn();
    bindDashboard(load, assert.fail);
    const { start } = reportQuery();
    const issues = ["Баг", "Задача", "Подзадача", "Идея"].map((type, i) => ({
        ...issue, type, typeId: String(i + 1), key: "P-" + i, created: start, resolved: null, entries: []
    }));
    function publish(version: string, rows = issues) {
        setReport({ issues: rows, version, projects: [], updated: start,
            index: { labels: rows, participants: [], tasks: rows.length, entries: 0, users: 0 } });
    }
    publish("v1");
    for (const key of facets) assert.equal(field(key).multiple, true);
    assert.equal(field("mode").multiple, undefined);
    const { trigger, search, list, popup, found } = showTypes();
    assert.equal(found.hidden, true);
    const all = list.children[0];
    assert.equal(all.getAttribute("aria-checked"), "true");
    const bug = list.children.find(item => item.textContent === "Баг");
    assert.equal(bug.getAttribute("role"), "checkbox");
    assert.equal(bug.firstElementChild.src, "?handler=TypeIcon&id=1");
    const icon = bug.firstElementChild;
    publish("v1");
    assert.equal(list.children.find(item => item.textContent === "Баг"), bug);
    assert.equal(bug.firstElementChild, icon);
    bug.click();
    assert.equal(bug.getAttribute("aria-checked"), "true");
    assert.equal(all.getAttribute("aria-checked"), "false");
    assert.equal(field("issues").textContent, "1");
    search.value = " ЗАДАЧ ";
    search.oninput();
    assert.equal(list.children.length, 2);
    assert.equal(found.hidden, false);
    assert.equal(found.disabled, false);
    list.scrollTop = 42;
    found.click();
    assert.equal(found.disabled, true);
    assert.equal(list.scrollTop, 42);
    assert.equal(popup.open, true);
    assert.equal(trigger.textContent, "Выбрано 3");
    assert.equal(trigger.title, "Баг, Задача, Подзадача");
    assert.equal(field("issues").textContent, "3");
    assert.equal(field("count").textContent, "1");
    assert.deepEqual(preferences(saved.get(storageKey)).filters.values.type, ["id:1", "id:2", "id:3"]);
    assert.ok(list.children.every(item => item.getAttribute("aria-checked") === "true"));
    publish("v2", issues.filter(item => item.typeId !== "3"));
    assert.equal(list.children.length, 1);
    assert.equal(list.children[0].firstElementChild.src, "?handler=TypeIcon&id=2");
    assert.equal(search.value, " ЗАДАЧ ");
    assert.equal(trigger.textContent, "Баг, Задача");
    assert.equal(field("issues").textContent, "2");
    search.focus();
    popup.onkeydown({ key: "Enter" });
    assert.equal(trigger.textContent, "Баг");
    assert.equal(found.disabled, false);
    search.value = "несуществующий";
    search.oninput();
    assert.equal(found.hidden, true);
    assert.match(list.textContent, /Ничего не найдено/);
    search.value = "";
    search.oninput();
    list.children[1].click();
    assert.equal(trigger.textContent, "Все");
    assert.equal(field("issues").textContent, "3");
    list.children[1].click();
    list.children[2].click();
    list.children[0].click();
    assert.equal(select.selectedOptions.length, 1);
    assert.equal(select.value, "");
    assert.equal(field("count").textContent, "");
    list.children[1].click();
    list.children[2].click();
    field("reset").click();
    assert.equal(select.value, "");
    assert.equal(field("issues").textContent, "3");
    select.options[1].selected = true;
    select.onchange();
    assert.equal(select.value, "id:1");
    assert.equal(field("issues").textContent, "1");
    select.options[0].selected = true;
    select.onchange();
    assert.equal(select.selectedOptions.length, 1);
    assert.equal(field("issues").textContent, "3");
    assert.equal(load.mock.callCount(), 0);
});
