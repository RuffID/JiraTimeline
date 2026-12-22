export function el<T extends HTMLElement = HTMLElement>(key: string): T {
    const element = document.querySelector<T>("[data-" + key + "]");
    if (!element) throw new Error("Отсутствует элемент " + key);
    return element;
}

export function node<K extends keyof HTMLElementTagNameMap>(tag: K, classes = "", text?: string) {
    const item = document.createElement(tag);
    if (classes) item.classList.add(...classes.split(" "));
    if (text !== undefined) item.textContent = text;
    return item;
}

export function dateLabel(iso: string): string {
    return new Date(iso).toLocaleString("ru-RU", {
        day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit"
    });
}

export function hours(seconds: number): string {
    const h = Math.floor(seconds / 3600);
    const m = Math.floor(seconds / 60) % 60;
    const s = seconds % 60;
    return [h && h + " ч", m && m + " мин", s && s + " с"].filter(Boolean).join(" ") || "0 ч";
}
