using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using DalcoDemo.Models;
using DalcoDemo.Dtos;
using DalcoDemo.Data;
using DalcoDemo.Services;

namespace DalcoDemo.Controllers;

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
            AiIntegration = request.AiIntegration,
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

    [HttpPut("{id:int}")]
    public async Task<ActionResult<ProjectResponse>> UpdateProject(int id, ProjectCreateDto request)
    {
        var (project, error) = await FindOwned(id);
        if (project is null)
            return error!;

        project.Name = request.Name;
        project.Goal = request.Goal;
        project.Type = request.Type;
        project.AiIntegration = request.AiIntegration;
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
