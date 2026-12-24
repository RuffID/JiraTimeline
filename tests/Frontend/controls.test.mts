import test from "node:test";
import assert from "node:assert/strict";
import { ElementStub, installDom, installTypeFilter, replaceGlobal } from "./dom.mts";
import { bindCatalogs, showCatalogs } from "../../artifacts/frontend/ui/catalog.js";
import { bindCalendar } from "../../artifacts/frontend/ui/calendar.js";
import { bindChoices, refreshChoices } from "../../artifacts/frontend/ui/choices.js";
import { bindDialogs } from "../../artifacts/frontend/ui/dialogs.js";
import { resizeColumns } from "../../artifacts/frontend/ui/columns.js";
import { monthPeriod } from "../../artifacts/frontend/state/range.js";
import { renderHelpTooltip } from "../../artifacts/frontend/shared/helpTooltip.js";

function runTimer(timers, delay: number) {
    assert.equal(timers.size, 1);
    const [[id, timer]] = timers;
    assert.equal(timer.delay, delay);
    timers.delete(id);
    return timer.run();
}

test("при смене версии открытый справочник повторяет поиск и игнорирует старый ответ", async t => {
    const { field, timers } = installDom(t);
    const old = Promise.withResolvers();
    const calls = [];
    const catalogs = [{ label: "Люди", title: "Участники", remote: "user", count: 1 }];
    bindCatalogs(async (...args) => {
        calls.push(args);
        if (calls.length === 1) return old.promise;
        return { count: 1, items: [{ key: "u", name: "Alex", active: false }] };
    });
    showCatalogs(catalogs, "v1", []);
    const strip = field("catalog-strip");
    strip.onclick({ target: strip.children[0] });
    const first = runTimer(timers, 0);
    const search = field("catalog-search");
    search.value = " AL ";
    search.oninput();
    search.value = " ALEX ";
    search.oninput();
    assert.equal(timers.size, 1);

    showCatalogs(catalogs, "v2", [{ id: "u", assigned: 3, logs: 2 }]);
    await runTimer(timers, 0);
    old.resolve({ count: 1, items: [{ key: "x", name: "Old" }] });
    await first;

    assert.deepEqual(calls, [["user", "", 0, "v1"], ["user", "alex", 0, "v2"]]);
    const text = field("catalog-list").textContent;
    assert.match(text, /Alex/);
    assert.doesNotMatch(text, /Old/);
    assert.match(text, /Неактивен в Jira/);
    assert.match(text, /Списаний · 2/);
    assert.equal(field("catalog-count").textContent, "1 из 1");
    assert.equal(field("catalog-more").hidden, true);
    field("catalog").close();
    assert.equal(field("catalog-list").children.length, 0);
    assert.equal(search.oninput, null);
});

test("справочники не запрашивают заведомо отсутствующие аватары пользователей и авторов", async t => {
    const { field, timers } = installDom(t);
    const people = [{ id: "a", hasAvatar: false }, { id: "b", hasAvatar: true }];
    const catalogs = ["user", "log"].map(remote => ({ label: remote, title: remote, remote, count: 3 }));
    bindCatalogs(async () => ({ count: 3, items: ["a", "b", "c"].map(key => ({
        key, name: key, authorId: key, seconds: 60, started: "2026-03-01T10:00:00Z"
    })) }));
    showCatalogs(catalogs, "avatars", people);
    const strip = field("catalog-strip");
    for (const target of strip.children) {
        strip.onclick({ target });
        await runTimer(timers, 0);
        const list = field("catalog-list");
        assert.equal(list.children.length, 3);
        assert.deepEqual(list.querySelectorAll("img").map(image => image.src), ["?handler=Avatar&id=b", "?handler=Avatar&id=c"]);
        field("catalog").close();
    }
});

test("перетаскивание не открывает справочник, локальный поиск не обращается к серверу", async t => {
    const { field, timers } = installDom(t);
    const fetch = t.mock.fn();
    bindCatalogs(fetch);
    showCatalogs([{ title: "Проекты", label: "Проекты", count: 1,
        items: () => [{ kind: "project", key: "DEV", name: "Development" }] }], "v3", []);
    const strip = field("catalog-strip");
    const click = () => strip.onclick({ target: strip.children[0], detail: 1 });

    strip.onpointerdown({ button: 0, pointerType: "mouse", clientX: 40, pointerId: 7 });
    strip.onpointermove({ pointerId: 7, buttons: 1, clientX: 20 });
    strip.onpointerup();
    click();
    assert.equal(strip.scrollLeft, 20);
    assert.equal(field("catalog").open, false);
    click();
    await runTimer(timers, 0);
    assert.match(field("catalog-list").textContent, /Development/);
    field("catalog-search").value = "missing";
    field("catalog-search").oninput();
    await runTimer(timers, 0);
    assert.match(field("catalog-list").textContent, /Ничего не найдено/);
    assert.equal(fetch.mock.callCount(), 0);
    field("catalog").close();
});

