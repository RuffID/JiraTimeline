import test from "node:test";
import assert from "node:assert/strict";
import { installDom } from "./dom.mts";
import { bindThemes } from "../../artifacts/frontend/ui/themes.js";
import { preferences, storageKey } from "../../artifacts/frontend/state/preferences.js";

function fixture(t) {
    const { document, field, saved } = installDom(t);
    const trigger = field("appearance");
    const panel = field("theme-panel");
    const options = field("theme-options");
    panel.append(options);
    function dispatch(type, target, key = "") {
        const event = new Event(type, { cancelable: true });
        Object.defineProperty(event, "target", { value: target });
        Object.assign(event, { key });
        document.dispatchEvent(event);
        return event;
    }
    function checkTheme(name) {
        assert.deepEqual([...document.body.classList].filter(x => x.startsWith("theme-")), ["theme-" + name]);
        const dark = ["graphite", "midnight"].includes(name);
        assert.equal(document.body.classList.contains("dark-palette"), dark);
        assert.equal(document.body.dataset.bsTheme, dark ? "dark" : undefined);
    }
    const button = name => options.children.find(item => item.dataset.themeOption === name);
    return { document, field, saved, trigger, panel, options, button, dispatch, checkTheme };
}

test("без сохранённой темы и при неизвестном имени выбирается Оригинал без потери вида отчёта", () => {
    assert.equal(preferences(null).theme, "classic");
    assert.equal(preferences('{"board":false}').theme, "classic");
    assert.equal(preferences('{"theme":"aurora"}').theme, "aurora");
    for (const theme of ["other", 2, ["midnight"], null]) {
        const parsed = preferences(JSON.stringify({ theme, view: "charts", chart: "ring" }));
        assert.equal(parsed.theme, "classic");
        assert.equal(parsed.view, "charts");
        assert.equal(parsed.chart, "ring");
    }
});

test("Оригинал выбран по умолчанию, Midnight идёт сразу за ним, доступны все восемь тем", t => {
    const { trigger, options, checkTheme } = fixture(t);
    bindThemes(preferences(null).theme, t.mock.fn());
    trigger.click();
    checkTheme("classic");
    assert.equal(trigger.title, "Оформление · Оригинал");
    assert.deepEqual(options.children.map(item => item.querySelectorAll("strong")[0].textContent),
        ["Оригинал", "Midnight", "Aurora", "Blueprint", "Soft Mesh", "Graphite", "Porcelain", "Sage"]);
    assert.deepEqual(options.children.filter(item => item.attributes.get("aria-pressed") === "true"),
        [options.children[0]]);
});

test("примерка всех тем, уход мыши, Escape и клик снаружи не меняют сохранённый выбор", t => {
    const { document, trigger, panel, options, button, dispatch, checkTheme } = fixture(t);
    const save = t.mock.fn();
    document.body.classList.add("loading-period");
    bindThemes("blueprint", save);
    checkTheme("blueprint");
    assert.equal(panel.hidden, true);
    trigger.click();
    assert.equal(trigger.attributes.get("aria-expanded"), "true");
    const names = ["classic", "midnight", "aurora", "blueprint", "mesh", "graphite", "porcelain", "sage"];
    assert.deepEqual(options.children.map(x => x.dataset.themeOption), names);
    options.children.forEach((button, index) => {
        options.onpointerover({ target: button.children[0], pointerType: "mouse" });
        checkTheme(names[index]);
        assert.equal(button.attributes.get("aria-pressed"), String(names[index] === "blueprint"));
    });
    options.onpointerleave();
    checkTheme("blueprint");
    options.onpointerover({ target: button("graphite"), pointerType: "touch" });
    checkTheme("blueprint");
    options.onpointerover({ target: button("graphite"), pointerType: "mouse" });
    assert.equal(dispatch("keydown", trigger, "Escape").defaultPrevented, true);
    checkTheme("blueprint");
    assert.equal(panel.hidden, true);
    assert.equal(document.activeElement, trigger);
    trigger.click();
    options.onpointerover({ target: options.children[0], pointerType: "mouse" });
    dispatch("pointerdown", document.body);
    assert.equal(panel.hidden, true);
    checkTheme("blueprint");
    assert.equal(document.body.classList.contains("loading-period"), true);
    assert.equal(save.mock.callCount(), 0);
});

