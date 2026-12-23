import test from "node:test";
import assert from "node:assert/strict";
import { installDom, installTypeFilter } from "./dom.mts";
import { timeline } from "../../artifacts/frontend/ui/timeline.js";
import { details } from "../../artifacts/frontend/ui/views.js";
import { defaults, extent, selectRows } from "../../artifacts/frontend/state/report.js";
import { catalogs, directory, statusSelection } from "../../artifacts/frontend/state/catalog.js";
import { preferences, storageKey } from "../../artifacts/frontend/state/preferences.js";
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
    const rows = selectRows(source, range, defaults());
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
        resolved: statusColor === "green" ? new Date((start + end) / 2).toISOString() : null
    }));
    const rows = selectRows(tasks, range, { ...defaults(), mode: "created", order: "key", descending: false });
    const grid = timeline(rows, range);
    for (const [i, color] of colors.entries()) {
        const lane = grid.children[i + 1].children[1];
        const bar = lane.children.find(item => item.classList.contains("interval"));
        const tones = [...bar.classList].filter(name => name.startsWith("tone-"));
        assert.deepEqual(tones, color && color !== "other" ? ["tone-" + color] : []);
        assert.ok(bar.title.startsWith("Статус " + i + " · "));
        assert.equal(lane.children.some(item => item.classList.contains("finish")), color === "green");
    }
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
    const group = statusSelection(grouped, "id:8");
    assert.equal(group, "group:Active");
    assert.equal(statusSelection(separate, group, "id:8"), "id:8");
    assert.equal(statusSelection(separate, group, "id:99"), undefined);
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
    assert.equal(state.mergeTypes, false);
    merge.click();
    assert.equal(select.value, "id:8");
    assert.equal(field("issues").textContent, "1");
    assert.equal(load.mock.callCount(), 0);
});