test("календарь откатывает ошибочный интервал без запроса и переходит через границу года", t => {
    const { field } = installDom(t);
    let range = monthPeriod(2024, 1);
    const apply = t.mock.fn(value => { range = value; });
    bindCalendar(() => range, apply);
    assert.equal(field("until").value, "2024-02-29");

    field("from").value = "2024-03-01";
    field("from").onchange();
    assert.equal(field("from").value, "2024-02-01");
    assert.match(field("until").reported, /Неверные границы/);
    assert.equal(apply.mock.callCount(), 0);
    field("prev-month").onclick();
    field("prev-month").onclick();
    assert.equal(field("from").value, "2023-12-01");
    field("next-year").onclick();
    field("next-month").onclick();
    assert.equal(field("until").value, "2025-01-31");
    assert.equal(apply.mock.callCount(), 4);
});

test("изменение ширины стрелкой и мышью учитывает минимальную ширину и захваченный указатель", t => {
    const { field } = installDom(t);
    const grid = field("grid");
    const cell = grid.child("div");
    cell.dataset.column = "summary";
    const widths = {};
    const save = t.mock.fn();
    resizeColumns(grid, "boardTasks", widths, save);
    const [grip] = cell.children;

    grip.onkeydown({ key: "ArrowRight", preventDefault() {} });
    assert.equal(widths.summary, 210);
    grip.onpointerdown({ isPrimary: true, button: 0, pointerId: 5, clientX: 200, preventDefault() {} });
    grip.onpointermove({ pointerId: 4, clientX: 0 });
    assert.equal(widths.summary, 210);
    grip.onpointermove({ pointerId: 5, clientX: 0 });
    assert.equal(save.mock.callCount(), 1);
    grip.onlostpointercapture();

    assert.equal(widths.summary, 132);
    assert.equal(grid.style["--name-width"], "132px");
    assert.equal(grip.attributes.get("aria-valuenow"), "132");
    assert.equal(save.mock.callCount(), 2);
    assert.equal(grip.onpointermove, null);
});

test("поиск вариантов пропускает отключённые элементы, Enter выбирает найденный проект", t => {
    const { document, field } = installDom(t);
    replaceGlobal(t, "innerHeight", 600);
    replaceGlobal(t, "innerWidth", 900);
    replaceGlobal(t, "HTMLElement", class { showPopover() {} });
    const select = field("project");
    select.id = "project";
    select.name = "Проект";
    const a = new Option("Alpha", "A");
    const b = new Option("Beta", "B");
    const removed = new Option("Beta Old", "X");
    removed.disabled = true;
    select.replaceChildren(a, b, removed);
    select.selectedOptions = [a];
    const changed = t.mock.fn();
    select.addEventListener("change", changed);
    let trigger, popup;
    select.after = (...nodes) => { [trigger, popup] = nodes; };
    t.mock.method(document, "querySelectorAll", () => [select]);
    bindChoices();
    refreshChoices();
    assert.equal(trigger.title, "Alpha");
    const [, search, list] = popup.children;
    popup.matches = () => popup.open;
    popup.hidePopover = () => { popup.open = false; };
    list.querySelector = () => null;
    popup.open = true;
    popup.dispatchEvent(new Event("toggle"));

    search.value = " beT ";
    search.oninput();
    assert.equal(list.children.length, 1);
    popup.onkeydown({ key: "Enter" });

    assert.equal(select.value, "B");
    assert.equal(changed.mock.callCount(), 1);
    assert.equal(popup.open, false);
    assert.equal(document.activeElement, trigger);
});