test("стрелки перебирают темы, выход из панели отменяет примерку, повторный выбор не пишет настройки", t => {
    const { document, trigger, panel, options, button, dispatch, checkTheme } = fixture(t);
    const save = t.mock.fn();
    bindThemes("sage", save);
    const sage = button("sage");
    const classic = button("classic");
    trigger.click();
    dispatch("keydown", trigger, "ArrowDown");
    assert.equal(document.activeElement, sage);
    dispatch("keydown", sage, "ArrowDown");
    assert.equal(document.activeElement, classic);
    dispatch("keydown", classic, "ArrowUp");
    assert.equal(document.activeElement, sage);
    dispatch("keydown", sage, "ArrowDown");
    dispatch("focusin", classic);
    checkTheme("classic");
    dispatch("focusin", document.body);
    checkTheme("sage");
    assert.equal(panel.hidden, true);
    trigger.click();
    options.onclick({ target: classic.children[1] });
    checkTheme("classic");
    assert.equal(trigger.attributes.get("aria-expanded"), "false");
    assert.equal(classic.attributes.get("aria-pressed"), "true");
    assert.equal(sage.attributes.get("aria-pressed"), "false");
    trigger.click();
    options.onclick({ target: classic });
    assert.equal(save.mock.callCount(), 1);
    assert.deepEqual(save.mock.calls[0].arguments, ["classic"]);
});

test("новые темы сохраняются по отдельности, при отмене восстанавливается выбранная палитра", t => {
    const { trigger, options, button, dispatch, checkTheme } = fixture(t);
    const save = t.mock.fn();
    bindThemes("mesh", save);
    for (const name of ["graphite", "porcelain", "sage"]) {
        trigger.click();
        options.onclick({ target: button(name) });
        checkTheme(name);
        assert.equal(button(name).attributes.get("aria-pressed"), "true");
        const saved = save.mock.calls.at(-1).arguments[0];
        assert.equal(preferences(JSON.stringify({ theme: saved })).theme, name);
        trigger.click();
        options.onpointerover({ target: button(name === "graphite" ? "mesh" : "graphite"), pointerType: "mouse" });
        dispatch("keydown", trigger, "Escape");
        checkTheme(name);
    }
    assert.equal(save.mock.callCount(), 3);
});

test("запрет чтения localStorage не мешает входу и оставляет Оригинал", async t => {
    const { document, field, checkTheme } = fixture(t);
    t.mock.method(localStorage, "getItem", () => { throw new Error("Чтение запрещено"); });
    const write = t.mock.method(localStorage, "setItem", () => assert.fail("Лишняя запись"));
    const fetch = t.mock.method(globalThis, "fetch", async () => assert.fail("Лишний запрос"));
    field("login").dataset.target = "/dashboard";
    field("signin").disabled = true;
    await import("../../artifacts/frontend/pages/login.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    checkTheme("classic");
    assert.equal(field("signin").disabled, false);
    assert.equal(typeof field("login").onsubmit, "function");
    assert.equal(write.mock.callCount(), 0);
    assert.equal(fetch.mock.callCount(), 0);
});

test("отчёт восстанавливает Midnight и меняет только тему без загрузки данных", async t => {
    const { field, saved, trigger, options, button, checkTheme } = fixture(t);
    const reload = t.mock.fn();
    const fetch = t.mock.method(globalThis, "fetch", async () => assert.fail("Лишний запрос"));
    const start = preferences(JSON.stringify({
        theme: "midnight", view: "charts", chart: "ring", projects: true, filters: { text: "P-7" }
    }));
    saved.set(storageKey, JSON.stringify(start));
    const { bindDashboard } = await import("../../artifacts/frontend/pages/dashboard.js");
    bindDashboard(reload, t.mock.fn());
    checkTheme("midnight");
    const content = field("content");
    const chart = content.child("svg");
    trigger.click();
    options.onclick({ target: button("mesh") });
    checkTheme("mesh");
    assert.deepEqual(preferences(saved.get(storageKey)), { ...start, theme: "mesh" });
    t.mock.method(localStorage, "setItem", () => { throw new Error("Запись запрещена"); });
    trigger.click();
    options.onclick({ target: button("blueprint") });
    checkTheme("blueprint");
    assert.equal(preferences(saved.get(storageKey)).theme, "mesh");
    assert.match(field("zone").textContent, /запретил сохранение/);
    assert.equal(content.children[0], chart);
    assert.equal(reload.mock.callCount(), 0);
    assert.equal(fetch.mock.callCount(), 0);
});
