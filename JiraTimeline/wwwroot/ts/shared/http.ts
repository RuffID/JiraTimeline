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
    if (response.status === 429) throw new RequestError(429, "Слишком много попыток. Повторите через минуту.");
    if (!response.headers.get("content-type")?.includes("application/json")) {
        throw new RequestError(response.status, "Сессия устарела или сервер недоступен. Откройте страницу заново.");
    }
    return unwrapOrThrow<T>(response, await response.json());
}
