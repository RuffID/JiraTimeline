import test from "node:test";
import assert from "node:assert/strict";
import { ElementStub, failure, flush, installDom, success } from "./dom.mts";
import { bindDiscussion, refreshDiscussion } from "../../artifacts/frontend/pages/discussion.js";
import { taskDate } from "../../artifacts/frontend/state/task.js";

const loadedAt = "2026-03-02T10:00:00Z";
const cached = (value: unknown, date = loadedAt) => success({ value, loadedAt: date });

function page(id: string, total = 2) {
    return { total, comments: [{ id, author: "Alex", created: "2026-03-01T10:00:00Z", text: "Запись " + id }] };
}

test("старый ответ не заменяет новую сортировку, пересечение страниц требует перезапуска", async t => {
    const { field } = installDom(t);
    const old = Promise.withResolvers<Response>();
    const replies = [old.promise, cached(page("A")), cached(page("A")), failure(502, "Повторите"), cached(page("B", 1))];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";

    field("discuss").onclick();
    field("comment-sort").onclick();
    await flush();
    old.resolve(cached(page("OLD")));
    await flush();
    assert.match(field("comments").textContent, /Запись A/);
    assert.doesNotMatch(field("comments").textContent, /OLD/);
    assert.equal(field("later").disabled, false);
    assert.equal(field("earlier").disabled, true);
    assert.match(fetch.mock.calls[0].arguments[0], /descending=true/);
    assert.match(fetch.mock.calls[1].arguments[0], /descending=false/);

    await field("later").onclick();
    assert.match(fetch.mock.calls[2].arguments[0], /start=1/);
    assert.equal(field("comments").textContent, "");
    assert.match(field("discussion-status").textContent, /изменилось/);
    field("retry").onclick();
    await flush();
    assert.equal(field("retry").hidden, false);
    assert.equal(field("discussion-status").textContent, "Повторите");
    await field("retry").onclick();
    assert.equal(fetch.mock.calls[4].arguments[0], "?handler=RefreshComments");
    assert.equal(fetch.mock.calls[4].arguments[1].body.get("start"), "0");
    assert.match(field("comments").textContent, /Запись B/);
    assert.equal(field("later").disabled, true);
    assert.equal(field("retry").hidden, true);
    refreshDiscussion(false);
    assert.equal(field("discussion").open, false);
});

test("обсуждение обновляется вручную, при неудаче остаются страница, дата и навигация", async t => {
    const { field } = installDom(t);
    const newer = "2026-03-03T11:30:00Z";
    const replies = [cached(page("A")), failure(502, "Ошибка"), cached(page("B", 3), newer),
        cached(page("C", 3)), cached(page("D", 3), newer)];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";
    field("discuss").onclick();
    await flush();
    const refresh = field("discussion-refresh");
    const stamp = field("discussion-loaded");
    assert.equal(stamp.textContent, "Получено из Jira · " + taskDate(loadedAt, "short"));
    refreshDiscussion(true);
    assert.equal(fetch.mock.callCount(), 1);
    await refresh.onclick();
    const [url, options] = fetch.mock.calls[1].arguments;
    assert.equal(url, "?handler=RefreshComments");
    assert.equal(options.headers["X-CSRF-TOKEN"], "token");
    assert.deepEqual(Object.fromEntries(options.body), { key: "ABC-1", start: "0", descending: "true" });
    assert.match(field("discussion-status").textContent, /сохранённые/);
    assert.match(field("comments").textContent, /Запись A/);
    assert.equal(stamp.textContent, "Получено из Jira · " + taskDate(loadedAt, "short"));
    assert.equal(field("later").disabled, false);
    await refresh.onclick();
    assert.match(field("comments").textContent, /Запись B/);
    assert.equal(stamp.textContent, "Получено из Jira · " + taskDate(newer, "short"));
    await field("later").onclick();
    assert.match(field("comments").textContent, /Запись C/);
    assert.equal(fetch.mock.calls[3].arguments[1].method, "GET");
    await refresh.onclick();
    assert.equal(fetch.mock.calls[4].arguments[1].body.get("start"), "1");
    assert.match(field("comments").textContent, /Запись D/);
    assert.equal(field("earlier").disabled, false);
    assert.equal(field("later").disabled, false);
    assert.equal(stamp.textContent, "Получено из Jira · " + taskDate(newer, "short"));
});

