import { setImmediate } from "node:timers/promises";
import type { TestContext } from "node:test";

export function replaceGlobal(t: TestContext, name: string, value: unknown) {
    const previous = Object.getOwnPropertyDescriptor(globalThis, name);
    Object.defineProperty(globalThis, name, { value, configurable: true, writable: true });
    t.after(() => {
        if (previous) Object.defineProperty(globalThis, name, previous);
        else Reflect.deleteProperty(globalThis, name);
    });
}

export const flush = () => setImmediate();
export const success = (data: unknown) => Response.json({ success: true, data });
export const failure = (status: number, message: string) => Response.json({ success: false, message }, { status });

class Classes extends Set<string> {
    add(...names: string[]) { for (const name of names) super.add(name); return this; }
    remove(name: string) { this.delete(name); }
    contains(name: string) { return this.has(name); }
    toggle(name: string, enabled: boolean) { if (enabled) this.add(name); else this.delete(name); }
}

/** Минимальные операции над узлами, которые используют обработчики отчёта. */
export class ElementStub extends EventTarget {
    tag: string;
    children: (ElementStub | string)[] = [];
    dataset: Record<string, string> = {};
    attributes = new Map<string, string>();
    classList = new Classes();
    style = {
        setProperty(name: string, value: string) { this[name] = value; },
        removeProperty(name: string) { delete this[name]; }
    };
    open = false;
    value = "";
    clientWidth = 640;
    scrollWidth = 640;
    scrollLeft = 0;

    constructor(tag = "div") { super(); this.tag = tag; }
    get options() { return this.children; }
    get firstElementChild() { return this.children.find(x => x instanceof ElementStub) ?? null; }
    get childElementCount() { return this.children.filter(x => x instanceof ElementStub).length; }
    get textContent(): string { return this.children.map(x => typeof x === "string" ? x : x.textContent).join(""); }
    set textContent(value: string) { this.replaceChildren(value); }
    setAttribute(key: string, value: string) { this.attributes.set(key, value); }
    getAttribute(key: string) { return this.attributes.get(key) ?? null; }
    append(...items) {
        for (const item of items) {
            if (item instanceof ElementStub) item.parentElement = this;
            this.children.push(item);
        }
    }
    prepend(...items) {
        for (const item of items) {
            if (item instanceof ElementStub) item.parentElement = this;
        }
        this.children.unshift(...items);
    }
    replaceChildren(...items) { this.children = []; this.append(...items); }
    replaceChild(item: ElementStub, previous: ElementStub) {
        this.insertBefore(item, previous);
        previous.remove();
        return previous;
    }
    insertBefore(item: ElementStub, reference: ElementStub | null) {
        if (item === reference) return item;
        item.remove();
        const index = reference === null ? this.children.length : this.children.indexOf(reference);
        if (index < 0) throw new Error("Неизвестный опорный элемент");
        this.children.splice(index, 0, item);
        item.parentElement = this;
        return item;
    }
    add(item) { this.append(item); }
    cloneNode(deep) {
        const copy = new ElementStub(this.tag);
        copy.classList.add(...this.classList);
        Object.assign(copy.dataset, this.dataset);
        if (deep) copy.append(...this.children.map(x => typeof x === "string" ? x : x.cloneNode(true)));
        return copy;
    }
    remove() {
        const parent = this.parentElement;
        if (parent) parent.children = parent.children.filter(x => x !== this);
    }
    contains(item) { return this === item || this.children.some(x => x instanceof ElementStub && x.contains(item)); }
    closest(selector: string) {
        if (selector.includes(",")) {
            for (const part of selector.split(",")) {
                const match = this.closest(part.trim());
                if (match) return match;
            }
            return null;
        }
        const key = selector.match(/^\[data-([\w-]+)\]$/)?.[1]
            .replace(/-([a-z])/g, (_, letter) => letter.toUpperCase());
        if (key && key in this.dataset) return this;
        return this.parentElement?.closest(selector) ?? null;
    }
    querySelectorAll(selector: string) {
        return this.children.filter(x => x instanceof ElementStub)
            .flatMap(x => [...(x.closest(selector) === x || selector === x.tag ? [x] : []), ...x.querySelectorAll(selector)]);
    }
    showModal() { this.open = true; }
    close() { this.open = false; this.onclose?.(); }
    focus() { document.activeElement = this; }
    click() { this.onclick?.(new Event("click")); }
    getClientRects() { return [this.getBoundingClientRect()]; }
    setCustomValidity(message) { this.validityMessage = message; }
    reportValidity() { this.reported = this.validityMessage; }
    getBoundingClientRect() { return { left: 10, top: 10, right: 210, bottom: 60, width: 200, height: 50 }; }
    setPointerCapture(id) { this.captured = id; }
    scrollTo(x, y) { this.scrollLeft = x; this.scrollTop = y; }
    child(tag) { const result = new ElementStub(tag); this.append(result); return result; }
    createTHead() { return this.child("thead"); }
    createTBody() { return this.child("tbody"); }
    insertRow() { return this.child("tr"); }
    insertCell() { return this.child("td"); }
}

