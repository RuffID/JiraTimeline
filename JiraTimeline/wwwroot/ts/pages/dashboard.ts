import type { CatalogPage, Report } from "../api/models.js";
import { RequestError, sendJsonRequest } from "../shared/http.js";
import { refreshedTask } from "../state/publication.js";
import { refreshDiscussion } from "./discussion.js";
import { el } from "../shared/dom.js";
import { caption, period } from "../state/range.js";
import { defaults, extent, facets, selectRows, type Filters, type Order, type Row } from "../state/report.js";
import { isChart, isView, loadPreferences, preferences, storageKey } from "../state/preferences.js";
import { groupProjects, type ProjectOrder } from "../state/groups.js";
import { catalogs, directory, statusSelection, typeSelection, visiblePeople } from "../state/catalog.js";
import { bindCatalogs, showCatalogs } from "../ui/catalog.js";
import { timeline } from "../ui/timeline.js";
import { reportChart } from "../ui/charts.js";
import { captureReport } from "../ui/reportMotion.js";
import { layoutKey } from "../state/columns.js";
import { resizeColumns } from "../ui/columns.js";
import { details, empty, options, projectColumns, projectTable, summary, table } from "../ui/views.js";
import { bindChoices, bindTypeMode, refreshChoices } from "../ui/choices.js";
import { bindDialogs } from "../ui/dialogs.js";
import { bindThemes } from "../ui/themes.js";
import { bindMotion, press } from "../ui/segments.js";
import { bindCalendar } from "../ui/calendar.js";
import { insights } from "../ui/insights.js";
import { projectLabel } from "../ui/identity.js";
import { renderHelpTooltip } from "../shared/helpTooltip.js";
import { setExportRows } from "./export.js";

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
let separateType: string | undefined;
let separateStatus: string | undefined;

function persist() {
    try { localStorage.setItem(storageKey, JSON.stringify(prefs)); }
    catch { el("zone").textContent = "Браузер запретил сохранение фильтров"; }
}

export function reportQuery() {
    return { start: new Date(range.start).toISOString(), end: new Date(range.end).toISOString(),
        done: String(filters.mode === "done"), created: String(filters.mode === "created") };
}

export function setReport(data: Report) {
    const changed = report && report.version !== data.version;
    const drawer = el<HTMLDialogElement>("drawer");
    const openKey = changed && drawer.open ? el("discuss").dataset.issue : undefined;
    const previous = openKey ? rows.find(item => item.issue.key === openKey)?.issue : undefined;
    const breakdown = el<HTMLDialogElement>("insights");
    if (changed) el("change").hidden = true;
    report = data;
    const lookup = directory(data, prefs.mergeTypes, prefs.mergeStatuses);
    filters.values.type = typeSelection(lookup, filters.values.type, separateType);
    filters.values.status = statusSelection(lookup, filters.values.status, separateStatus);
    showCatalogs(catalogs(data, lookup), data.version, lookup.users);
    let choices = lookup;
    if (prefs.hideInactive) {
        const periodRows = selectRows(data.issues, range, { ...defaults(), mode: filters.mode });
        choices = visiblePeople(lookup, periodRows);
    }
    options(choices, data.projects, filters);
    if (drill && !data.projects?.some(project => project.key === drill)) drill = "";
    restoreControls();
    render();
    if (changed && breakdown.open && breakdown.dataset.kind) showInsights(breakdown.dataset.kind);
    if (openKey) {
        const row = refreshedTask(rows, openKey, previous?.jiraId);
        if (row) details(row, data.site);
        else drawer.close();
        const removed = refreshDiscussion(!!row, row?.issue.key !== openKey ||
            !previous?.contentRevision || previous.contentRevision !== row?.issue.contentRevision);
        if (!row || removed) {
            el("change").hidden = false;
            el("change").textContent = row ? "Списания больше нет в отчёте." : "Задача больше не входит в текущую выборку.";
        }
    }
}

