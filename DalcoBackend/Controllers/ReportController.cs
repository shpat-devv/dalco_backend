using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using DalcoBackend.Models;
using DalcoBackend.Dtos;
using DalcoBackend.Data;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

// Create: workers assigned to the task. Read: author, project owner, task supervisor
// (AccessQueries.ReportsVisibleTo). Delete: author. Invisible reports are 404, visible but not allowed 403.
[ApiController]
[Authorize]
[Route("api/report")]
public class ReportController(AppDbContext db) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<ReportResponse>> Create(ReportDto request)
    {
        var userId = User.GetUserId();

        var task = await db.TasksVisibleTo(userId).AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.TaskId);
        if (task is null)
            return Problem("Task not found.", statusCode: StatusCodes.Status404NotFound);

        if (!await db.TaskUsers.AnyAsync(tu => tu.TaskId == task.Id && tu.UserId == userId))
            return Forbid();

        var report = new Report
        {
            Message = request.Message,
            Difficulties = request.Difficulties,
            TaskId = task.Id,
            ProjectId = task.ProjectId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow
        };

        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        // Unconditional, so it waits for TaskDueRunner when that is handling this task.
        await db.Tasks.Where(t => t.Id == task.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.MissedUpdates, 0));
        await transaction.CommitAsync();

        return CreatedAtAction(nameof(GetReport), new { id = report.Id }, ReportResponse.From(report));
    }

    [HttpGet]
    public async Task<ActionResult<List<ReportResponse>>> Get([FromQuery] PageQuery paging, [FromQuery] int? taskId)
    {
        var query = db.ReportsVisibleTo(User.GetUserId()).AsNoTracking();
        if (taskId is not null)
            query = query.Where(r => r.TaskId == taskId);

        var reports = await query
            .OrderBy(r => r.Id)
            .Skip(paging.Skip).Take(paging.PageSize)
            .ToListAsync();

        return Ok(reports.Select(ReportResponse.From));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ReportResponse>> GetReport(int id)
    {
        var report = await db.ReportsVisibleTo(User.GetUserId()).AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        return report is null ? NotFound() : Ok(ReportResponse.From(report));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteReport(int id)
    {
        var userId = User.GetUserId();
        var report = await db.ReportsVisibleTo(userId).FirstOrDefaultAsync(r => r.Id == id);
        if (report is null)
            return NotFound();
        if (report.UserId != userId)
            return Forbid();

        db.Reports.Remove(report);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