test("кнопка под поиском типа объединяет все совпадения и возвращает прежний выбор", async t => {
    const { field, saved, select, showTypes } = installTypeFilter(t, "type");
    const { bindDashboard, setReport } = await import("../../artifacts/frontend/pages/dashboard.js");
    const { preferences, storageKey } = await import("../../artifacts/frontend/state/preferences.js");
    saved.set(storageKey, JSON.stringify({ board: false, filters: { mode: "done", values: { type: "id:2" } } }));
    const reload = t.mock.fn();
    bindDashboard(reload, t.mock.fn());
    const date = new Date().toISOString();
    const issues = ["Задача", "Задача", "Ошибка", "Ошибка"].map((type, i) => ({
        type, typeId: String(i + 1), key: "P-" + i, status: "Done", priority: "High", summary: "Test",
        project: "P", created: date, resolved: date, entries: [], assigneeId: "", assignee: ""
    }));
    const report = { issues, updated: date, version: "v1", projects: [],
        index: { labels: issues, participants: [], tasks: 4, entries: 0, users: 0 } };
    setReport(report);
    assert.equal(field("issues").textContent, "1");
    const { trigger, popup, search, merge, list } = showTypes();
    search.value = "задач";
    search.oninput();
    assert.equal(list.children.length, 2);
    assert.equal(merge.textContent, "Объединить по названию");
    merge.focus();
    popup.onkeydown({ key: "Enter" });
    assert.equal(popup.open, true);
    merge.click();
    assert.equal(merge.textContent, "Разделить по ID");
    assert.equal(search.value, "задач");
    assert.equal(popup.open, true);
    assert.equal(list.children.length, 1);
    assert.equal(trigger.title, "Задача");
    assert.equal(field("issues").textContent, "2");
    assert.equal(JSON.parse(saved.get(storageKey)).mergeTypes, true);
    search.value = "";
    search.oninput();
    assert.deepEqual(list.children.map(row => row.textContent), ["Все", "Задача", "Ошибка"]);
    merge.click();
    assert.equal(select.value, "id:2");
    assert.equal(field("issues").textContent, "1");
    assert.equal(list.children.length, 5);
    merge.click();
    list.children[1].click();
    list.children[2].click();
    assert.equal(popup.open, true);
    assert.equal(trigger.title, "Ошибка");
    assert.equal(field("issues").textContent, "2");
    const restored = preferences(saved.get(storageKey));
    assert.equal(restored.mergeTypes, true);
    assert.equal(restored.filters.values.type, select.value);
    const extra = { ...issues[2], key: "P-5", typeId: "5" };
    const expanded = [...issues, extra];
    setReport({ ...report, issues: expanded, version: "v2", index: { ...report.index, labels: expanded, tasks: 5 } });
    assert.equal(field("issues").textContent, "3");
    assert.equal(trigger.title, "Ошибка");
    assert.equal(select.options.length, 3);
    assert.equal(reload.mock.callCount(), 0);
});

test("меню расположения запоминает выбор, Escape сначала закрывает меню", t => {
    const { field, document } = installDom(t);
    const drawer = field("drawer");
    const center = field("center");
    center.dataset.place = "center";
    field("layout-options").hidden = true;
    const save = t.mock.fn();
    bindDialogs(false, save);

    field("layout").onclick();
    const event = new Event("cancel", { cancelable: true });
    drawer.oncancel(event);
    assert.equal(event.defaultPrevented, true);
    assert.equal(field("layout-options").hidden, true);
    assert.equal(document.activeElement, field("layout"));
    center.onclick();
    assert.equal(drawer.classList.contains("centered"), true);
    assert.deepEqual(save.mock.calls[0].arguments, [true]);
});

test("подсказка открывается с задержкой, закрепляется и закрывается по Escape", t => {
    const { document, timers } = installDom(t);
    const host = new ElementStub();
    const trigger = renderHelpTooltip(host, { title: "Период", text: [
        "Данные", [{ text: "С начала", bold: true }, " месяца ", { text: "Подробнее", href: "/help" }]
    ] });

    trigger.dispatchEvent(new Event("mouseenter"));
    assert.equal(document.body.children.length, 0);
    runTimer(timers, 500);
    assert.match(document.body.textContent, /С начала месяца Подробнее/);
    trigger.dispatchEvent(new Event("click"));
    trigger.dispatchEvent(new Event("mouseleave"));
    runTimer(timers, 150);
    assert.equal(trigger.attributes.get("aria-expanded"), "true");
    trigger.dispatchEvent(Object.assign(new Event("keydown"), { key: "Escape" }));

    assert.equal(trigger.attributes.get("aria-expanded"), "false");
    assert.equal(document.body.children.length, 0);
    assert.equal(timers.size, 0);
});
