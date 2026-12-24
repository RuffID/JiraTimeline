export interface ExportQuery {
    version: string;
    start: string;
    end: string;
    done: boolean;
    created: boolean;
    all: boolean;
    timeZone: string;
    keys: string[];
    author: string | null;
    authors: string[] | null;
    filters: string | null;
    entries: number;
    seconds: number;
    projectKeys: string[] | null;
}

export interface IssueComment {
    id: string;
    author: string;
    authorId: string | null;
    created: string;
    updated: string | null;
    text: string;
}
export interface CommentPage { start: number; total: number; comments: IssueComment[]; removedIds?: string[] }
export interface CachedComment<T> { value: T; loadedAt: string }

export interface Entry {
    id: string;
    started: string;
    seconds: number;
    authorId: string;
    author: string;
}

export interface StatusValue {
    id: string | null;
    name: string | null;
    color: string | null;
}

export interface StatusHistory {
    observedAt: string;
    changes: { changeId: string; at: string; from: StatusValue; to: StatusValue }[];
}

export interface IssueDescription {
    body: { source: unknown; text: string } | null;
}

export interface Issue {
    key: string;
    jiraId: string | null;
    contentRevision: string | null;
    history: StatusHistory | null;
    summary: string;
    project: string;
    type: string;
    typeId: string | null;
    status: string;
    statusId: string | null;
    statusColor: string | null;
    priority: string;
    priorityColor: string | null;
    assigneeId: string;
    assignee: string;
    created: string;
    resolved: string | null;
    byStatus: boolean;
    entries: Entry[];
}

export interface JiraProject { id: string; key: string; name: string }
export interface Participant {
    id: string; name: string; assigned: number; logs: number; active?: boolean | null; hasAvatar?: boolean;
}
export type Labels = Pick<Issue, "type" | "typeId" | "priority" | "priorityColor" | "status" | "statusId" | "statusColor">;
export interface ReportIndex {
    tasks: number; entries: number; users: number; participants: Participant[]; labels: Labels[]; unassigned: boolean;
}
export interface Report {
    site: string; updated: string | null; issues: Issue[]; projects: JiraProject[] | null;
    version: string; previousUpdated: string | null; warning: string | null; index: ReportIndex | null; more: boolean;
}
export interface CatalogPage {
    count: number;
    items: { key: string; name: string; typeId: string | null; type: string | null; status: string | null;
        statusColor: string | null; authorId: string | null; started: string | null; seconds: number; active: boolean | null }[];
}
export interface SyncState {
    running: boolean; projectsOnly: boolean; count: number; revision: number; error: string | null;
    scheduled: boolean; projects: number; version: string; restoring: boolean;
    full: boolean; incremental: boolean; refreshingIssue: boolean; checkedAt: string | null;
}
export interface ScheduleSettings { enabled: boolean; time: string; serverTime: string; zone: string }
export interface Session { authenticated: boolean; token: string; imageScope: string | null }
export interface ImageVersions {
    projects: Record<string, string | null>;
    types: Record<string, string | null>;
    avatars: Record<string, string | null>;
}
