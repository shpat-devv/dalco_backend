using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using DalcoBackend.Dtos;
using DalcoBackend.Data;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

// "Time is up" notifications for the tasks the caller works on. Workers only see their own;
// anyone else's are 404. They are created by TaskDueRunner, never through the API.
[ApiController]
[Authorize]
[Route("api/notification")]
public class NotificationController(AppDbContext db) : ControllerBase
{
    /// <summary>Newest first; ?unreadOnly=true leaves out the ones already read.</summary>
    [HttpGet]
    public async Task<ActionResult<List<NotificationResponse>>> GetAll(
        [FromQuery] PageQuery paging, [FromQuery] bool unreadOnly = false)
    {
        var userId = User.GetUserId();
        var query =
            from n in db.TaskNotifications
            join tu in db.TaskUsers on n.TaskUserId equals tu.Id
            join t in db.Tasks on tu.TaskId equals t.Id
            where tu.UserId == userId && (!unreadOnly || n.ReadAt == null)
            orderby n.Id descending
            select new NotificationResponse(n.Id, t.Id, t.Name, n.DueAt, n.ReadAt);

        return Ok(await query.Skip(paging.Skip).Take(paging.PageSize).ToListAsync());
    }

    [HttpPatch("{id:int}/read")]
    public async Task<IActionResult> MarkRead(int id)
    {
        var userId = User.GetUserId();
        var notification = await db.TaskNotifications.FirstOrDefaultAsync(n =>
            n.Id == id && db.TaskUsers.Any(tu => tu.Id == n.TaskUserId && tu.UserId == userId));
        if (notification is null)
            return NotFound();

        notification.ReadAt ??= DateTime.UtcNow;
        await db.SaveChangesAsync();
        return NoContent();
    }
}
