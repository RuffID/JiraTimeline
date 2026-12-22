import type { Report } from "../api/models.js";
import { el } from "../shared/dom.js";
import { caption, period } from "../state/range.js";
import { defaults, extent, facets, selectRows, type Filters, type Order, type Row } from "../state/report.js";
import { preferences, storageKey } from "../state/preferences.js";
import { groupProjects, type ProjectOrder } from "../state/groups.js";
import { catalogs, directory } from "../state/catalog.js";
import { bindCatalogs, showCatalogs } from "../ui/catalog.js";
import { timeline } from "../ui/timeline.js";
import { layoutKey } from "../state/columns.js";
import { resizeColumns } from "../ui/columns.js";
import { details, empty, options, projectColumns, projectTable, summary, table } from "../ui/views.js";
import { bindChoices, refreshChoices } from "../ui/choices.js";
import { bindDialogs } from "../ui/dialogs.js";
import { bindCalendar } from "../ui/calendar.js";
import { insights } from "../ui/insights.js";
import { projectLabel } from "../ui/identity.js";
import { renderHelpTooltip } from "../shared/helpTooltip.js";

const pageSize = 50;
let report: Report | undefined;
let range = period("month", Date.now());
let prefs = preferences(null);
let filters = prefs.filters;
let page = 0;
let rows: Row[] = [];
let drill = "";
let overviewPage = 0;
let taskOrders: HTMLOptionElement[];
let showingProjects = false;

function persist() {
    try { localStorage.setItem(storageKey, JSON.stringify(prefs)); }
    catch { el("zone").textContent = "Браузер запретил сохранение фильтров"; }
}

export function setReport(data: Report) {
    report = data;
    const lookup = directory(data);
    showCatalogs(catalogs(data, lookup));
    options(lookup, data.projects, filters);
    if (drill && !data.issues.some(task => task.project === drill)) drill = "";
    restoreControls();
    render();
}

