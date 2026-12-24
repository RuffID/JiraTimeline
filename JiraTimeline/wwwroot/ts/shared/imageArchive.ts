/** Храним сами файлы. Адреса blob: действуют только до закрытия страницы. */
export type SavedImage = { key: string; version: string; file: Blob };

function openDatabase(scope: string): Promise<IDBDatabase> {
    return new Promise((resolve, reject) => {
        const request = indexedDB.open("jira-timeline.images." + scope, 1);
        request.onupgradeneeded = () => {
            const store = request.result.createObjectStore("images", { keyPath: "key" });
            store.createIndex("recent", "order");
        };
        request.onerror = () => reject(request.error);
        request.onsuccess = () => {
            const db = request.result;
            db.onversionchange = () => db.close();
            resolve(db);
        };
    });
}

/** При запрете хранилища или нехватке места остаётся кеш текущей страницы. */
export class ImageArchive {
    private db: Promise<IDBDatabase | undefined>;

    constructor(scope: string) {
        this.db = openDatabase(scope).catch(() => {
            console.warn("Браузер не открыл кеш изображений.");
            return undefined;
        });
    }

    private async access<T>(mode: IDBTransactionMode, operation: (store: IDBObjectStore) => IDBRequest<T>) {
        const db = await this.db;
        if (!db) return;
        try {
            return await new Promise<T>((resolve, reject) => {
                const transaction = db.transaction("images", mode);
                const request = operation(transaction.objectStore("images"));
                transaction.oncomplete = () => resolve(request.result);
                transaction.onabort = () => reject(transaction.error);
            });
        } catch {
            console.warn("Не удалось выполнить операцию с кешем изображений.");
            return undefined;
        }
    }

    recent(limit: number) {
        return this.access<SavedImage[]>("readonly", store => store.index("recent").getAll(undefined, limit));
    }

    read(key: string) {
        return this.access<SavedImage>("readonly", store => store.get(key));
    }

    save(image: SavedImage) {
        return this.access("readwrite", store => store.put({ ...image, order: -Date.now() }));
    }

    remove(key: string) {
        return this.access("readwrite", store => store.delete(key));
    }

    close() {
        void this.db.then(db => db?.close());
    }
}
