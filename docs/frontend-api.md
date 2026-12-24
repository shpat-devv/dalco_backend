# Frontend guide

Everything a frontend needs to use the Dalco API. **New** marks what was added on 2026-12-24.
Development: API at `http://localhost:5148`, interactive docs at `/scalar`, OpenAPI at `/openapi/v1.json`.

## Not possible yet

These need backend work before the related screens can be finished:

1. **Calls from another origin.** The API has no CORS setup, so a browser app at e.g. `http://localhost:4200` is blocked. In development, use the frontend's dev proxy (forward `/api` to `:5148`).
2. **Finding or naming people.** The API returns only user ids, and no endpoint finds a user by name or email. Assigning a supervisor or workers, and showing who wrote a report, is not usable without it.
3. **Changing account details or a forgotten password.** There are no endpoints.

## Basics

- Send `Authorization: Bearer <accessToken>` everywhere except register, login, refresh, logout and resend-verification.
- Bodies are JSON in camelCase. Times are UTC, ending in `Z`; convert to local time for display.
- Lists take `?page=1&pageSize=50` (max 100) and return a plain array without a total. A page shorter than `pageSize` is the last one.
- `PUT` replaces everything: **send every field**, or `description`, `requiredSkills` and `aiEnabled` are cleared or switched off.

### Sign-in

- Access tokens last 15 minutes, refresh tokens 7 days. On a `401`, call `refresh` once and repeat the request.
- Each refresh token works once. **Never send two refresh requests at the same time** (parallel requests, several tabs): using an old token again signs the user out everywhere.
- Login gives `403` when the email isn't verified: offer "Send again" (`resend-verification`). The links in emails open pages served by the API, so the frontend needs none.

### Errors

Errors are `application/problem+json`. Show `detail` when present. Validation errors have `errors`, by field name in PascalCase:

```json
{ "status": 400, "title": "One or more validation errors occurred.", "errors": { "Name": ["..."] } }
```

| Status | Meaning |
|---|---|
| 400 | Invalid input |
| 401 | Not signed in, or the token expired |
| 403 | You can see it but not do this |
| 404 | Doesn't exist, or you can't see it |
| 409 | Conflict: name or email taken, AI switched off, a newer analysis exists, or changed by someone else |
| 429 | Too many attempts (sign-in: 10 a minute; AI: 10 an hour per user) |
| 502, 503 | AI gave no usable answer, or isn't available. Offer "Try again" |

## Who sees what

Roles are per project and task, not per account. Compare the signed-in user's id (`GET /api/user`) with `project.ownerId`, `task.supervisorId` and `task.workerIds`. One person can have several roles.

| Action | Owner | Supervisor | Worker |
|---|---|---|---|
| See the project | yes | if `supervisorVisible` | if `workerVisible` |
| Edit project; create, edit, delete tasks | yes | no | no |
| Project progress page (**new**) | yes | no | no |
| Get AI task suggestions (**new**) | yes | no | no |
| Change a task's progress | yes | yes | no |
| Run, read and review an AI analysis (**new**) | yes | yes | no |
| Accept a task, write reports | no | no | yes |
| Read a task's reports | all | all | own only |

## Endpoints

### New

| Method and path | Body | Returns |
|---|---|---|
| `GET /api/project/{id}/progress` (paged) | | `ProjectProgress` |
| `POST /api/project/{id}/task-suggestions` | `{ instructions?: string (max 1000), count?: 1-10 (default 6) }` | `TaskSuggestion[]`, not saved |
| `POST /api/task/{id}/analysis` | none | `201 TaskAnalysis`, or `200` with the latest one if nothing changed |
| `GET /api/task/{id}/analysis` (paged) | | `TaskAnalysis[]`, newest first |
| `GET /api/task/{id}/analysis/{analysisId}` | | `TaskAnalysis` |
| `PATCH /api/task/{id}/analysis/{analysisId}/review` | `{ progress, completed, note?: string (max 300) }` | `TaskAnalysis`; also sets the task's progress |
| `POST /api/task/{id}/accept` (replaces the `GET`) | none | `204` |

### Existing

| Method and path | Body | Returns |
|---|---|---|
| `POST /api/user/register` | `{ username, email, password }` | `201 User` |
| `POST /api/user/login` | `{ usernameOrEmail, password }` | `Tokens` |
| `POST /api/user/refresh` | `{ refreshToken }` | `Tokens` |
| `POST /api/user/logout` | `{ refreshToken }` | `204` |
| `POST /api/user/logout-all` | none | `204` |
| `POST /api/user/resend-verification` | `{ email }` | `202` |
| `GET /api/user` | | `User` |
| `DELETE /api/user` | | `204`; also deletes the user's projects |
| `GET /api/project` (paged), `GET /api/project/{id}` | | `Project[]`, `Project` |
| `POST /api/project`, `PUT /api/project/{id}` | `ProjectInput` | `201` / `200 Project` |
| `DELETE /api/project/{id}` | | `204`; also deletes its tasks and reports |
| `GET /api/task?projectId=` (paged), `GET /api/task/{id}` | | `Task[]`, `Task` |
| `POST /api/task`, `PUT /api/task/{id}` | `TaskInput` | `201` / `200 Task` |
| `PATCH /api/task/{id}/progress` | `{ progress, completed }` | `Task` |
| `DELETE /api/task/{id}` | | `204` |
| `GET /api/report?taskId=` (paged), `GET /api/report/{id}` | | `Report[]`, `Report` |
| `POST /api/report` | `{ taskId, message, difficulties }` (300 characters each, both required) | `201 Report` |
| `DELETE /api/report/{id}` | | `204`; author only |
| `GET /api/notification?unreadOnly=` (paged) | | `Notification[]`, newest first |
| `PATCH /api/notification/{id}/read` | none | `204` |

