import { el, hours, node } from "../shared/dom.js";
import { matchesItem, type Catalog, type CatalogItem } from "../state/catalog.js";
import { taskDate } from "../state/task.js";
import { addProjectIcon, avatar, typeLabel } from "./identity.js";
import { badge, priorityBadge } from "./views.js";

const pageSize = 60;
let catalogs: Catalog[] = [];

function row(item: CatalogItem) {
    const line = node("li", "catalog-row");
    const text = node("span", "identity");
    switch (item.kind) {
        case "user": {
            const { id, name, assigned, logs } = item.person;
            const roles = [];
            if (assigned) roles.push("Задач в исполнении · " + assigned);
            if (logs) roles.push("Списаний · " + logs);
            text.append(node("strong", "", name), node("small", "muted", roles.join("   /   ")));
            line.append(avatar(id, name), text);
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
            line.append(avatar(item.entry.authorId, item.entry.author), text, node("strong", "result", hours(item.entry.seconds)));
            break;
    }
    return line;
}

function openCatalog(catalog: Catalog) {
    const dialog = el<HTMLDialogElement>("catalog");
    const search = el<HTMLInputElement>("catalog-search");
    const list = el("catalog-list");
    const more = el("catalog-more");
    const items = catalog.items();
    let matches = items;
    let shown = 0;
    function append() {
        const batch = matches.slice(shown, shown + pageSize);
        list.append(...batch.map(row));
        shown += batch.length;
        more.hidden = shown === matches.length;
        el("catalog-count").textContent = shown.toLocaleString("ru-RU") + " из " + matches.length.toLocaleString("ru-RU");
    }
    function filter() {
        const query = search.value.trim().toLocaleLowerCase("ru");
        matches = query ? items.filter(item => matchesItem(item, query)) : items;
        shown = 0;
        list.replaceChildren();
        list.scrollTop = 0;
        append();
        if (!matches.length) list.append(node("li", "muted p-3", query ? "Ничего не найдено" : "Нет загруженных записей"));
    }
    el("catalog-title").textContent = catalog.title;
    search.value = "";
    search.oninput = filter;
    more.onclick = () => {
        const firstNew = shown;
        append();
        list.children[firstNew]?.scrollIntoView({ block: "start" });
    };
    dialog.onclose = () => {
        if (dialog.open) return;
        search.oninput = more.onclick = null;
        list.replaceChildren();
        dialog.onclose = null;
    };
    filter();
    dialog.showModal();
}

function arrows() {
    const strip = el("catalog-strip");
    el<HTMLButtonElement>("catalog-back").disabled = strip.scrollLeft <= 1;
    el<HTMLButtonElement>("catalog-forward").disabled = strip.scrollLeft + strip.clientWidth >= strip.scrollWidth - 1;
}

export function showCatalogs(data: Catalog[]) {
    catalogs = data;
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
export function bindCatalogs() {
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
        if (card) openCatalog(catalogs[Number(card.dataset.catalogIndex)]);
    };
    strip.onscroll = arrows;
    new ResizeObserver(arrows).observe(strip);
    el("catalog-back").onclick = () => strip.scrollBy({ left: -strip.clientWidth * .8 });
    el("catalog-forward").onclick = () => strip.scrollBy({ left: strip.clientWidth * .8 });
}
