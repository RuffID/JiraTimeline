import test from "node:test";
import assert from "node:assert/strict";
import { failure, flush, installDom, success } from "./dom.mts";

test("обновление из карточки меняет задачу и итоги без загрузки комментариев", async t => {
    const { document, field, timers } = installDom(t);
    const now = new Date(2026, 2, 10, 12).getTime();
    t.mock.method(Date, "now", () => now);
    field("tasks-stat").dataset.stat = "issues";
    const date = new Date(now).toISOString();
    const log = { id: "11", started: date, seconds: 3600, authorId: "a", author: "Alex" };
    const issue = {
        key: "P-1", project: "P", type: "Task", typeId: "7", status: "Done", priority: "High",
        summary: "Review", assigneeId: "a", assignee: "Alex", created: date, resolved: date, entries: [log]
    };
    const changed = { ...issue, summary: "Updated", status: "Closed", entries: [{ ...log, id: "22", seconds: 7200 }] };
    const report = (version: string, issues: typeof issue[]) => ({
        site: "https://example.invalid", updated: date, version, issues, more: false, projects: [],
        index: { participants: [{ id: "a", name: "Alex", assigned: 1, logs: 1 }], labels: issues,
            tasks: issues.length, entries: issues.length, users: 1 }
    });
    const idle = (version: string, error: string | null = null) => success({ version, running: false, error });
    const replies = [
        success({ token: "token", authenticated: true }), success(report("v1", [issue])), idle("v1"),
        success({}), success({ running: true, refreshingIssue: true }), idle("v2"), success(report("v2", [changed])),
        success({}), idle("v2", "Ошибка Jira"), failure(409, "Занято"),
        success({}), idle("v2"), success({}), idle("v3"), success(report("v3", []))
    ];
    const calls = [];
    t.mock.method(globalThis, "fetch", async (url, options) => {
        calls.push({ handler: new URLSearchParams(url).get("handler"), ...options });
        return replies.shift();
    });
    await import("../../artifacts/frontend/pages/index.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    await flush();
    field("tasks-stat").onclick();
    const [list] = field("insights-content").children;
    list.onclick({ target: list.children[0] });
    const button = field("issue-refresh");
    const status = field("issue-refresh-state");
    const drawer = field("drawer");
    const details = field("details");
    assert.equal(drawer.open, true);
    const stamp = field("stamp").textContent;
    await button.onclick();
    assert.equal(calls[3].handler, "RefreshIssue");
    assert.equal(calls[3].method, "POST");
    assert.equal(calls[3].headers["X-CSRF-TOKEN"], "token");
    assert.deepEqual(Object.fromEntries(calls[3].body), { key: "P-1", version: "v1" });
    assert.equal(button.disabled, true);
    assert.equal(field("sync").disabled, true);
    assert.match(status.textContent, /Обновление/);
    const [[id, poll]] = timers;
    assert.equal(poll.delay, 1800);
    timers.delete(id);
    await poll.run();
    await flush();
    assert.equal(button.disabled, false);
    assert.equal(drawer.open, true);
    assert.match(details.textContent, /Updated/);
    assert.match(details.textContent, /Closed/);
    assert.match(details.textContent, /Всего · 2 ч/);
    assert.equal(details.querySelectorAll("[data-log]")[0].dataset.log, "22");
    assert.equal(field("hours").textContent, "2 ч");
    assert.equal(field("stamp").textContent, stamp);
    assert.match(status.textContent, /обновлены/);

    await button.onclick();
    assert.equal(calls[7].body.get("version"), "v2");
    assert.equal(status.textContent, "Ошибка Jira");
    assert.match(details.textContent, /Updated/);
    await button.onclick();
    assert.equal(status.textContent, "Занято");
    assert.equal(button.disabled, false);
    await button.onclick();
    assert.match(status.textContent, /обновлены/);
    assert.equal(calls.filter(call => call.handler === "Report").length, 2);

    await button.onclick();
    assert.equal(drawer.open, false);
    assert.match(field("change").textContent, /Задача больше не входит/);
    assert.equal(field("issues").textContent, "0");
    assert.ok(calls.every(call => ["Session", "Report", "Status", "RefreshIssue"].includes(call.handler)));
    assert.equal(replies.length, 0);
});
