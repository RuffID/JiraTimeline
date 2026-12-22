import test from "node:test";
import assert from "node:assert/strict";
import { ElementStub, failure, flush, installDom, success } from "./dom.mts";
import { bindDiscussion, refreshDiscussion } from "../../artifacts/frontend/pages/discussion.js";

function page(id: string, total = 2) {
    return { total, comments: [{ id, author: "Alex", created: "2026-03-01T10:00:00Z", text: "Запись " + id }] };
}

test("старый ответ не заменяет новую сортировку, пересечение страниц требует перезапуска", async t => {
    const { field } = installDom(t);
    const old = Promise.withResolvers<Response>();
    const replies = [old.promise, success(page("A")), success(page("A")), failure(502, "Повторите"), success(page("B", 1))];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    bindDiscussion(() => "token", assert.fail);
    field("discuss").dataset.issue = "ABC-1";

    field("discuss").onclick();
    field("comment-sort").onclick();
    await flush();
    old.resolve(success(page("OLD")));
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
    assert.match(fetch.mock.calls[4].arguments[0], /start=0/);
    assert.match(field("comments").textContent, /Запись B/);
    assert.equal(field("later").disabled, true);
    assert.equal(field("retry").hidden, true);
    refreshDiscussion(false);
    assert.equal(field("discussion").open, false);
});

test("задержавшееся обновление списания не затирает новый текст, ошибка сохраняет копию", async t => {
    const { field } = installDom(t);
    const old = Promise.withResolvers<Response>();
    const replies = [success("Копия 1"), old.promise, success("Копия 2"), failure(502, "Ошибка")];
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
    show("2");
    await flush();
    old.resolve(success("Устарело"));
    await flush();

    const [url, options] = fetch.mock.calls[3].arguments;
    assert.equal(url, "?handler=RefreshComment");
    assert.equal(options.headers["X-CSRF-TOKEN"], "token");
    assert.deepEqual(Object.fromEntries(options.body), { key: "P-1", id: "2" });
    assert.equal(field("note-text").textContent, "Копия 2");
    assert.match(field("note-state").textContent, /сохранённые/);
    assert.equal(refreshDiscussion(true), true);
    assert.equal(field("note").open, false);
    assert.equal(fetch.mock.callCount(), 4);
});

test("закрытие до получения копии не запускает обновление, 401 запрашивает повторный вход", async t => {
    const { field } = installDom(t);
    const replies = [success("Старое"), failure(401, "Вход")];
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
    t.mock.method(globalThis, "fetch", async () => success(text));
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
    assert.equal(field("note-state").textContent, "Проверено в Jira");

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
