import test from "node:test";
import assert from "node:assert/strict";
import { flush, installDom, success } from "./dom.mts";
import { watchReport } from "../../artifacts/frontend/pages/updates.js";

function transport(window: object) {
    const hub = {
        starts: 0, stops: 0, fail: false,
        published: (_: string) => {}, restored: () => {}, closed: () => {},
        on(name, callback) {
            assert.equal(name, "ReportPublished");
            this.published = callback;
        },
        onreconnected(callback) { this.restored = callback; },
        onclose(callback) { this.closed = callback; },
        async start() {
            this.starts++;
            if (this.fail) throw new Error("offline");
        },
        async stop() { this.stops++; this.closed(); }
    };
    class HubConnectionBuilder {
        withUrl(url) { assert.equal(url, "/hubs/report"); return this; }
        withAutomaticReconnect() { return this; }
        build() { return hub; }
    }
    Object.assign(window, { signalR: { HubConnectionBuilder } });
    return hub;
}

test("ошибка старта и разрыв планируют один повтор, остановка исключает новые попытки", async t => {
    const { window, timers } = installDom(t);
    const hub = transport(window);
    hub.fail = true;
    const checks: (string | undefined)[] = [];
    const stop = watchReport("/hubs/report", version => checks.push(version));
    await flush();
    hub.closed();
    assert.equal(timers.size, 1);
    const [[key, retry]] = timers;
    timers.delete(key);
    hub.fail = false;
    await retry.run();
    hub.published("v2");
    hub.restored();
    assert.deepEqual(checks, [undefined, "v2", undefined]);
    hub.closed();
    assert.equal(timers.size, 1);
    stop();
    hub.published("v3");
    hub.restored();
    assert.equal(checks.length, 3);
    assert.equal(hub.stops, 1);
    assert.equal(hub.starts, 2);
    assert.equal(timers.size, 0);
});

test("SignalR обновляет выбранный период и обсуждение по ID, игнорирует дубли и позднюю загрузку, останавливается при выходе", async t => {
    const { window, document, field, redirects, timers } = installDom(t);
    const hub = transport(window);
    field("app").dataset = { hubUrl: "/hubs/report", loginUrl: "/login" };
    field("tasks-stat").dataset.stat = "issues";
    const now = new Date(2026, 2, 10, 12).getTime();
    t.mock.method(Date, "now", () => now);
    const date = new Date(now).toISOString();
    const report = (version: string, key: string, revision: string) => {
        const issue = {
            key, jiraId: "101", contentRevision: revision, project: "P", type: "Task", status: "Active",
            summary: "Review " + version, priority: "High", assigneeId: "a", assignee: "Alex", created: date,
            resolved: null, entries: [{ id: "11", started: date, seconds: 3600, authorId: "a", author: "Alex" }]
        };
        return success({ site: "https://example.invalid", updated: date, version, issues: [issue], projects: [],
            index: { participants: [{ id: "a", name: "Alex", assigned: 1, logs: 1 }], labels: [issue],
                tasks: 1, entries: 1, users: 1 }, more: false });
    };
    const status = (version: string) => success({ version, running: false });
    const comments = (text: string) => success({ loadedAt: date, value: {
        total: 1, comments: [{ id: "1", author: "Alex", created: date, text }]
    } });
    const late = Promise.withResolvers<Response>();
    const lateDescription = Promise.withResolvers<Response>();
    const descriptions = [];
    const replies = [success({ authenticated: true, token: "session" }), report("v1", "P-1", "a"), status("v1"),
        comments("Первый"), status("v2"), late.promise, status("v3"), report("v3", "P-3", "b"), comments("Новый"),
        status("v4"), report("v4", "P-3", "b"), success({})];
    const calls = [];
    t.mock.method(globalThis, "fetch", async (url, options) => {
        const query = new URLSearchParams(url);
        if (query.get("handler") === "Description") {
            descriptions.push({ key: query.get("key"), revision: query.get("revision"), signal: options.signal });
            if (descriptions.length === 1) return lateDescription.promise;
            return success({ body: { source: "Новое описание", text: "Новое описание" } });
        }
        calls.push({ query: new URLSearchParams(url), signal: options.signal });
        return replies.shift();
    });
    await import("../../artifacts/frontend/pages/index.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    await flush();
    field("tasks-stat").onclick();
    const [list] = field("insights-content").children;
    list.onclick({ target: list.children[0] });
    field("discuss").onclick();
    await flush();
    assert.match(field("comments").textContent, /Первый/);
    const first = field("comments").firstElementChild;
    const entry = field("details").querySelectorAll("[data-log]")[0];
    hub.published("v1");
    hub.published("v2");
    hub.published("v2");
    await flush();
    assert.equal(calls.length, 6);
    hub.published("v3");
    await flush();
    assert.equal(calls[5].signal.aborted, true);
    late.resolve(report("v2", "P-2", "stale"));
    lateDescription.resolve(success({ body: { source: "Старое", text: "Старое" } }));
    await flush();
    assert.deepEqual(descriptions.map(item => [item.key, item.revision]), [["P-1", "a"], ["P-3", "b"]]);
    assert.equal(descriptions[0].signal.aborted, true);
    assert.match(field("details").textContent, /Новое описание/);
    assert.doesNotMatch(field("details").textContent, /Старое/);
    assert.equal(field("drawer").open, true);
    assert.equal(field("discussion").open, true);
    assert.equal(field("discussion-key").textContent, "P-3");
    assert.match(field("comments").textContent, /Новый/);
    assert.match(field("details").textContent, /Review v3/);
    assert.equal(calls[8].query.get("key"), "P-3");
    assert.equal(calls[8].query.get("revision"), "b");
    assert.equal(calls[8].query.get("visible"), "1");
    assert.ok(field("comments").firstElementChild === first);
    assert.ok(field("details").querySelectorAll("[data-log]")[0] === entry);
    assert.equal(entry.dataset.issue, "P-3");
    for (const key of ["start", "end", "created", "done"])
        assert.equal(calls[7].query.get(key), calls[1].query.get(key));
    hub.restored();
    await flush();
    assert.match(field("details").textContent, /Review v4/);
    assert.equal(descriptions.length, 2);
    assert.equal(calls.length, 11);
    assert.equal(timers.size, 1);
    assert.equal([...timers.values()][0].delay, 30000);
    await field("logout").onclick();
    hub.published("v5");
    hub.closed();
    assert.equal(hub.stops, 1);
    assert.equal(timers.size, 0);
    assert.equal(calls.length, 12);
    assert.deepEqual(redirects, ["/login"]);
});
