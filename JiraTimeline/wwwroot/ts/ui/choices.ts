import { node } from "../shared/dom.js";
import type { Choice } from "../state/catalog.js";
import type { FilterValue } from "../state/report.js";
import { addProjectIcon, addTypeIcon, avatar, priorityTone, statusTone } from "./identity.js";

const controls = new Map<HTMLSelectElement, HTMLButtonElement>();
const displayed = new WeakMap<HTMLButtonElement, HTMLOptionElement>();
type TypeMode = { readonly merged: boolean; toggle(): void };
const typeModes = new WeakMap<HTMLSelectElement, TypeMode>();
const refreshOpen = new WeakMap<HTMLSelectElement, () => void>();

export function setChoiceValues(select: HTMLSelectElement, value?: FilterValue) {
    if (!Array.isArray(value)) {
        select.value = value ?? "";
        return;
    }
    const selected = new Set(value);
    for (const option of select.options) option.selected = selected.has(option.value);
}

/** У таблицы и расшифровки разные выборки и независимое переключение одноимённых типов. */
export function bindTypeMode(select: HTMLSelectElement, mode: TypeMode) {
    typeModes.set(select, mode);
}

export function choiceOption([id, name, hint]: Choice) {
    const option = new Option(name, id);
    if (hint) option.dataset.hint = hint;
    return option;
}

function isType(field: string) {
    return field === "type" || field === "insight-type";
}

function decorate(button: HTMLButtonElement, field: string, option: HTMLOptionElement) {
    const hint = option.dataset.hint;
    if (isType(field)) addTypeIcon(button, hint ?? null, option.text);
    if (field === "project" || field === "insight-project") addProjectIcon(button, option.value, option.text);
    if (field === "status") statusTone(button, hint);
    if (field === "priority") {
        priorityTone(button, hint);
        button.classList.toggle("priority-choice", !!hint);
    }
    if ((field === "assignee" || field === "author") && option.value && option.value !== "-") {
        button.prepend(avatar(hint === "initials" ? null : option.value, option.text));
    }
}