test("первый отказ Jira не показывает вымышленную дату, повторная команда сохраняет пустую страницу", async t => {
    const { field } = installDom(t);
    const replies = [failure(502, "Нет ответа"), cached({ start: 0, total: 0, comments: [] })];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";
    field("discuss").onclick();
    await flush();
    assert.equal(field("discussion-loaded").textContent, "");
    assert.equal(field("discussion-status").textContent, "Нет ответа");
    await field("retry").onclick();
    assert.equal(fetch.mock.calls[1].arguments[1].method, "GET");
    assert.equal(field("discussion-status").textContent, "Комментариев пока нет");
    assert.equal(field("discussion-loaded").textContent, "Получено из Jira · " + taskDate(loadedAt, "short"));
    assert.equal(field("later").disabled, true);
    assert.equal(field("discussion-refresh").disabled, false);
});

test("задержавшееся обновление списания не затирает новый текст, ошибка сохраняет копию", async t => {
    const { field } = installDom(t);
    const old = Promise.withResolvers<Response>();
    const replies = [cached("Копия 1"), old.promise, cached("Копия 2"), failure(502, "Ошибка")];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    const show = (log: string) => {
        const target = new ElementStub("button");
        target.dataset = { issue: "P-1", log };
        field("details").onclick({ target });
    };

    show("1");
    await flush();
    assert.equal(field("note-text").textContent, "Копия 1");
    assert.equal(fetch.mock.callCount(), 1);
    field("note-refresh").onclick();
    show("2");
    await flush();
    old.resolve(cached("Устарело"));
    await flush();
    assert.equal(field("note-text").textContent, "Копия 2");
    await field("note-refresh").onclick();

    const [url, options] = fetch.mock.calls[3].arguments;
    assert.equal(url, "?handler=RefreshComment");
    assert.equal(options.headers["X-CSRF-TOKEN"], "token");
    assert.deepEqual(Object.fromEntries(options.body), { key: "P-1", id: "2" });
    assert.equal(field("note-text").textContent, "Копия 2");
    assert.match(field("note-state").textContent, /сохранённые/);
    assert.equal(field("note-loaded").textContent, "Получено из Jira · " + taskDate(loadedAt, "short"));
    assert.equal(refreshDiscussion(true), true);
    assert.equal(field("note").open, false);
    assert.equal(fetch.mock.callCount(), 4);
});

test("при прежней редакции обновляется только заголовок списания, ручная загрузка обновляет текст и дату", async t => {
    const { field } = installDom(t);
    const newer = "2026-04-04T11:15:00Z";
    const replies = [cached(""), cached("Новый", newer)];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    const target = field("details").child("button");
    target.dataset = { issue: "P-1", log: "11", amount: "1 ч" };
    field("details").onclick({ target });
    await flush();
    assert.match(field("note-text").textContent, /нет комментария/);
    target.dataset.amount = "2 ч";
    assert.equal(refreshDiscussion(true), false);
    assert.equal(field("note-amount").textContent, "2 ч");
    assert.equal(fetch.mock.callCount(), 1);
    await field("note-refresh").onclick();
    assert.equal(field("note-text").textContent, "Новый");
    assert.equal(field("note-loaded").textContent, "Получено из Jira · " + taskDate(newer, "short"));
});

