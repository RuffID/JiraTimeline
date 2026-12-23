import test from "node:test";
import assert from "node:assert/strict";
import { ElementStub, failure, installDom, success } from "./dom.mts";
import { renderDescription } from "../../artifacts/frontend/ui/description.js";
import { bindDescription, showDetails } from "../../artifacts/frontend/pages/description.js";

test("описание ADF отображает разметку и таблицу без HTML, активных схем и загрузки ресурсов", t => {
    installDom(t);
    const target = new ElementStub();
    const text = (value, ...marks) => ({ type: "text", text: value, marks });
    const paragraph = (...content) => ({ type: "paragraph", content });
    const link = href => ({ type: "link", attrs: { href } });
    const source = { type: "doc", version: 1, content: [
        { type: "heading", attrs: { level: 2 }, content: [text("Тема")] },
        paragraph(text("<img onerror=alert(1)>", { type: "strong" }, { type: "em" }),
            { type: "hardBreak" }, text("Сайт", link("https://example.org/a")),
            text("Опасно", link("javascript:alert(1)")), text("Данные", link("data:text/html,test"))),
        { type: "orderedList", attrs: { order: 4 }, content: [{ type: "listItem", content: [
            paragraph(text("Шаг")), { type: "bulletList", content: [{ type: "listItem", content: [paragraph(text("Пункт"))] }] }
        ] }] },
        { type: "table", content: [{ type: "tableRow", content: [
            { type: "tableHeader", attrs: { colspan: 2 }, content: [paragraph(text("Имя"))] },
            { type: "tableCell", attrs: { rowspan: -1 }, content: [paragraph(text("Значение", { type: "code" }))] }
        ] }] },
        { type: "media", attrs: { url: "https://example.org/b.png" } },
        { type: "script", content: [text("Только текст")] }
    ] };
    renderDescription(target, { body: { source, text: "Резерв" } });
    for (const tag of ["h2", "strong", "em", "br", "ul", "table", "tr", "code", "a"])
        assert.equal(target.querySelectorAll(tag).length, 1, tag);
    assert.equal(target.querySelectorAll("ol")[0].start, 4);
    assert.equal(target.querySelectorAll("th")[0].colSpan, 2);
    assert.equal(target.querySelectorAll("td")[0].rowSpan, 1);
    const [anchor] = target.querySelectorAll("a");
    assert.equal(anchor.href, "https://example.org/a");
    assert.equal(anchor.rel, "noopener noreferrer");
    assert.equal(anchor.target, "_blank");
    assert.equal(target.querySelectorAll("img").length + target.querySelectorAll("script").length, 0);
    assert.match(target.textContent, /<img onerror=alert\(1\)>СайтОпасноДанные/);
    assert.match(target.textContent, /Только текст/);
    assert.doesNotMatch(target.textContent, /Резерв/);
});

test("пустое и текстовое описание, неизвестный формат и очистка старого документа", t => {
    installDom(t);
    const target = new ElementStub();
    for (const source of ["<b>строка</b>", { type: "other" }, { type: "doc", content: [] }]) {
        renderDescription(target, { body: { source, text: "<b>строка</b>" } });
        assert.equal(target.textContent, "<b>строка</b>");
        assert.equal(target.querySelectorAll("b").length, 0);
    }
    renderDescription(target, { body: null });
    assert.equal(target.textContent, "Описание не заполнено.");
});

test("смена задачи и закрытие отменяют чтение, ошибки старого запроса не затрагивают сессию", async t => {
    const { field } = installDom(t);
    const unauthorized = t.mock.fn();
    bindDescription(unauthorized);
    const row = key => ({ issue: { key, summary: key, contentRevision: "r", entries: [], project: "P",
        status: "Open", type: "Test", priority: "High", created: "2026-03-01T10:00:00Z" }, logs: [], spent: 0 });
    const first = Promise.withResolvers<Response>();
    const closed = Promise.withResolvers<Response>();
    const replies = [first.promise, success({ body: { text: "Другая" } }), closed.promise, failure(409, ""), failure(401, "")];
    const fetch = t.mock.method(globalThis, "fetch", () => replies.shift());
    const site = "https://example.invalid";
    const old = showDetails(row("A"), site);
    await showDetails(row("B"), site);
    first.resolve(failure(401, ""));
    await old;
    assert.equal(fetch.mock.calls[0].arguments[1].signal.aborted, true);
    assert.match(field("details").textContent, /Другая/);
    const loading = showDetails(row("C"), site);
    field("drawer").close();
    field("drawer").dispatchEvent(new Event("close"));
    closed.resolve(success({ body: { text: "Поздно" } }));
    await loading;
    assert.equal(fetch.mock.calls[2].arguments[1].signal.aborted, true);
    assert.doesNotMatch(field("details").textContent, /Поздно/);
    await showDetails(row("D"), site);
    assert.match(field("details").textContent, /изменилась/);
    assert.equal(unauthorized.mock.callCount(), 0);
    await showDetails(row("E"), site);
    assert.equal(unauthorized.mock.callCount(), 1);
});