/** Select хранит значение и набор вариантов. Оформление заменяем только при поддержке popover. */
export function bindChoices() {
    if (!("showPopover" in HTMLElement.prototype)) return;
    for (const select of document.querySelectorAll<HTMLSelectElement>("[data-app] select, [data-insight-type], [data-insight-project]")) {
        const calendar = select.id === "month" || select.id === "year";
        const label = select.labels?.[0];
        const name = label?.textContent?.trim() || select.name;
        const trigger = node("button", "form-select choice truncate");
        trigger.type = "button";
        trigger.id = select.id + "-button";
        trigger.setAttribute("aria-expanded", "false");
        trigger.setAttribute("aria-haspopup", "dialog");
        const popup = node("div", "choice-popup");
        popup.popover = "auto";
        popup.id = select.id + "-options";
        popup.setAttribute("role", "dialog");
        popup.setAttribute("aria-label", name);
        trigger.setAttribute("aria-controls", popup.id);
        const search = node("input", "form-control");
        search.type = "search";
        search.id = search.name = select.id + "-search";
        search.placeholder = "Поиск…";
        search.autocomplete = "off";
        const caption = node("label", "visually-hidden", "Поиск · " + name);
        caption.htmlFor = search.id;
        const list = node("div", "choice-list");
        popup.append(caption, search);
        if (isType(select.id) || select.id === "status") {
            const merge = node("button", "control");
            merge.type = "button";
            const updateLabel = () => {
                merge.textContent = typeModes.get(select)?.merged ? "Разделить по ID" : "Объединить по названию";
            };
            popup.addEventListener("toggle", updateLabel);
            merge.onclick = () => {
                const mode = typeModes.get(select);
                if (!mode) throw new Error("Не настроена группировка для " + select.id);
                mode.toggle();
                updateLabel();
                if (!select.multiple) populate();
                place();
            };
            popup.append(merge);
        }
        const found = node("button", "control choice-found", "Выбрать все найденные");
        found.type = "button";
        found.hidden = true;
        if (select.multiple) popup.append(found);
        popup.append(list);
        select.hidden = true;
        select.after(trigger, popup);
        if (label) label.htmlFor = trigger.id;
        trigger.dataset.label = name;
        controls.set(select, trigger);

        const visible = new Map<HTMLOptionElement, HTMLButtonElement>();
        const buttons = new WeakMap<HTMLOptionElement, HTMLButtonElement>();
        let first: HTMLOptionElement | undefined;
        let lastQuery: string | undefined;
        function markSelected() {
            let remaining = false;
            for (const [option, button] of visible) {
                const checked = String(option.selected);
                if (button.getAttribute("aria-checked") !== checked) button.setAttribute("aria-checked", checked);
                if (option.value && !option.selected) remaining = true;
            }
            found.disabled = !remaining;
        }

        function change(option?: HTMLOptionElement) {
            if (!option) {
                for (const item of visible.keys()) item.selected = true;
            } else if (option.value) {
                option.selected = !option.selected;
            } else {
                select.value = "";
            }
            // «Все» — отсутствие ограничений, отдельно от явного набора найденных вариантов.
            if (!option || option.value) select.options[0].selected = !Array.from(select.selectedOptions).some(item => item.value);
            select.dispatchEvent(new Event("change", { bubbles: true }));
        }
        found.onclick = () => change();

        function buttonFor(option: HTMLOptionElement) {
            const existing = buttons.get(option);
            if (existing) return existing;
            const button = node("button", "", option.text);
            decorate(button, select.id, option);
            button.type = "button";
            if (select.multiple) {
                button.setAttribute("role", "checkbox");
                button.onclick = () => change(option);
            } else {
                button.onclick = () => {
                    popup.hidePopover();
                    select.value = option.value;
                    select.dispatchEvent(new Event("change", { bubbles: true }));
                    trigger.focus({ preventScroll: true });
                };
            }
            buttons.set(option, button);
            return button;
        }

        function populate() {
            const query = search.value.trim().toLocaleLowerCase("ru");
            if (select.multiple && query === lastQuery && first === select.options[0]) {
                markSelected();
                list.scrollTop = 0;
                return;
            }
            lastQuery = query;
            const items: HTMLButtonElement[] = [];
            first = select.options[0];
            visible.clear();
            for (const option of select.options) {
                if (select.multiple && query && !option.value) continue;
                if (option.disabled || !option.text.toLocaleLowerCase("ru").includes(query)) continue;
                const button = buttonFor(option);
                if (select.multiple) visible.set(option, button);
                else button.setAttribute("aria-pressed", String(option.selected));
                items.push(button);
            }
            if (items.length !== list.childElementCount || items.some((item, i) => item !== list.children[i])) {
                list.replaceChildren(...items);
            }
            if (select.multiple) {
                found.hidden = !query || !items.length;
                markSelected();
            }
            if (!items.length) list.append(node("p", "muted m-2", "Ничего не найдено"));
            list.scrollTop = 0;
        }

        // Публикация отчёта и смена группировки могут заменить варианты при открытом поиске.
        if (select.multiple) refreshOpen.set(select, () => {
            if (!popup.matches(":popover-open")) return;
            if (first === select.options[0]) return markSelected();
            const scroll = list.scrollTop;
            populate();
            list.scrollTop = scroll;
            place();
        });

        function place() {
            if (!popup.matches(":popover-open")) return;
            const rect = trigger.getBoundingClientRect();
            const width = Math.min(innerWidth - 24, Math.max(rect.width, calendar ? 140 : 290));
            const above = innerHeight - rect.bottom < 290 && rect.top > innerHeight - rect.bottom;
            popup.style.width = width + "px";
            popup.style.left = Math.max(12, Math.min(rect.left, innerWidth - width - 12)) + "px";
            popup.style.top = above ? "auto" : rect.bottom + 5 + "px";
            popup.style.bottom = above ? innerHeight - rect.top + 5 + "px" : "auto";
            popup.style.maxHeight = Math.max(100, (above ? rect.top : innerHeight - rect.bottom) - 17) + "px";
        }

        trigger.popoverTargetElement = popup;
        popup.addEventListener("toggle", () => {
            const open = popup.matches(":popover-open");
            trigger.setAttribute("aria-expanded", String(open));
            if (!open) return;
            search.value = "";
            search.hidden = caption.hidden = calendar || select.id === "mode";
            populate();
            place();
            const current = list.querySelector<HTMLButtonElement>('[aria-pressed="true"], [aria-checked="true"]');
            (search.hidden ? current : search)?.focus({ preventScroll: true });
            if (current) list.scrollTop = current.offsetTop - list.offsetTop - 48;
        });
        search.oninput = populate;
        popup.onkeydown = event => {
            const items = Array.from(list.querySelectorAll("button"));
            const index = items.findIndex(item => item === document.activeElement);
            if (event.key === "Enter" && document.activeElement === search) items[0]?.click();
            if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
            event.preventDefault();
            const next = index + (event.key === "ArrowDown" ? 1 : -1);
            if (next < 0 && !search.hidden && index === 0) search.focus();
            else items[next < 0 ? items.length - 1 : next % items.length]?.focus();
        };
        popup.addEventListener("focusout", event => {
            if (event.relatedTarget instanceof Node && !popup.contains(event.relatedTarget) && event.relatedTarget !== trigger) {
                popup.hidePopover();
            }
        });
        window.addEventListener("resize", place);
        window.addEventListener("scroll", place, { passive: true });
    }
}

export function refreshChoices() {
    for (const [select, trigger] of controls) {
        refreshOpen.get(select)?.();
        const options = select.selectedOptions;
        const option = options.length === 1 ? options[0] : undefined;
        trigger.disabled = select.disabled;
        if (option && displayed.get(trigger) === option) continue;
        const text = options.length > 2 ? "Выбрано " + options.length
            : options.length === 2 ? options[0].text + ", " + options[1].text : option?.text ?? "Все";
        trigger.title = options.length > 2 ? Array.from(options, item => item.text).join(", ") : text;
        if (!option) {
            statusTone(trigger);
            priorityTone(trigger);
            trigger.classList.remove("priority-choice");
        }
        trigger.replaceChildren(node("span", "truncate", text));
        if (select.id === "month") {
            // Все названия занимают одну ячейку сетки. Ширину задаёт самое длинное в текущем шрифте.
            for (const item of select.options) {
                const sample = node("span", "month-sample", item.text);
                sample.setAttribute("aria-hidden", "true");
                trigger.append(sample);
            }
        }
        if (option) {
            decorate(trigger, select.id, option);
            displayed.set(trigger, option);
        } else displayed.delete(trigger);
        trigger.setAttribute("aria-label", trigger.dataset.label + " · " + text);
    }
}