test("новая редакция перечитывает открытое списание, при удалении закрывает его и отбрасывает старый ответ", async t => {
    const { field } = installDom(t);
    const late = Promise.withResolvers<Response>();
    const replies = [late.promise, cached("Обновлено")];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    const target = field("details").child("button");
    target.dataset = { issue: "P-1", log: "11", amount: "1 ч" };
    field("details").onclick({ target });
    target.dataset.issue = "P-2";
    refreshDiscussion(true, true);
    await flush();
    late.resolve(cached("Устарело"));
    await flush();
    assert.equal(field("note-text").textContent, "Обновлено");
    assert.match(fetch.mock.calls[1].arguments[0], /key=P-2&id=11/);
    field("details").replaceChildren();
    assert.equal(refreshDiscussion(true, true), true);
    assert.equal(field("note").open, false);
    assert.equal(fetch.mock.callCount(), 2);
});

test("обновление обсуждения сохраняет порядок и страницу, при исчезновении страницы возвращает к началу", async t => {
    const { field } = installDom(t);
    const replies = [cached(page("A")), cached(page("B")), cached(page("C")),
        cached(page("D")), cached({ comments: [], total: 1 }), cached(page("E", 1))];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "P-1";
    field("discuss").onclick();
    await flush();
    field("comment-sort").onclick();
    await flush();
    await field("later").onclick();
    refreshDiscussion(true, true);
    await flush();
    assert.match(fetch.mock.calls[3].arguments[0], /start=1&descending=false/);
    assert.match(field("comments").textContent, /Запись D/);
    refreshDiscussion(true, true);
    await flush();
    assert.match(fetch.mock.calls[5].arguments[0], /start=0&descending=false/);
    assert.match(field("comments").textContent, /Запись E/);
    assert.equal(field("earlier").disabled, true);
});

test("закрытие до получения копии не запускает обновление, 401 запрашивает повторный вход", async t => {
    const { field } = installDom(t);
    const replies = [cached("Старое"), failure(401, "Вход")];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    const expired = t.mock.fn();
    bindDiscussion(() => "token", expired);
    const target = new ElementStub();
    target.dataset = { issue: "P-1", log: "11" };

    field("details").onclick({ target });
    refreshDiscussion(false);
    await flush();
    assert.equal(fetch.mock.callCount(), 1);
    field("details").onclick({ target });
    await flush();
    assert.equal(expired.mock.callCount(), 1);
    assert.equal(fetch.mock.callCount(), 2);
});

test("текст из Jira остаётся текстом, ссылки и вложения получают раздельные действия", async t => {
    const { field } = installDom(t);
    const text = "<b>raw</b> [сайт|https://example.invalid/] !image.png! https://%";
    t.mock.method(globalThis, "fetch", async () => cached(text));
    bindDiscussion(() => "token", assert.fail);
    const target = new ElementStub();
    target.dataset = { issue: "P-1", log: "11" };

    field("details").onclick({ target });
    await flush();
    const content = field("note-text");
    assert.match(content.textContent, /<b>raw<\/b>/);
    assert.equal(content.querySelectorAll("b").length, 0);
    const [link] = content.querySelectorAll("a");
    assert.equal(link.href, "https://example.invalid/");
    assert.equal(link.rel, "noopener noreferrer");
    const [button] = content.querySelectorAll("button");
    assert.equal(button.dataset.attachment, "image.png");
    assert.equal(button.dataset.issue, "P-1");
    assert.equal(field("note-loaded").textContent, "Получено из Jira · " + taskDate(loadedAt, "short"));

    const preview = () => {
        const click = new Event("click");
        Object.defineProperty(click, "target", { value: button });
        content.dispatchEvent(click);
    };
    preview();
    const [image] = field("preview-frame").children;
    assert.equal(image.src, "?handler=Attachment&key=P-1&name=image.png");
    field("preview").close();
    preview();
    image.onload();
    assert.equal(image.hidden, true);
    const [current] = field("preview-frame").children;
    current.onerror();
    assert.match(field("preview-status").textContent, /Не удалось открыть файл/);
    refreshDiscussion(false);
    assert.equal(field("preview-frame").children.length, 0);
});
