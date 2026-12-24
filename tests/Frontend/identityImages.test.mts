import test, { type TestContext } from "node:test";
import assert from "node:assert/strict";
import { ElementStub, flush, installDom, replaceGlobal, success } from "./dom.mts";
import { avatar, personLabel, projectLabel, typeLabel } from "../../artifacts/frontend/ui/identity.js";
import { refreshIdentityImages, watchIdentityImages } from "../../artifacts/frontend/shared/identityImages.js";

const picture = (size = 10, type = "image/png") => new Response(new Uint8Array(size), { headers: { "Content-Type": type } });
const firstHash = "a".repeat(64);
const secondHash = "b".repeat(64);
const versioned = (hash: string) => new Response(new Uint8Array(12), {
    headers: { "Content-Type": "image/png", "X-Image-Version": hash }
});

/** Моделируем отдельные базы и завершение транзакций после возврата IDBRequest. */
function fakeStorage(t: TestContext) {
    const databases = new Map();
    replaceGlobal(t, "indexedDB", {
        open(name, version) {
            assert.equal(version, 1);
            const create = !databases.has(name);
            const rows = databases.get(name) ?? new Map();
            databases.set(name, rows);
            const store = {
                createIndex() {},
                index: () => ({ getAll: (_, count) => ({ result: [...rows.values()].slice(0, count) }) }),
                get: key => ({ result: rows.get(key) }),
                put: row => ({ result: rows.set(row.key, row) }),
                delete: key => ({ result: rows.delete(key) })
            };
            const request = { result: {
                close() {},
                createObjectStore: () => store,
                transaction() {
                    const tx = { objectStore: () => store };
                    queueMicrotask(() => tx.oncomplete());
                    return tx;
                }
            } };
            queueMicrotask(() => {
                if (create) request.onupgradeneeded();
                request.onsuccess();
            });
            return request;
        }
    });
    return databases;
}

function setup(t: TestContext, reply = async () => picture(), scope?: string, unauthorized?: () => void) {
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
    const stop = watchIdentityImages(scope, unauthorized);
    t.after(() => { if (changes) stop(); });
    function attach(parent, nested = false) {
        const [image] = parent.querySelectorAll("img");
        image.isConnected = true;
        image.removeAttribute = name => { if (name === "src") delete image.src; };
        image.addEventListener("error", () => image.onerror());
        if (nested) {
            const query = parent.querySelectorAll.bind(parent);
            t.mock.method(parent, "querySelectorAll", selector => selector === "img[data-identity]"
                ? query("img").filter(item => item.dataset.identity !== undefined) : query(selector));
        }
        changes([{ addedNodes: [nested ? parent : image], removedNodes: [] }]);
        assert.ok(observed.has(image.dataset.compactAvatar !== undefined ? parent : image));
        return image;
    }
    function remove(image) {
        image.isConnected = false;
        changes([{ addedNodes: [], removedNodes: [image] }]);
        assert.ok(!observed.has(image));
    }
    function visible(image, isIntersecting = true) {
        const target = image.dataset.compactAvatar !== undefined ? image.parentElement.parentElement : image;
        assert.ok(observed.has(target));
        intersection([{ target, isIntersecting }]);
    }
    return { fetch, attach, remove, visible, revoked, stop, observed, document };
}

test("после F5 три вида картинок готовы до показа, другая учётная запись их не видит", async t => {
    const databases = fakeStorage(t);
    const requests: string[] = [];
    const reply = async url => {
        if (url === "?handler=ImageVersions") return success({
            projects: { "A+B": firstHash }, types: { "7": firstHash }, avatars: { "7": firstHash }
        });
        requests.push(url);
        return versioned(firstHash);
    };
    const first = setup(t, reply, "site-1");
    const create = view => [view.attach(projectLabel("A+B")), view.attach(typeLabel("7", "Баг")), view.attach(avatar("7", "Имя"))];
    for (const image of create(first)) first.visible(image);
    await flush();
    assert.equal(requests.length, 3);
    const saved = databases.values().next().value;
    assert.equal(saved.size, 3);
    for (const row of saved.values()) assert.ok(row.file instanceof Blob);
    first.stop();
    await flush();

    const next = setup(t, reply, "site-1");
    await flush();
    for (const image of create(next)) {
        assert.ok(image.src.startsWith("blob:"));
        next.visible(image);
    }
    await flush();
    assert.equal(requests.length, 3);
    next.stop();

    const other = setup(t, reply, "site-2");
    await flush();
    const project = other.attach(projectLabel("A+B"));
    assert.equal(project.src, undefined);
    other.visible(project);
    await flush();
    assert.equal(requests.length, 4);
    assert.equal(databases.size, 2);
});