## Types

```ts
type User = { id: number; username: string; email: string; role: string; emailVerified: boolean };
type Tokens = { accessToken: string; accessTokenExpiresAt: string; refreshToken: string; refreshTokenExpiresAt: string };

type ProjectInput = {
  name: string;                 // max 50
  goal: string;                 // max 400
  type: string;                 // max 50
  supervisorVisible: boolean;
  workerVisible: boolean;
  description?: string | null;  // new, max 4000; more detail gives better AI suggestions
  aiEnabled?: boolean;          // new, false when left out
};
type Project = Required<ProjectInput> & { id: number; ownerId: number; updatedAt: string };

type TaskInput = {
  name: string;                 // max 50
  goal: string;                 // max 300
  updateFrequency: number;      // days between reports, 1-365
  progress: number;             // 0-100
  completed: boolean;           // only with progress 100
  projectId: number;
  supervisorId: number;
  workerIds: number[];          // 1-100, unique
  requiredSkills?: string[];    // new, max 10, each max 50
};
type Task = {
  id: number; name: string; goal: string; updateFrequency: number; updatedAt: string;
  progress: number; completed: boolean; projectId: number;
  supervisorId: number | null;      // null when that account was deleted
  nextUpdateDueAt: string | null;   // null when completed
  missedUpdates: number;            // new: periods in a row without any report
  requiredSkills: string[];         // new
  workerIds: number[];
  acceptedWorkerIds?: number[];     // only for the project owner
  accepted?: boolean;               // for everyone else: did I accept it
};

type Report = {
  id: number; message: string; difficulties: string; taskId: number; projectId: number; authorId: number;
  createdAt: string | null;         // new; null for old reports
};
type Notification = { id: number; taskId: number; taskName: string; dueAt: string; readAt: string | null };

// All new:
type AnalysisStatus = "OnTrack" | "AtRisk" | "OffTrack" | "NotEnoughInformation";
type ProjectProgress = {
  projectId: number; taskCount: number; tasksCompleted: number;
  tasksBehind: number;              // tasks with missedUpdates > 0
  averageProgress: number;          // 0-100
  tasks: {                          // paged; tasks nobody reports on come first
    taskId: number; name: string; progress: number; completed: boolean; nextUpdateDueAt: string | null;
    missedUpdates: number; reportCount: number; lastReportAt: string | null;
    latestAnalysis: { id: number; status: AnalysisStatus; suggestedProgress: number | null; createdAt: string; reviewed: boolean } | null;
  }[];
};
type TaskSuggestion = { name: string; goal: string; updateFrequency: number; requiredSkills: string[]; reason: string };
type TaskAnalysis = {
  id: number; taskId: number; createdAt: string; status: AnalysisStatus;
  suggestedProgress: number | null; // null when the reports don't support a number
  summary: string;
  alignment: string | null;         // null when the project is hidden from supervisors
  blockers: { text: string; reportIds: number[] }[];
  nextSteps: string[]; reportCount: number;
  reviewedAt: string | null; reviewedByUserId: number | null; reviewNote: string | null;
};
```

## Screens to add or change

1. **Project form:** add a description field and an "Allow AI" switch that says project, task and report text is sent to Anthropic. Off by default.
2. **Project progress (owner's main page):** totals on top, then the task list as delivered. Make `missedUpdates > 0`, the analysis status and "analysis not reviewed" easy to spot.
3. **Suggest tasks (owner):** optional instructions and a count, then editable cards. The owner changes the text, picks a supervisor and workers, and adds each one with `POST /api/task`. Drafts are lost when the page closes, so warn before leaving.
4. **Task page, supervisor and owner:** an "Analyse progress" button, the latest analysis, and older ones below. Link each blocker to its reports.
5. **Review:** a form filled in with `suggestedProgress` (or the current progress when null), which can be changed, plus a note. Say that saving updates the task. Only the latest analysis can be reviewed.
6. **Task form and page:** required skills, and how many updates were missed.
7. **Reports:** show the date, or "Date unknown".
8. **Worker's start page:** tasks to accept, tasks due next, unread notifications.

### AI requests

- They usually take 4 to 7 seconds and can take 90. Show progress, disable the button and don't set a shorter timeout.
- Hide the AI buttons when `aiEnabled` is false. A supervisor can't always read the project; in that case show the button and handle the `409`.
- Every click counts towards the 10 an hour, even when the same analysis comes back.
- Label the results as AI-generated, and show them as text, never as HTML.
