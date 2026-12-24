using System.ComponentModel.DataAnnotations;
using DalcoBackend.Models;

namespace DalcoBackend.Dtos;

public class ProjectCreateDto
{
    [Required] [MaxLength(50)] public required string Name { get; set; }
    [Required] [MaxLength(400)] public required string Goal { get; set; }
    [Required] [MaxLength(50)] public required string Type { get; set; }
    public required bool SupervisorVisible { get; set; }
    public required bool WorkerVisible { get; set; }
    [MaxLength(4000)] public string? Description { get; set; }
    /// <summary>Allow sending project, task and report text to the AI provider. Off unless set.</summary>
    public bool AiEnabled { get; set; }
}

public record ProjectResponse(
    int Id,
    string Name,
    string Goal,
    string Type,
    bool SupervisorVisible,
    bool WorkerVisible,
    DateTime UpdatedAt,
    int OwnerId,
    string? Description,
    bool AiEnabled)
{
    public static ProjectResponse From(Project p) =>
        new(p.Id, p.Name, p.Goal, p.Type, p.SupervisorVisible, p.WorkerVisible, p.UpdatedAt, p.UserId,
            p.Description, p.AiEnabled);
}
