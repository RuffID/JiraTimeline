import { el, node } from "../shared/dom.js";
import { downloadWorkbook, RequestError } from "../shared/http.js";
import { workbookRequest, type Selection } from "../state/export.js";

let selection: Selection | undefined;
let loading = true;
let pending: AbortController | undefined;

function refresh() {
    const button = el<HTMLButtonElement>("export");
    button.disabled = loading || !!pending || !selection;
    button.setAttribute("aria-busy", String(!!pending));
    el("export-label").textContent = pending ? "Готовим…" : "Excel";
}

export function setExportRows(version: string, range: Selection["range"], filters: Selection["filters"],
    rows: Selection["rows"], groups?: Selection["groups"], choices?: Selection["choices"]) {
    selection = rows.length ? { version, range, filters, rows, groups, choices } : undefined;
    refresh();
}

export function setExportLoading(value: boolean) {
    loading = value;
    refresh();
}

export function cancelExport() {
    pending?.abort();
    selection = undefined;
    setExportLoading(true);
}

function save(file: Blob, name: string) {
    const link = node("a");
    const url = URL.createObjectURL(file);
    try {
        link.href = url;
        link.download = name;
        link.hidden = true;
        document.body.append(link);
        link.click();
    } finally {
        link.remove();
        window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
}

export function bindExport(token: () => string, notice: (message?: string) => void, unauthorized: () => void) {
    el("export").onclick = async () => {
        if (loading || pending || !selection) return;
        const request = pending = new AbortController();
        refresh();
        notice();
        try {
            const { name, payload } = workbookRequest(selection);
            const file = await downloadWorkbook(token(), payload, request.signal);
            if (!request.signal.aborted) save(file, name);
        } catch (error) {
            if (request.signal.aborted) return;
            if (error instanceof RequestError && error.status === 401) unauthorized();
            else notice(error instanceof RequestError ? error.message : "Не удалось скачать файл Excel.");
        } finally {
            pending = undefined;
            refresh();
        }
    };
}
