import type { JiraProject } from "../api/models.js";
import { el, hours, node } from "../shared/dom.js";
import { authors, groupProjects, type Author } from "../state/groups.js";
import type { Row } from "../state/report.js";
import { badge } from "./views.js";

function avatar(person: Author) {
    const face = node("span", "face", person.name.split(/\s+/).slice(0, 2).map(word => word[0]).join("").toUpperCase());
    face.setAttribute("aria-hidden", "true");
    const image = node("img");
    image.alt = "";
    image.loading = "lazy";
    image.onerror = () => image.remove();
    image.src = "?" + new URLSearchParams({ handler: "Avatar", id: person.id });
    face.append(image);
    return face;
}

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
            button.prepend(position, avatar(person));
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

export function insights(kind: string, rows: Row[], projects: JiraProject[] | null, scope: string,
    open: (row: Row) => void, narrow: (field: "project" | "author", value: string) => void) {
    const dialog = el<HTMLDialogElement>("insights");
    const title = el("insights-title");
    const content = el("insights-content");
    const list = node("div", "breakdown-list");
    content.replaceChildren(list);
    el("insights-scope").textContent = scope;
    if (kind === "people") {
        title.textContent = "Рейтинг авторов";
        if (rows.some(row => row.logs.length)) {
            content.replaceChildren(...ranking(rows, id => { dialog.close(); narrow("author", id); }));
        }
    } else if (kind === "hours") {
        const groups = groupProjects(rows, projects, "spent", true);
        const total = groups.reduce((sum, group) => sum + group.spent, 0);
        title.textContent = "Списано · " + hours(total);
        for (const group of groups) {
            const item = line(group.name, group.key + " · задач " + group.issues, hours(group.spent), group.spent / Math.max(1, total));
            item.onclick = () => { dialog.close(); narrow("project", group.key); };
            list.append(item);
        }
    } else {
        title.textContent = "Задачи · " + rows.length;
        for (const row of rows) {
            const item = line(row.issue.summary, row.issue.key, hours(row.spent));
            item.append(badge(row.issue));
            item.onclick = () => { dialog.close(); open(row); };
            list.append(item);
        }
    }
    if (!list.childElementCount && content.contains(list)) list.append(node("p", "muted", "Нет данных для выбранных условий."));
    dialog.showModal();
    list.scrollTop = 0;
}
