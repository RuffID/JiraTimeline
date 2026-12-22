import type { JiraProject } from "../api/models.js";
import { el, hours, node } from "../shared/dom.js";
import { authors, groupProjects, insightRows } from "../state/groups.js";
import { typeDirectory, typeSelection } from "../state/catalog.js";
import type { Row } from "../state/report.js";
import { badge } from "./views.js";
import { addProjectIcon, addTypeIcon, avatar } from "./identity.js";
import { bindTypeMode, choiceOption, refreshChoices } from "./choices.js";

function line(title: string, detail: string, value: string, share?: number) {
    const button = node("button", "breakdown");
    const identity = node("span", "identity");
    identity.append(node("strong", "", title), node("small", "muted", detail));
    if (share !== undefined) {
        const bar = node("span", "meter");
        bar.style.setProperty("--share", share * 100 + "%");
        identity.append(bar);
    }
    button.append(identity, node("strong", "result", value));
    return button;
}

/** При равенстве основной метрики место общее. Вторая метрика только для справки. */
function ranking(rows: Row[], select: (id: string) => void) {
    const controls = node("div", "segments");
    const list = node("div", "breakdown-list");
    const byHours = node("button", "", "Часы");
    const byIssues = node("button", "", "Задачи с участием");
    controls.append(byHours, byIssues);
    function show(field: "spent" | "issues") {
        byHours.setAttribute("aria-pressed", String(field === "spent"));
        byIssues.setAttribute("aria-pressed", String(field === "issues"));
        const sorted = authors(rows, field);
        let rank = 0;
        list.replaceChildren(...sorted.map((person, i) => {
            if (!i || sorted[i - 1][field] !== person[field]) rank = i + 1;
            const time = hours(person.spent);
            const button = line(person.name, field === "spent" ? "Задач с участием · " + person.issues : time,
                field === "spent" ? time : String(person.issues), person[field] / Math.max(1, sorted[0][field]));
            const position = node("span", "rank", String(rank));
            if (rank <= 3) position.classList.add("rank-" + rank);
            button.prepend(position, avatar(person.id, person.name));
            button.title = "Отобрать списания автора";
            button.onclick = () => select(person.id);
            return button;
        }));
        list.scrollTop = 0;
    }
    byHours.onclick = () => show("spent");
    byIssues.onclick = () => show("issues");
    show("spent");
    return [controls, list];
}

type InsightTypeMode = { merged: boolean; save(value: boolean): void };

/** Список типов строится по всем строкам окна до фильтрации по проекту и разбиения на страницы. */
function bindTaskTypes(select: HTMLSelectElement, rows: Row[], mode: InsightTypeMode,
    draw: () => void, keep: boolean) {
    const labels = rows.map(row => row.issue);
    let separate: string | undefined;
    function populate(selected: string) {
        const data = typeDirectory(labels, mode.merged);
        const value = typeSelection(data, selected, separate);
        select.replaceChildren(new Option("Все типы", ""), ...data.choices.type.map(choiceOption));
        select.value = value && data.choices.type.some(([key]) => key === value) ? value : "";
    }
    populate(keep ? select.value : "");
    select.onchange = draw;
    bindTypeMode(select, {
        get merged() { return mode.merged; },
        toggle() {
            if (!mode.merged) separate = select.value;
            mode.merged = !mode.merged;
            mode.save(mode.merged);
            populate(select.value);
            draw();
        }
    });
}

export function insights(kind: string, rows: Row[], projects: JiraProject[] | null, scope: string,
    open: (row: Row) => void, narrow: (field: "project" | "author", value: string) => void,
    typeMode: InsightTypeMode) {
    const dialog = el<HTMLDialogElement>("insights");
    const title = el("insights-title");
    const content = el("insights-content");
    const list = node("div", "breakdown-list");
    const empty = node("p", "muted", "Нет данных для выбранных условий.");
    content.replaceChildren(list);
    el("insights-scope").textContent = scope;
    el("insight-controls").hidden = kind === "people";
    el("insight-type-field").hidden = kind !== "issues";
    if (kind === "people") {
        title.textContent = "Рейтинг авторов";
        if (rows.some(row => row.logs.length)) {
            content.replaceChildren(...ranking(rows, id => { dialog.close(); narrow("author", id); }));
        } else list.append(empty);
    } else {
        const keep = dialog.open && dialog.dataset.kind === kind;
        const project = el<HTMLSelectElement>("insight-project");
        const previousProject = keep ? project.value : "";
        project.replaceChildren(new Option("Все проекты", ""));
        for (const group of groupProjects(rows, projects, "key", false)) {
            project.append(new Option(group.key === group.name ? group.key : group.key + " · " + group.name, group.key));
        }
        project.value = Array.from(project.options).some(option => option.value === previousProject) ? previousProject : "";
        const type = el<HTMLSelectElement>("insight-type");
        if (kind === "issues") bindTaskTypes(type, rows, typeMode, draw, keep);
        const sort = el<HTMLButtonElement>("insight-sort");
        let descending = true;
        function draw() {
            refreshChoices();
            sort.textContent = "Списано " + (descending ? "↓" : "↑");
            sort.title = descending ? "Сортировать по возрастанию" : "Сортировать по убыванию";
            sort.setAttribute("aria-label", sort.title + " списанного времени");
            list.replaceChildren();
            list.scrollTop = 0;
            const selected = insightRows(rows, project.value, descending, kind === "issues" ? type.value : "");
            if (kind === "hours") {
                const groups = groupProjects(selected, projects, "spent", descending);
                const total = groups.reduce((sum, group) => sum + group.spent, 0);
                title.textContent = "Списано · " + hours(total);
                for (const group of groups) {
                    const item = line(group.name, group.key + " · задач " + group.issues, hours(group.spent), group.spent / Math.max(1, total));
                    addProjectIcon(item, group.key, group.name);
                    item.dataset.projectKey = group.key;
                    list.append(item);
                }
            } else {
                title.textContent = "Задачи · " + selected.length;
                const more = node("button", "control w-100", "Показать ещё");
                let offset = 0;
                function appendTasks() {
                    more.remove();
                    const batch = selected.slice(offset, offset + 60);
                    for (const row of batch) {
                        const item = line(row.issue.summary, row.issue.key, hours(row.spent));
                        addTypeIcon(item, row.issue.typeId, row.issue.type);
                        item.append(badge(row.issue));
                        item.dataset.taskKey = row.issue.key;
                        list.append(item);
                    }
                    offset += batch.length;
                    if (offset < selected.length) list.append(more);
                }
                more.onclick = appendTasks;
                appendTasks();
            }
            if (!list.childElementCount) list.append(empty);
        }
        list.onclick = event => {
            if (!(event.target instanceof Element)) return;
            const item = event.target.closest<HTMLElement>("[data-project-key], [data-task-key]");
            if (!item) return;
            dialog.close();
            if (item.dataset.projectKey) narrow("project", item.dataset.projectKey);
            else {
                const row = rows.find(row => row.issue.key === item.dataset.taskKey);
                if (row) open(row);
            }
        };
        project.onchange = draw;
        sort.onclick = () => { descending = !descending; draw(); };
        draw();
    }
    dialog.dataset.kind = kind;
    if (!dialog.open) dialog.showModal();
    list.scrollTop = 0;
}
