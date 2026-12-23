import type { IssueDescription } from "../api/models.js";
import { node } from "../shared/dom.js";

type Fields = Record<string, unknown>;

function object(value: unknown): Fields {
    return value !== null && typeof value === "object" && !Array.isArray(value) ? value as Fields : {};
}

function label(value: unknown) {
    return typeof value === "string" ? value : "";
}

function link(address: unknown) {
    if (typeof address !== "string" || !/^https?:\/\//i.test(address) || !URL.canParse(address)) return;
    const url = new URL(address);
    if (url.username || url.password) return;
    const anchor = node("a", "comment-link");
    anchor.href = url.href;
    anchor.target = "_blank";
    anchor.rel = "noopener noreferrer";
    return anchor;
}

function markedText(item: Fields) {
    let text = node("span", "", label(item.text));
    const applied = new Set<string>();
    if (!Array.isArray(item.marks)) return text;
    for (const mark of item.marks) {
        const { type, attrs } = object(mark);
        if (typeof type !== "string" || applied.has(type)) continue;
        const attributes = object(attrs);
        let wrapper: HTMLElement | undefined;
        switch (type) {
            case "strong": wrapper = node("strong"); break;
            case "em": wrapper = node("em"); break;
            case "strike": wrapper = node("s"); break;
            case "underline": wrapper = node("u"); break;
            case "code": wrapper = node("code"); break;
            case "subsup": wrapper = node(attributes.type === "sub" ? "sub" : "sup"); break;
            case "link": wrapper = link(attributes.href); break;
            case "textColor":
            case "backgroundColor": {
                const color = label(attributes.color);
                if (/^#[0-9a-f]{6}$/i.test(color)) {
                    wrapper = node("span");
                    wrapper.style.setProperty(type === "textColor" ? "color" : "background-color", color);
                }
                break;
            }
        }
        if (wrapper) {
            applied.add(type);
            wrapper.append(text);
            text = wrapper;
        }
    }
    return text;
}

function positive(value: unknown, limit: number) {
    return typeof value === "number" && Number.isInteger(value) && value > 0 && value <= limit ? value : 1;
}

/** Только известные теги и отдельные проверенные атрибуты. Внешние ресурсы не встраиваются. */
function block(type: unknown, attrs: Fields): HTMLElement | undefined {
    switch (type) {
        case "paragraph": return node("p");
        case "heading": return node((["h1", "h2", "h3", "h4", "h5", "h6"] as const)[positive(attrs.level, 6) - 1]);
        case "hardBreak": return node("br");
        case "rule": return node("hr");
        case "blockquote": return node("blockquote");
        case "panel": return node("div", "description-panel");
        case "codeBlock": return node("pre");
        case "bulletList": return node("ul");
        case "orderedList": {
            const list = node("ol");
            list.start = positive(attrs.order, 2147483647);
            return list;
        }
        case "listItem": return node("li");
        case "table": return node("table");
        case "tableRow": return node("tr");
        case "tableHeader":
        case "tableCell": {
            const cell = node(type === "tableHeader" ? "th" : "td");
            cell.colSpan = positive(attrs.colspan, 1000);
            cell.rowSpan = positive(attrs.rowspan, 65534);
            return cell;
        }
    }
}

function appendContent(parent: HTMLElement, content: unknown) {
    if (!Array.isArray(content)) return;
    for (const value of content) {
        const item = object(value);
        const attrs = object(item.attrs);
        if (item.type === "text") {
            parent.append(markedText(item));
        } else if (item.type === "inlineCard" || item.type === "blockCard") {
            const card = link(attrs.url) ?? node("span");
            card.textContent = label(attrs.url);
            parent.append(card);
        } else if (item.type === "mention" || item.type === "emoji") {
            parent.append(label(attrs.text) || label(attrs.shortName));
        } else {
            const target = block(item.type, attrs);
            if (target) parent.append(target);
            appendContent(target ?? parent, item.content);
        }
    }
}

export function renderDescription(container: HTMLElement, { body }: IssueDescription) {
    const doc = object(body?.source);
    const content = node("div", "description-content");
    if (doc.type === "doc") appendContent(content, doc.content);
    if (!content.textContent?.trim() && !content.querySelectorAll("hr").length) {
        const text = body?.text || label(body?.source);
        content.replaceChildren(node("p", text.trim() ? "" : "muted", text.trim() ? text : "Описание не заполнено."));
    }
    container.replaceChildren(content);
}
