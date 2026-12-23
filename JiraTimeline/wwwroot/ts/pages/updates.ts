/** Минимальный используемый контракт локального @microsoft/signalr. */
interface Connection {
    on(event: "ReportPublished", handler: (version: string) => void): void;
    onreconnected(handler: () => void): void;
    onclose(handler: () => void): void;
    start(): Promise<void>;
    stop(): Promise<void>;
}

interface Builder {
    withUrl(url: string): Builder;
    withAutomaticReconnect(): Builder;
    build(): Connection;
}

declare global {
    interface Window {
        signalR?: { HubConnectionBuilder: new () => Builder };
    }
}

/** Первичное подключение и исчерпание автоматических повторов требуют отдельного запуска. */
export function watchReport(url: string, check: (version?: string) => void) {
    const client = window.signalR;
    if (!client) {
        console.warn("SignalR недоступен. Отчёт обновляется по таймеру.");
        return;
    }
    const connection = new client.HubConnectionBuilder().withUrl(url).withAutomaticReconnect().build();
    let stopped = false;
    let retry: number | undefined;

    function reconnect() {
        if (stopped || retry !== undefined) return;
        retry = window.setTimeout(start, 15000);
    }

    async function start() {
        retry = undefined;
        if (stopped) return;
        try {
            await connection.start();
        } catch {
            reconnect();
            return;
        }
        // Между чтением страницы и подпиской могла завершиться публикация.
        if (!stopped) check();
    }

    connection.on("ReportPublished", version => {
        if (!stopped) check(version);
    });
    connection.onreconnected(() => {
        if (!stopped) check();
    });
    connection.onclose(reconnect);
    void start();

    return () => {
        stopped = true;
        window.clearTimeout(retry);
        void connection.stop().catch(() => console.warn("Соединение SignalR уже недоступно."));
    };
}
