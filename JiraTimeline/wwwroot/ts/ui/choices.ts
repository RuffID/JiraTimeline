import { node } from "../shared/dom.js";

const controls = new Map<HTMLSelectElement, HTMLButtonElement>();

/** Select хранит значение и набор вариантов. Оформление заменяем только при поддержке popover. */
export function bindChoices() {
    if (!("showPopover" in HTMLElement.prototype)) return;
    for (const select of document.querySelectorAll<HTMLSelectElement>("[data-app] select")) {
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
        popup.append(caption, search, list);
        select.hidden = true;
        select.after(trigger, popup);
        if (label) label.htmlFor = trigger.id;
        trigger.dataset.label = name;
        controls.set(select, trigger);

        function populate() {
            const query = search.value.trim().toLocaleLowerCase("ru");
            const items: HTMLButtonElement[] = [];
            for (const option of select.options) {
                if (option.disabled || !option.text.toLocaleLowerCase("ru").includes(query)) continue;
                const button = node("button", "", option.text);
                button.type = "button";
                button.setAttribute("aria-pressed", String(option.selected));
                button.onclick = () => {
                    popup.hidePopover();
                    select.value = option.value;
                    select.dispatchEvent(new Event("change", { bubbles: true }));
                    trigger.focus({ preventScroll: true });
                };
                items.push(button);
            }
            list.replaceChildren(...items);
            if (!items.length) list.append(node("p", "muted m-2", "Ничего не найдено"));
            list.scrollTop = 0;
        }

        function place() {
            if (!popup.matches(":popover-open")) return;
            const rect = trigger.getBoundingClientRect();
            const width = Math.min(innerWidth - 24, Math.max(rect.width, 290));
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
            search.hidden = caption.hidden = select.id === "mode";
            populate();
            place();
            const current = list.querySelector<HTMLButtonElement>('[aria-pressed="true"]');
            (search.hidden ? current : search)?.focus({ preventScroll: true });
            if (current) list.scrollTop = current.offsetTop - list.offsetTop - 48;
        });
        search.oninput = populate;
        popup.onkeydown = event => {
            const items = Array.from(list.querySelectorAll("button"));
            const index = items.findIndex(item => item === document.activeElement);
            if (event.key === "Enter" && index < 0) items[0]?.click();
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
        const text = select.selectedOptions[0]?.text ?? "Все";
        trigger.disabled = select.disabled;
        trigger.title = trigger.textContent = text;
        trigger.setAttribute("aria-label", trigger.dataset.label + " · " + text);
    }
}
