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
dotnet test --solution DalcoDemo.slnx                          # all tests (xUnit v3, Microsoft.Testing.Platform)
dotnet test --solution DalcoDemo.slnx --filter-class "DalcoDemo.Tests.TaskTests"   # one class
```

The API needs `Jwt__Key` (see Secrets below); `dotnet ef` also runs `Program.cs` and needs it.

In Development, OpenAPI is served at `/openapi/v1.json` and the Scalar UI at `/scalar`.

### Testing

Testing is integration testing over HTTP; there are no unit tests of controllers in isolation.

- **`tests/DalcoDemo.Tests`** (xUnit v3, in the `.slnx`; run it after any behavior change and add tests for new behavior). `global.json` opts `dotnet test` into Microsoft.Testing.Platform, which xUnit v3 4.x requires on the .NET 10+ SDK.
  - `Infrastructure/ApiFactory.cs`: `WebApplicationFactory<Program>` with a temporary SQLite file (migrated on start, deleted on dispose), a random JWT key and a high rate limit, Production environment. Settings go through `UseSetting`, because `Program.cs` reads the JWT key and rate limit before `Build()`. `WithDb` gives direct database access for checks the API doesn't expose.
  - `Infrastructure/Api.cs`: `Api` (send requests; `NewUser`, `NewProject`, `NewTask`, `NewReport`, body builders), `ApiResponse.Expect(status)` (fails with the response body), and `Scenario.Create` (owner, supervisor, two workers, outsider, one project with one task).
  - Test classes derive from `ApiTestBase` (one API and database per class via `IClassFixture`; classes run in parallel). Tests create their own uniquely named users, so they don't depend on order. `RateLimitTests` uses its own factory with a limit of 3. `MigrationTests` checks that all migrations apply, the model has no pending changes, and seeded pre-rename data survives (`Tasks.UserId` → `SupervisorId`, visibility columns, lower-cased usernames).
- **JetBrains HTTP Client**: start the API on `:5148`, then use "Run All Requests in File" on `DalcoDemo/HttpTests/Test.http` (full owner/supervisor/worker scenario) or `DalcoDemo.http` (user/project edge cases). The first request sets a fresh `runId`, each request asserts its status with `client.test`, and the files clean up after themselves. Requests depend on values captured from earlier responses, so run each file top to bottom. `appsettings.Development.json` raises the auth rate limit to 100/min so both files fit in one minute.

## Architecture

Single project `DalcoDemo/` with controller-based routing; all wiring is in `Program.cs` (EF Core SQLite context, JWT bearer auth, `AuthService`, `PasswordHasher<User>`).

- **Controllers** (`api/user`, `api/project`, `api/task`, `api/report`) query `AppDbContext` directly; there's no repository or service layer apart from `AuthService` (tokens). They return response records from `Dtos/` (`ProjectResponse`, `TaskResponse`, ...), never entities, and 201 + Location on create, 204 on delete. List endpoints are paged with `PageQuery` (`?page=&pageSize=`, max 100; the action parameter must not be named `page`, or binding silently ignores `pageSize`). Get the caller's id with `User.GetUserId()` (`Services/ClaimsPrincipalExtensions.cs`).
- **Auth**: `POST api/user/register`, `login`, `refresh` and `logout` are anonymous; everything else is `[Authorize]`. `AuthService` issues short-lived HS512 access JWTs (`Jwt:AccessTokenMinutes`, default 15) with `NameIdentifier` = user id, `Name`, `Role` (new users get `"User"`), plus opaque random refresh tokens stored as SHA-256 hashes in `RefreshTokens` (`Jwt:RefreshTokenDays`, default 7). Refresh rotates the token; presenting an already-rotated token revokes all of that user's refresh tokens. `logout-all` revokes them all. `JwtBearerEvents.OnTokenValidated` in `Program.cs` looks the user up on every request: deleted users are rejected and `Name`/`Role` claims are replaced from the database. Login, register and refresh are rate limited per client IP (`RateLimiting:AuthPermitPerMinute`, default 10). Usernames (no `@`) and emails are stored trimmed and lower-cased, so lookups are case-insensitive; login uses an email lookup when the identifier contains `@`.
- **Secrets**: the signing key is `Jwt__Key` in `DalcoDemo/.env` (gitignored; template in `.env.example`), loaded by `Services/DotEnv.cs` before the builder runs. Real environment variables override the file. Startup fails if the key is missing or under 64 bytes. Issuer, audience and lifetimes are in `appsettings.json` under `Jwt`.
- **Data model**: relationships are **plain `int` id columns without EF navigation properties**, but they are real foreign keys configured in `AppDbContext.OnModelCreating` (`Project.UserId` = owner, `ProjectTask.ProjectId`/`SupervisorId`, `TaskUser` join table for worker assignments, `Report.TaskId/ProjectId/UserId`, `RefreshToken.UserId`). All cascade on delete except `ProjectTask.SupervisorId`, which is nullable and set to null when the supervisor is deleted. Deleting a user, project or task removes dependent rows in the database; don't clean them up by hand. `TaskUsers (TaskId, UserId)` is unique. `Report.ProjectId` duplicates the task's project and is kept in sync in `TaskController.Update`. Controllers still validate references up front (e.g. `TaskController.ValidateReferences`) so bad ids give 400 instead of a constraint error. The task entity class is `ProjectTask` (to avoid clashing with `System.Threading.Tasks.Task`), but its DbSet/table is `Tasks`.
- **Authorization rules**: read access is defined once in `Data/AccessQueries.cs` (`ProjectsVisibleTo`, `TasksVisibleTo`, `ReportsVisibleTo`). Projects: owner, plus task supervisors when `SupervisorVisible` and assigned workers when `WorkerVisible`. Tasks: project owner, supervisor, assigned workers. Reports: author, project owner, task supervisor. Writes: project owner only, except `PATCH api/task/{id}/progress` (supervisor too), report create (assigned workers) and report delete (author). Something the caller cannot see returns 404; visible but not allowed returns 403 (`Forbid()`).
- **Validation** is DataAnnotations (plus `IValidatableObject` for cross-field rules) on the request DTOs only; `[ApiController]` returns 400 problem details automatically, so controllers don't check `ModelState`. Errors are problem+json; outside Development unhandled exceptions return a generic 500.
- **Migrations**: file and class names were tidied, but the ids in `[Migration("...")]` (e.g. `20261207103647_init]`, `20261211100559_test1`) are what databases record, so never change them. `20261211110000_RenameTaskSupervisor.cs` was written by hand (no `.Designer.cs`). Use column renames rather than drop/add so existing data survives, and put data fix-ups (`migrationBuilder.Sql`) before new constraints. `dalco.db` is local and gitignored; create it with `dotnet ef database update`.
