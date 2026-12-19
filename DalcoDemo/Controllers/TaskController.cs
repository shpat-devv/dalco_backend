using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using DalcoDemo.Models;
using DalcoDemo.Dtos;
using DalcoDemo.Data;
using DalcoDemo.Services;

namespace DalcoDemo.Controllers;

// Read: project owner, supervisor, assigned workers (AccessQueries.TasksVisibleTo).
// Write: project owner; progress also by the supervisor. Invisible tasks are 404, visible but not allowed 403.
[ApiController]
[Authorize]
[Route("api/task")]
public class TaskController(AppDbContext db) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<TaskOwnerResponse>> Create(TaskCreateDto request)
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
        };

        // Two saves (the assignments need the generated task id), one transaction.
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Tasks.Add(task);
        await db.SaveChangesAsync();

        var taskUsers = new List<TaskUser>();
        foreach (var workerId in request.WorkerIds)
            taskUsers.Add(new TaskUser { TaskId = task.Id, UserId = workerId, Accepted = false });

        db.TaskUsers.AddRange(taskUsers);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return CreatedAtAction(nameof(Get), new { id = task.Id }, TaskWorkerResponse.From(task, request.WorkerIds));
    }

    [HttpGet("{taskId}/accept")]
    public async Task<ActionResult<TaskWorkerResponse>> AcceptTask(int taskId)
    {
        var taskUser = await db.TaskUsers.FirstOrDefaultAsync(tu => tu.TaskId == taskId && tu.UserId == User.GetUserId());
        if (taskUser is null)
            return NotFound();

        taskUser.Accepted = true;
        await db.SaveChangesAsync();

        return Ok();
    }

    [HttpGet]
    public async (Task<ActionResult<List<TaskOwnerResponse>>>, Task<List<TaskWorkerResponse>>)GetAll([FromQuery] PageQuery paging, [FromQuery] int? projectId)
    {
        //Default query, if a project is specified, filter by project, otherwise, return all tasks visible to the user
        var query = db.TasksVisibleTo(User.GetUserId()).AsNoTracking();
        if (projectId is not null)
            query = query.Where(t => t.ProjectId == projectId);

        //Get all tasks using the query
        var tasks = await query
            .OrderBy(t => t.Id)
            .Skip(paging.Skip).Take(paging.PageSize)
            .ToListAsync();

        //Convert to int array
        var taskIds = tasks.Select(t => t.Id).ToArray();
        
        //Get workers
        var workers = (await db.TaskUsers
                .Where(tu => taskIds.Contains(tu.TaskId))
                .Select(tu => new { tu.TaskId, tu.UserId })
                .ToListAsync())
            .ToLookup(tu => tu.TaskId, tu => tu.UserId);
        
        
        var returnTasks = tasks.Select(t => TaskResponse.From(t, workers[t.Id].ToList())).ToList();
        
        if (workers.Contains(User.GetUserId()))
            returnTasks = returnTasks.Where(t => workers[t.Id].Contains(User.GetUserId())).ToList();
        
        return Ok(returnTasks);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TaskResponse>> Get(int id)
    {
        var task = await db.TasksVisibleTo(User.GetUserId()).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        return Ok(TaskResponse.From(task, await WorkerIdsOf(id)));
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
        task.UpdateFrequency = request.UpdateFrequency;
        task.UpdatedAt = DateTime.UtcNow;
        task.Progress = request.Progress;
        task.Completed = request.Completed;
        task.ProjectId = request.ProjectId;
        task.SupervisorId = request.SupervisorId;

        // Sync assignments: drop workers no longer listed, add new ones. (TaskId, UserId) is unique.
        var current = await db.TaskUsers.Where(tu => tu.TaskId == id).ToListAsync();
        db.TaskUsers.RemoveRange(current.Where(tu => !request.WorkerIds.Contains(tu.UserId)));
        db.TaskUsers.AddRange(request.WorkerIds
            .Except(current.Select(tu => tu.UserId))
            .Select(workerId => new TaskUser { TaskId = id, UserId = workerId, Accepted = false }));

        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return Ok(TaskResponse.From(task, request.WorkerIds));
    }

    [HttpPatch("{id:int}/progress")]
    public async Task<ActionResult<TaskResponse>> UpdateProgress(int id, TaskProgressDto request)
    {
        var (task, error) = await FindForWrite(id, allowSupervisor: true);
        if (task is null)
            return error!;

        task.Progress = request.Progress;
        task.Completed = request.Completed;
        task.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        return Ok(TaskResponse.From(task, await WorkerIdsOf(id)));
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

    // The target project must be the caller's own, and every referenced user must exist.
    private async Task<ActionResult?> ValidateReferences(TaskCreateDto request)
    {
        var userId = User.GetUserId();
        var project = await db.ProjectsVisibleTo(userId).AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId);
        if (project is null)
            return BadRequest("Project not found.");
        if (project.UserId != userId)
            return Forbid();

        var referencedUserIds = request.WorkerIds.Append(request.SupervisorId).Distinct().ToArray();
        var existingUsers = await db.Users.CountAsync(u => referencedUserIds.Contains(u.Id));
        if (existingUsers != referencedUserIds.Length)
            return BadRequest("Supervisor or worker user not found.");

        return null;
    }

    /* Checks if user has accepted any tasks in the project
    private async Task<bool> CheckTasksAccepted(int projectId, int userId)
    {
        return await db.TaskUsers.AnyAsync(
            tu => tu.UserId == userId && 
                  tu.Accepted && db.Tasks.Any(
                      t => t.Id == tu.TaskId && t.ProjectId == projectId));
    }
    */
    
    private Task<List<int>> WorkerIdsOf(int taskId) =>
        db.TaskUsers.Where(tu => tu.TaskId == taskId).Select(tu => tu.UserId).ToListAsync();
}
