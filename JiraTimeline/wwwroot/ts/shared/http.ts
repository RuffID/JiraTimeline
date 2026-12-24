import type { ExportQuery } from "../api/models.js";

type Result<T> = { success: true; data: T } | { success: false; message: string };

export class RequestError extends Error {
    constructor(public readonly status: number, message: string) {
        super(message);
    }
}

function unwrapOrThrow<T>(response: Response, body: Result<T>): T {
    if (!body.success) throw new RequestError(response.status, body.message);
    if (!response.ok) throw new RequestError(response.status, "Ошибка запроса.");
    return body.data;
}

export async function sendJsonRequest<T>(handler: string, token?: string, body?: FormData,
    query?: Record<string, string>, signal?: AbortSignal): Promise<T> {
    const response = await fetch("?" + new URLSearchParams({ ...query, handler }), {
        method: token ? "POST" : "GET",
        headers: token ? { "X-CSRF-TOKEN": token } : {},
        cache: "no-store", signal,
        body
    });
    return readJson<T>(response);
}

async function readJson<T>(response: Response): Promise<T> {
    if (response.status === 429) throw new RequestError(429, "Слишком много попыток. Повторите через минуту.");
    if (!response.headers.get("content-type")?.includes("application/json")) {
        throw new RequestError(response.status, "Сессия устарела или сервер недоступен. Откройте страницу заново.");
    }
    return unwrapOrThrow<T>(response, await response.json());
}

/** Только небольшие растровые изображения отчёта. Ответы входа и вложения здесь не используются. */
export async function downloadIcon(url: string, signal: AbortSignal) {
    const response = await fetch(url, { method: "GET", mode: "same-origin", redirect: "error", cache: "no-store", signal });
    const limit = 256 * 1024;
    const type = response.headers.get("content-type")?.split(";")[0];
    if (!response.ok || !type || !/^image\/(png|jpeg|webp|gif|avif)$/.test(type)
        || Number(response.headers.get("content-length")) > limit) {
        throw new RequestError(response.status, "Не удалось загрузить иконку.");
    }
    const file = await response.blob();
    if (!file.size || file.size > limit) throw new RequestError(response.status, "Некорректный размер иконки.");
    const version = response.headers.get("X-Image-Version");
    if (version !== null && !/^[a-f0-9]{64}$/.test(version)) {
        throw new RequestError(response.status, "Некорректная версия иконки.");
    }
    return { file, version };
}

export async function downloadWorkbook(token: string, payload: ExportQuery, signal: AbortSignal): Promise<Blob> {
    if (!token) throw new RequestError(401, "Войдите заново для выгрузки отчёта.");
    const mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    const response = await fetch("?handler=Export", {
        method: "POST", cache: "no-store", signal,
        headers: { "X-CSRF-TOKEN": token, "Content-Type": "application/json" },
        body: JSON.stringify(payload)
    });
    if (response.ok && response.headers.get("content-type")?.split(";")[0] === mime) {
        const file = await response.blob();
        if (file.size) return file;
    } else {
        await readJson<unknown>(response);
    }
    throw new RequestError(response.status, "Не удалось получить файл Excel.");
}
