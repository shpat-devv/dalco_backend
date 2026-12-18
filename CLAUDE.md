# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

Minimal demo of a full-stack project-management app. Currently only the ASP.NET Core (.NET 10) Web API exists; the README's target stack (Angular frontend, PostgreSQL, Docker, AWS, GitHub Actions) is not implemented yet. The API uses **SQLite** (`DalcoDemo/dalco.db`, gitignored, connection string `DalcoDemoContext` in `appsettings.json`), not PostgreSQL.

## Commands

Run from the repository root.

```bash
dotnet build DalcoDemo.slnx                                   # build API + test runner
dotnet run --project DalcoDemo/DalcoDemo.csproj --launch-profile http   # API on http://localhost:5148
dotnet ef database update --project DalcoDemo/DalcoDemo.csproj          # apply migrations to dalco.db
dotnet ef migrations add <Name> --project DalcoDemo/DalcoDemo.csproj    # new migration
dotnet run --project tests/DalcoDemo.HttpTests/DalcoDemo.HttpTests.csproj  # end-to-end checks
```

The API needs `Jwt__Key` (see Secrets below); `dotnet ef` also runs `Program.cs` and needs it.

In Development, OpenAPI is served at `/openapi/v1.json` and the Scalar UI at `/scalar`.

### Testing

There is no unit-test framework. Testing is end-to-end over HTTP:

- **`tests/DalcoDemo.HttpTests`** (in the `.slnx`; run it after any behavior change): a console runner that creates a temporary SQLite database, checks the `Tasks.UserId` → `SupervisorId` migration with seeded data, hosts the API in-process with `WebApplicationFactory` (own random JWT key, raised rate limit, Production environment) and runs PASS/FAIL checks for auth, access rules, validation, paging and cascades. Exit code 1 on failure. Add a `Check(...)` there for new behavior.
- **JetBrains HTTP Client**: start the API on `:5148`, then run `DalcoDemo/HttpTests/Test.http` (full owner/supervisor/worker scenario) or `DalcoDemo.http` (user/project edge cases). Requests are ordered and depend on variables captured from earlier responses, so run each file top to bottom. Expected statuses are in the request comments.

## Architecture

Single project `DalcoDemo/` with controller-based routing; all wiring is in `Program.cs` (EF Core SQLite context, JWT bearer auth, `AuthService`, `PasswordHasher<User>`).

- **Controllers** (`api/user`, `api/project`, `api/task`, `api/report`) query `AppDbContext` directly; there's no repository or service layer apart from `AuthService` (tokens). They return response records from `Dtos/` (`ProjectResponse`, `TaskResponse`, ...), never entities, and 201 + Location on create, 204 on delete. List endpoints are paged with `PageQuery` (`?page=&pageSize=`, max 100; the action parameter must not be named `page`, or binding silently ignores `pageSize`). Get the caller's id with `User.GetUserId()` (`Services/ClaimsPrincipalExtensions.cs`).
- **Auth**: `POST api/user/register`, `login`, `refresh` and `logout` are anonymous; everything else is `[Authorize]`. `AuthService` issues short-lived HS512 access JWTs (`Jwt:AccessTokenMinutes`, default 15) with `NameIdentifier` = user id, `Name`, `Role` (new users get `"User"`), plus opaque random refresh tokens stored as SHA-256 hashes in `RefreshTokens` (`Jwt:RefreshTokenDays`, default 7). Refresh rotates the token; presenting an already-rotated token revokes all of that user's refresh tokens. `logout-all` revokes them all. `JwtBearerEvents.OnTokenValidated` in `Program.cs` looks the user up on every request: deleted users are rejected and `Name`/`Role` claims are replaced from the database. Login, register and refresh are rate limited per client IP (`RateLimiting:AuthPermitPerMinute`, default 10). Usernames (no `@`) and emails are stored trimmed and lower-cased, so lookups are case-insensitive; login uses an email lookup when the identifier contains `@`.
- **Secrets**: the signing key is `Jwt__Key` in `DalcoDemo/.env` (gitignored; template in `.env.example`), loaded by `Services/DotEnv.cs` before the builder runs. Real environment variables override the file. Startup fails if the key is missing or under 64 bytes. Issuer, audience and lifetimes are in `appsettings.json` under `Jwt`.
- **Data model**: relationships are **plain `int` id columns without EF navigation properties**, but they are real foreign keys configured in `AppDbContext.OnModelCreating` (`Project.UserId` = owner, `ProjectTask.ProjectId`/`SupervisorId`, `TaskUser` join table for worker assignments, `Report.TaskId/ProjectId/UserId`, `RefreshToken.UserId`). All cascade on delete except `ProjectTask.SupervisorId`, which is nullable and set to null when the supervisor is deleted. Deleting a user, project or task removes dependent rows in the database; don't clean them up by hand. `TaskUsers (TaskId, UserId)` is unique. `Report.ProjectId` duplicates the task's project and is kept in sync in `TaskController.Update`. Controllers still validate references up front (e.g. `TaskController.ValidateReferences`) so bad ids give 400 instead of a constraint error. The task entity class is `ProjectTask` (to avoid clashing with `System.Threading.Tasks.Task`), but its DbSet/table is `Tasks`.
- **Authorization rules**: read access is defined once in `Data/AccessQueries.cs` (`ProjectsVisibleTo`, `TasksVisibleTo`, `ReportsVisibleTo`). Projects: owner, plus task supervisors when `SupervisorVisible` and assigned workers when `WorkerVisible`. Tasks: project owner, supervisor, assigned workers. Reports: author, project owner, task supervisor. Writes: project owner only, except `PATCH api/task/{id}/progress` (supervisor too), report create (assigned workers) and report delete (author). Something the caller cannot see returns 404; visible but not allowed returns 403 (`Forbid()`).
- **Validation** is DataAnnotations (plus `IValidatableObject` for cross-field rules) on the request DTOs only; `[ApiController]` returns 400 problem details automatically, so controllers don't check `ModelState`. Errors are problem+json; outside Development unhandled exceptions return a generic 500.
- **Migrations**: file and class names were tidied, but the ids in `[Migration("...")]` (e.g. `20261207103647_init]`, `20261211100559_test1`) are what databases record, so never change them. `20261211110000_RenameTaskSupervisor.cs` was written by hand (no `.Designer.cs`). Use column renames rather than drop/add so existing data survives, and put data fix-ups (`migrationBuilder.Sql`) before new constraints. `dalco.db` is local and gitignored; create it with `dotnet ef database update`.
