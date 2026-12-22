export interface IssueComment {
    id: string;
    author: string;
    authorId: string | null;
    created: string;
    updated: string | null;
    text: string;
}
export interface CommentPage { start: number; total: number; comments: IssueComment[] }

export interface Entry {
    id: string;
    started: string;
    seconds: number;
    authorId: string;
    author: string;
}

export interface Issue {
    key: string;
    summary: string;
    project: string;
    type: string;
    typeId: string | null;
    status: string;
    statusColor: string | null;
    priority: string;
    priorityColor: string | null;
    assigneeId: string;
    assignee: string;
    created: string;
    resolved: string;
    byStatus: boolean;
    entries: Entry[];
}

export interface JiraProject { id: string; key: string; name: string }
export interface Report { site: string; updated: string | null; issues: Issue[]; projects: JiraProject[] | null }
export interface SyncState {
    running: boolean; projectsOnly: boolean; count: number; revision: number; error: string | null;
    scheduled: boolean; projects: number;
}
export interface ScheduleSettings { enabled: boolean; time: string; serverTime: string; zone: string }
export interface Session { authenticated: boolean; token: string }
