using DalcoBackend.Models;

namespace DalcoBackend.Data;

public static class AccessQueries
{
    /// <summary>Owner, or a supervisor / worker of one of its tasks when the project allows it.</summary>
    public static IQueryable<Project> ProjectsVisibleTo(this AppDbContext db, int userId) =>
        db.Projects.Where(p =>
            p.UserId == userId ||
            (p.SupervisorVisible && db.Tasks.Any(t => t.ProjectId == p.Id && t.SupervisorId == userId)) ||
            (p.WorkerVisible && db.TaskUsers.Any(tu =>
                tu.UserId == userId && db.Tasks.Any(t => t.Id == tu.TaskId && t.ProjectId == p.Id))));

    /// <summary>Project owner, the task's supervisor, or an assigned worker.</summary>
    public static IQueryable<ProjectTask> TasksVisibleTo(this AppDbContext db, int userId) =>
        db.Tasks.Where(t =>
            t.SupervisorId == userId ||
            db.Projects.Any(p => p.Id == t.ProjectId && p.UserId == userId) ||
            db.TaskUsers.Any(tu => tu.TaskId == t.Id && tu.UserId == userId));

    /// <summary>Author, the owner of the report's project, or the task's supervisor.</summary>
    public static IQueryable<Report> ReportsVisibleTo(this AppDbContext db, int userId) =>
        db.Reports.Where(r =>
            r.UserId == userId ||
            db.Projects.Any(p => p.Id == r.ProjectId && p.UserId == userId) ||
            db.Tasks.Any(t => t.Id == r.TaskId && t.SupervisorId == userId));
}
