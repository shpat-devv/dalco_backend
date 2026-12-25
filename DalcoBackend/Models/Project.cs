using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Models;

public class Project
{
    public int Id { get; set; }
    [MaxLength(50)]
    public required string Name { get; set; }
    [MaxLength(400)]
    public required string Goal { get; set; }
    // Longer background for people and for AI suggestions.
    [MaxLength(4000)]
    public string? Description { get; set; }
    // Whether project, task and report text may be sent to the AI provider. The owner decides.
    public bool AiEnabled { get; set; }
    [MaxLength(50)]
    public required string Type { get; set; }
    // When set, supervisors / workers of a task in this project may read the project.
    public required bool SupervisorVisible { get; set; }
    public required bool WorkerVisible { get; set; }
    public required DateTime UpdatedAt { get; set; }
    // Owner. Foreign key to Users (cascade delete).
    public required int UserId { get; set; }
}
