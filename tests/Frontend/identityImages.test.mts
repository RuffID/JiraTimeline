import test, { type TestContext } from "node:test";
import assert from "node:assert/strict";
import { ElementStub, flush, installDom, replaceGlobal } from "./dom.mts";
import { avatar, projectLabel, typeLabel } from "../../artifacts/frontend/ui/identity.js";
import { watchIdentityImages } from "../../artifacts/frontend/shared/identityImages.js";

const picture = (size = 10, type = "image/png") => new Response(new Uint8Array(size), { headers: { "Content-Type": type } });

function setup(t: TestContext, reply = async () => picture()) {
    const { document } = installDom(t);
    const fetch = t.mock.method(globalThis, "fetch", reply);
    const revoked: string[] = [];
    let serial = 0;
    t.mock.method(URL, "createObjectURL", () => "blob:local-" + ++serial);
    t.mock.method(URL, "revokeObjectURL", value => revoked.push(value));
    const observed = new Set<ElementStub>();
    let intersection, changes;
    replaceGlobal(t, "HTMLImageElement", class {
        static [Symbol.hasInstance](item) { return item.tag === "img"; }
    });
    replaceGlobal(t, "IntersectionObserver", class {
        constructor(callback) { intersection = callback; }
        observe(node) { observed.add(node); }
        unobserve(node) { observed.delete(node); }
        disconnect() { observed.clear(); }
    });
    replaceGlobal(t, "MutationObserver", class {
        constructor(callback) { changes = callback; }
        observe(root, options) {
            assert.equal(root, document.body);
            assert.deepEqual(options, { childList: true, subtree: true });
        }
        disconnect() { changes = undefined; }
    });
    const stop = watchIdentityImages();
    t.after(() => { if (changes) stop(); });
    function attach(parent, nested = false) {
        const [image] = parent.querySelectorAll("img");
        image.isConnected = true;
        image.addEventListener("error", () => image.onerror());
        if (nested) {
            const query = parent.querySelectorAll.bind(parent);
            t.mock.method(parent, "querySelectorAll", selector => selector === "img[data-identity]"
                ? query("img").filter(item => item.dataset.identity !== undefined) : query(selector));
        }
        changes([{ addedNodes: [nested ? parent : image], removedNodes: [] }]);
        assert.ok(observed.has(image));
        return image;
    }
    function remove(image) {
        image.isConnected = false;
        changes([{ addedNodes: [], removedNodes: [image] }]);
        assert.ok(!observed.has(image));
    }
    function visible(image, isIntersecting = true) {
        assert.ok(observed.has(image));
        intersection([{ target: image, isIntersecting }]);
    }
    return { fetch, attach, remove, visible, revoked, stop, observed };
}

test("видимые аватары разделяют один запрос, типы и проекты с тем же ID имеют отдельные записи", async t => {
    const { fetch, attach, visible, remove, stop, revoked } = setup(t);
    const first = attach(avatar("A+B", "Имя"));
    const second = attach(avatar("A+B", "Имя"));
    const project = attach(projectLabel("A+B"), true);
    const type = attach(typeLabel("A+B", "Баг"));
    visible(first, false);
    assert.equal(fetch.mock.callCount(), 0);
    for (const image of [first, second, project, type]) visible(image);
    await flush();
    assert.deepEqual(fetch.mock.calls.map(call => call.arguments[0]), [
        "?handler=Avatar&id=A%2BB", "?handler=ProjectIcon&key=A%2BB", "?handler=TypeIcon&id=A%2BB"
    ]);
    const options = fetch.mock.calls[0].arguments[1];
    assert.equal(options.method, "GET");
    assert.equal(options.cache, "no-store");
    assert.equal(options.mode, "same-origin");
    assert.equal(options.redirect, "error");
    assert.equal(options.signal.aborted, false);
    assert.ok(first.src.startsWith("blob:"));
    assert.equal(second.src, first.src);
    assert.equal(new Set([first.src, project.src, type.src]).size, 3);
    remove(first);
    const again = attach(avatar("A+B", "Имя"));
    assert.equal(again.src, first.src);
    visible(again);
    assert.equal(again.src, first.src);
    assert.equal(fetch.mock.callCount(), 3);
    stop();
    assert.equal(options.signal.aborted, true);
    assert.deepEqual(revoked.sort(), [first.src, project.src, type.src].sort());
});

test("закрытый список не получает запоздалый ответ, повторное открытие использует готовую картинку", async t => {
    const { attach, visible, fetch } = setup(t);
    const image = attach(projectLabel("P"));
    visible(image);
    visible(image, false);
    await flush();
    assert.equal(image.src, undefined);
    visible(image);
    assert.equal(fetch.mock.callCount(), 1);
    assert.ok(image.src.startsWith("blob:"));
});

