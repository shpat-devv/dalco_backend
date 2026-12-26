# Dalco Backend

The REST API behind Dalco, a small project-management app: owners create projects, split them into tasks, assign a supervisor and workers, and workers file reports on their tasks. The API also reminds workers when an update is due, sends emails, and can use Claude to suggest tasks and analyse progress.

| Part | Technology | Where |
|------|------------|-------|
| Backend (this repository) | ASP.NET Core Web API, .NET 10 | [Azure App Service](https://dalco-api-2faa7d.azurewebsites.net) |
| Database | PostgreSQL | Azure Database for PostgreSQL |
| Frontend ([dalco_frontend](https://github.com/shpat-devv/dalco_frontend)) | Angular, Tailwind CSS | [Azure Static Web Apps](https://calm-pebble-04afa340f.5.azurestaticapps.net) |

## Contents

- [Tech stack](#tech-stack)
- [Architecture](#architecture)
- [Project structure](#project-structure)
- [Getting started](#getting-started)
- [Configuration](#configuration)
- [API overview](#api-overview)
- [Email](#email)
- [AI](#ai)
- [Testing](#testing)
- [Hosting](#hosting)
- [Frontend](#frontend)
- [TODO](#todo)

## Tech stack

| Technology | Used for |
|------------|----------|
| [.NET 10](https://dotnet.microsoft.com) / ASP.NET Core | Controller-based Web API, background services, rate limiting |
| [Entity Framework Core 10](https://learn.microsoft.com/ef/core/) with [Npgsql](https://www.npgsql.org/efcore/) | Database access and migrations |
| [PostgreSQL](https://www.postgresql.org) | Database |
| JWT bearer authentication | Access tokens (HS512), with rotating refresh tokens |
| [Resend](https://resend.com) | Sending emails |
| [Claude](https://platform.claude.com/docs) (`Anthropic` SDK) | Task suggestions and task analysis |
| OpenAPI and [Scalar](https://scalar.com) | Interactive API documentation in Development |
| [xUnit v3](https://xunit.net), `WebApplicationFactory` | Integration tests over HTTP |
| Microsoft Azure | Hosting |

## Architecture

```
Angular frontend ──HTTPS, JSON──▶ ASP.NET Core API ──EF Core──▶ PostgreSQL
                                    │
                                    ├──▶ Resend (emails)
                                    └──▶ Claude (AI)
```

- **Controllers** query the database directly through `AppDbContext` and return response records from `Dtos/`, never entities. There is no separate repository layer.
- **Visibility rules** (who can see which project, task or report) are defined once, in `Data/AccessQueries.cs`.
- **Background services** run inside the API process. `TaskDueRunner` checks every minute for tasks that are due for an update; `EmailOutboxRunner` sends queued emails and retries failures.
- **Emails** are saved in the same transaction as the change that causes them, so requests never wait for Resend and no email is lost when it is down.
- **Errors** are returned as `application/problem+json`.

## Project structure

```
DalcoBackend/
  Controllers/   API endpoints, and the pages opened from email links
  Data/          AppDbContext and visibility queries
  Dtos/          Request/response records and validation
  Models/        EF Core entities
  Migrations/    EF Core migrations
  Services/      Auth tokens, email, AI, background services, options, helpers
  HttpTests/     .http request file
  Program.cs     App setup and wiring
tests/
  DalcoBackend.Tests/  xUnit integration tests (in-memory API, temporary PostgreSQL databases)
docs/
  frontend-api.md      API guide for frontend developers
  ai-plan.md           Design notes for the AI features
.env.example           Template for DalcoBackend/.env
DalcoBackend.slnx      Solution file
```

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

## Configuration

Defaults are in `DalcoBackend/appsettings.json`, with changes for Development in `appsettings.Development.json`. Secrets belong in `DalcoBackend/.env`, which is not committed. Real environment variables override both; write nested settings with two underscores, e.g. `Email__From` for `Email:From`.

| Setting | Meaning |
|---------|---------|
| `Jwt__Key` | Required. Signing key for tokens, at least 64 bytes. |
| `ConnectionStrings__DalcoBackendContext` | Required. PostgreSQL connection string. |
| `RESEND_API_KEY` | Required outside Development. See [Email](#email). |
| `ANTHROPIC_API_KEY` | Needed on servers for the AI features. See [AI](#ai). |
| `Jwt:AccessTokenMinutes`, `Jwt:RefreshTokenDays` | Token lifetimes: 15 minutes and 7 days. |
| `RateLimiting:AuthPermitPerMinute` | Login, register, refresh and resend-verification requests per IP address and minute (default 10). |
| `RateLimiting:AiPermitPerHour` | AI requests per user and hour (default 10). |
| `TaskNotifications:PollSeconds` | How often to check for due tasks (default 60). |
| `Ai:Model`, `Ai:TimeoutSeconds` | Claude model and time limit. |
| `Frontend:Url` | Address of the website. Browsers there may call the API (CORS), and the "email confirmed" page links to its login. Empty by default: no other origin is allowed. |
| `Email:*` | See [Email](#email). |

## API overview

This is a summary; [docs/frontend-api.md](docs/frontend-api.md) describes the endpoints in detail.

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

**Auth:** access tokens are short-lived JWTs (15 min by default); refresh tokens last 7 days and rotate on every use. Login, register, refresh and resend-verification are rate limited per IP.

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
| `Email:RequireVerified` | Block login until the email is verified. `false` in Development, so the `.http` file can log in right away. |

Emails to reserved test domains such as `example.test` are never sent.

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

With the API running on `:5148`, open `DalcoBackend/HttpTests/DalcoBackend.http` (user and project edge cases) in Rider / the JetBrains HTTP Client and use **Run All Requests in File**.

Each run uses fresh usernames, checks every response status (see the Tests tab) and deletes what it created. Run the requests in order: later ones use ids and tokens captured from earlier ones. In Development the auth rate limit is raised to 100 per minute so the file can run in one go.

## Hosting

Everything runs on Microsoft Azure:

| Part | Service |
|------|---------|
| API | App Service (Linux, .NET 10): https://dalco-api-2faa7d.azurewebsites.net |
| Database | Azure Database for PostgreSQL, flexible server (PostgreSQL 17) |
| Frontend | Static Web Apps: https://calm-pebble-04afa340f.5.azurestaticapps.net |

The API has no start page, and the OpenAPI document and Scalar UI are only available in Development.

**App settings.** In App Service, set these as environment variables instead of using a `.env` file:

| Variable | Value |
|----------|-------|
| `Jwt__Key` | A signing key of its own, not the one from development |
| `ConnectionStrings__DalcoBackendContext` | Connection string of the Azure database, with `SSL Mode=Require` |
| `RESEND_API_KEY` | Resend API key |
| `ANTHROPIC_API_KEY` | Claude API key, for the AI features |
| `Email__PublicBaseUrl` | Address of the API |
| `Frontend__Url` | Address of the frontend |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true`, so rate limits use the client's IP address and not the one of Azure's proxy |

Keep **Always On** enabled: without it App Service stops an idle API, and reminders and emails stop with it.

**Deploying** is done by hand for now. The app does not apply migrations on startup, so update the database first (its firewall must allow your IP address):

```bash
# 1. Apply new migrations to the Azure database
ConnectionStrings__DalcoBackendContext='<azure connection string>' \
  dotnet ef database update --project DalcoBackend/DalcoBackend.csproj

# 2. Publish and upload the API
dotnet publish DalcoBackend/DalcoBackend.csproj -c Release -o publish
(cd publish && zip -r ../publish.zip .)
az webapp deploy --resource-group <resource-group> --name <app-name> --src-path publish.zip --type zip
```

Delete `publish/` afterwards; it is not in `.gitignore`.

## Frontend

The website is an **Angular** app in its own repository, [dalco_frontend](https://github.com/shpat-devv/dalco_frontend), with its own setup instructions. The endpoints, roles and error handling it relies on are described in [docs/frontend-api.md](docs/frontend-api.md).

During development its dev server on `http://localhost:4200` forwards `/api` to the API on `http://localhost:5148`. In production it calls the API directly, which `Frontend__Url` allows (CORS).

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
