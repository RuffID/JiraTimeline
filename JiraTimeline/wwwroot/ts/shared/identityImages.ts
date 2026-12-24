import { downloadIcon } from "./http.js";

type Cached = { url: string; size: number; expires: number };
const maxBytes = 4 * 1024 * 1024;
const maxItems = 128;
const maxRequests = 6;
const lifetime = 5 * 60_000;

/** Одна вкладка и одна сессия. Ключ включает вид картинки и идентификатор. */
class IdentityImages {
    private readonly cache = new Map<string, Cached>();
    private readonly waiting = new Map<string, Set<HTMLImageElement>>();
    private readonly active = new Map<string, Set<HTMLImageElement>>();
    private readonly controller = new AbortController();
    private bytes = 0;

    private forget(key: string) {
        const item = this.cache.get(key);
        if (!item) return;
        this.cache.delete(key);
        this.bytes -= item.size;
        URL.revokeObjectURL(item.url);
    }

    /** Повторный рендер сразу получает локальный URL, без ожидания события видимости. */
    preview(image: HTMLImageElement, key: string) {
        const item = this.cache.get(key);
        if (item && Date.now() < item.expires) image.src = item.url;
    }

    failed(image: HTMLImageElement, key: string) {
        const item = this.cache.get(key);
        if (item && item.url === image.src) this.forget(key);
    }

    visible(image: HTMLImageElement, key: string) {
        if (this.controller.signal.aborted) return;
        const item = this.cache.get(key);
        if (item && Date.now() < item.expires) {
            this.cache.delete(key);
            this.cache.set(key, item);
            if (image.src !== item.url) image.src = item.url;
            return;
        }
        if (item) this.forget(key);
        const group = this.active.get(key) ?? this.waiting.get(key);
        if (group) group.add(image);
        else {
            this.waiting.set(key, new Set([image]));
            this.pump();
        }
    }

    hidden(image: HTMLImageElement, key: string) {
        const group = this.waiting.get(key);
        if (group?.delete(image) && !group.size) this.waiting.delete(key);
        this.active.get(key)?.delete(image);
    }

    private pump() {
        for (const [key, targets] of this.waiting) {
            if (this.active.size >= maxRequests) break;
            this.waiting.delete(key);
            this.active.set(key, targets);
            void this.load(key, targets);
        }
    }

    private async load(key: string, targets: Set<HTMLImageElement>) {
        const { signal } = this.controller;
        try {
            const file = await downloadIcon(key, signal);
            if (signal.aborted) return;
            const url = URL.createObjectURL(file);
            this.cache.set(key, { url, size: file.size, expires: Date.now() + lifetime });
            this.bytes += file.size;
            while (this.cache.size > maxItems || this.bytes > maxBytes) {
                this.forget(this.cache.keys().next().value!);
            }
            for (const image of targets) if (image.isConnected) image.src = url;
        } catch {
            if (!signal.aborted) {
                for (const image of targets) if (image.isConnected) image.dispatchEvent(new Event("error"));
            }
        } finally {
            this.active.delete(key);
            this.pump();
        }
    }

    dispose() {
        this.controller.abort();
        this.waiting.clear();
        this.active.clear();
        for (const key of this.cache.keys()) this.forget(key);
    }
}

const sources = new WeakMap<HTMLImageElement, string>();
let images: IdentityImages | undefined;

/** URL строится только при создании элемента, а не берётся из изменяемой разметки. */
export function setIdentityImage(image: HTMLImageElement, key: string) {
    if (!images) {
        image.loading = "lazy";
        image.src = key;
        return;
    }
    sources.set(image, key);
    image.dataset.identity = "";
    image.addEventListener("error", () => images?.failed(image, key));
    images.preview(image, key);
}

/** Учитываем реальную видимость в прокручиваемом списке, включая повторное открытие popover. */
export function watchIdentityImages() {
    if (typeof IntersectionObserver === "undefined") return;
    images = new IdentityImages();
    const visibility = new IntersectionObserver(entries => {
        for (const entry of entries) {
            const image = entry.target as HTMLImageElement;
            const key = sources.get(image);
            if (!key) continue;
            if (entry.isIntersecting && image.isConnected) images?.visible(image, key);
            else images?.hidden(image, key);
        }
    });

    function track(image: HTMLImageElement) {
        const key = sources.get(image);
        if (!key) return;
        if (image.isConnected) visibility.observe(image);
        else {
            visibility.unobserve(image);
            images?.hidden(image, key);
        }
    }

    // Удалённые строки не должны удерживаться наблюдателем. Поиск может вернуть их обратно.
    function scan(nodes: NodeList) {
        for (const node of nodes) {
            if (!(node instanceof Element)) continue;
            if (node instanceof HTMLImageElement) track(node);
            else if (node.childElementCount) node.querySelectorAll<HTMLImageElement>("img[data-identity]").forEach(track);
        }
    }
    const changes = new MutationObserver(records => {
        for (const record of records) {
            scan(record.removedNodes);
            scan(record.addedNodes);
        }
    });
    changes.observe(document.body, { childList: true, subtree: true });

    return () => {
        changes.disconnect();
        visibility.disconnect();
        images?.dispose();
        images = undefined;
    };
}
