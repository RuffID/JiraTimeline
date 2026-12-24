import { el, hours, node } from "../shared/dom.js";
import type { Participant } from "../api/models.js";
import { matchesItem, type Catalog, type CatalogItem } from "../state/catalog.js";
import { taskDate } from "../state/task.js";
import { addProjectIcon, avatar, typeLabel } from "./identity.js";
import { badge, priorityBadge } from "./views.js";

const pageSize = 60;
let catalogs: Catalog[] = [];
let revision = "";
let instance = 0;
let reopen: (() => void) | undefined;
let participants = new Map<string, Participant>();
type FetchPage = (kind: string, search: string, offset: number, version: string) => Promise<import("../api/models.js").CatalogPage>;

function row(item: CatalogItem) {
    const line = node("li", "catalog-row");
    const text = node("span", "identity");
    switch (item.kind) {
        case "user": {
            const { id, name, assigned, logs } = item.person;
            const roles = [];
            if (item.person.active === false) roles.push("Неактивен в Jira");
            if (assigned) roles.push("Задач в исполнении · " + assigned);
            if (logs) roles.push("Списаний · " + logs);
            text.append(node("strong", "", name), node("small", "muted", roles.join("   /   ")));
            line.append(avatar(participants.get(id)?.hasAvatar === false ? null : id, name), text);
            break;
        }
        case "issue":
            text.append(typeLabel(item.issue.typeId, item.issue.key), node("span", "", item.issue.summary));
            line.append(text, badge(item.issue));
            break;
        case "project":
            addProjectIcon(line, item.key, item.name);
            line.append(node("span", "ticket", item.key), node("strong", "", item.name));
            break;
        case "status":
            line.append(badge(item.issue));
            if (item.issue.statusId) line.append(node("small", "muted ms-auto", "ID " + item.issue.statusId));
            break;
        case "priority":
            line.append(priorityBadge(item.issue));
            break;
        case "type":
            line.append(typeLabel(item.issue.typeId, item.issue.type));
            if (item.issue.typeId) line.append(node("small", "muted ms-auto", "ID " + item.issue.typeId));
            break;
        case "log":
            text.append(node("strong", "", item.entry.author), node("small", "muted", item.issue.key + " · " + taskDate(item.entry.started)));
            const author = item.entry.authorId;
            line.append(avatar(participants.get(author)?.hasAvatar === false ? null : author, item.entry.author),
                text, node("strong", "result", hours(item.entry.seconds)));
            break;
    }
    return line;
}

function openCatalog(catalog: Catalog, fetchPage: FetchPage) {
    const dialog = el<HTMLDialogElement>("catalog");
    const search = el<HTMLInputElement>("catalog-search");
    const list = el("catalog-list");
    const more = el<HTMLButtonElement>("catalog-more");
    const count = el("catalog-count");
    el("activity").hidden = catalog.remote !== "user";
    const items = catalog.remote ? [] : catalog.items();
    const version = revision;
    const owner = ++instance;
    let shown = 0;
    let sequence = 0;
    let timer: number | undefined;
    async function append() {
        const id = ++sequence;
        const query = search.value.trim().toLocaleLowerCase("ru");
        more.disabled = true;
        let batch: CatalogItem[];
        let total: number;
        try {
            if (catalog.remote) {
                const page = await fetchPage(catalog.remote, query, shown, version);
                if (owner !== instance || id !== sequence || !dialog.open || version !== revision) return;
                total = page.count;
                batch = page.items.map((item): CatalogItem => {
                    if (catalog.remote === "user") {
                        const profile = participants.get(item.key);
                        return { kind: "user", person: { id: item.key, name: item.name, active: item.active,
                            assigned: profile?.assigned ?? 0, logs: profile?.logs ?? 0 } };
                    }
                    if (catalog.remote === "log") return { kind: "log", issue: { key: item.key },
                        entry: { authorId: item.authorId!, author: item.name, seconds: item.seconds, started: item.started! } };
                    return { kind: "issue", issue: { key: item.key, summary: item.name, typeId: item.typeId,
                        status: item.status!, statusColor: item.statusColor } };
                });
            } else {
                const matches = query ? items.filter(item => matchesItem(item, query)) : items;
                total = matches.length;
                batch = matches.slice(shown, shown + pageSize);
            }
            list.append(...batch.map(row));
            if (shown) list.children[shown]?.scrollIntoView({ block: "start" });
            shown += batch.length;
            more.hidden = shown >= total || !batch.length;
            count.textContent = shown.toLocaleString("ru-RU") + " из " + total.toLocaleString("ru-RU");
            if (!total) list.append(node("li", "muted p-3", query ? "Ничего не найдено" : "Нет загруженных записей"));
        } catch (reason) {
            if (owner !== instance || id !== sequence || !dialog.open) return;
            count.textContent = reason instanceof Error ? reason.message : "Ошибка загрузки.";
            more.hidden = false;
        } finally {
            if (owner === instance && id === sequence) more.disabled = false;
        }
    }
    function filter(delay: number) {
        sequence++;
        window.clearTimeout(timer);
        shown = 0;
        list.replaceChildren();
        list.scrollTop = 0;
        more.hidden = true;
        count.textContent = "Загрузка…";
        timer = window.setTimeout(append, delay);
    }
    el("catalog-title").textContent = catalog.title;
    if (!dialog.open) search.value = "";
    reopen = () => {
        sequence++;
        window.clearTimeout(timer);
        const updated = catalogs.find(item => item.title === catalog.title);
        if (updated) openCatalog(updated, fetchPage);
        else dialog.close();
    };
    search.oninput = () => filter(catalog.remote ? 250 : 0);
    more.onclick = () => void append();
    dialog.onclose = () => {
        if (dialog.open) return;
        sequence++;
        window.clearTimeout(timer);
        search.oninput = more.onclick = null;
        list.replaceChildren();
        dialog.onclose = null;
        reopen = undefined;
    };
    if (!dialog.open) dialog.showModal();
    filter(0);
}