function render(resetPage = false) {
    if (!report) return;
    if (resetPage) page = 0;
    const { board, fit } = prefs;
    const projects = prefs.projects && !drill;
    // Провал в проект не подменяет сохранённый фильтр сводки.
    const active = drill ? { ...filters, values: { ...filters.values, project: drill } } : filters;
    rows = selectRows(report.issues, range, active);
    const groups = projects ? groupProjects(rows, report.projects, prefs.projectOrder, prefs.projectDescending) : undefined;
    const length = groups?.length ?? rows.length;
    page = Math.min(page, Math.max(0, Math.ceil(length / pageSize) - 1));
    const offset = page * pageSize;
    const visible = rows.slice(offset, offset + pageSize);
    const slice = groups?.slice(offset, offset + pageSize);
    const axis = fit ? extent(rows, range) : range;
    summary(rows, range, filters.mode);
    el("return").hidden = !drill;
    el("legend").hidden = !board || projects;
    el("fit-group").hidden = !board;
    el("fit").setAttribute("aria-pressed", String(fit));
    el("fit-icon").setAttribute("href", fit ? "#i-check" : "#i-expand");
    const descending = projects ? prefs.projectDescending : filters.descending;
    el("direction").title = descending ? "По убыванию · изменить" : "По возрастанию · изменить";
    el("direction").setAttribute("aria-label", el("direction").title);
    el("direction").classList.toggle("ascending", !descending);
    const order = el<HTMLSelectElement>("order");
    if (showingProjects !== projects) {
        const choices = projects ? projectColumns.map(([key, title]) => new Option(title, key)) : taskOrders;
        order.replaceChildren(...choices);
        showingProjects = projects;
    }
    order.value = projects ? prefs.projectOrder : filters.order;
    refreshChoices();
    persist();
    const count = Object.values(filters.values).filter(Boolean).length + Number(filters.min !== null) + Number(filters.max !== null);
    el("count").textContent = count ? String(count) : "";
    const scope = filters.mode === "work" ? "Часы по дате списания" : "Все часы по задачам, решённым за период";
    const scopeLabel = el("scope");
    scopeLabel.textContent = scope + (board ? "  ·  Шкала " + caption(axis) : "")
        + (projects && board ? " · Чем темнее ячейка, тем больше списано" : "");
    if (drill) scopeLabel.prepend(projectLabel(drill), " · ");
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-group]")) {
        button.setAttribute("aria-pressed", String(button.dataset.group === (projects ? "projects" : "tasks")));
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-period]")) {
        button.setAttribute("aria-pressed", String(button.dataset.period === range.scale));
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-view]")) {
        button.setAttribute("aria-pressed", String(button.dataset.view === (board ? "board" : "table")));
    }
    el("page").textContent = length ? (offset + 1) + "–" + Math.min(offset + pageSize, length) + " из " + length
        : projects ? "0 проектов" : "0 задач";
    el<HTMLButtonElement>("back").disabled = page === 0;
    el<HTMLButtonElement>("forward").disabled = offset + pageSize >= length;
    const pane = el("content");
    pane.setAttribute("aria-label", projects ? "Проекты" : "Задачи");
    if (!report.updated) pane.replaceChildren(empty("Задачи ещё не загружены",
        "При входе загружается только справочник проектов. Нажмите «Обновить», чтобы получить задачи и списания."));
    else if (!report.issues.length) pane.replaceChildren(empty("Нет завершённых задач", "Проверьте проекты и доступ к задачам в Jira."));
    else if (!rows.length) pane.replaceChildren(empty("Нет совпадений", "Измените период, условия отбора или сбросьте фильтры."));
    else {
        const grid = board ? timeline(visible, axis, slice)
            : slice ? projectTable(slice, prefs.projectOrder, prefs.projectDescending) : table(visible, filters);
        if (board && fit) grid.classList.add("fit-axis");
        pane.replaceChildren(grid);
        const layout = layoutKey(board, projects);
        resizeColumns(grid, layout, prefs.widths[layout], persist);
    }
    pane.scrollTo(0, 0);
}

function restoreControls() {
    el<HTMLInputElement>("find").value = filters.text;
    el<HTMLSelectElement>("mode").value = filters.mode;
    for (const key of facets) el<HTMLSelectElement>(key).value = filters.values[key] ?? "";
    for (const key of ["min", "max"] as const) el<HTMLInputElement>(key).value = String(filters[key] ?? "");
}

function bindFilters() {
    el("filters").onclick = () => {
        el("refine").hidden = !el("refine").hidden;
        el("filters").setAttribute("aria-expanded", String(!el("refine").hidden));
    };
    el("find").oninput = () => {
        filters.text = el<HTMLInputElement>("find").value;
        render(true);
    };
    el("mode").onchange = () => {
        filters.mode = el<HTMLSelectElement>("mode").value as Filters["mode"];
        render(true);
    };
    for (const key of facets) {
        const input = el<HTMLSelectElement>(key);
        input.onchange = () => {
            filters.values[key] = input.value;
            if (key === "project") drill = "";
            render(true);
        };
    }
    for (const key of ["min", "max"] as const) {
        const input = el<HTMLInputElement>(key);
        input.oninput = () => {
            filters[key] = input.value === "" ? null : Math.max(0, input.valueAsNumber);
            render(true);
        };
    }
    el("reset").onclick = () => {
        drill = "";
        prefs.projectOrder = "spent";
        prefs.projectDescending = true;
        filters = prefs.filters = { ...defaults(), mode: filters.mode };
        restoreControls();
        render(true);
    };
    el("order").onchange = () => {
        const value = el<HTMLSelectElement>("order").value;
        if (showingProjects) prefs.projectOrder = value as ProjectOrder;
        else filters.order = value as Order;
        render(true);
    };
    el("direction").onclick = () => {
        if (showingProjects) prefs.projectDescending = !prefs.projectDescending;
        else filters.descending = !filters.descending;
        render(true);
    };
}

