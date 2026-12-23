import test from "node:test";
import assert from "node:assert/strict";
import { ElementStub, failure, flush, installDom, replaceGlobal } from "./dom.mts";
import { motion, setMotion, countTo, play } from "../../artifacts/frontend/shared/motion.js";
import { preferences, storageKey } from "../../artifacts/frontend/state/preferences.js";
import { press } from "../../artifacts/frontend/ui/segments.js";
import { captureReport } from "../../artifacts/frontend/ui/reportMotion.js";
import { reportChart } from "../../artifacts/frontend/ui/charts.js";
import { summary } from "../../artifacts/frontend/ui/views.js";
import { applyTheme } from "../../artifacts/frontend/ui/themes.js";
import { liveList } from "../../artifacts/frontend/ui/listMotion.js";
import { worklogs } from "../../artifacts/frontend/ui/worklogs.js";

function fixture(t) {
    const media = { matches: false };
    const original = Object.getOwnPropertyDescriptor(ElementStub.prototype, "animate");
    // Завершаем кадры до того, как installDom восстановит глобальные объекты.
    t.after(() => {
        media.matches = true;
        media.onchange();
        if (original) Object.defineProperty(ElementStub.prototype, "animate", original);
        else Reflect.deleteProperty(ElementStub.prototype, "animate");
    });
    const dom = installDom(t);
    const frames = new Map();
    const effects = new Map();
    let now = 0;
    let id = 0;
    replaceGlobal(t, "performance", { now: () => now });
    replaceGlobal(t, "getComputedStyle", () => ({ getPropertyValue: () => "#abcdef" }));
    dom.document.createElementNS = (_, tag) => new ElementStub(tag);
    dom.window.matchMedia = query => {
        assert.equal(query, "(prefers-reduced-motion: reduce)");
        return media;
    };
    dom.window.requestAnimationFrame = draw => { frames.set(++id, draw); return id; };
    dom.window.cancelAnimationFrame = key => frames.delete(key);
    function advance(ms) {
        now += ms;
        const callbacks = Array.from(frames.values());
        frames.clear();
        callbacks.forEach(callback => callback(now));
    }
    function finish(target) {
        const effect = effects.get(target);
        effects.delete(target);
        effect.onfinish();
    }
    ElementStub.prototype.animate = function (keys, options) {
        const target = this;
        const animation = {
            keys, options,
            cancel() { effects.delete(target); animation.oncancel(); }
        };
        effects.set(target, animation);
        return animation;
    };
    setMotion("full");
    return { ...dom, media, frames, effects, advance, finish };
}

test("распыляются только удалённые строки, сдвиг страницы не запускает частицы", t => {
    const { field, document, effects, frames, advance, media, finish } = fixture(t);
    const dialog = field("dialog");
    const list = field("list");
    dialog.showModal();
    const painted: string[] = [];
    let particles = 0;
    replaceGlobal(t, "NodeFilter", { SHOW_TEXT: 4 });
    document.createTreeWalker = row => {
        const nodes = [{ textContent: row.textContent, parentElement: row }];
        return { nextNode: () => nodes.shift() ?? null };
    };
    document.createRange = () => ({ selectNodeContents() {}, getClientRects: () => list.getClientRects() });
    const create = document.createElement;
    document.createElement = tag => {
        const canvas = create(tag);
        if (tag === "canvas") canvas.getContext = () => ({
            canvas, fillText(text) { painted.push(text); }, clearRect() {}, fillRect() { particles++; },
            getImageData: () => ({ data: new Uint8ClampedArray(canvas.width * canvas.height * 4).fill(255) })
        });
        return canvas;
    };
    const render = liveList(list, list, dialog, item => {
        const row = new ElementStub("li");
        row.textContent = item.id;
        row.getBoundingClientRect = () => ({ ...list.getBoundingClientRect(), top: 10 + list.children.indexOf(row) * 10 });
        return row;
    }, () => false);
    const [a, b, c] = ["A", "B", "C"].map(id => ({ id }));
    render([a, b, c], false);
    render([a, b], true, new Set());
    assert.deepEqual(painted, []);
    assert.equal(dialog.childElementCount, 0);
    render([b, c], true, new Set(["A"]));
    assert.deepEqual(painted, ["A"]);
    assert.equal(dialog.firstElementChild.getAttribute("aria-hidden"), "true");
    assert.equal(dialog.firstElementChild.style.pointerEvents, "none");
    assert.equal(dialog.firstElementChild.style.position, "fixed");
    assert.equal(dialog.firstElementChild.style.top, "10px");
    assert.equal(effects.get(list.children[0]).keys[0].transform, "translateY(10px)");
    assert.equal(effects.get(list.children[1]).keys[0].opacity, 0);
    particles = 0;
    advance(180);
    assert.ok(particles > 0 && particles <= 3600);
    advance(230);
    assert.equal(dialog.childElementCount + frames.size, 0);
    setMotion("moderate");
    render([c], true);
    assert.equal(frames.size, 0);
    assert.equal(effects.get(dialog.firstElementChild).options.duration, 160);
    finish(dialog.firstElementChild);
    assert.equal(dialog.childElementCount, 0);
    setMotion("full");
    render([a], true);
    assert.equal(frames.size, 1);
    media.matches = true;
    media.onchange();
    render([], true);
    assert.deepEqual(painted, ["A", "B", "C"]);
    assert.equal(dialog.childElementCount + effects.size + frames.size, 0);
});

