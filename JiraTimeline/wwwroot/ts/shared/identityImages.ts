import type { ImageVersions } from "../api/models.js";
import { downloadIcon, RequestError, sendJsonRequest } from "./http.js";
import { ImageArchive } from "./imageArchive.js";

type Cached = { url: string; size: number; version: string | null };
const maxBytes = 4 * 1024 * 1024;
const maxItems = 128;
const maxRequests = 6;
const checkInterval = 2 * 60_000;

/** Храним в памяти только рабочий набор. Срок жизни записей на диске не ограничен. */
class IdentityImages {
    private readonly cache = new Map<string, Cached>();
    private readonly targets = new Map<string, Set<HTMLImageElement>>();
    private readonly shown = new WeakMap<HTMLImageElement, Cached>();
    private readonly reading = new Set<string>();
    private readonly waiting = new Set<string>();
    private readonly active = new Set<string>();
    private readonly controller = new AbortController();
    private readonly archive?: ImageArchive;
    private versions?: Map<string, string | null>;
    private checking?: Map<string, string | null>;
    private nextCheck = 0;
    private bytes = 0;

    constructor(private readonly scope?: string | null, private readonly unauthorized?: () => void) {
        if (!scope) return;
        this.archive = new ImageArchive(scope);
        void this.warm();
        void this.refresh();
    }

    /** Чтение идёт одновременно с загрузкой отчёта, до создания строк и фильтров. */
    private async warm() {
        const recent = await this.archive!.recent(maxItems);
        for (const { key, file, version } of recent ?? []) {
            if (this.controller.signal.aborted || this.bytes >= maxBytes) break;
            if (this.missingAvatar(key)) {
                void this.archive?.remove(key);
                continue;
            }
            if (!this.cache.has(key) && file instanceof Blob && file.size <= maxBytes - this.bytes) {
                this.remember(key, file, version);
                const item = this.cache.get(key)!;
                const preview = document.createElement("img");
                preview.src = item.url;
                // Запускаем декодирование до окончания загрузки отчёта.
                if (preview.decode) void preview.decode().catch(() => this.failed(preview, key));
            }
        }
    }

    /** Версии не зависят от публикации отчёта. Ответы файлов новее начатой сверки имеют приоритет. */
    async refresh() {
        const { signal } = this.controller;
        if (!this.scope || signal.aborted || this.checking || Date.now() < this.nextCheck) return;
        this.nextCheck = Date.now() + checkInterval;
        this.checking = new Map();
        try {
            const data = await sendJsonRequest<ImageVersions>("ImageVersions", undefined, undefined, undefined, signal);
            if (signal.aborted) return;
            const versions = new Map<string, string | null>();
            for (const [key, version] of Object.entries(data.projects))
                versions.set("?" + new URLSearchParams({ handler: "ProjectIcon", key }), version);
            for (const [id, version] of Object.entries(data.types))
                versions.set("?" + new URLSearchParams({ handler: "TypeIcon", id }), version);
            for (const [id, version] of Object.entries(data.avatars))
                versions.set("?" + new URLSearchParams({ handler: "Avatar", id }), version);
            for (const [key, version] of this.checking) versions.set(key, version);
            this.versions = versions;
            for (const [key, group] of this.targets) {
                for (const image of group) this.visible(image, key);
            }
        } catch (error) {
            if (signal.aborted) return;
            if (error instanceof RequestError && error.status === 401) this.unauthorized?.();
            else console.warn("Не удалось сверить версии изображений.");
        } finally {
            this.checking = undefined;
        }
    }

    private remember(key: string, file: Blob, version: string | null, url = URL.createObjectURL(file)) {
        const item = { url, size: file.size, version };
        this.forget(key);
        this.cache.set(key, item);
        this.bytes += item.size;
        while (this.cache.size > maxItems || this.bytes > maxBytes) {
            this.forget(this.cache.keys().next().value!);
        }
        for (const image of this.targets.get(key) ?? []) if (image.isConnected) this.show(image, item);
    }

    private show(image: HTMLImageElement, item: Cached) {
        this.shown.set(image, item);
        if (image.src !== item.url) image.src = item.url;
    }

    private forget(key: string) {
        const item = this.cache.get(key);
        if (!item) return;
        this.cache.delete(key);
        this.bytes -= item.size;
        URL.revokeObjectURL(item.url);
    }

    /** Повторный рендер сразу получает локальный URL, без ожидания события видимости. */
    preview(image: HTMLImageElement, key: string) {
        if (this.missingAvatar(key)) return;
        const item = this.cache.get(key);
        if (item) this.show(image, item);
    }

    failed(image: HTMLImageElement, key: string) {
        const item = this.cache.get(key);
        this.shown.delete(image);
        if (item && item.url === image.src) {
            this.forget(key);
            void this.archive?.remove(key);
        }
    }