function bindHints() {
    renderHelpTooltip(el("help-view"), {
        title: "Вид отчёта",
        text: [
            [{ text: "Шахматка", bold: true }, " показывает срок задачи. Высота столбика отражает объём списаний, флажок отмечает решение."],
            [{ text: "Проекты", bold: true }, " объединяют задачи в строки. Чем темнее ячейка, тем больше списано."],
            [{ text: "Таблица", bold: true }, " показывает точные значения. Нажмите заголовок, чтобы отсортировать строки."]
        ]
    });
    renderHelpTooltip(el("help-mode"), {
        title: "Что попадает в отчёт",
        text: [
            [{ text: "Списания за период", bold: true }, " — только работа за выбранные даты по завершённым задачам. Дата решения может быть другой."],
            [{ text: "Решённые за период", bold: true }, " — все списания по задачам, завершённым в эти даты, включая работу до начала периода."]
        ]
    });
    renderHelpTooltip(el("help-fit"), {
        title: "Масштаб шахматки",
        text: [
            [{ text: "Весь срок задач", bold: true }, " подстраивает шкалу от самого раннего создания до последнего решения или учтённого списания."],
            [{ text: "Выбранный период", bold: true }, " остаётся фильтром. Состав задач и суммы часов при смене масштаба сохраняются."]
        ]
    });
}

export function bindDashboard() {
    try { prefs = preferences(localStorage.getItem(storageKey)); }
    catch { prefs = preferences(null); }
    filters = prefs.filters;
    taskOrders = Array.from(el<HTMLSelectElement>("order").options);
    bindFilters();
    bindCalendar(() => range, next => { range = next; render(true); });
    bindHints();
    bindChoices();
    bindCatalogs();
    refreshChoices();
    bindDialogs(prefs.center, center => { prefs.center = center; persist(); });
    el("zone").textContent = "Местное время · " + Intl.DateTimeFormat().resolvedOptions().timeZone;
    el("fit").onclick = () => { prefs.fit = !prefs.fit; render(); };
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-view]")) {
        button.onclick = () => { prefs.board = button.dataset.view === "board"; render(); };
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-group]")) {
        button.onclick = () => {
            drill = "";
            prefs.projects = button.dataset.group === "projects";
            render(true);
        };
    }
    el("return").onclick = () => { drill = ""; page = overviewPage; render(); };
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-stat]")) {
        button.onclick = () => {
            const data = report;
            if (!data) return;
            const scope = (filters.mode === "work" ? "Списания" : "Решённые задачи") + " · " + caption(range);
            insights(button.dataset.stat!, rows, data.projects, scope, row => details(row, data.site), (field, value) => {
                if (field === "project") {
                    drill = "";
                    prefs.projects = false;
                }
                filters.values[field] = value;
                el("refine").hidden = false;
                el("filters").setAttribute("aria-expanded", "true");
                restoreControls();
                render(true);
            });
        };
    }
    el("content").onclick = event => {
        if (!(event.target instanceof Element) || !report) return;
        const project = event.target.closest<HTMLElement>("[data-drill]")?.dataset.drill;
        if (project) {
            overviewPage = page;
            drill = project;
            render(true);
            return;
        }
        const field = event.target.closest<HTMLElement>("[data-sort]")?.dataset.sort;
        if (field) {
            if (showingProjects) {
                prefs.projectDescending = prefs.projectOrder === field && !prefs.projectDescending;
                prefs.projectOrder = field as ProjectOrder;
            } else {
                filters.descending = filters.order === field && !filters.descending;
                filters.order = field as Order;
            }
            render(true);
            return;
        }
        const key = event.target.closest<HTMLElement>("[data-key]")?.dataset.key;
        const row = rows.find(item => item.issue.key === key);
        if (row) details(row, report.site);
    };
    el("back").onclick = () => { page--; render(); };
    el("forward").onclick = () => { page++; render(); };
}
