import { el } from "../shared/dom.js";

/** Проверяем обе точки клика, чтобы выделение текста за краем карточки не закрывало её. */
function outside(event: MouseEvent, dialog: HTMLDialogElement) {
    const rect = dialog.getBoundingClientRect();
    return event.target === dialog && (event.clientX < rect.left || event.clientX >= rect.right
        || event.clientY < rect.top || event.clientY >= rect.bottom);
}

export function bindDialogs(centered: boolean, save: (center: boolean) => void) {
    for (const dialog of document.querySelectorAll("dialog")) {
        let beganOutside = false;
        dialog.onpointerdown = event => { beganOutside = outside(event, dialog); };
        dialog.addEventListener("click", event => {
            if (beganOutside && outside(event, dialog)) dialog.close();
            if (event.target instanceof Element && event.target.closest("[data-dismiss]")) dialog.close();
            beganOutside = false;
        });
    }
    const drawer = el<HTMLDialogElement>("drawer");
    const trigger = el("layout");
    const menu = el("layout-options");
    const buttons = document.querySelectorAll<HTMLButtonElement>("[data-place]");
    function toggle(open: boolean) {
        menu.hidden = !open;
        trigger.setAttribute("aria-expanded", String(open));
    }
    function layout(center: boolean) {
        drawer.classList.toggle("centered", center);
        for (const button of buttons) {
            button.setAttribute("aria-pressed", String((button.dataset.place === "center") === center));
        }
    }
    layout(centered);
    trigger.onclick = () => toggle(Boolean(menu.hidden));
    drawer.onclose = () => toggle(false);
    drawer.addEventListener("click", event => {
        if (event.target instanceof Node && !trigger.contains(event.target)) toggle(false);
    });
    drawer.oncancel = event => {
        if (menu.hidden) return;
        event.preventDefault();
        toggle(false);
        trigger.focus();
    };
    for (const button of buttons) {
        button.onclick = () => {
            const center = button.dataset.place === "center";
            layout(center);
            save(center);
            trigger.focus();
        };
    }
}