function arrows() {
    const strip = el("catalog-strip");
    el<HTMLButtonElement>("catalog-back").disabled = strip.scrollLeft <= 1;
    el<HTMLButtonElement>("catalog-forward").disabled = strip.scrollLeft + strip.clientWidth >= strip.scrollWidth - 1;
}

export function showCatalogs(data: Catalog[], version: string, users: Participant[]) {
    const changed = revision !== version;
    revision = version;
    participants = new Map(users.map(item => [item.id, item]));
    catalogs = data;
    if (changed && el<HTMLDialogElement>("catalog").open) reopen?.();
    const strip = el("catalog-strip");
    strip.replaceChildren(...data.map((catalog, index) => {
        const card = node("button", "catalog-card");
        card.type = "button";
        card.dataset.catalogIndex = String(index);
        card.setAttribute("aria-haspopup", "dialog");
        card.disabled = catalog.count === null;
        card.append(node("span", "", catalog.label), node("strong", "", catalog.count?.toLocaleString("ru-RU") ?? "—"));
        return card;
    }));
    arrows();
}

/** До начала перетаскивания клик остаётся у кнопки. На сенсорном экране действует нативная прокрутка. */
export function bindCatalogs(fetchPage: FetchPage) {
    const strip = el("catalog-strip");
    let dragged = false;
    strip.onpointerdown = event => {
        if (event.pointerType !== "mouse" || event.button !== 0) return;
        dragged = false;
        const left = strip.scrollLeft;
        strip.onpointermove = move => {
            if (move.pointerId !== event.pointerId || !(move.buttons & 1)) return;
            const delta = move.clientX - event.clientX;
            if (!dragged && Math.abs(delta) < 5) return;
            if (!dragged) {
                dragged = true;
                strip.setPointerCapture(event.pointerId);
                strip.classList.add("dragging");
            }
            strip.scrollLeft = left - delta;
        };
    };
    function release() {
        strip.onpointermove = null;
        strip.classList.remove("dragging");
    }
    strip.onpointerup = strip.onpointercancel = strip.onlostpointercapture = release;
    strip.onclick = event => {
        if (dragged && event.detail) {
            dragged = false;
            return;
        }
        if (!(event.target instanceof Element)) return;
        const card = event.target.closest<HTMLElement>("[data-catalog-index]");
        if (card) openCatalog(catalogs[Number(card.dataset.catalogIndex)], fetchPage);
    };
    strip.onscroll = arrows;
    new ResizeObserver(arrows).observe(strip);
    el("catalog-back").onclick = () => strip.scrollBy({ left: -strip.clientWidth * .8 });
    el("catalog-forward").onclick = () => strip.scrollBy({ left: strip.clientWidth * .8 });
}