function showInsights(kind: string) {
    const data = report;
    if (!data) return;
    const names = { work: "Списания", done: "Решённые задачи", created: "Созданные задачи" };
    const scope = names[filters.mode] + " · " + caption(range);
    insights(kind, rows, data.projects, scope, row => details(row, data.site), (field, value) => {
        if (field === "project") {
            drill = "";
            prefs.projects = false;
        }
        filters.values[field] = value;
        el("refine").hidden = false;
        el("filters").setAttribute("aria-expanded", "true");
        restoreControls();
        render(true);
    }, {
        merged: prefs.mergeInsightTypes ?? prefs.mergeTypes,
        save(merged) {
            prefs.mergeInsightTypes = merged;
            persist();
        }
    });
}

function render(resetPage = false) {
    if (!report) return;
    if (resetPage) page = 0;
    const { view, chart, fit } = prefs;
    const board = view === "board";
    const charts = view === "charts";
    const projects = prefs.projects && !drill;
    // Провал в проект не подменяет сохранённый фильтр сводки.
    const active = drill ? { ...filters, values: { ...filters.values, project: drill } } : filters;
    rows = selectRows(report.issues, range, active);
    const groups = projects ? groupProjects(rows, report.projects, prefs.projectOrder, prefs.projectDescending) : undefined;
    setExportRows(report.version, range, active, rows, groups);
    const length = groups?.length ?? rows.length;
    page = Math.min(page, Math.max(0, Math.ceil(length / pageSize) - 1));
    const offset = page * pageSize;
    const visible = rows.slice(offset, offset + pageSize);
    const slice = groups?.slice(offset, offset + pageSize);
    const snapshot = report.updated ? Date.parse(report.updated) : range.end;
    const axis = board && fit ? extent(rows, range, snapshot) : range;
    const trend = summary(rows, range, filters.mode);
    el("chart-types").hidden = !charts;
    el("sorting").hidden = charts;
    el("paging").hidden = charts;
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
    const scope = {
        work: "Часы по дате списания", done: "Все часы по задачам, решённым за период",
        created: "Все часы по задачам, созданным за период"
    }[filters.mode];
    const scopeLabel = el("scope");
    scopeLabel.textContent = scope + " · " + caption(range) + (board ? "  ·  Шкала " + caption(axis) : "")
        + (projects && board ? " · Чем темнее ячейка, тем больше списано" : "");
    if (drill) scopeLabel.prepend(projectLabel(drill), " · ");
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-group]")) {
        press(button, button.dataset.group === (projects ? "projects" : "tasks"));
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-period]")) {
        press(button, button.dataset.period === range.scale);
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-view]")) {
        press(button, button.dataset.view === view);
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-chart]")) {
        press(button, button.dataset.chart === chart);
    }
    el("page").textContent = length ? (offset + 1) + "–" + Math.min(offset + pageSize, length) + " из " + length
        : projects ? "0 проектов" : "0 задач";
    el<HTMLButtonElement>("back").disabled = page === 0;
    el<HTMLButtonElement>("forward").disabled = offset + pageSize >= length;
    const pane = el("content");
    const presentation = rows.length && (!charts || trend.spent)
        ? (charts ? chart : view) + (projects ? "-projects" : "-tasks") : "empty";
    const change = captureReport(pane, presentation, charts);
    pane.setAttribute("aria-label", charts ? "Графики списаний" : projects ? "Проекты" : "Задачи");
    if (!report.updated) pane.replaceChildren(empty("Задачи ещё не загружены",
        "При входе загружается только справочник проектов. Нажмите «Обновить», чтобы получить задачи и списания."));
    else if (!report.index?.tasks) pane.replaceChildren(empty("Нет задач", "Проверьте проекты и доступ к задачам в Jira."));
    else if (!rows.length) pane.replaceChildren(empty("Нет совпадений", "Измените период, условия отбора или сбросьте фильтры."));
    else if (charts) pane.replaceChildren(trend.spent ? reportChart(chart, trend, rows, groups, change.previous)
        : empty("Нет списаний", "Для выбранных задач нет списанного времени. Измените период или фильтры."));
    else {
        const grid = board ? timeline(visible, axis, slice, snapshot)
            : slice ? projectTable(slice, prefs.projectOrder, prefs.projectDescending) : table(visible, filters);
        if (board && fit) grid.classList.add("fit-axis");
        pane.replaceChildren(grid);
        const layout = layoutKey(board, projects);
        resizeColumns(grid, layout, prefs.widths[layout], persist);
    }
    pane.scrollTo(0, 0);
    change.finish();
}