test("сверка изменяет только нужный файл, оставляет прежний при сбое и до декодирования", async t => {
    const databases = fakeStorage(t);
    let now = 0;
    t.mock.method(Date, "now", () => now);
    let hash = firstHash;
    let fail = false;
    const requests: string[] = [];
    const view = setup(t, async url => {
        if (url === "?handler=ImageVersions") return success({
            projects: { P: hash }, types: { "7": firstHash }, avatars: {}
        });
        requests.push(url);
        return fail ? new Response("", { status: 503 }) : versioned(hash);
    }, "site");
    const project = view.attach(projectLabel("P"));
    const type = view.attach(typeLabel("7", "Баг"));
    view.visible(project);
    view.visible(type);
    await flush();
    const old = project.src;
    const stable = type.src;
    assert.ok(old && stable);
    hash = secondHash;
    fail = true;
    now += 120000;
    refreshIdentityImages();
    await flush();
    assert.equal(project.src, old);
    assert.equal(type.src, stable);
    assert.deepEqual(view.revoked, []);

    fail = false;
    let finish;
    t.mock.method(view.document, "createElement", () => ({ decode: () => new Promise(resolve => finish = resolve) }));
    now += 120000;
    refreshIdentityImages();
    await flush();
    assert.equal(project.src, old);
    finish();
    await flush();
    assert.notEqual(project.src, old);
    assert.deepEqual(view.revoked, [old]);
    assert.equal(type.src, stable);
    const key = "?handler=ProjectIcon&key=P";
    assert.equal(databases.values().next().value.get(key).version, secondHash);
    now += 120000;
    refreshIdentityImages();
    await flush();
    assert.deepEqual(requests, [key, "?handler=TypeIcon&id=7", key, key]);
});

test("запоздалый список не отменяет первую загрузку, прозрачный аватар не пишется на диск", async t => {
    const databases = fakeStorage(t);
    let finish;
    const view = setup(t, async url => {
        if (url === "?handler=ImageVersions") return new Promise(resolve => finish = resolve);
        if (url.includes("Avatar")) return picture(1, "image/gif");
        return versioned(firstHash);
    }, "site");
    const image = view.attach(projectLabel("P"));
    view.visible(image);
    view.visible(view.attach(avatar("u", "Имя")));
    await flush();
    finish(success({ projects: { P: null }, types: {}, avatars: {} }));
    await flush();
    assert.equal(view.fetch.mock.callCount(), 3);
    assert.equal(databases.values().next().value.size, 1);
    assert.ok(image.src.startsWith("blob:"));
});

test("без IndexedDB остаётся кеш страницы, отказ в доступе останавливает сеанс", async t => {
    replaceGlobal(t, "indexedDB", { open() { throw new Error("disabled"); } });
    const warning = t.mock.method(console, "warn", () => {});
    let now = 0;
    t.mock.method(Date, "now", () => now);
    const logout = t.mock.fn();
    const view = setup(t, async url => {
        if (url !== "?handler=ImageVersions") return versioned(firstHash);
        if (now) return Response.json({ success: false, message: "Войдите" }, { status: 401 });
        return success({ projects: { P: firstHash }, types: {}, avatars: {} });
    }, "site", logout);
    view.visible(view.attach(projectLabel("P")));
    await flush();
    assert.equal(warning.mock.callCount(), 1);
    assert.ok(view.attach(projectLabel("P")).src.startsWith("blob:"));
    now += 120000;
    refreshIdentityImages();
    await flush();
    assert.equal(logout.mock.callCount(), 1);
    assert.equal(view.fetch.mock.callCount(), 3);
});

test("удаление фото убирает его с диска и из подписи, новое фото возвращается без перезагрузки", async t => {
    const databases = fakeStorage(t);
    let now = 0;
    t.mock.method(Date, "now", () => now);
    let hash: string | null = firstHash;
    const view = setup(t, async url => {
        if (url === "?handler=ImageVersions") return success({ avatars: { a: hash }, types: {}, projects: {} });
        return versioned(hash!);
    }, "site");
    const image = view.attach(personLabel("a", "Анна"));
    view.visible(image);
    await flush();
    const rows = databases.values().next().value;
    assert.equal(rows.size, 1);
    image.onload();
    assert.equal(image.parentElement.hidden, false);
    hash = null;
    now += 120000;
    refreshIdentityImages();
    await flush();
    assert.equal(image.src, undefined);
    assert.equal(image.parentElement.hidden, true);
    assert.equal(rows.size, 0);
    assert.equal(view.fetch.mock.callCount(), 3);
    hash = secondHash;
    now += 120000;
    refreshIdentityImages();
    await flush();
    assert.ok(image.src.startsWith("blob:"));
    image.onload();
    assert.equal(image.parentElement.hidden, false);
    assert.equal(rows.values().next().value.version, secondHash);
});

test("после вытеснения из памяти файл читается с диска без сети", async t => {
    fakeStorage(t);
    const projects = Object.fromEntries(Array.from({ length: 129 }, (_, i) => ["P" + i, firstHash]));
    const view = setup(t, async url => url === "?handler=ImageVersions"
        ? success({ projects, types: {}, avatars: {} }) : versioned(firstHash), "site");
    for (const key of Object.keys(projects)) view.visible(view.attach(projectLabel(key)));
    await flush();
    assert.equal(view.fetch.mock.callCount(), 130);
    assert.equal(view.revoked.length, 1);
    const again = view.attach(projectLabel("P0"));
    assert.equal(again.src, undefined);
    view.visible(again);
    await flush();
    assert.ok(again.src.startsWith("blob:"));
    assert.equal(view.fetch.mock.callCount(), 130);
});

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

test("повторный показ не требует загрузки ни через пять минут, ни через месяц", async t => {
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
    now += 31 * 86400000;
    visible(image, false);
    visible(image);
    await flush();
    assert.equal(fetch.mock.callCount(), 1);
    assert.equal(image.src, url);
    assert.deepEqual(revoked, []);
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
