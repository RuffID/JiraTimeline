import test from "node:test";
import assert from "node:assert/strict";
import { installDom, installTypeFilter } from "./dom.mts";
import { timeline } from "../../artifacts/frontend/ui/timeline.js";
import { statusIntervals, issueEnd } from "../../artifacts/frontend/state/statusHistory.js";
import { details } from "../../artifacts/frontend/ui/views.js";
import { defaults, extent, selectRows } from "../../artifacts/frontend/state/report.js";
import { catalogs, directory, labelSelection } from "../../artifacts/frontend/state/catalog.js";
import { preferences, storageKey } from "../../artifacts/frontend/state/preferences.js";
import { caption } from "../../artifacts/frontend/state/range.js";
import { workbookRequest } from "../../artifacts/frontend/state/export.js";

const start = +new Date(2026, 2, 1);
const end = +new Date(2026, 2, 2);
const range = { start, end, scale: "day" };
const date = new Date(start).toISOString();
const next = new Date(end).toISOString();
const open = { key: "P-1", summary: "First", project: "P", created: date, resolved: null,
    type: "Task", typeId: "1", status: "Active", statusId: "7", statusColor: "blue",
    priority: "High", entries: [], assigneeId: "", assignee: "" };
const second = { ...open, key: "P-2", typeId: "2", statusId: "8", statusColor: "yellow" };
const legacy = { ...open, key: "P-3", statusId: null };
const report = { issues: [open, second, legacy], projects: [] };

test("открытые задачи отбираются по работе и созданию, но не по решению", () => {
    const work = { ...second, entries: [{ started: date, seconds: 60 }, { started: next, seconds: 120 }] };
    const done = { ...open, key: "P-4", resolved: date, status: "Done" };
    const source = [open, work, done, { ...legacy, created: next }];
    const rows = selectRows(source, range, { ...defaults(), mode: "work" });
    assert.deepEqual(rows.map(row => row.spent), [60]);
    assert.equal(rows[0].duration, null);
    assert.deepEqual(selectRows(source, range, { ...defaults(), mode: "done" }).map(row => row.issue.key), ["P-4"]);
    const created = { ...defaults(), mode: "created", order: "resolved" };
    const tasks = selectRows(source, range, created);
    assert.deepEqual(tasks.map(row => row.issue.key), ["P-4", "P-1", "P-2"]);
    assert.equal(tasks[2].spent, 180);
    assert.equal(extent([tasks[1]], range, end).end, +new Date(2026, 2, 3));
    const { payload } = workbookRequest({ version: "v", rows: tasks, range, filters: created });
    assert.equal(payload.created, true);
    assert.equal(payload.done, false);
    assert.equal(payload.seconds, 180);
});

test("у открытой задачи полоса заканчивается у снимка без флажка, дата и длительность пусты", t => {
    const { field } = installDom(t);
    const rows = selectRows([open], range, { ...defaults(), mode: "created" });
    const grid = timeline(rows, range, undefined, (start + end) / 2);
    const lane = grid.children[1].children[1];
    const bar = lane.children.find(item => item.classList.contains("interval"));
    assert.equal(bar.style.width, "50%");
    assert.equal(lane.children.some(item => item.classList.contains("finish")), false);
    details(rows[0], "https://example.invalid");
    assert.match(field("details").textContent, /Решена—Длительность—/);
});

test("полоса срока использует цвет статуса Jira, неизвестные цвета не меняют палитру", t => {
    installDom(t);
    const colors = ["blue", "yellow", "green", "blue-gray", "red", null, "other"];
    const tasks = colors.map((statusColor, i) => ({
        ...open, key: "P-" + i, statusColor, status: "Статус " + i,
        history: { observedAt: next, changes: [] },
        resolved: statusColor === "green" ? new Date((start + end) / 2).toISOString() : null
    }));
    const rows = selectRows(tasks, range, { ...defaults(), mode: "created", order: "key", descending: false });
    const grid = timeline(rows, range);
    for (const [i, color] of colors.entries()) {
        const lane = grid.children[i + 1].children[1];
        const bar = lane.children.find(item => item.classList.contains("interval"));
        assert.equal(bar.children.length, 1);
        const [slice] = bar.children;
        const tones = [...slice.classList].filter(name => name.startsWith("tone-"));
        assert.deepEqual(tones, color && color !== "other" ? ["tone-" + color] : []);
        assert.ok(slice.title.startsWith("Статус " + i + " · "));
        assert.equal(lane.children.some(item => item.classList.contains("finish")), color === "green");
    }
});

