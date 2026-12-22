import test from "node:test";
import assert from "node:assert/strict";
import { RequestError, sendJsonRequest } from "../../artifacts/frontend/shared/http.js";
import { readPeriod } from "../../artifacts/frontend/state/publication.js";

test("GET кодирует ключ, сохраняет обработчик и передаёт отмену без тела", async t => {
    const controller = new AbortController();
    const fetch = t.mock.method(globalThis, "fetch", async () => Response.json({ success: true, data: 0 }));

    const result = await sendJsonRequest("Comment", undefined, undefined,
        { key: "А & ?", handler: "Other" }, controller.signal);

    assert.equal(result, 0);
    assert.equal(fetch.mock.callCount(), 1);
    const [url, options] = fetch.mock.calls[0].arguments;
    assert.equal(url, "?key=%D0%90+%26+%3F&handler=Comment");
    assert.equal(options.method, "GET");
    assert.equal(options.cache, "no-store");
    assert.equal(options.body, undefined);
    assert.deepEqual(options.headers, {});
    assert.equal(options.signal, controller.signal);
});

test("POST передаёт исходную форму и antiforgery только в заголовке", async t => {
    const body = new FormData();
    body.set("version", "v1");
    const fetch = t.mock.method(globalThis, "fetch", async () => Response.json({ success: true, data: false }));

    assert.equal(await sendJsonRequest("Restore", "test-token", body), false);

    const [url, options] = fetch.mock.calls[0].arguments;
    assert.equal(url, "?handler=Restore");
    assert.equal(options.method, "POST");
    assert.equal(options.body, body);
    assert.deepEqual(options.headers, { "X-CSRF-TOKEN": "test-token" });
});

test("ошибки JSON, HTML, противоречивого статуса и лимита попыток различимы", async t => {
    const replies = [
        Response.json({ success: false, message: "Требуется вход" }, { status: 401 }),
        new Response("<html>", { status: 502 }),
        Response.json({ success: true, data: "hidden" }, { status: 500 }),
        new Response(null, { status: 429 }),
        new Response("{", { headers: { "Content-Type": "application/json" } })
    ];
    t.mock.method(globalThis, "fetch", async () => replies.shift());

    for (const [status, message] of [[401, /Требуется вход/], [502, /Сессия/], [500, /Ошибка запроса/], [429, /минуту/]]) {
        await assert.rejects(sendJsonRequest("Status"), error =>
            error instanceof RequestError && error.status === status && message.test(error.message));
    }
    await assert.rejects(sendJsonRequest("Status"), SyntaxError);
    assert.equal(replies.length, 0);
});

test("отмена чтения отчёта не приводит к следующему запросу", async t => {
    const controller = new AbortController();
    const fetch = t.mock.method(globalThis, "fetch", async (_, options) => options.signal.throwIfAborted());
    controller.abort();

    await assert.rejects(readPeriod(() =>
        sendJsonRequest("Report", undefined, undefined, {}, controller.signal)), { name: "AbortError" });

    assert.equal(fetch.mock.callCount(), 1);
});

test("страницы одной версии собираются по фактическому смещению с сохранённым индексом", async () => {
    const calls = [];
    const previous = { version: "v1", index: { tasks: 3 } };
    const result = await readPeriod(async (offset, version) => {
        calls.push([offset, version]);
        return { version, issues: offset ? ["C"] : ["A", "B"], more: !offset };
    }, previous);

    assert.deepEqual(calls, [[0, "v1"], [2, "v1"]]);
    assert.deepEqual(result.issues, ["A", "B", "C"]);
    assert.equal(result.index, previous.index);
    assert.equal(result.more, false);
});

test("нет индекса новой версии или нет продвижения страницы — чтение прекращается", async () => {
    await assert.rejects(readPeriod(async () => ({ version: "v2" }),
        { version: "v1", index: {} }), /Справочники/);
    let count = 0;
    await assert.rejects(readPeriod(async () => {
        assert.ok(++count <= 2);
        return { version: "v1", index: {}, more: true, issues: count === 1 ? ["A"] : [] };
    }), /изменился отчёт/);
    assert.equal(count, 2);
});
