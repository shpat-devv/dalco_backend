using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using DalcoBackend.Models;
using DalcoBackend.Dtos;
using DalcoBackend.Data;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

[ApiController]
[Authorize]
[Route("api/project")]
public class ProjectController(AppDbContext db) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<ProjectResponse>> Create(ProjectCreateDto request)
    {
        var project = new Project
        {
            Name = request.Name,
            Goal = request.Goal,
            Type = request.Type,
            Description = request.Description,
            AiEnabled = request.AiEnabled,
            SupervisorVisible = request.SupervisorVisible,
            WorkerVisible = request.WorkerVisible,
            UpdatedAt = DateTime.UtcNow,
            UserId = User.GetUserId()
        };
        db.Projects.Add(project);
        await db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetProject), new { id = project.Id }, ProjectResponse.From(project));
    }

    [HttpGet]
    public async Task<ActionResult<List<ProjectResponse>>> Get([FromQuery] PageQuery paging)
    {
        var projects = await db.ProjectsVisibleTo(User.GetUserId())
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .Skip(paging.Skip).Take(paging.PageSize)
            .ToListAsync();

        return Ok(projects.Select(ProjectResponse.From));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ProjectResponse>> GetProject(int id)
    {
        var project = await db.ProjectsVisibleTo(User.GetUserId())
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id);

        return project is null ? NotFound() : Ok(ProjectResponse.From(project));
    }

    /// <summary>What is moving and what isn't: totals, and the tasks that need attention first. Owner only.</summary>
    [HttpGet("{id:int}/progress")]
    public async Task<ActionResult<ProjectProgressResponse>> GetProgress(int id, [FromQuery] PageQuery paging)
    {
        var (project, error) = await FindOwned(id);
        if (project is null)
            return error!;

        var tasks = db.Tasks.Where(t => t.ProjectId == id);
        var totals = await tasks.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(),
            Completed = g.Count(t => t.Completed),
            Behind = g.Count(t => t.MissedUpdates > 0),
            Progress = g.Average(t => (double)t.Progress)
        }).FirstOrDefaultAsync();

        var page = await tasks
            .OrderBy(t => t.Completed).ThenByDescending(t => t.MissedUpdates).ThenBy(t => t.Progress).ThenBy(t => t.Id)
            .Skip(paging.Skip).Take(paging.PageSize)
            .Select(t => new TaskProgressResponse(
                t.Id, t.Name, t.Progress, t.Completed, t.NextUpdateDueAt, t.MissedUpdates,
                db.Reports.Count(r => r.TaskId == t.Id),
                db.Reports.Where(r => r.TaskId == t.Id).Max(r => r.CreatedAt),
                null))
            .ToListAsync();

        var taskIds = page.Select(t => t.TaskId).ToArray();
        var latest = await db.TaskAnalyses.AsNoTracking()
            .Where(a => taskIds.Contains(a.TaskId) && !db.TaskAnalyses.Any(b => b.TaskId == a.TaskId && b.Id > a.Id))
            .ToDictionaryAsync(a => a.TaskId, a => new LatestAnalysis(
                a.Id, a.Status.ToString(), a.SuggestedProgress, a.CreatedAt, a.ReviewedAt is not null));
        page = page.Select(t => t with { LatestAnalysis = latest.GetValueOrDefault(t.TaskId) }).ToList();

        return Ok(new ProjectProgressResponse(
            id, totals?.Count ?? 0, totals?.Completed ?? 0, totals?.Behind ?? 0,
            (int)Math.Round(totals?.Progress ?? 0), page));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<ProjectResponse>> UpdateProject(int id, ProjectCreateDto request)
    {
        var (project, error) = await FindOwned(id);
        if (project is null)
            return error!;

        project.Name = request.Name;
        project.Goal = request.Goal;
        project.Type = request.Type;
        project.Description = request.Description;
        project.AiEnabled = request.AiEnabled;
        project.SupervisorVisible = request.SupervisorVisible;
        project.WorkerVisible = request.WorkerVisible;
        project.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        return Ok(ProjectResponse.From(project));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteProject(int id)
    {
        var (project, error) = await FindOwned(id);
        if (project is null)
            return error!;

        // Tasks, their TaskUsers and Reports are removed by the database (cascade delete).
        db.Projects.Remove(project);
        await db.SaveChangesAsync();
        return NoContent();
    }

    // 404 if the caller cannot see the project, 403 if they can see it but do not own it.
    private async Task<(Project? Project, ActionResult? Error)> FindOwned(int id)
    {
        var userId = User.GetUserId();
        var project = await db.ProjectsVisibleTo(userId).FirstOrDefaultAsync(p => p.Id == id);
        if (project is null)
            return (null, NotFound());
        if (project.UserId != userId)
            return (null, Forbid());
        return (project, null);
    }
}
