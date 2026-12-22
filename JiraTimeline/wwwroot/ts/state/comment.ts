export type CommentPart = { text: string; href?: string; image?: boolean };

/** При возврате на просмотренную страницу проверяем также прежний порядок её ID. */
export function changedPage(pages: string[][], index: number, ids: string[], total: number, expected?: number) {
    if (expected !== undefined && expected !== total) return true;
    const known = pages[index];
    if (known && (known.length !== ids.length || known.some((id, i) => ids[i] !== id))) return true;
    const incoming = new Set(ids);
    return pages.some((page, i) => i !== index && page.some(id => incoming.has(id)));
}

// Сохранённые комментарии могут содержать и обычный текст, и обозначения ссылок/вложений Jira.
const tokens = /\[([^\[\]|\r\n]+)\|(https?:\/\/[^\s\]]+)\]|(?:https?:\/\/|www\.)[^\s<>"«»]+|!([^!\r\n|]+\.(?:png|jpe?g|gif|webp|avif))(?:\|[^!\r\n]*)?!|\[\^([^\]\r\n]+\.(?:png|jpe?g|gif|webp|avif))\]|(?<![\p{L}\p{N}_.\/-])[\p{L}\p{N}_.-]+\.(?:png|jpe?g|gif|webp|avif)\b/giu;

function trimUrl(raw: string) {
    let url = raw.replace(/[.,!?;:…'»]+$/u, "");
    for (const [open, close] of [["(", ")"], ["[", "]"]]) {
        let extra = url.split(close).length - url.split(open).length;
        while (extra-- > 0 && url.endsWith(close)) url = url.slice(0, -1);
    }
    return url;
}

export function commentParts(text: string): CommentPart[] {
    const parts: CommentPart[] = [];
    let offset = 0;
    for (const match of text.matchAll(tokens)) {
        const [raw, label, address, media, attachment] = match;
        const index = match.index!;
        if (index > offset) parts.push({ text: text.slice(offset, index) });
        offset = index + raw.length;
        if (!address && !/^(?:https?:\/\/|www\.)/i.test(raw)) {
            parts.push({ text: media ?? attachment ?? raw, image: true });
            continue;
        }
        const target = address ?? trimUrl(raw);
        const href = /^www\./i.test(target) ? "https://" + target : target;
        let url: URL;
        try { url = new URL(href); }
        catch { parts.push({ text: raw }); continue; }
        if (!["http:", "https:"].includes(url.protocol)) {
            parts.push({ text: raw });
            continue;
        }
        parts.push({ text: label ?? target, href: url.href });
        if (!address && raw.length > target.length) parts.push({ text: raw.slice(target.length) });
    }
    if (offset < text.length) parts.push({ text: text.slice(offset) });
    return parts;
}
