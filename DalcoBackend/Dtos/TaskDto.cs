using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using DalcoBackend.Models;

namespace DalcoBackend.Dtos;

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

/// <summary>
/// Fields every caller who can see the task gets. Always returned as one of the subtypes below;
/// the attributes make System.Text.Json write the subtype's extra fields (no "$type" property is added).
/// </summary>
[JsonDerivedType(typeof(TaskOwnerResponse))]
[JsonDerivedType(typeof(TaskUserResponse))]
public abstract record TaskResponse(
    int Id, string Name, string Goal, int UpdateFrequency, DateTime UpdatedAt,
    int Progress, bool Completed, int ProjectId, int? SupervisorId, DateTime? NextUpdateDueAt,
    IReadOnlyList<int> WorkerIds);

/// <summary>For the project owner: which assigned workers have accepted the task.</summary>
public record TaskOwnerResponse(
    int Id, string Name, string Goal, int UpdateFrequency, DateTime UpdatedAt,
    int Progress, bool Completed, int ProjectId, int? SupervisorId, DateTime? NextUpdateDueAt,
    IReadOnlyList<int> WorkerIds, IReadOnlyList<int> AcceptedWorkerIds)
    : TaskResponse(Id, Name, Goal, UpdateFrequency, UpdatedAt, Progress,
        Completed, ProjectId, SupervisorId, NextUpdateDueAt, WorkerIds)
{
    public static TaskOwnerResponse From(
        ProjectTask t, IReadOnlyList<int> workerIds, IReadOnlyList<int> acceptedWorkerIds) =>
        new(t.Id, t.Name, t.Goal, t.UpdateFrequency, t.UpdatedAt, t.Progress,
            t.Completed, t.ProjectId, t.SupervisorId, t.NextUpdateDueAt, workerIds, acceptedWorkerIds);
}

/// <summary>For a supervisor or worker: whether the caller has accepted the task.</summary>
public record TaskUserResponse(
    int Id, string Name, string Goal, int UpdateFrequency, DateTime UpdatedAt,
    int Progress, bool Completed, int ProjectId, int? SupervisorId, DateTime? NextUpdateDueAt,
    IReadOnlyList<int> WorkerIds, bool Accepted)
    : TaskResponse(Id, Name, Goal, UpdateFrequency, UpdatedAt, Progress,
        Completed, ProjectId, SupervisorId, NextUpdateDueAt, WorkerIds)
{
    public static TaskUserResponse From(ProjectTask t, IReadOnlyList<int> workerIds, bool accepted) =>
        new(t.Id, t.Name, t.Goal, t.UpdateFrequency, t.UpdatedAt, t.Progress,
            t.Completed, t.ProjectId, t.SupervisorId, t.NextUpdateDueAt, workerIds, accepted);
}
