import test from "node:test";
import assert from "node:assert/strict";
import { failure, flush, installDom, success } from "./dom.mts";
import { bindDiscussion, refreshDiscussion } from "../../artifacts/frontend/pages/discussion.js";
import { details } from "../../artifacts/frontend/ui/views.js";

const date = "2026-03-01T10:00:00Z";
const page = (ids: string[], removedIds: string[] = [], start = 0, total = ids.length) => success({ loadedAt: date, value: {
    start, total, removedIds,
    comments: ids.map(id => ({ id, author: "Alex", created: date, text: "Запись " + id }))
} });

test("фоновая загрузка сохраняет видимые комментарии, прокрутку и узлы оставшихся строк", async t => {
    const { field } = installDom(t);
    const next = Promise.withResolvers<Response>();
    const replies = [page(["1", "2", "3"]), next.promise, failure(502, "Ошибка")];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";
    field("discuss").onclick();
    await flush();
    const body = field("comments");
    const [one, two, three] = body.children;
    field("discussion-scroll").scrollTop = 137;
    refreshDiscussion(true, true, "version2");
    const query = new URLSearchParams(fetch.mock.calls[1].arguments[0]);
    assert.equal(query.get("revision"), "version2");
    assert.equal(query.get("visible"), "1,2,3");
    assert.equal(body.children[1], two);
    assert.doesNotMatch(field("discussion-status").textContent, /Загрузка/);
    next.resolve(page(["1", "3", "4"], ["2"]));
    await flush();
    assert.equal(body.children[0], one);
    assert.equal(body.children[1], three);
    assert.match(body.textContent, /Запись 4/);
    assert.doesNotMatch(body.textContent, /Запись 2/);
    assert.equal(field("discussion-scroll").scrollTop, 137);
    refreshDiscussion(true, true, "version3");
    await flush();
    assert.equal(body.children[0], one);
    assert.match(field("discussion-status").textContent, /сохранённые/);
});

test("запоздалый ответ не заменяет страницу, после удаления последней строки открывается предыдущая", async t => {
    const { field } = installDom(t);
    const stale = Promise.withResolvers<Response>();
    const replies = [page(["1"], [], 0, 2), stale.promise, failure(502, "Ошибка"),
        page(["2"], [], 1, 2), page(["1"], ["2"])];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";
    field("discuss").click();
    await flush();
    refreshDiscussion(true, true, "v2");
    refreshDiscussion(true, true, "v3");
    await flush();
    stale.resolve(page(["9"]));
    await flush();
    assert.match(field("comments").textContent, /Запись 1/);
    assert.equal(field("later").disabled, false);
    field("later").click();
    await flush();
    refreshDiscussion(true, true, "v4");
    await flush();
    const query = new URLSearchParams(fetch.mock.calls[4].arguments[0]);
    assert.equal(query.get("start"), "1");
    assert.equal(query.get("visible"), "2");
    assert.match(field("comments").textContent, /Запись 1/);
    assert.equal(field("earlier").disabled, true);
    assert.equal(field("later").disabled, true);
    assert.equal(fetch.mock.callCount(), 5);
});

test("редактирование комментария сохраняет строку, автора и дату", async t => {
    const { field } = installDom(t);
    const replies = [page(["1"]), success({ loadedAt: date, value: { start: 0, total: 1,
        comments: [{ id: "1", author: "Alex", created: date, text: "Исправлено" }] } })];
    t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";
    field("discuss").click();
    await flush();
    const row = field("comments").firstElementChild;
    const author = row.firstElementChild.firstElementChild;
    const dateCell = row.children[1];
    refreshDiscussion(true, true, "v2");
    await flush();
    assert.ok(field("comments").firstElementChild === row);
    assert.ok(row.firstElementChild.firstElementChild === author);
    assert.ok(row.children[1] === dateCell);
    assert.match(row.textContent, /Исправлено/);
    assert.doesNotMatch(row.textContent, /Запись 1/);
});

const log = (id: string, seconds: number) => ({ id, seconds, started: date, author: "Alex", authorId: "a" });
function task(entries: ReturnType<typeof log>[], key = "P-1") {
    const logs = entries.filter(entry => entry.id !== "3");
    return { issue: { key, summary: "Тема", status: "Active", type: "Task", priority: "High",
        project: "P", created: date, entries }, logs, spent: logs.reduce((sum, entry) => sum + entry.seconds, 0) };
}

test("списания сохраняют сортировку и кнопки, обновляют длительность, выборку и общий итог", t => {
    const { field } = installDom(t);
    details(task([log("1", 60), log("2", 120), log("4", 180)]), "");
    const [, head, sum, list] = field("details").children;
    const buttons = () => list.querySelectorAll("[data-log]");
    head.children[1].children[1].click();
    const [four, two, one] = buttons();
    list.scrollTop = 42;
    details(task([log("1", 240), log("2", 120), log("3", 60)]), "", true);
    assert.ok(field("details").children[3] === list);
    assert.equal(list.scrollTop, 42);
    assert.deepEqual(buttons().map(button => button.dataset.log), ["1", "2", "3"]);
    assert.ok(buttons()[0] === one && buttons()[1] === two && !list.contains(four));
    assert.equal(one.dataset.amount, "4 мин");
    assert.equal(one.children[1].textContent, "4 мин");
    assert.match(buttons()[2].textContent, /вне выборки/);
    assert.equal(sum.children[0].textContent, "В выборке · 6 мин");
    assert.equal(sum.children[1].textContent, "Всего · 7 мин");
    details(task([]), "", true);
    assert.match(list.textContent, /нет доступных списаний/);
    assert.equal(sum.children[1].textContent, "Всего · 0 ч");
    details(task([log("5", 60)]), "", true);
    assert.equal(list.children.length, 1);
    assert.equal(buttons()[0].dataset.log, "5");
    details(task([], "P-2"), "", true);
    assert.ok(!field("details").contains(list));
});

test("открытая заметка не мигает при обновлении и закрывается при удалении списания", async t => {
    const { field } = installDom(t);
    const pending = Promise.withResolvers<Response>();
    const replies = [success({ loadedAt: date, value: "Прежде" }), pending.promise];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    details(task([log("1", 60)]), "");
    const target = field("details").querySelectorAll("[data-log]")[0];
    field("details").onclick({ target });
    await flush();
    details(task([log("1", 120)]), "", true);
    refreshDiscussion(true, true, "v2");
    assert.match(fetch.mock.calls[1].arguments[0], /revision=v2/);
    assert.equal(field("note-amount").textContent, "2 мин");
    assert.equal(field("note-text").textContent, "Прежде");
    pending.resolve(success({ loadedAt: date, value: "Теперь" }));
    await flush();
    assert.equal(field("note-text").textContent, "Теперь");
    details(task([]), "", true);
    assert.equal(refreshDiscussion(true, true, "v3"), true);
    assert.equal(field("note").open, false);
    assert.equal(fetch.mock.callCount(), 2);
});