test("переходы после повторного открытия сохраняют границы, цвета, короткий интервал и полную длительность", t => {
    installDom(t);
    const time = ms => new Date(start + ms).toISOString();
    const a = { id: "7", name: "Открыта", color: "blue" };
    const b = { id: "8", name: "Готово", color: "green" };
    const task = { ...open, created: time(-3600000), history: { observedAt: time(7200000), changes: [
        { at: time(3600000), from: a, to: b },
        { at: time(3600250), from: b, to: a }
    ] } };
    const visible = { ...range, end: start + 5400000 };
    const finish = issueEnd(task, start);
    assert.equal(finish, start + 7200000);
    const parts = statusIntervals(task, visible, finish);
    assert.deepEqual(parts.map(item => item.status.id), ["7", "8", "7"]);
    assert.deepEqual(parts.map(item => item.to - item.from), [7200000, 250, 3599750]);
    assert.equal(parts[0].left, 0);
    assert.equal(parts[1].width, 100 * 250 / 5400000);
    assert.equal(parts[2].left + parts[2].width, 100);
    const grid = timeline([{ issue: task, logs: [], spent: 0 }], visible, undefined, start);
    const lane = grid.children[1].children[1];
    const bar = lane.children.find(item => item.classList.contains("interval"));
    const [first, short, last] = bar.children;
    assert.ok(first.classList.has("tone-blue"));
    assert.ok(first.children[0].classList.has("status-blend"));
    assert.ok(first.children[0].classList.has("tone-green"));
    assert.ok(last.classList.has("tone-blue"));
    assert.match(first.title, /Открыта .*→.*2 ч/);
    assert.match(short.title, /Готово .*250 мс/);
    bar.onpointerenter();
    assert.match(first.title, /Готово .*250 мс/);
    assert.match(last.title, /Готово .*250 мс/);
    assert.equal(short.style.width, parts[1].width + "%");
    assert.ok(bar.classList.has("past") && bar.classList.has("future"));
    assert.equal(lane.children.some(item => item.classList.has("finish")), false);
});

test("неизвестный журнал и разрыв цепочки не подменяются текущим статусом", () => {
    const first = { id: "1", name: "Первый", color: null };
    const second = { id: "2", name: "Второй", color: "yellow" };
    const at = ms => new Date(start + ms).toISOString();
    assert.equal(statusIntervals(open, range, end)[0].status, null);
    const issue = { ...open, resolved: at(4000), history: { observedAt: next, changes: [
        { from: first, to: second, at: at(1000) },
        { from: first, to: second, at: at(2000) },
        { from: second, to: first, at: at(2000) },
        { from: first, to: second, at: at(4000) }
    ] } };
    const finish = issueEnd(issue, end);
    assert.equal(finish, start + 4000);
    const visible = statusIntervals(issue, range, finish);
    assert.deepEqual(visible.map(part => part.status), [first, null, first]);
    assert.deepEqual(visible.map(part => part.width), [25, 25, 50]);
    assert.deepEqual(statusIntervals(issue, { ...range, start: finish }, finish), []);
});

test("справочник статусов сохраняет ID и старые записи при независимой группировке фильтров", () => {
    const separate = directory(report, true);
    const grouped = directory(report, false, true);
    assert.equal(separate.choices.type.length, 1);
    assert.equal(grouped.choices.type.length, 2);
    assert.equal(separate.choices.status.length, 3);
    assert.deepEqual(separate.choices.status.find(([key]) => key === "id:8"), ["id:8", "Active · 8", "yellow"]);
    assert.equal(grouped.choices.status.length, 1);
    assert.equal(catalogs(report, grouped).find(item => item.title === "Статусы").items().length, 3);
    const group = labelSelection(grouped, "status", "id:8");
    assert.equal(group, "group:Active");
    assert.equal(labelSelection(separate, "status", group, "id:8"), "id:8");
    assert.deepEqual(labelSelection(separate, "status", group, "id:99"), ["id:7", "id:8", "name:Active"]);
    const keys = status => selectRows(report.issues, range, { ...defaults(), mode: "created", values: { status } })
        .map(row => row.issue.key);
    assert.deepEqual(keys(group), ["P-1", "P-2", "P-3"]);
    assert.deepEqual(keys("name:Active"), ["P-3"]);
    assert.deepEqual(keys("id:7"), ["P-1"]);
    const old = preferences(JSON.stringify({ filters: { values: { status: "Active" } } }));
    assert.equal(old.mergeStatuses, true);
    assert.equal(old.filters.values.status, group);
});

