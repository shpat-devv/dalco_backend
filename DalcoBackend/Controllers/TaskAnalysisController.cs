using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DalcoBackend.Data;
using DalcoBackend.Dtos;
using DalcoBackend.Models;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

// AI analysis of all reports of a task. Only for the task's supervisor and the project owner: workers can't read
// each other's reports, and an analysis would reveal them. Workers get 403, people who can't see the task 404.
[ApiController]
[Authorize]
[Route("api/task/{taskId:int}/analysis")]
public class TaskAnalysisController(AppDbContext db, IProjectAi ai, IOptions<AiOptions> aiOptions) : ControllerBase
{
    // Raise when the prompt changes, so unchanged tasks are analysed again.
    private const int PromptVersion = 1;

    /// <summary>201 with a new analysis, or 200 with the latest one when nothing changed since.</summary>
    [HttpPost]
    [EnableRateLimiting(RateLimits.Ai)]
    public async Task<ActionResult<TaskAnalysisResponse>> Analyse(int taskId, CancellationToken cancellationToken)
    {
        var (task, error) = await FindTask(taskId);
        if (task is null)
            return error!;

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == task.ProjectId, cancellationToken);
        if (!project.AiEnabled)
            return Problem("AI is switched off for this project.", statusCode: StatusCodes.Status409Conflict);

        var reports = await db.Reports.AsNoTracking()
            .Where(r => r.TaskId == taskId).OrderBy(r => r.Id).ToListAsync(cancellationToken);
        var workers = reports.Select(r => r.UserId).Distinct().ToList();
        var input = new AnalysisInput(
            // Supervisors read the analysis, so it must not draw on a project they may not see.
            project.SupervisorVisible
                ? new ProjectContext(project.Name, project.Type, project.Goal, project.Description)
                : null,
            new TaskContext(task.Name, task.Goal, task.Progress, task.Completed, task.UpdateFrequency, task.MissedUpdates),
            reports.Select(r => new ReportContext(
                r.Id, r.CreatedAt, $"Worker {workers.IndexOf(r.UserId) + 1}", r.Message, r.Difficulties)).ToList());

        var hash = Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { PromptVersion, aiOptions.Value.Model, input })));
        var latest = await Latest(taskId).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (latest?.InputHash == hash)
            return Ok(TaskAnalysisResponse.From(latest));

        var now = DateTime.UtcNow;
        var result = reports.Count == 0
            ? new AnalysisResult(AnalysisStatus.NotEnoughInformation, null,
                "There are no reports on this task yet.", null, [], ["Ask the workers for a first report."])
            : await ai.AnalyseTaskAsync(input, now,
                latest is null
                    ? null
                    : new PreviousAnalysis(latest.CreatedAt, latest.Status, latest.SuggestedProgress, latest.Summary),
                cancellationToken);

        var reportIds = reports.Select(r => r.Id).ToHashSet();
        var analysis = new TaskAnalysis
        {
            TaskId = taskId,
            CreatedAt = now,
            Status = result.Status,
            SuggestedProgress = result.SuggestedProgress is >= 0 and <= 100 ? result.SuggestedProgress : null,
            Summary = result.Summary,
            Alignment = input.Project is null ? null : result.Alignment,
            Blockers = result.Blockers
                .Select(b => b with { ReportIds = b.ReportIds.Where(reportIds.Contains).Distinct().ToArray() }).ToList(),
            NextSteps = result.NextSteps.ToList(),
            ReportCount = reports.Count,
            InputHash = hash,
            RequestedByUserId = User.GetUserId()
        };
        db.TaskAnalyses.Add(analysis);
        await db.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(Get), new { taskId, id = analysis.Id }, TaskAnalysisResponse.From(analysis));
    }

    /// <summary>Newest first.</summary>
    [HttpGet]
    public async Task<ActionResult<List<TaskAnalysisResponse>>> GetAll(int taskId, [FromQuery] PageQuery paging)
    {
        var (task, error) = await FindTask(taskId);
        if (task is null)
            return error!;

        var analyses = await Latest(taskId).AsNoTracking().Skip(paging.Skip).Take(paging.PageSize).ToListAsync();
        return Ok(analyses.Select(TaskAnalysisResponse.From));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<TaskAnalysisResponse>> Get(int taskId, int id)
    {
        var (task, error) = await FindTask(taskId);
        if (task is null)
            return error!;

        var analysis = await Latest(taskId).AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
        return analysis is null ? NotFound() : Ok(TaskAnalysisResponse.From(analysis));
    }

    /// <summary>
    /// The person's check of the latest analysis. Sets the task's progress to what they enter, which may differ
    /// from the suggestion.
    /// </summary>
    [HttpPatch("{id:int}/review")]
    public async Task<ActionResult<TaskAnalysisResponse>> Review(int taskId, int id, AnalysisReviewDto request)
    {
        var (task, error) = await FindTask(taskId);
        if (task is null)
            return error!;

        var analysis = await Latest(taskId).FirstOrDefaultAsync(a => a.Id == id);
        if (analysis is null)
            return NotFound();
        if (await db.TaskAnalyses.AnyAsync(a => a.TaskId == taskId && a.Id > id))
            return Problem("There is a newer analysis. Review that one.", statusCode: StatusCodes.Status409Conflict);

        analysis.ReviewedAt = DateTime.UtcNow;
        analysis.ReviewedByUserId = User.GetUserId();
        analysis.ReviewNote = request.Note;
        task.SetProgress(request.Progress, request.Completed);
        await db.SaveChangesAsync(); // One save, so one transaction.

        return Ok(TaskAnalysisResponse.From(analysis));
    }

    private IQueryable<TaskAnalysis> Latest(int taskId) =>
        db.TaskAnalyses.Where(a => a.TaskId == taskId).OrderByDescending(a => a.Id);

    private async Task<(ProjectTask? Task, ActionResult? Error)> FindTask(int taskId)
    {
        var userId = User.GetUserId();
        var task = await db.TasksVisibleTo(userId).FirstOrDefaultAsync(t => t.Id == taskId);
        if (task is null)
            return (null, NotFound());

        var allowed = task.SupervisorId == userId ||
                      await db.Projects.AnyAsync(p => p.Id == task.ProjectId && p.UserId == userId);
        return allowed ? (task, null) : (null, Forbid());
    }
}
