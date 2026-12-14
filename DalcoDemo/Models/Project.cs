using System.ComponentModel.DataAnnotations;

namespace DalcoDemo.Models;

public class Project
{
    public int Id { get; set; }
    [MaxLength(50)]
    public required string Name { get; set; }
    [MaxLength(400)]
    public required string Goal { get; set; }
    [MaxLength(50)]
    public required string Type { get; set; }
    public required bool AiIntegration { get; set; }
    // When set, supervisors / workers of a task in this project may read the project.
    public required bool SupervisorVisible { get; set; }
    public required bool WorkerVisible { get; set; }
    public required DateTime UpdatedAt { get; set; }
    // Owner. Foreign key to Users (cascade delete).
    public required int UserId { get; set; }
}
