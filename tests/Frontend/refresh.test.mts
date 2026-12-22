import test from "node:test";
import assert from "node:assert/strict";
import { failure, flush, installDom, success } from "./dom.mts";

test("смена периода отменяет загрузку, поздний ответ не обновляет отчёт, 401 прекращает опрос", async t => {
    const { document, field, timers, redirects } = installDom(t);
    t.mock.method(Date, "now", () => new Date(2026, 11, 12).getTime());
    field("app").dataset.loginUrl = "/login";
    const pending = Promise.withResolvers<Response>();
    const report = {
        site: "https://example.invalid", updated: null, version: "v2", issues: [], projects: [],
        index: { participants: [], labels: [], tasks: 0, entries: 0, users: 0 }, more: false
    };
    const replies = [success({ token: "session", authenticated: true }), pending.promise,
        success(report), success({ running: false, version: "v2" }), failure(401, "Вход")];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    await import("../../artifacts/frontend/pages/index.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    await flush();
    const [url, options] = fetch.mock.calls[1].arguments;
    assert.equal(new URLSearchParams(url).get("start"), new Date(2026, 11, 1).toISOString());
    assert.equal(options.signal.aborted, false);
    assert.equal(field("progress").hidden, false);
    assert.equal(field("app").classList.contains("syncing"), true);
    assert.equal(field("app").classList.contains("loading-period"), true);

    field("next-month").onclick();
    await flush();
    assert.equal(options.signal.aborted, true);
    const [nextUrl, nextOptions] = fetch.mock.calls[2].arguments;
    assert.equal(new URLSearchParams(nextUrl).get("start"), new Date(2027, 0, 1).toISOString());
    assert.equal(field("stamp").textContent, "Нет загрузок");
    assert.equal(field("progress").hidden, true);
    assert.equal(field("app").classList.contains("syncing"), false);
    assert.equal(field("app").classList.contains("loading-period"), false);
    pending.resolve(success({ ...report, version: "v1", warning: "Старые данные" }));
    await flush();
    assert.equal(field("warning").hidden, true);
    assert.equal(field("progress").hidden, true);
    assert.equal(fetch.mock.callCount(), 4);
    assert.equal(timers.size, 1);

    await field("sync").onclick();
    assert.equal(nextOptions.signal.aborted, true);
    assert.equal(timers.size, 0);
    assert.equal(field("app").hidden, true);
    assert.deepEqual(redirects, ["/login"]);
});
