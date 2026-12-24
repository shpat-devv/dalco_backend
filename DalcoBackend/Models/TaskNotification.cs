namespace DalcoBackend.Models;

/// <summary>Tells one assigned worker that a task's update period is over. Created by TaskDueRunner. Times are UTC.</summary>
public class TaskNotification
{
    public int Id { get; set; }
    // The assignment (task + worker), not the two ids: the row disappears with the worker's assignment,
    // and so also with the task, its project, or the worker's / owner's account.
    public required int TaskUserId { get; set; }
    public required DateTime DueAt { get; set; }
    public DateTime? ReadAt { get; set; }
}
