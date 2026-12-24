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
    // Update periods in a row that ended without any report (TaskDueRunner). A new report resets it.
    public int MissedUpdates { get; private set; }
    // Skills the work needs, e.g. "electrical safety". Stored as a JSON array.
    public List<string> RequiredSkills { get; set; } = [];

    /// <summary>
    /// Call after setting UpdateFrequency or Completed. A new, reopened or re-timed task is due a full
    /// period from now; other edits leave the running period alone.
    /// </summary>
    public void Reschedule(bool restart)
    {
        if (!Completed && !restart && NextUpdateDueAt is not null)
            return;

        NextUpdateDueAt = Completed ? null : DateTime.UtcNow.AddDays(UpdateFrequency);
        MissedUpdates = 0;
    }

    /// <summary>The supervisor's or owner's word on how far the task is. AI never calls this.</summary>
    public void SetProgress(int progress, bool completed)
    {
        Progress = progress;
        Completed = completed;
        UpdatedAt = DateTime.UtcNow;
        Reschedule(restart: false);
    }
}