test("длительность и итоги списаний плавно меняются до последнего значения", t => {
    const { field, advance, frames, effects } = fixture(t);
    const { list, sum, draw } = worklogs(field("drawer"));
    function row(seconds: number) {
        const entries = [{ id: "1", seconds, started: "2026-03-01T10:00:00Z", author: "A" }];
        return { issue: { key: "P-1", entries }, logs: entries, spent: seconds };
    }
    draw(row(60), false);
    const amount = list.firstElementChild.firstElementChild.children[1];
    draw(row(180), true);
    assert.equal(effects.get(list.firstElementChild).keys[0].backgroundColor, "var(--jt-tint)");
    assert.equal(amount.textContent, "1 мин");
    advance(165);
    assert.equal(amount.textContent, "2 мин 45 с");
    draw(row(120), true);
    assert.equal(amount.textContent, "2 мин 45 с");
    advance(330);
    assert.equal(amount.textContent, "2 мин");
    assert.equal(sum.children[0].textContent, "В выборке · 2 мин");
    assert.equal(sum.children[1].textContent, "Всего · 2 мин");
    assert.equal(frames.size, 0);
});

test("счётчик меняет направление с текущего значения и сразу завершается при уменьшении движения", t => {
    const { media, frames, field, advance, effects } = fixture(t);
    const amount = field("amount");
    countTo(amount, 80);
    advance(175);
    assert.equal(amount.textContent, "70");
    countTo(amount, 6);
    assert.equal(amount.textContent, "70");
    assert.equal(frames.size, 1);
    advance(175);
    assert.equal(amount.textContent, "14");
    const cleanup = t.mock.fn();
    play(field("popup"), [{ opacity: 0 }, { opacity: 1 }], 200, cleanup);
    media.matches = true;
    media.onchange();
    assert.equal(motion(), "off");
    assert.equal(amount.textContent, "6");
    assert.equal(frames.size + effects.size, 0);
    assert.equal(cleanup.mock.callCount(), 1);
    media.matches = false;
    media.onchange();
    assert.equal(motion(), "full");
    countTo(amount, 0);
    advance(350);
    assert.equal(amount.textContent, "0");
    assert.equal(frames.size, 0);
});

test("выбор интенсивности сохраняется с темой и не перезагружает отчёт", async t => {
    const { field, saved, document, media, effects, frames } = fixture(t);
    const reload = t.mock.fn();
    const fetch = t.mock.method(globalThis, "fetch", async () => assert.fail("Лишний запрос"));
    assert.equal(preferences(null).motion, "full");
    assert.equal(preferences('{"motion":"unknown"}').motion, "full");
    for (const key of ["off", "moderate", "full"]) field(key).dataset.motion = key;
    saved.set(storageKey, JSON.stringify({ theme: "sage", motion: "moderate" }));
    const { bindDashboard } = await import("../../artifacts/frontend/pages/dashboard.js");
    bindDashboard(reload, t.mock.fn());
    assert.equal(motion(), "moderate");
    assert.equal(field("moderate").getAttribute("aria-pressed"), "true");
    countTo(field("issues"), 41);
    assert.equal(field("issues").textContent, "41");
    assert.equal(frames.size, 0);
    field("off").click();
    assert.equal(motion(), "off");
    play(field("issues"), [{ opacity: 0 }], 100);
    assert.equal(effects.size, 0);
    assert.equal(document.body.classList.contains("motion-off"), true);
    assert.equal(preferences(saved.get(storageKey)).motion, "off");
    const write = t.mock.method(localStorage, "setItem");
    field("off").click();
    assert.equal(write.mock.callCount(), 0);
    media.matches = true;
    field("full").click();
    assert.equal(motion(), "off");
    assert.equal(preferences(saved.get(storageKey)).motion, "full");
    assert.equal(preferences(saved.get(storageKey)).theme, "sage");
    assert.equal(field("off").getAttribute("aria-pressed"), "false");
    assert.equal(fetch.mock.callCount() + reload.mock.callCount(), 0);
});

