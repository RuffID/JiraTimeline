import { node } from "../shared/dom.js";
import { commentParts } from "../state/comment.js";

export function commentText(container: HTMLElement, key: string, text: string) {
    container.replaceChildren();
    for (const part of commentParts(text)) {
        if (part.href) {
            const link = node("a", "comment-link", part.text);
            link.href = part.href;
            link.target = "_blank";
            link.rel = "noopener noreferrer";
            container.append(link);
        } else if (part.image) {
            const button = node("button", "comment-link attachment-link", part.text);
            button.type = "button";
            button.dataset.attachment = part.text;
            button.dataset.issue = key;
            button.setAttribute("aria-haspopup", "dialog");
            button.title = "Открыть изображение";
            container.append(button);
        } else container.append(part.text);
    }
}
