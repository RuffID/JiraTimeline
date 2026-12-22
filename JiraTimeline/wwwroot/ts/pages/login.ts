import { el } from "../shared/dom.js";
import { sendJsonRequest } from "../shared/http.js";
import { loadPreferences } from "../state/preferences.js";
import { applyTheme } from "../ui/themes.js";
import { play, setMotion } from "../shared/motion.js";

async function login(form: HTMLFormElement, target: string) {
    const button = el<HTMLButtonElement>("signin");
    const error = el("error");
    error.hidden = true;
    button.disabled = true;
    try {
        const data = new FormData(form);
        const token = data.get("__RequestVerificationToken");
        if (!token || typeof token !== "string") throw new Error("Не найден токен формы входа.");
        await sendJsonRequest("Login", token, data);
        form.reset();
        location.replace(target);
    } catch (reason) {
        error.textContent = reason instanceof Error ? reason.message : "Не удалось войти.";
        error.hidden = false;
        button.disabled = false;
        play(form, [0, -5, 5, -3, 3, 0].map(x => ({ transform: "translateX(" + x + "px)" })), 310);
    }
}

function init() {
    const prefs = loadPreferences();
    setMotion(prefs.motion);
    applyTheme(prefs.theme);
    const form = el<HTMLFormElement>("login");
    const target = form.dataset.target;
    if (!target) throw new Error("Не задана страница отчёта.");
    form.onsubmit = event => {
        event.preventDefault();
        void login(form, target);
    };
    el<HTMLButtonElement>("signin").disabled = false;
}

document.addEventListener("DOMContentLoaded", init);
