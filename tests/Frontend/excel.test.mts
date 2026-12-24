import test from "node:test";
import assert from "node:assert/strict";
import { failure, installDom, success } from "./dom.mts";
import { defaults, selectRows } from "../../artifacts/frontend/state/report.js";
import { groupProjects } from "../../artifacts/frontend/state/groups.js";
import { workbookRequest } from "../../artifacts/frontend/state/export.js";
import { bindExport, setExportLoading, setExportRows, cancelExport } from "../../artifacts/frontend/pages/export.js";
import { downloadWorkbook, RequestError } from "../../artifacts/frontend/shared/http.js";

const range = { start: +new Date(2026, 5, 6), end: +new Date(2026, 5, 7), scale: "day" };
const started = new Date(range.start).toISOString();
const filters = { ...defaults(), text: " поиск ", min: 0, max: 2, order: "key", descending: true,
    values: { author: "secret-id", project: "P", assignee: "-", type: "group:Ошибка", priority: "Средний", status: "id:17" } };
function issue(key: string) {
    return { key, project: key[0], summary: "Поиск по тексту", type: "Ошибка", priority: "Средний",
        status: "Готово", statusId: "17", assigneeId: "", created: started, resolved: started, entries: [
            { id: "1", started, authorId: "secret-id", author: "Аня", seconds: 3600 },
            { id: "2", started, authorId: "other", author: "Иван", seconds: 7200 }
        ] };
}
const rows = selectRows([issue("P-1")], range, filters);
const mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

test("Excel использует весь отбор проекта до пагинации и только списания выбранного автора", () => {
    const issues = Array.from({ length: 60 }, (_, i) => issue("P-" + (i + 1)));
    issues.push(issue("Q-1"), { ...issue("P-61"), summary: "Другое" });
    const all = selectRows(issues, range, filters);
    const { name, payload } = workbookRequest({ rows: all, version: "v1", range, filters });
    assert.equal(name, "JiraTimeline_2026-06-06_2026-06-06.xlsx");
    assert.equal(payload.keys.length, 60);
    assert.equal(payload.keys[0], "P-60");
    assert.equal(payload.keys.at(-1), "P-1");
    assert.equal(payload.author, "secret-id");
    assert.equal(payload.seconds, 60 * 3600);
    assert.equal(payload.entries, 60);
    assert.equal(payload.start, started);
    assert.equal(payload.end, new Date(range.end).toISOString());
    assert.equal(payload.done, false);
    assert.equal(payload.version, "v1");
    assert.equal(payload.timeZone, Intl.DateTimeFormat().resolvedOptions().timeZone);
    assert.equal(payload.projectKeys, null);
    assert.doesNotMatch(payload.filters, /secret-id|Иван|group:/);
    for (const text of ["поиск", "Проект P", "Аня", "Без исполнителя", "Ошибка", "Средний", "Готово", "От 0 ч", "До 2 ч"]) {
        assert.ok(payload.filters.includes(text));
    }
});

test("Excel передаёт все выбранные ID авторов и подписи даже для вариантов без строк", () => {
    const data = [issue("P-1"), issue("Q-1")];
    data[0].entries.push({ id: "3", started, authorId: "skip", author: "Прочий", seconds: 1 });
    const filters = { ...defaults(), mode: "work", order: "key", descending: false, values: {
        project: ["P", "Q"], author: ["secret-id", "other", "absent"], type: ["group:Ошибка", "id:2"],
        priority: ["Средний", "Низкий"], assignee: ["-", "assigned"], status: ["id:17", "id:18"]
    } };
    const choices = {
        author: [["secret-id", "Аня"], ["skip", "Прочий"], ["other", "Иван"], ["absent", "Катя"]],
        type: [["group:Ошибка", "Ошибка"], ["id:2", "Задача"]],
        status: [["id:17", "Готово"], ["id:18", "Начато"]],
        assignee: [["-", "Без исполнителя"], ["assigned", "Борис"]]
    };
    const rows = selectRows(data, range, filters);
    const { payload } = workbookRequest({ version: "v3", range, filters, rows, choices });
    assert.deepEqual(JSON.parse(JSON.stringify(payload)), {
        version: "v3", start: started, end: new Date(range.end).toISOString(), done: false, created: false, all: false,
        timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, keys: ["P-1", "Q-1"], author: null,
        authors: ["secret-id", "other", "absent"], entries: 4, seconds: 21600, projectKeys: null,
        filters: "Проект P, Q   ·   Автор Аня, Иван, Катя   ·   Исполнитель Без исполнителя, Борис" +
            "   ·   Тип Ошибка, Задача   ·   Статус Готово, Начато   ·   Приоритет Средний, Низкий"
    });
    const long = workbookRequest({ version: "v3", range, rows, filters: { ...filters, text: "а".repeat(33000) }, choices });
    assert.equal(long.payload.filters.length, 32767);
    assert.ok(long.payload.filters.endsWith("…"));
    assert.equal(long.payload.seconds, 21600);
});