function restoreControls() {
    el<HTMLInputElement>("find").value = filters.text;
    el<HTMLSelectElement>("mode").value = filters.mode;
    for (const key of facets) el<HTMLSelectElement>(key).value = filters.values[key] ?? "";
    for (const key of ["min", "max"] as const) el<HTMLInputElement>(key).value = String(filters[key] ?? "");
}

function bindFilters(reload: () => void) {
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
        page = 0;
        reload();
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
            [{ text: "Шахматка", bold: true }, " показывает срок задачи полосой. Цвет полосы соответствует статусу при последнем обновлении из Jira. Высота столбика отражает объём списаний, флажок отмечает решение."],
            [{ text: "Проекты", bold: true }, " объединяют задачи в строки. Чем темнее ячейка, тем больше списано."],
            [{ text: "Таблица", bold: true }, " показывает точные значения. Нажмите заголовок, чтобы отсортировать строки."],
            [{ text: "Графики", bold: true }, " показывают динамику и доли списаний по всей выборке. Выберите столбцы, линию или кольцо."]
        ]
    });
    renderHelpTooltip(el("help-mode"), {
        title: "Что попадает в отчёт",
        text: [
            [{ text: "Списания за период", bold: true }, " — только работа за выбранные даты по задачам в любом статусе."],
            [{ text: "Созданные за период", bold: true }, " — задачи, созданные в эти даты, даже без списаний. Учитываются все их часы."],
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

export function bindDashboard(reload: () => void, unauthorized: () => void) {
    prefs = loadPreferences();
    filters = prefs.filters;
    bindMotion(prefs.motion, level => { prefs.motion = level; persist(); });
    bindThemes(prefs.theme, theme => { prefs.theme = theme; persist(); });
    taskOrders = Array.from(el<HTMLSelectElement>("order").options);
    const inactive = el<HTMLInputElement>("hide-inactive");
    inactive.checked = prefs.hideInactive;
    inactive.onchange = () => {
        prefs.hideInactive = inactive.checked;
        persist();
        if (report) setReport(report);
    };
    bindFilters(reload);
    bindCalendar(() => range, next => { range = next; page = 0; reload(); });
    bindHints();
    bindTypeMode(el<HTMLSelectElement>("type"), {
        get merged() { return prefs.mergeTypes; },
        toggle() {
            if (!prefs.mergeTypes) separateType = filters.values.type;
            prefs.mergeTypes = !prefs.mergeTypes;
            page = 0;
            if (report) setReport(report);
            else persist();
        }
    });
    bindTypeMode(el<HTMLSelectElement>("status"), {
        get merged() { return prefs.mergeStatuses; },
        toggle() {
            if (!prefs.mergeStatuses) separateStatus = filters.values.status;
            prefs.mergeStatuses = !prefs.mergeStatuses;
            page = 0;
            if (report) setReport(report);
            else persist();
        }
    });
    bindChoices();
    bindCatalogs(async (kind, search, offset, version) => {
        try {
            return await sendJsonRequest<CatalogPage>("Catalog", undefined, undefined,
                { kind, search, offset: String(offset), version });
        } catch (reason) {
            if (reason instanceof RequestError && reason.status === 401) unauthorized();
            throw reason;
        }
    });
    refreshChoices();
    bindDialogs(prefs.center, center => { prefs.center = center; persist(); });
    el("zone").textContent = "Местное время · " + Intl.DateTimeFormat().resolvedOptions().timeZone;
    el("fit").onclick = () => { prefs.fit = !prefs.fit; render(); };
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-view]")) {
        const view = button.dataset.view;
        if (!isView(view)) throw new Error("Неизвестный вид отчёта");
        button.onclick = () => { prefs.view = view; render(); };
    }
    for (const button of document.querySelectorAll<HTMLButtonElement>("[data-chart]")) {
        const chart = button.dataset.chart;
        if (!isChart(chart)) throw new Error("Неизвестный вид графика");
        button.onclick = () => { prefs.chart = chart; render(); };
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
        button.onclick = () => showInsights(button.dataset.stat!);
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