test("подложка переключателя и старый фон удаляются после перехода", t => {
    const { document, field, finish, effects } = fixture(t);
    const group = field("group");
    const first = group.child("button");
    const second = group.child("button");
    first.offsetWidth = second.offsetWidth = 100;
    second.getBoundingClientRect = () => ({ left: 110, width: 100, height: 30 });
    press(first, true);
    press(first, false);
    press(second, true);
    const slide = group.children.at(-1);
    assert.match(effects.get(slide).keys[0].transform, /translateX\(-100px\)/);
    assert.equal(group.classList.contains("sliding"), true);
    finish(slide);
    assert.equal(group.children.length, 2);
    assert.equal(group.classList.contains("sliding"), false);
    applyTheme("classic");
    applyTheme("graphite");
    const layer = document.body.firstElementChild;
    assert.equal(layer.style.background, "#abcdef");
    finish(layer);
    assert.equal(document.body.childElementCount, 0);
});

test("смена режима во время движения сразу фиксирует итог и удаляет временные слои", t => {
    const { field, frames, effects, document } = fixture(t);
    const amount = field("amount");
    countTo(amount, 128);
    applyTheme("classic");
    applyTheme("mesh");
    assert.equal(document.body.childElementCount, 1);
    setMotion("moderate");
    assert.equal(amount.textContent, "128");
    assert.equal(document.body.childElementCount, 0);
    assert.equal(frames.size + effects.size, 0);
    play(field("popup"), [{ opacity: 0 }, { opacity: 1 }], 150);
    assert.equal(effects.size, 1);
    setMotion("off");
    assert.equal(effects.size, 0);
});

test("при отказе входа форма покачивается один раз и доступна для повторного ввода", async t => {
    const { field, document, effects, saved } = fixture(t);
    const form = field("login");
    form.dataset.target = "/dashboard";
    saved.set(storageKey, JSON.stringify({ motion: "moderate" }));
    replaceGlobal(t, "FormData", class extends FormData {
        constructor() { super(); this.set("__RequestVerificationToken", "test-token"); }
    });
    const fetch = t.mock.method(globalThis, "fetch", async () => failure(401, "Отказ"));
    await import("../../artifacts/frontend/pages/login.js");
    document.dispatchEvent(new Event("DOMContentLoaded"));
    assert.equal(motion(), "moderate");
    form.onsubmit(new Event("submit", { cancelable: true }));
    await flush();
    assert.equal(fetch.mock.callCount(), 1);
    assert.equal(field("error").textContent, "Отказ");
    assert.equal(field("signin").disabled, false);
    assert.equal(effects.size, 1);
    assert.equal(effects.get(form).keys.at(-1).transform, "translateX(0px)");
});

test("строки перемещаются по ключу, исчезнувшая строка временно остаётся только в неактивном слое", t => {
    const { field, effects, finish } = fixture(t);
    const pane = field("content");
    const old = pane.child("table");
    old.dataset.presentation = "table-tasks";
    function row(grid, key, top) {
        const r = grid.child("tr");
        r.dataset.key = key;
        r.getBoundingClientRect = () => ({ top });
        return r;
    }
    const removed = row(old, "P-1", 10);
    row(old, "P-2", 60);
    const change = captureReport(pane, "table-tasks", false);
    const next = new ElementStub("table");
    const moved = row(next, "P-2", 10);
    const added = row(next, "P-3", 60);
    pane.replaceChildren(next);
    change.finish();
    assert.equal(effects.get(moved).keys[0].transform, "translateY(50px)");
    assert.equal(effects.get(added).keys[0].opacity, 0);
    const layer = pane.children[1];
    assert.equal(layer.inert, true);
    assert.equal(layer.getAttribute("aria-hidden"), "true");
    assert.equal(removed.classList.contains("leaving-row"), true);
    finish(layer);
    assert.equal(pane.childElementCount, 1);
    const swap = captureReport(pane, "line-tasks", true);
    pane.replaceChildren(new ElementStub());
    swap.finish();
    assert.equal(swap.previous, undefined);
    assert.equal(effects.get(pane.firstElementChild).keys[0].opacity, 0);
    finish(pane.children[1]);
    assert.equal(pane.childElementCount, 1);
    const app = field("app");
    app.dataset.app = "";
    app.append(pane);
    app.classList.add("loading-period");
    const reload = captureReport(pane, "line-tasks", true);
    assert.equal(reload.previous, undefined);
    pane.replaceChildren(new ElementStub());
    reload.finish();
    assert.equal(pane.childElementCount, 1);
});