    visible(image: HTMLImageElement, key: string) {
        if (this.controller.signal.aborted) return;
        const group = this.targets.get(key) ?? new Set<HTMLImageElement>();
        group.add(image);
        this.targets.set(key, group);
        if (this.missingAvatar(key)) {
            if (this.cache.has(key)) {
                this.forget(key);
                void this.archive?.remove(key);
            }
            if (this.shown.has(image)) image.removeAttribute("src");
            image.dispatchEvent(new Event("error"));
            return;
        }
        const item = this.cache.get(key);
        if (item) {
            this.cache.delete(key);
            this.cache.set(key, item);
            this.show(image, item);
        }
        if (this.reading.has(key) || this.active.has(key) || this.waiting.has(key)) return;
        const current = this.shown.get(image);
        if (current && this.fresh(key, current)) return;
        if (this.archive && !item) void this.lookup(key);
        else this.enqueue(key);
    }

    /** Только проверенный профиль с пустой версией означает отсутствие фото. */
    private missingAvatar(key: string) {
        return key.startsWith("?handler=Avatar&") && this.versions?.get(key) === null;
    }

    private fresh(key: string, item: Cached) {
        if (!this.versions) return true;
        return this.versions.get(key) === item.version;
    }

    /** Локальные чтения не стоят в очереди за сетевыми запросами. */
    private async lookup(key: string) {
        this.reading.add(key);
        const saved = await this.archive!.read(key);
        this.reading.delete(key);
        if (this.controller.signal.aborted || !this.targets.has(key) || this.missingAvatar(key)) return;
        if (!this.cache.has(key) && saved?.file instanceof Blob) {
            this.remember(key, saved.file, saved.version);
        }
        const item = this.cache.get(key);
        if (!item || !this.fresh(key, item)) this.enqueue(key);
    }

    private enqueue(key: string) {
        this.waiting.add(key);
        this.pump();
    }

    hidden(image: HTMLImageElement, key: string) {
        const group = this.targets.get(key);
        if (group?.delete(image) && !group.size) {
            this.targets.delete(key);
            this.waiting.delete(key);
        }
    }

    private pump() {
        for (const key of this.waiting) {
            if (this.active.size >= maxRequests) break;
            this.waiting.delete(key);
            this.active.add(key);
            void this.load(key);
        }
    }

    private async load(key: string) {
        const { signal } = this.controller;
        try {
            const { file, version } = await downloadIcon(key, signal);
            if (signal.aborted) return;
            const url = URL.createObjectURL(file);
            // Сохраняем прежний кадр, пока браузер не сможет показать замену.
            if (version && this.cache.has(key)) {
                const next = document.createElement("img");
                next.src = url;
                try {
                    await next.decode();
                } catch (error) {
                    URL.revokeObjectURL(url);
                    throw error;
                }
                if (signal.aborted) {
                    URL.revokeObjectURL(url);
                    return;
                }
            }
            this.checking?.set(key, version);
            this.versions?.set(key, version);
            this.remember(key, file, version, url);
            if (version) void this.archive?.save({ key, file, version });
            else void this.archive?.remove(key);
        } catch {
            if (signal.aborted) return;
            for (const image of this.targets.get(key) ?? []) {
                if (image.isConnected && !this.shown.has(image)) image.dispatchEvent(new Event("error"));
            }
        } finally {
            this.active.delete(key);
            this.pump();
        }
    }

    dispose() {
        this.controller.abort();
        this.archive?.close();
        this.targets.clear();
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
export function watchIdentityImages(scope?: string | null, unauthorized?: () => void) {
    if (typeof IntersectionObserver === "undefined") return;
    images = new IdentityImages(scope, unauthorized);
    const observed = new WeakMap<HTMLImageElement, Element>();
    const pictures = new WeakMap<Element, HTMLImageElement>();
    const visibility = new IntersectionObserver(entries => {
        for (const entry of entries) {
            const image = pictures.get(entry.target);
            if (!image) continue;
            const key = sources.get(image);
            if (!key) continue;
            if (entry.isIntersecting && image.isConnected) images?.visible(image, key);
            else images?.hidden(image, key);
        }
    });

    function track(image: HTMLImageElement) {
        const key = sources.get(image);
        if (!key) return;
        if (image.isConnected) {
            // В компактной подписи место под отсутствующее фото скрыто, но сама подпись видна.
            const target = image.dataset.compactAvatar !== undefined ? image.parentElement!.parentElement! : image;
            observed.set(image, target);
            pictures.set(target, image);
            visibility.observe(target);
        } else {
            const target = observed.get(image);
            if (target) {
                visibility.unobserve(target);
                pictures.delete(target);
                observed.delete(image);
            }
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

/** Вызывается вместе с обычным опросом состояния, включая открытый неизменный отчёт. */
export function refreshIdentityImages() {
    void images?.refresh();
}
