# Dalco Demo

purpose of this is to have a minimal demo of my project.

goal: Create a fullstack web application using .NET Core 10 and angular with crud operation


The project should have the following:

### Models

User Model
Project Model
Task Model
Report Model

### Controllers

User Controller
Project Controller
Task Controller
Report Controller

### Database

PostgreSQL
EF Core Context

### Authentication

JWT Tokens

### Hosting/Deployment/Containerization

AWS
Github Actions
Docker

by the user who owns the project

## HTTP and task API checks

Build the solution and run the isolated end-to-end HTTP checks from the repository root:

```bash
dotnet build DalcoDemo.slnx
dotnet run --project tests/DalcoDemo.HttpTests/DalcoDemo.HttpTests.csproj --no-build
```

The runner creates a uniquely named SQLite database under `tests/DalcoDemo.HttpTests`, applies the EF Core migrations, seeds a task using the old `Tasks.UserId` column, and verifies that the migration preserves that value as `SupervisorId`. It then launches the API against that temporary database and removes the database and SQLite sidecar files when finished; it does not use or alter `DalcoDemo/dalco.db`.

For the JetBrains HTTP Client workflow, start the API on `http://localhost:5148`, then run `DalcoDemo/HttpTests/Test.http`. Each run uses a timestamp in its usernames and project name, captures the created task IDs, exercises task listing, retrieval, update, and cleanup, and avoids the fixed-name collisions from earlier runs.

To migrate the normal development database after pulling schema changes, install the EF Core CLI tool if needed and run `dotnet ef database update --project DalcoDemo/DalcoDemo.csproj` from the repository root. The task supervisor migration renames `Tasks.UserId` to `Tasks.SupervisorId` without dropping existing values.