using System.ComponentModel.DataAnnotations;

namespace DalcoDemo.Models;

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
}