test("заглушка аватара оставляет инициалы, недоступная иконка восстанавливается после ошибки", async t => {
    const replies = [picture(10, "image/gif"), new Response("", { status: 404 }), picture()];
    const { attach, visible } = setup(t, async () => replies.shift());
    const face = avatar("a", "Анна Иванова");
    const image = attach(face);
    visible(image);
    await flush();
    image.naturalWidth = image.naturalHeight = 1;
    image.onload();
    assert.equal(image.classList.contains("loaded"), false);
    assert.equal(face.textContent, "АИ");
    const icon = attach(typeLabel("1", "Баг"));
    visible(icon);
    await flush();
    assert.equal(icon.style.visibility, "hidden");
    visible(icon, false);
    visible(icon);
    await flush();
    assert.ok(icon.src.startsWith("blob:"));
    icon.onload();
    assert.equal(icon.style.visibility, "");
});

test("срок кеша отсчитывается от загрузки, а не от повторного показа", async t => {
    let now = 0;
    t.mock.method(Date, "now", () => now);
    const { fetch, attach, visible, revoked } = setup(t);
    const image = attach(projectLabel("P"));
    visible(image);
    await flush();
    const url = image.src;
    now = 299999;
    visible(image, false);
    visible(image);
    assert.equal(fetch.mock.callCount(), 1);
    now++;
    visible(image, false);
    visible(image);
    await flush();
    assert.equal(fetch.mock.callCount(), 2);
    assert.notEqual(image.src, url);
    assert.deepEqual(revoked, [url]);
});

test("ошибки запроса и декодирования не закрепляются, инициалы остаются до загрузки", async t => {
    const replies = [new Response("", { status: 404 }), picture(1, "text/html"), picture(0),
        picture(256 * 1024 + 1), picture(), picture()];
    const { fetch, attach, visible, revoked } = setup(t, async () => replies.shift());
    const face = avatar("a", "Анна Иванова");
    const image = attach(face);
    for (let i = 0; i < 4; i++) {
        visible(image);
        await flush();
        assert.equal(image.src, undefined);
        assert.equal(face.textContent, "АИ");
        assert.equal(image.classList.contains("loaded"), false);
        visible(image, false);
    }
    visible(image);
    await flush();
    const bad = image.src;
    image.dispatchEvent(new Event("error"));
    assert.deepEqual(revoked, [bad]);
    visible(image, false);
    visible(image);
    await flush();
    image.naturalWidth = image.naturalHeight = 48;
    image.onload();
    assert.equal(image.classList.contains("loaded"), true);
    assert.notEqual(image.src, bad);
    assert.equal(fetch.mock.callCount(), 6);
});

test("очередь ограничена, пропускает скрытые строки и игнорирует ответы после выхода", async t => {
    const pending = [];
    const { attach, fetch, visible, stop, observed, revoked } = setup(t, () => new Promise(resolve => pending.push(resolve)));
    const items = Array.from({ length: 10 }, (_, i) => attach(projectLabel("P" + i)));
    for (const image of items) visible(image);
    const same = attach(projectLabel("P8"));
    visible(same);
    visible(items[6], false);
    visible(items[7], false);
    assert.equal(fetch.mock.callCount(), 6);
    pending.shift()(picture());
    await flush();
    assert.equal(fetch.mock.callCount(), 7);
    assert.equal(fetch.mock.calls[6].arguments[0], "?handler=ProjectIcon&key=P8");
    stop();
    assert.equal(observed.size, 0);
    assert.ok(fetch.mock.calls.every(call => call.arguments[1].signal.aborted));
    for (const resolve of pending) resolve(picture());
    await flush();
    assert.equal(fetch.mock.callCount(), 7);
    assert.equal(same.src, undefined);
    assert.deepEqual(revoked, [items[0].src]);
});

for (const [limit, size] of [[128, 16], [16, 256 * 1024]]) {
    test("при лимите " + limit + " изображений по " + size + " байт вытесняется давно не используемая запись", async t => {
        const { attach, fetch, visible, revoked } = setup(t, async () => picture(size));
        const icons = Array.from({ length: limit }, (_, i) => attach(projectLabel("P" + i)));
        for (const image of icons) visible(image);
        await flush();
        assert.equal(fetch.mock.callCount(), limit);
        assert.equal(revoked.length, 0);
        visible(icons[0]);
        visible(attach(projectLabel("extra")));
        await flush();
        assert.deepEqual(revoked, [icons[1].src]);
        assert.equal(fetch.mock.callCount(), limit + 1);
    });
}
