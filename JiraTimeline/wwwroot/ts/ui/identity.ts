import { node } from "../shared/dom.js";
import { setIdentityImage } from "../shared/identityImages.js";

export function avatar(id: string | null, name: string, hideMissing = false) {
    const face = node("span", "face", name.split(/\s+/).slice(0, 2).map(word => word[0]).join("").toUpperCase());
    face.setAttribute("aria-hidden", "true");
    if (!id) return face;
    const image = node("img");
    image.alt = "";
    const showFallback = () => {
        if (image.dataset.identity !== undefined) {
            image.classList.remove("loaded");
            if (hideMissing) face.hidden = true;
        }
        else if (hideMissing) face.remove();
        else image.remove();
    };
    image.onload = () => {
        // Прозрачная заглушка сервера оставляет инициалы видимыми.
        if (image.naturalWidth === 1 && image.naturalHeight === 1) showFallback();
        else {
            face.hidden = false;
            image.classList.add("loaded");
        }
    };
    image.onerror = showFallback;
    if (hideMissing) image.dataset.compactAvatar = "";
    setIdentityImage(image, "?" + new URLSearchParams({ handler: "Avatar", id }));
    face.append(image);
    return face;
}

export function personLabel(id: string | null, name: string) {
    const label = node("span", "person-label");
    if (id) label.append(avatar(id, name, true));
    label.append(node("span", "", name));
    return label;
}

function icon(classes: string, name: string, query: Record<string, string>) {
    const image = node("img", classes);
    image.alt = "";
    image.title = name;
    image.onerror = () => {
        if (image.dataset.identity !== undefined) image.style.visibility = "hidden";
        else image.remove();
    };
    image.onload = () => { image.style.visibility = ""; };
    setIdentityImage(image, "?" + new URLSearchParams(query));
    return image;
}

export function addTypeIcon(parent: HTMLElement, id: string | null, name: string) {
    if (id) parent.prepend(icon("type-icon", name, { handler: "TypeIcon", id }));
}

export function addProjectIcon(parent: HTMLElement, key: string, name = key) {
    if (key) parent.prepend(icon("project-icon", name, { handler: "ProjectIcon", key }));
}

export function projectLabel(key: string, name = key) {
    const label = node("span", "project-label", name);
    addProjectIcon(label, key, name);
    return label;
}

export function typeLabel(id: string | null, name: string) {
    const label = node("span", "type-label", name);
    addTypeIcon(label, id, name);
    return label;
}

const tones = ["green", "yellow", "blue", "blue-gray", "red"];

export function statusTone(element: HTMLElement, color?: string | null) {
    for (const tone of tones) element.classList.toggle("tone-" + tone, color === tone);
}

export function priorityTone(element: HTMLElement, color?: string | null) {
    if (color && /^#[0-9a-f]{6}$/i.test(color)) element.style.setProperty("--priority", color);
    else element.style.removeProperty("--priority");
}
