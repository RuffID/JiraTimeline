import test from "node:test";
import assert from "node:assert/strict";
import { failure, flush, installDom, replaceGlobal, success } from "./dom.mts";
import { storageKey } from "../../artifacts/frontend/state/preferences.js";

test("вход требует токен, разблокирует форму после отказа и очищает её при успехе", async t => {
    const { document, field, redirects, saved } = installDom(t);
    const settings = JSON.stringify({ theme: "midnight", filters: { text: "P-7" } });
    saved.set(storageKey, settings);
    const form = field("login");
    form.dataset.target = "/dashboard";
    let resets = 0;
    form.reset = () => resets++;
    let token = "";
    let rememberMe = false;
    replaceGlobal(t, "FormData", class extends FormData {
        constructor(source) {
            super();
            assert.equal(source, form);
            this.set("__RequestVerificationToken", token);
            if (rememberMe) this.set("rememberMe", "true");
        }
    });
    const replies = [failure(401, "Нет доступа"), success("bootstrap")];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    await import("../../artifacts/frontend/pages/login.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    assert.equal(document.body.classList.contains("theme-midnight"), true);
    assert.equal(document.body.dataset.bsTheme, "dark");
    const submit = () => {
        const event = new Event("submit", { cancelable: true });
        form.onsubmit(event);
        assert.equal(event.defaultPrevented, true);
    };

    submit();
    assert.match(field("error").textContent, /токен/);
    assert.equal(fetch.mock.callCount(), 0);
    token = "login-token";
    submit();
    assert.equal(field("signin").disabled, true);
    await flush();
    assert.equal(field("error").textContent, "Нет доступа");
    assert.equal(field("signin").disabled, false);
    assert.equal(resets, 0);
    assert.deepEqual(redirects, []);
    assert.equal(fetch.mock.calls[0].arguments[1].body.has("rememberMe"), false);

    rememberMe = true;
    submit();
    await flush();
    assert.equal(fetch.mock.callCount(), 2);
    const [url, options] = fetch.mock.calls[1].arguments;
    assert.equal(url, "?handler=Login");
    assert.equal(options.headers["X-CSRF-TOKEN"], token);
    assert.equal(options.body.get("rememberMe"), "true");
    assert.equal(resets, 1);
    assert.equal(saved.get(storageKey), settings);
    assert.deepEqual(redirects, ["/dashboard"]);
});

test("сессия, фильтры, обновление, настройки и выход работают на одной версии отчёта", async t => {
    const { document, field, window, redirects, timers, saved } = installDom(t);
    const now = new Date(2026, 2, 10, 12).getTime();
    t.mock.method(Date, "now", () => now);
    field("app").dataset.loginUrl = "/login";
    const stopVisibility = t.mock.fn();
    const stopChanges = t.mock.fn();
    replaceGlobal(t, "IntersectionObserver", class { disconnect = stopVisibility; });
    replaceGlobal(t, "MutationObserver", class { observe() {} disconnect = stopChanges; });
    field("table").dataset.view = "table";
    field("board").dataset.view = "board";
    field("projects").dataset.group = "projects";
    field("people-stat").dataset.stat = "people";
    field("tasks-stat").dataset.stat = "issues";
    field("hours-stat").dataset.stat = "hours";
    const date = new Date(now).toISOString();
    const issue = {
        key: "P-1", project: "P", type: "Task", typeId: "7", status: "Done", priority: "High",
        summary: "Review", assigneeId: "a", assignee: "Alex", created: date, resolved: date,
        entries: [{ id: "11", started: date, seconds: 3660, authorId: "a", author: "Alex" }]
    };
    const report = {
        site: "https://example.invalid", updated: date, version: "v1", issues: [issue], more: false,
        projects: [{ id: "7", key: "P", name: "Portal" }], previousUpdated: date,
        index: { participants: [{ id: "a", name: "Alex", assigned: 1, logs: 1 }], labels: [issue],
            tasks: 1, entries: 1, users: 1 }
    };
    const settings = { enabled: true, time: "15:45", zone: "UTC", serverTime: "12:00" };
    const replies = [
        success({ token: "session-token", authenticated: true }), success(report),
        success({ running: false, version: "v1" }), success(settings), failure(400, "Проверьте время"),
        success(settings), failure(409, "Занято"), success({ running: true, projects: 1, count: 3 }),
        success({}), success({ running: false, version: "v2" }),
        success({ ...report, version: "v2", issues: [], warning: "Меньше данных" }),
        success({}), success({ running: false, version: "v2", checkedAt: date }),
        success({}), success({ running: false, version: "v2", checkedAt: new Date(now + 600000).toISOString() }),
        success("anonymous")
    ];
    const calls = [];
    t.mock.method(globalThis, "fetch", async (url, options) => {
        const query = new URLSearchParams(url);
        calls.push({ handler: query.get("handler"), query, ...options });
        return replies.shift();
    });

    await import("../../artifacts/frontend/pages/index.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    await flush();

    assert.equal(field("error").textContent, "");
    assert.deepEqual(calls.map(x => x.handler), ["Session", "Report", "Status"]);
    assert.equal(calls[1].query.get("offset"), "0");
    assert.equal(calls[1].query.get("start"), new Date(2026, 2, 1).toISOString());
    assert.equal(field("hours").textContent, "1 ч 1 мин");
    assert.equal(field("page").textContent, "1–1 из 1");
    assert.equal(field("sync").disabled, false);
    assert.equal(timers.size, 1);
    field("find").value = "missing";
    field("find").oninput();
    assert.equal(field("issues").textContent, "0");
    field("reset").onclick();
    field("table").onclick();
    assert.match(field("content").textContent, /Review/);
    field("people-stat").onclick();
    assert.match(field("insights-content").textContent, /Alex/);
    field("insights").close();
    field("hours-stat").onclick();
    assert.equal(field("insights-title").textContent, "Списано · 1 ч 1 мин");
    field("insight-sort").onclick();
    assert.match(field("insight-sort").textContent, /↑/);
    field("insights").close();
    field("tasks-stat").onclick();
    assert.equal(field("insights-title").textContent, "Задачи · 1");
    const [list] = field("insights-content").children;
    list.onclick({ target: list.children[0] });
    assert.equal(field("drawer").open, true);
    assert.equal(field("link").href, "https://example.invalid/browse/P-1");
    assert.equal(field("details").querySelectorAll("[data-log]")[0].dataset.log, "11");
    assert.match(field("details").textContent, /В выборке · 1 ч 1 мин/);
    field("projects").onclick();
    assert.match(field("content").textContent, /Portal/);
    field("board").onclick();
    const [row] = field("content").querySelectorAll("[data-drill]");
    field("content").onclick({ target: row });
    assert.equal(field("return").hidden, false);
    field("return").onclick();
    assert.equal(field("return").hidden, true);
    assert.equal(saved.size, 1);
    assert.equal(calls.length, 3);

    await field("settings").onclick();
    assert.equal(field("time").value, "15:45");
    assert.equal(field("enabled").checked, true);
    const submit = () => field("schedule").onsubmit(new Event("submit"));
    submit();
    await flush();
    assert.equal(field("schedule-error").textContent, "Проверьте время");
    assert.equal(field("save").disabled, false);
    assert.equal(field("preferences").open, true);
    submit();
    await flush();
    assert.equal(field("preferences").open, false);
    assert.equal(calls[5].body.get("time"), "15:45");
    assert.equal(calls[5].body.get("enabled"), "true");

    await field("sync").onclick();
    assert.equal(field("sync").disabled, true);
    assert.equal(field("full-sync").disabled, true);
    assert.equal(field("progress").hidden, false);
    assert.match(field("stamp").textContent, /загружено задач 3/);
    assert.equal([...timers.values()][0].delay, 1800);
    field("restore").onclick();
    assert.equal(calls.length, 8);
    window.confirm = () => true;
    field("restore").onclick();
    await flush();
    assert.equal(calls[8].handler, "Restore");
    assert.equal(calls[8].body.get("version"), "v1");
    assert.equal(calls[10].query.get("version"), "v1");
    assert.equal(field("warning").textContent, "Меньше данных");
    assert.equal(field("issues").textContent, "0");
    assert.equal(field("drawer").open, false);
    assert.match(field("change").textContent, /Задача больше не входит/);

    assert.equal(field("full-sync").disabled, false);
    assert.equal(field("progress").hidden, true);
    await field("full-sync").onclick();
    assert.equal(calls[11].handler, "Sync");
    assert.deepEqual([...calls[11].body], [["full", "true"]]);
    assert.equal(calls[12].handler, "Status");
    const stamp = field("stamp").textContent;
    await field("sync").onclick();
    assert.equal(calls[13].handler, "Sync");
    assert.ok(!calls[13].body?.has("full"));
    assert.notEqual(field("stamp").textContent, stamp);
    assert.equal(calls.length, 15);

    field("appearance").click();
    const options = field("theme-options");
    options.onclick({ target: options.children.find(item => item.dataset.themeOption === "midnight") });
    await field("logout").onclick();
    assert.equal(stopVisibility.mock.callCount(), 1);
    assert.equal(stopChanges.mock.callCount(), 1);
    assert.equal(JSON.parse(saved.get(storageKey)).theme, "midnight");
    assert.equal(calls.at(-1).handler, "Logout");
    for (const index of [4, 5, 6, 8, 11, 13, 15]) {
        assert.equal(calls[index].method, "POST");
        assert.equal(calls[index].headers["X-CSRF-TOKEN"], "session-token");
    }
    assert.equal(timers.size, 0);
    assert.equal(field("app").hidden, true);
    assert.deepEqual(redirects, ["/login"]);
});