const start = +new Date(2026, 2, 9);
const day = 86400000;
const range = { start, end: start + day * 2, scale: "custom" };
function row(key, first, second) {
    return {
        issue: { key, summary: key },
        spent: first + second,
        logs: [first, second].map((seconds, i) => ({
            seconds, started: new Date(start + day * i).toISOString(), authorId: key
        }))
    };
}
function charts(field, type) {
    const pane = field("content");
    return rows => {
        const trend = summary(rows, range, "work");
        const change = captureReport(pane, type, true);
        const chart = reportChart(type, trend, rows, undefined, change.previous);
        pane.replaceChildren(chart);
        change.finish();
        return chart;
    };
}

test("столбцы появляются волной и перестраиваются с промежуточного кадра при быстром поиске", t => {
    const { field, advance, frames } = fixture(t);
    const render = charts(field, "bars");
    const a = row("A", 60, 120);
    const b = row("B", 60, 0);
    const points = render([a, b]).querySelectorAll("[data-point]");
    const first = points[0].firstElementChild;
    const second = points[1].firstElementChild;
    advance(120);
    assert.ok(parseFloat(first.firstElementChild.style.height) > 0);
    assert.equal(second.firstElementChild.style.height, "0%");
    advance(520);
    assert.equal(first.firstElementChild.style.height, "50%");
    assert.equal(second.firstElementChild.style.height, "100%");
    const filtered = render([a]).querySelectorAll("[data-point]")[0].firstElementChild;
    advance(170);
    const remaining = parseFloat(filtered.children[1].style.height);
    assert.ok(remaining > 0 && remaining < 50);
    const reset = render([a, b]).querySelectorAll("[data-point]")[0].firstElementChild;
    assert.equal(parseFloat(reset.children[1].style.height), remaining);
    advance(350);
    assert.equal(reset.children[1].style.height, "50%");
    assert.equal(field("hours").textContent, "4 мин");
    assert.equal(field("people").textContent, "2");
    assert.equal(field("issues").textContent, "2");
    assert.equal(field("trend").children[0].firstElementChild.style.height, "100%");
    assert.equal(frames.size, 0);
});

test("линия прорисовывается, затем меняет координаты без повторного появления", t => {
    const { field, advance } = fixture(t);
    const render = charts(field, "line");
    const a = row("A", 60, 120);
    const b = row("B", 60, 0);
    const first = render([a, b]).querySelectorAll("polyline")[0];
    assert.match(first.parentElement.style.clipPath, /100%/);
    advance(640);
    assert.equal(first.parentElement.style.clipPath, "");
    assert.equal(first.getAttribute("points"), "25,0 75,0");
    const next = render([a]).querySelectorAll("polyline")[0];
    assert.equal(next.getAttribute("points"), first.getAttribute("points"));
    advance(170);
    assert.equal(next.getAttribute("points"), "25,43.75 75,0");
    advance(170);
    assert.equal(next.getAttribute("points"), "25,50 75,0");
});

test("кольцо заполняется по часовой стрелке и удаляет исчезнувший сектор после пересчёта", t => {
    const { field, advance } = fixture(t);
    const render = charts(field, "ring");
    const a = row("A", 60, 0);
    const b = row("B", 0, 60);
    const chart = render([a, b]);
    const sectors = chart.querySelectorAll("path");
    assert.equal(sectors[0].getAttribute("d"), "");
    advance(320);
    assert.match(sectors[0].getAttribute("d"), /^M50 7 A43 43 0 0 1 93 50/);
    advance(320);
    assert.match(chart.textContent, /Всего списано2 мин/);
    const next = render([b]);
    assert.equal(next.querySelectorAll("path").length, 2);
    advance(340);
    assert.equal(next.querySelectorAll("path").length, 1);
    assert.match(next.querySelectorAll("path")[0].getAttribute("d"), /A43 43 .* A43 43/);
    assert.match(next.textContent, /Всего списано1 мин/);
});