export function installDom(t: TestContext) {
    const fields = new Map<string, ElementStub>();
    function field(key: string) {
        if (!fields.has(key)) fields.set(key, new ElementStub());
        return fields.get(key)!;
    }
    class Table extends ElementStub {}
    class Option extends ElementStub {
        constructor(text, value) { super("option"); this.textContent = text; this.text = text; this.value = value; }
    }
    const document = Object.assign(new EventTarget(), {
        body: new ElementStub("body"),
        createElement: tag => tag === "table" ? new Table(tag) : new ElementStub(tag),
        createTextNode: text => text,
        querySelector: selector => field(selector.slice(6, -1)),
        querySelectorAll: selector => Array.from(fields.values()).filter(item => item.closest(selector) === item)
    });
    const timers = new Map<number, { run: () => void; delay: number }>();
    let counter = 0;
    const window = Object.assign(new EventTarget(), {
        innerWidth: 1024, innerHeight: 768,
        matchMedia: () => Object.assign(new EventTarget(), { matches: true }),
        setTimeout(run, delay) { timers.set(++counter, { run, delay }); return counter; },
        clearTimeout(id) { timers.delete(id); },
        confirm: () => false
    });
    const saved = new Map();
    const redirects: string[] = [];
    const globals = {
        window, document, Element: ElementStub, HTMLElement: ElementStub, Node: ElementStub,
        Option, HTMLTableElement: Table, getComputedStyle: () => ({ position: "static", fontSize: "16px" }),
        ResizeObserver: class { observe() {} disconnect() {} },
        location: { replace: url => redirects.push(url) },
        localStorage: { getItem: key => saved.get(key) ?? null, setItem: (key, value) => saved.set(key, value) }
    };
    for (const [name, value] of Object.entries(globals)) replaceGlobal(t, name, value);
    return { field, document, window, redirects, timers, saved };
}

export function installTypeFilter(t: TestContext, id: "type" | "insight-type" | "status" | "author" | "project" | "assignee" | "priority") {
    const { document, field, saved } = installDom(t);
    replaceGlobal(t, "innerHeight", 600);
    replaceGlobal(t, "innerWidth", 900);
    replaceGlobal(t, "HTMLElement", class { showPopover() {} });
    const select = field(id);
    select.id = id;
    select.name = id === "status" ? "Статус" : "Тип";
    Object.defineProperties(select, {
        selectedOptions: { get: () => select.options.filter(item => item.selected) },
        value: {
            get: () => select.selectedOptions[0]?.value ?? "",
            set: value => { for (const option of select.options) option.selected = option.value === value; }
        }
    });
    let trigger, popup;
    select.after = (...nodes) => {
        [trigger, popup] = nodes;
        popup.matches = () => popup.open;
        popup.hidePopover = () => { popup.open = false; };
    };
    select.addEventListener("change", () => select.onchange());
    const find = document.querySelectorAll.bind(document);
    const target = id === "insight-type" ? "[data-insight-type]" : "[data-app] select";
    t.mock.method(document, "querySelectorAll", selector => selector.includes(target) ? [select] : find(selector));
    function showTypes() {
        const [, search, merge] = popup.children;
        const list = popup.children.at(-1);
        const found = popup.children.find(item => item.classList.has("choice-found"));
        list.querySelector = () => null;
        popup.open = true;
        popup.dispatchEvent(new Event("toggle"));
        return { trigger, popup, search, merge, list, found };
    }
    return { field, saved, select, showTypes };
}
