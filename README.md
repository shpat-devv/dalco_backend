# Dalco

A small project-management demo: owners create projects, split them into tasks, assign a supervisor and workers, and workers file reports on their tasks.

Right now only the backend exists: an **ASP.NET Core (.NET 10) Web API** with EF Core on **PostgreSQL** and JWT authentication. The frontend and deployment are planned (see [Roadmap](#roadmap)).

## Getting started

Requirements: .NET 10 SDK, PostgreSQL and the EF Core CLI (`dotnet tool install --global dotnet-ef`).

1. **Set the JWT signing key** in `DalcoBackend/.env` (template: `.env.example`; at least 64 bytes):
   ```bash
   echo "Jwt__Key=$(openssl rand -base64 64 | tr -d '\n')" > DalcoBackend/.env
   ```
   A real `Jwt__Key` environment variable overrides the file. To send emails, add your [Resend](https://resend.com) key as `RESEND_API_KEY` (see [Email](#email)).
2. **Create the database.** Make a user and a database (the user may create databases, which the tests need):
   ```bash
   sudo -u postgres createuser --createdb --pwprompt dalco
   sudo -u postgres createdb --owner=dalco dalco
   ```
   Add the connection string to `DalcoBackend/.env`, then create the tables:
   ```bash
   echo 'ConnectionStrings__DalcoBackendContext=Host=localhost;Database=dalco;Username=dalco;Password=<password>' >> DalcoBackend/.env
   dotnet ef database update --project DalcoBackend/DalcoBackend.csproj
   ```
3. **Run the API** on http://localhost:5148:
   ```bash
   dotnet run --project DalcoBackend/DalcoBackend.csproj --launch-profile http
   ```

In Development, the OpenAPI document is at `/openapi/v1.json` and the Scalar UI at `/scalar`.

## API overview

All endpoints except register, login, refresh, logout, resend-verification and the email link pages (`/link/...`) need a `Bearer` access token.

| Area | Endpoints |
|------|-----------|
| Users | `POST api/user/register`, `login`, `refresh`, `logout`, `logout-all`, `resend-verification` · `GET api/user` · `DELETE api/user` |
| Projects | `POST/GET api/project` · `GET/PUT/DELETE api/project/{id}` · `GET api/project/{id}/progress` · `POST api/project/{id}/task-suggestions` (AI) |
| Tasks | `POST/GET api/task` (`?projectId=`) · `GET/PUT/DELETE api/task/{id}` · `PATCH api/task/{id}/progress` · `POST api/task/{id}/accept` |
| Task analysis (AI) | `POST/GET api/task/{id}/analysis` · `GET api/task/{id}/analysis/{analysisId}` · `PATCH api/task/{id}/analysis/{analysisId}/review` |
| Reports | `POST/GET api/report` · `GET/DELETE api/report/{id}` |
| Notifications | `GET api/notification` (`?unreadOnly=`) · `PATCH api/notification/{id}/read` |

List endpoints are paged with `?page=&pageSize=` (max 100).

**Who can do what**

- **Owner** of a project can see and change the project and all of its tasks.
- **Supervisor** of a task can see it, update its progress and read its reports.
- **Workers** assigned to a task can see it, accept it and file reports on it.
- Report authors can delete their own reports.

Anything you can't see returns `404`; things you can see but aren't allowed to change return `403`.

**Auth:** access tokens are short-lived JWTs (15 min by default); refresh tokens last 7 days and rotate on every use. Login, register and refresh are rate limited per IP. Settings live under `Jwt` and `RateLimiting` in `appsettings.json`.

## Email

Emails are sent through [Resend](https://resend.com):

- **Verification** on registration. Login returns `403` until the link is confirmed; `POST api/user/resend-verification` sends a new one.
- **Invitation** to every worker when a task is created, or when they are added later, with a link to accept the task without logging in.
- **Reminder** each `updateFrequency` days, while the task isn't completed, to every worker who hasn't reported in that period.
- **No update** to the supervisor when nobody reported in a period, and from the second one in a row also to the project owner.

| Setting | Meaning |
|---------|---------|
| `RESEND_API_KEY` (`.env`) | API key. Required outside Development; without it, Development writes emails to the log. |
| `Email:From` | Sender, set in `appsettings.json`. Its domain must be verified in Resend. |
| `Email:PublicBaseUrl` | Address of this API as users reach it, used in links. Required; `http://localhost:5148` in Development. |
| `Frontend:Url` | Address of the website. Browsers there may call the API (CORS), and the "email confirmed" page links to its login. Empty by default: no other origin is allowed. |
| `Email:RequireVerified` | Block login until the email is verified. `false` in Development, so the `.http` files can log in right away. |

Environment variables work too, e.g. `Email__From`. Emails to reserved test domains such as `example.test` are never sent.

## AI

Claude can help in projects where the owner sets `aiEnabled` (off by default). Project, task and report text is then sent to Anthropic, without the names or emails of users.

- **Task suggestions** (owner): drafts with goals and needed skills. Nothing is saved; edit them and create the ones you want with `POST api/task`.
- **Task analysis** (supervisor and owner, not workers): reads all reports of a task and gives a status, suggested progress, blockers, next steps and how the work fits the project's goal. The task's progress only changes when the supervisor or owner reviews the analysis.

On your own machine, sign in with `ant auth login` ([ant CLI](https://platform.claude.com/docs/en/cli-sdks-libraries/cli/quickstart)); on a server, set `ANTHROPIC_API_KEY`. The model is `Ai:Model`; each user gets `RateLimiting:AiPermitPerHour` requests an hour (default 10). Without credentials the AI endpoints return 503 and everything else works.

## Testing

### Automated tests

```bash
export DALCO_TEST_POSTGRES='Host=localhost;Username=dalco;Password=<password>'
dotnet test --solution DalcoBackend.slnx
```

`tests/DalcoBackend.Tests` is an xUnit project that hosts the API in memory (`WebApplicationFactory`) and tests it over HTTP: auth and tokens, rate limiting, who can see and change projects, tasks and reports, task acceptance and progress, validation, paging, cascade deletes and migrations. It needs a PostgreSQL server but no running API and no `.env`: each test class gets its own temporary database, dropped afterwards, and a random JWT key. Your development database is never touched. The tests also run from Rider's test explorer.

### Manual requests

With the API running on `:5148`, open these files in Rider / the JetBrains HTTP Client and use **Run All Requests in File**:

- `DalcoBackend/HttpTests/Test.http`: full owner / supervisor / worker scenario
- `DalcoBackend/HttpTests/DalcoBackend.http`: user and project edge cases

Each run uses fresh usernames, checks every response status (see the Tests tab) and deletes what it created. Run them in order: later requests use ids and tokens captured from earlier ones. In Development the auth rate limit is raised to 100 per minute so the files can run back to back.

## Project layout

```
DalcoBackend/
  Controllers/   User, Project, Task, Report endpoints
  Data/          AppDbContext and access (visibility) queries
  Dtos/          Request/response records and validation
  Models/        EF Core entities
  Migrations/    EF Core migrations
  Services/      Auth tokens, .env loader, helpers
  HttpTests/     .http request files
  Program.cs     App setup and wiring
tests/
  DalcoBackend.Tests/  xUnit integration tests (in-memory API, temporary PostgreSQL databases)
```

## TODO
- [ ] Test project throughout 
- [ ] Set Up Timed Intervals
    - Configure Timed Intervals
    - Connect with database
    - Configure Task 
- [x] Setup Email API
- [x] Switch to PostgreSQL
- [ ] Docker / docker-compose for API + database
- [ ] GitHub Actions: build and test on every push
- [x] Automated test project (`dotnet test`)
- [ ] Run the tests in CI
