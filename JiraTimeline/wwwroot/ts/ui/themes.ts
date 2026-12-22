import { el, node } from "../shared/dom.js";
import { themes, type Theme } from "../state/preferences.js";
import { motion, play } from "../shared/motion.js";

const captions: Record<Theme, [string, string]> = {
    classic: ["Оригинал", "Светлый фон без текстуры"],
    midnight: ["Midnight", "Ночное небо и яркие акценты"],
    aurora: ["Aurora", "Сиреневое сияние и матовое стекло"],
    blueprint: ["Blueprint", "Голубая бумага с точечной сеткой"],
    mesh: ["Soft Mesh", "Персиковые и лавандовые переливы"],
    graphite: ["Graphite", "Тёмный графит и холодная сталь"],
    porcelain: ["Porcelain", "Светлый фарфор и серебристая дымка"],
    sage: ["Sage", "Шалфей, тёплый песок и хвоя"]
};

export function applyTheme(theme: Theme) {
    const body = document.body;
    if (body.classList.contains("theme-" + theme)) return;
    if (motion() !== "off" && themes.some(name => body.classList.contains("theme-" + name))) {
        const layer = node("div", "previous-theme");
        layer.style.background = getComputedStyle(body).getPropertyValue("--scene");
        body.append(layer);
        play(layer, [{ opacity: 1 }, { opacity: 0 }], 260, () => layer.remove());
    }
    for (const name of themes) document.body.classList.toggle("theme-" + name, name === theme);
    const dark = theme === "midnight" || theme === "graphite";
    document.body.classList.toggle("dark-palette", dark);
    if (dark) document.body.dataset.bsTheme = "dark";
    else delete document.body.dataset.bsTheme;
}

export function bindThemes(initial: Theme, save: (theme: Theme) => void) {
    const trigger = el("appearance");
    const panel = el("theme-panel");
    const options = el("theme-options");
    const buttons = themes.map(theme => {
        const [title, description] = captions[theme];
        const button = node("button", "theme-option");
        button.type = "button";
        button.dataset.themeOption = theme;
        const sample = node("span", "theme-sample theme-" + theme);
        sample.setAttribute("aria-hidden", "true");
        const label = node("span", "theme-label");
        label.append(node("strong", "", title), node("span", "muted", description));
        button.append(sample, label);
        return button;
    });
    options.replaceChildren(...buttons);
    let selected = initial;

    function showSelection() {
        applyTheme(selected);
        trigger.title = "Оформление · " + captions[selected][0];
        buttons.forEach((button, i) => button.setAttribute("aria-pressed", String(themes[i] === selected)));
    }

    function toggle(open: boolean) {
        panel.hidden = !open;
        trigger.setAttribute("aria-expanded", String(open));
        if (!open) showSelection();
    }

    function option(target: EventTarget | null) {
        if (!(target instanceof Element)) return;
        const button = target.closest<HTMLButtonElement>("[data-theme-option]");
        if (!button) return;
        const index = buttons.indexOf(button);
        if (index < 0) throw new Error("Неизвестный вариант оформления");
        return themes[index];
    }

    toggle(false);
    trigger.onclick = () => toggle(Boolean(panel.hidden));
    // Примерка меняет только стили. До нажатия остальные настройки сохраняют выбранную ранее тему.
    options.onpointerover = event => {
        if (event.pointerType === "touch") return;
        const theme = option(event.target);
        if (theme) applyTheme(theme);
    };
    options.onpointerleave = () => applyTheme(option(document.activeElement) ?? selected);
    options.onclick = event => {
        const theme = option(event.target);
        if (!theme) return;
        const changed = selected !== theme;
        selected = theme;
        toggle(false);
        trigger.focus();
        if (changed) save(theme);
    };
    document.addEventListener("pointerdown", event => {
        if (!panel.hidden && event.target instanceof Node && !panel.contains(event.target) && !trigger.contains(event.target)) {
            toggle(false);
        }
    });
    document.addEventListener("focusin", event => {
        if (panel.hidden || !(event.target instanceof Node)) return;
        if (!panel.contains(event.target) && !trigger.contains(event.target)) toggle(false);
        else applyTheme(option(event.target) ?? selected);
    });
    document.addEventListener("keydown", event => {
        if (panel.hidden) return;
        if (event.key === "Escape") {
            event.preventDefault();
            toggle(false);
            trigger.focus();
        } else if ((event.key === "ArrowDown" || event.key === "ArrowUp")
            && (event.target === trigger || event.target instanceof Node && options.contains(event.target))) {
            event.preventDefault();
            const step = event.key === "ArrowDown" ? 1 : -1;
            const current = option(event.target);
            const next = current ? (themes.indexOf(current) + step + themes.length) % themes.length : themes.indexOf(selected);
            buttons[next].focus();
        }
    });
}
