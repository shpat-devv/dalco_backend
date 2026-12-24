using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using DalcoBackend.Models;
using DalcoBackend.Dtos;
using DalcoBackend.Data;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

// Read: project owner, supervisor, assigned workers (AccessQueries.TasksVisibleTo).
// Write: project owner; progress also by the supervisor. Invisible tasks are 404, visible but not allowed 403.
[ApiController]
[Authorize]
[Route("api/task")]
public class TaskController(AppDbContext db, EmailOutbox outbox, EmailOutboxRunner outboxRunner) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<TaskResponse>> Create(TaskCreateDto request)
    {
        var referenceError = await ValidateReferences(request);
        if (referenceError is not null)
            return referenceError;

        var task = new ProjectTask
        {
            Name = request.Name,
            Goal = request.Goal,
            UpdateFrequency = request.UpdateFrequency,
            UpdatedAt = DateTime.UtcNow,
            Progress = request.Progress,
            Completed = request.Completed,
            ProjectId = request.ProjectId,
            SupervisorId = request.SupervisorId,
            RequiredSkills = Skills(request),
        };
        task.Reschedule(restart: true);

        // Several saves (assignments need the task id, invitations the assignment ids), one transaction.
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Tasks.Add(task);
        await db.SaveChangesAsync();

        var taskUsers = new List<TaskUser>();
        foreach (var workerId in request.WorkerIds)
            taskUsers.Add(new TaskUser { TaskId = task.Id, UserId = workerId, Accepted = false });

        db.TaskUsers.AddRange(taskUsers);
        await db.SaveChangesAsync();
        await outbox.AddInvitationsAsync(task, taskUsers);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        outboxRunner.Wake();

        return CreatedAtAction(nameof(Get), new { id = task.Id }, await ToResponse(task));
    }

    // POST is the one to use. GET changes data too and only remains for existing clients.
    [HttpPost("{taskId:int}/accept")]
    [HttpGet("{taskId:int}/accept")]
    public async Task<IActionResult> AcceptTask(int taskId)
    {
        var taskUser = await db.TaskUsers.FirstOrDefaultAsync(tu => tu.TaskId == taskId && tu.UserId == User.GetUserId());
        if (taskUser is null)
            return NotFound();

        taskUser.Accepted = true;
        await db.SaveChangesAsync();

        return NoContent();
    }

    [HttpGet]
    public async Task<ActionResult<List<TaskResponse>>> GetAll([FromQuery] PageQuery paging, [FromQuery] int? projectId)
    {
        var query = db.TasksVisibleTo(User.GetUserId()).AsNoTracking();
        if (projectId is not null)
            query = query.Where(t => t.ProjectId == projectId);

        var tasks = await query
            .OrderBy(t => t.Id)
            .Skip(paging.Skip).Take(paging.PageSize)
            .ToListAsync();

        return Ok(await ToResponses(tasks));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TaskResponse>> Get(int id)
    {
        var task = await db.TasksVisibleTo(User.GetUserId()).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        return Ok(await ToResponse(task));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<TaskResponse>> Update(int id, TaskCreateDto request)
    {
        var (task, error) = await FindForWrite(id, allowSupervisor: false);
        if (task is null)
            return error!;

        var referenceError = await ValidateReferences(request);
        if (referenceError is not null)
            return referenceError;

        await using var transaction = await db.Database.BeginTransactionAsync();

        // Reports carry a copy of the project id; keep it correct when the task moves.
        if (task.ProjectId != request.ProjectId)
            await db.Reports.Where(r => r.TaskId == id)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProjectId, request.ProjectId));

        task.Name = request.Name;
        task.Goal = request.Goal;
        var frequencyChanged = task.UpdateFrequency != request.UpdateFrequency;
        task.UpdateFrequency = request.UpdateFrequency;
        task.UpdatedAt = DateTime.UtcNow;
        task.Progress = request.Progress;
        task.Completed = request.Completed;
        task.ProjectId = request.ProjectId;
        task.SupervisorId = request.SupervisorId;
        task.RequiredSkills = Skills(request);
        task.Reschedule(restart: frequencyChanged);

        // Sync assignments: drop workers no longer listed, add new ones. (TaskId, UserId) is unique.
        var current = await db.TaskUsers.Where(tu => tu.TaskId == id).ToListAsync();
        db.TaskUsers.RemoveRange(current.Where(tu => !request.WorkerIds.Contains(tu.UserId)));
        var added = request.WorkerIds
            .Except(current.Select(tu => tu.UserId))
            .Select(workerId => new TaskUser { TaskId = id, UserId = workerId, Accepted = false })
            .ToList();
        db.TaskUsers.AddRange(added);

        await db.SaveChangesAsync();
        await outbox.AddInvitationsAsync(task, added);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        outboxRunner.Wake();

        return Ok(await ToResponse(task));
    }

    [HttpPatch("{id:int}/progress")]
    public async Task<ActionResult<TaskResponse>> UpdateProgress(int id, TaskProgressDto request)
    {
        var (task, error) = await FindForWrite(id, allowSupervisor: true);
        if (task is null)
            return error!;

        task.SetProgress(request.Progress, request.Completed);
        await db.SaveChangesAsync();

        return Ok(await ToResponse(task));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var (task, error) = await FindForWrite(id, allowSupervisor: false);
        if (task is null)
            return error!;

        // TaskUsers and Reports for this task are removed by the database (cascade delete).
        db.Tasks.Remove(task);
        await db.SaveChangesAsync();
        return NoContent();
    }

    private async Task<(ProjectTask? Task, ActionResult? Error)> FindForWrite(int id, bool allowSupervisor)
    {
        var userId = User.GetUserId();
        var task = await db.TasksVisibleTo(userId).FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return (null, NotFound());

        var allowed = (allowSupervisor && task.SupervisorId == userId) ||
                      await db.Projects.AnyAsync(p => p.Id == task.ProjectId && p.UserId == userId);
        return allowed ? (task, null) : (null, Forbid());
    }

    private static List<string> Skills(TaskCreateDto request) =>
        (request.RequiredSkills ?? []).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // The target project must be the caller's own, and every referenced user must exist.
    private async Task<ActionResult?> ValidateReferences(TaskCreateDto request)
    {
        var userId = User.GetUserId();
        var project = await db.ProjectsVisibleTo(userId).AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId);
        if (project is null)
            return Problem("Project not found.", statusCode: StatusCodes.Status400BadRequest);
        if (project.UserId != userId)
            return Forbid();

        var referencedUserIds = request.WorkerIds.Append(request.SupervisorId).Distinct().ToArray();
        var existingUsers = await db.Users.CountAsync(u => referencedUserIds.Contains(u.Id));
        if (existingUsers != referencedUserIds.Length)
            return Problem("Supervisor or worker user not found.", statusCode: StatusCodes.Status400BadRequest);

        return null;
    }
    
    // The project owner gets the ids of the workers who accepted (TaskOwnerResponse); anyone else who can
    // see the task (supervisor, worker) gets whether they accepted it themselves (TaskUserResponse).
    private async Task<List<TaskResponse>> ToResponses(IReadOnlyList<ProjectTask> tasks)
    {
        var userId = User.GetUserId();
        var taskIds = tasks.Select(t => t.Id).Distinct().ToArray();
        var projectIds = tasks.Select(t => t.ProjectId).Distinct().ToArray();

        var assignments = (await db.TaskUsers.AsNoTracking()
                .Where(tu => taskIds.Contains(tu.TaskId))
                .ToListAsync())
            .ToLookup(tu => tu.TaskId);

        var ownedProjectIds = (await db.Projects
                .Where(p => projectIds.Contains(p.Id) && p.UserId == userId)
                .Select(p => p.Id)
                .ToListAsync())
            .ToHashSet();

        return tasks.Select(TaskResponse (t) =>
        {
            var taskUsers = assignments[t.Id].ToList();
            var workerIds = taskUsers.Select(tu => tu.UserId).ToList();

            if (ownedProjectIds.Contains(t.ProjectId))
                return TaskOwnerResponse.From(t, workerIds,
                    taskUsers.Where(tu => tu.Accepted).Select(tu => tu.UserId).ToList());

            // A supervisor who isn't also an assigned worker has no assignment to accept, so false.
            return TaskUserResponse.From(t, workerIds,
                taskUsers.Any(tu => tu.UserId == userId && tu.Accepted));
        }).ToList();
    }

    private async Task<TaskResponse> ToResponse(ProjectTask task) => (await ToResponses([task]))[0];
}
