using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using DalcoBackend.Data;
using DalcoBackend.Dtos;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

// AI drafts for a project's tasks. Project owner only. Saves nothing: the owner edits the drafts, picks the
// people and creates the tasks they want with POST api/task.
[ApiController]
[Authorize]
[Route("api/project/{projectId:int}/task-suggestions")]
public class TaskSuggestionController(AppDbContext db, IProjectAi ai, ILogger<TaskSuggestionController> logger) : ControllerBase
{
    [HttpPost]
    [EnableRateLimiting(RateLimits.Ai)]
    public async Task<ActionResult<List<TaskSuggestion>>> Suggest(
        int projectId, TaskSuggestionRequest request, CancellationToken cancellationToken)
    {
        var userId = User.GetUserId();
        var project = await db.ProjectsVisibleTo(userId).AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        if (project is null)
            return NotFound();
        if (project.UserId != userId)
            return Forbid();
        if (!project.AiEnabled)
            return Problem("AI is switched off for this project.", statusCode: StatusCodes.Status409Conflict);

        var existing = await db.Tasks.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .OrderBy(t => t.Id)
            .Select(t => new ExistingTask(t.Name, t.Goal, t.Progress, t.Completed))
            .ToListAsync(cancellationToken);

        var drafts = await ai.SuggestTasksAsync(
            new SuggestionInput(new ProjectContext(project.Name, project.Type, project.Goal, project.Description),
                existing, request.Instructions, request.Count), cancellationToken);

        var usable = drafts.Select(Clean).OfType<TaskSuggestion>().Take(request.Count).ToList();
        if (usable.Count < drafts.Count)
            logger.LogInformation("Left out {Count} of {Total} task drafts.", drafts.Count - usable.Count, drafts.Count);
        if (usable.Count == 0)
            throw AiException.BadAnswer();

        return Ok(usable);
    }

    // Null when POST api/task would refuse the draft; the AI's schema can't enforce lengths or ranges.
    private static TaskSuggestion? Clean(TaskSuggestion draft)
    {
        var (name, goal) = (draft.Name.Trim(), draft.Goal.Trim());
        if (name.Length is 0 or > 50 || goal.Length is 0 or > 300 || draft.UpdateFrequency is < 1 or > 365)
            return null;

        var skills = draft.RequiredSkills.Select(s => s.Trim())
            .Where(s => s.Length is > 0 and <= TaskCreateDto.MaxSkillLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(TaskCreateDto.MaxSkills).ToList();
        return draft with { Name = name, Goal = goal, RequiredSkills = skills };
    }
}