test("переключатель статуса восстанавливает ID и сохраняет режим без повторной загрузки", async t => {
    const { field, saved, select, showTypes } = installTypeFilter(t, "status");
    const { bindDashboard, setReport, reportQuery } = await import("../../artifacts/frontend/pages/dashboard.js");
    saved.set(storageKey, JSON.stringify({ view: "table", mergeStatuses: false,
        filters: { mode: "created", values: { status: "id:8" } } }));
    const load = t.mock.fn();
    bindDashboard(load, t.mock.fn());
    const query = reportQuery();
    assert.equal(query.created, "true");
    assert.equal(query.done, "false");
    const issues = report.issues.map(issue => ({ ...issue, created: query.start }));
    setReport({ issues, projects: [], version: "v1", updated: query.end,
        index: { labels: issues, participants: [], tasks: 3, entries: 0, users: 0 } });
    assert.equal(field("issues").textContent, "1");
    const { merge } = showTypes();
    merge.click();
    assert.equal(field("issues").textContent, "3");
    assert.equal(merge.textContent, "Разделить по ID");
    const state = preferences(saved.get(storageKey));
    assert.equal(state.mergeStatuses, true);
    assert.equal(state.mergeTypes, true);
    merge.click();
    assert.equal(select.value, "id:8");
    assert.equal(field("issues").textContent, "1");
    assert.equal(load.mock.callCount(), 0);
});

test("без настроек первый запрос и список режимов используют «Все»", async t => {
    const { field, saved } = installDom(t);
    const { bindDashboard, setReport, reportQuery } = await import("../../artifacts/frontend/pages/dashboard.js");
    assert.equal(saved.has(storageKey), false);
    bindDashboard(t.mock.fn(), t.mock.fn());
    const query = reportQuery();
    assert.deepEqual([query.all, query.created, query.done], ["true", "false", "false"]);
    const issues = [{ ...open, created: query.start }];
    setReport({ issues, projects: [], version: "first", updated: query.end,
        index: { labels: issues, participants: [], tasks: 1, entries: 0, users: 0 } });
    assert.equal(field("mode").value, "all");
    assert.equal(field("issues").textContent, "1");
    assert.equal(preferences(saved.get(storageKey)).filters.mode, "all");
});

test("режим «Все» перезагружает период, сохраняется и не расширяет график до даты создания", async t => {
    const { field, saved } = installDom(t);
    const { bindDashboard, setReport, reportQuery } = await import("../../artifacts/frontend/pages/dashboard.js");
    saved.set(storageKey, JSON.stringify({ view: "table", filters: { mode: "work" } }));
    const load = t.mock.fn();
    bindDashboard(load, t.mock.fn());
    const query = reportQuery();
    assert.equal(query.all, "false");
    field("mode").value = "all";
    field("mode").onchange();
    assert.equal(load.mock.callCount(), 1);
    assert.deepEqual(reportQuery(), { ...query, created: "false", done: "false", all: "true" });
    const issues = [{ ...open, created: new Date(Date.parse(query.start) - 86400000).toISOString(), resolved: query.start }];
    setReport({ issues, projects: [], version: "v1", updated: query.end,
        index: { labels: issues, participants: [], tasks: 1, entries: 0, users: 0 } });
    assert.equal(field("issues").textContent, "1");
    assert.equal(preferences(saved.get(storageKey)).filters.mode, "all");
    assert.match(field("scope").textContent, /часы только за период/);
    const month = { start: Date.parse(query.start), end: Date.parse(query.end), scale: "month" };
    assert.equal(field("trend-label").textContent, "Списания · " + caption(month));
});