test("Excel в режиме «Все» сохраняет нулевые строки и считает только часы за период", () => {
    const filters = { ...defaults(), mode: "all" };
    const first = issue("P-1");
    first.entries[1].started = new Date(range.end).toISOString();
    const tasks = selectRows([first, { ...issue("P-2"), entries: [] }], range, filters);
    const { payload } = workbookRequest({ version: "v", range, filters, rows: tasks });
    assert.deepEqual(JSON.parse(JSON.stringify(payload)), {
        version: "v", start: started, end: new Date(range.end).toISOString(), done: false, created: false, all: true,
        timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, keys: ["P-1", "P-2"], author: null,
        authors: null, entries: 1, seconds: 3600, projectKeys: null, filters: null
    });
});

test("Excel учитывает сортировку проектов и решённые задачи без времени", () => {
    const done = { ...defaults(), mode: "done" };
    const tasks = selectRows([issue("P-1"), { ...issue("Q-1"), entries: [] }], range, done);
    const groups = groupProjects(tasks, null, "key", true);
    const { payload } = workbookRequest({ version: "v2", range, filters: done, rows: tasks, groups });
    assert.equal(payload.done, true);
    assert.equal(payload.author, null);
    assert.equal(payload.filters, null);
    assert.deepEqual(payload.keys, ["P-1", "Q-1"]);
    assert.deepEqual(payload.projectKeys, ["Q", "P"]);
    assert.equal(payload.entries, 2);
    assert.equal(payload.seconds, 10800);
});

test("скачивание Excel требует токен, исключает повторы и освобождает ссылку", async t => {
    const { field, document, timers } = installDom(t);
    const button = field("export");
    const link = document.createElement("a");
    const click = t.mock.method(link, "click");
    t.mock.method(document, "createElement", tag => {
        assert.equal(tag, "a");
        return link;
    });
    t.mock.method(URL, "createObjectURL", file => {
        assert.equal(file.size, 4);
        return "blob:test";
    });
    const revoke = t.mock.method(URL, "revokeObjectURL", () => {});
    const fetch = t.mock.method(globalThis, "fetch", async () => new Response("file", { headers: { "Content-Type": mime } }));
    const notices: string[] = [];
    await assert.rejects(downloadWorkbook("", {}, new AbortController().signal), { status: 401 });
    bindExport(() => "csrf", value => { if (value) notices.push(value); }, assert.fail);
    setExportLoading(true);
    setExportRows("v1", range, filters, rows);
    await button.onclick();
    assert.equal(fetch.mock.callCount(), 0);
    setExportLoading(false);
    const request = button.onclick();
    assert.equal(button.disabled, true);
    assert.equal(field("export-label").textContent, "Готовим…");
    await button.onclick();
    await request;
    assert.equal(fetch.mock.callCount(), 1);
    const [url, options] = fetch.mock.calls[0].arguments;
    assert.equal(url, "?handler=Export");
    assert.equal(options.method, "POST");
    assert.equal(options.cache, "no-store");
    assert.equal(options.headers["X-CSRF-TOKEN"], "csrf");
    assert.equal(options.headers["Content-Type"], "application/json");
    assert.deepEqual(JSON.parse(options.body).keys, ["P-1"]);
    assert.equal(click.mock.callCount(), 1);
    assert.equal(link.href, "blob:test");
    assert.equal(link.download, "JiraTimeline_2026-06-06_2026-06-06.xlsx");
    assert.equal(document.body.contains(link), false);
    for (const timer of timers.values()) timer.run();
    assert.equal(revoke.mock.calls[0].arguments[0], "blob:test");
    assert.equal(button.disabled, false);
    assert.deepEqual(notices, []);
    setExportRows("v2", range, filters, []);
    assert.equal(button.disabled, true);
    await button.onclick();
    assert.equal(fetch.mock.callCount(), 1);
});

test("отказ Excel не блокирует повтор, выход отменяет выдачу запоздалого файла", async t => {
    const { field } = installDom(t);
    const replies = [failure(409, "Обновите отчёт"), failure(401, "Нет доступа"),
        new Response("file", { headers: { "Content-Type": mime } })];
    const fetch = t.mock.method(globalThis, "fetch", async () => replies.shift());
    const create = t.mock.method(URL, "createObjectURL", () => "blob:test");
    const notices: string[] = [];
    let denied = 0;
    bindExport(() => "token", value => { if (value) notices.push(value); }, () => denied++);
    setExportRows("v", range, filters, rows);
    setExportLoading(false);
    const button = field("export");
    await button.onclick();
    assert.deepEqual(notices, ["Обновите отчёт"]);
    assert.equal(button.disabled, false);
    await button.onclick();
    assert.equal(denied, 1);
    const request = button.onclick();
    cancelExport();
    await request;
    assert.equal(fetch.mock.calls[2].arguments[1].signal.aborted, true);
    assert.equal(create.mock.callCount(), 0);
    assert.equal(button.disabled, true);
});

test("ответы HTML, JSON и пустое тело не сохраняются под видом XLSX", async t => {
    const replies = [new Response("<html>login</html>"), success("text"), new Response(null, { headers: { "Content-Type": mime } })];
    t.mock.method(globalThis, "fetch", async () => replies.shift());
    for (let i = 0; i < 3; i++) {
        await assert.rejects(downloadWorkbook("token", {}, new AbortController().signal), RequestError);
    }
});
