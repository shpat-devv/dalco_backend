using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Models;

public class ProjectTask
{
    public int Id { get; set; }
    [MaxLength(50)]
    public required string Name { get; set; }
    [MaxLength(300)]
    public required string Goal { get; set; }
    public required int UpdateFrequency { get; set; }
    public required DateTime UpdatedAt { get; set; }
    public required int Progress { get; set; }
    public required bool Completed { get; set; }
    public required int ProjectId { get; set; }
    // Null when the supervisor's account was deleted; the project owner can assign a new one.
    public int? SupervisorId { get; set; }
    // When the workers are next told that time is up (UTC, TaskDueRunner). Null while completed.
    public DateTime? NextUpdateDueAt { get; private set; }

    /// <summary>
    /// Call after setting UpdateFrequency or Completed. A new, reopened or re-timed task is due a full
    /// period from now; other edits leave the running period alone.
    /// </summary>
    public void Reschedule(bool restart)
    {
        if (Completed)
            NextUpdateDueAt = null;
        else if (restart || NextUpdateDueAt is null)
            NextUpdateDueAt = DateTime.UtcNow.AddDays(UpdateFrequency);
    }
}
