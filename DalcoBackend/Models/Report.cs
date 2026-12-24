using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Models;

public class Report
{
    public int Id { get; set; }
    [MaxLength(300)]
    public required string Message { get; set; }
    [MaxLength(300)]
    public required string Difficulties { get; set; }
    // UTC. Null for reports from before this was recorded.
    public DateTime? CreatedAt { get; set; }
    public required int TaskId { get; set; }
    // Copy of the task's project, kept in sync when a task moves (TaskController.Update).
    public required int ProjectId { get; set; }
    // Author.
    public required int UserId { get; set; }
}
