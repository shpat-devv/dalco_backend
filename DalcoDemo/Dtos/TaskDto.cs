using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using DalcoDemo.Models;

namespace DalcoDemo.Dtos;

public class TaskCreateDto : IValidatableObject
{
    [Required] [MaxLength(50)] public required string Name { get; set; }
    [Required] [MaxLength(300)] public required string Goal { get; set; }
    [Range(1, 365)] public required int UpdateFrequency { get; set; }
    [Range(0, 100)] public required int Progress { get; set; }
    public required bool Completed { get; set; }
    [Range(1, int.MaxValue)] public required int ProjectId { get; set; }
    [Range(1, int.MaxValue)] public required int SupervisorId { get; set; }
    [Required] [MinLength(1)] [MaxLength(100)] public required int[] WorkerIds { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (WorkerIds.Any(id => id <= 0) || WorkerIds.Distinct().Count() != WorkerIds.Length)
            yield return new ValidationResult("Worker ids must be positive and unique.", [nameof(WorkerIds)]);

        foreach (var error in TaskProgressDto.CheckConsistency(Progress, Completed)) 
            yield return error;
    }
}

/// <summary>Progress update a task's supervisor (or the project owner) may make.</summary>
public class TaskProgressDto : IValidatableObject
{
    [Range(0, 100)] public required int Progress { get; set; }
    public required bool Completed { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        CheckConsistency(Progress, Completed);

    internal static IEnumerable<ValidationResult> CheckConsistency(int progress, bool completed)
    {
        if (completed && progress != 100)
            yield return new ValidationResult("A completed task must have progress 100.", [nameof(Progress)]);
    }
}


[JsonDerivedType(typeof(TaskOwnerResponse))]
public record TaskResponse(
    int Id, string Name, string Goal, int UpdateFrequency, DateTime UpdatedAt,
    int Progress, bool Completed, int ProjectId, int? SupervisorId,
    IReadOnlyList<int> WorkerIds)
{
    public static TaskResponse From(ProjectTask t, IReadOnlyList<int> workerIds) =>
        new(t.Id, t.Name, t.Goal, t.UpdateFrequency, t.UpdatedAt, t.Progress,
            t.Completed, t.ProjectId, t.SupervisorId, workerIds);
}

public record TaskUserResponse(
    int Id, string Name, string Goal, int UpdateFrequency, DateTime UpdatedAt,
    int Progress, bool Completed, int ProjectId, int? SupervisorId,
    IReadOnlyList<int> WorkerIds, bool Accepted)
    : TaskResponse(Id, Name, Goal, UpdateFrequency, UpdatedAt, Progress,
        Completed, ProjectId, SupervisorId, WorkerIds)
{
    public static TaskUserResponse From(
        ProjectTask t, IReadOnlyList<int> workerIds, IReadOnlyList<int> acceptedIds) =>
        new(t.Id, t.Name, t.Goal, t.UpdateFrequency, t.UpdatedAt, t.Progress,
            t.Completed, t.ProjectId, t.SupervisorId, workerIds, acceptedIds.Contains(t.Id));
}