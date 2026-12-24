using System.ComponentModel.DataAnnotations;
using DalcoBackend.Models;

namespace DalcoBackend.Dtos;

public class TaskSuggestionRequest
{
    /// <summary>Optional wishes, e.g. "focus on the first month".</summary>
    [MaxLength(1000)] public string? Instructions { get; set; }
    [Range(1, 10)] public int Count { get; set; } = 6;
}

/// <summary>A draft, not saved. The owner edits it, picks people and creates it with POST api/task.</summary>
public record TaskSuggestion(string Name, string Goal, int UpdateFrequency, IReadOnlyList<string> RequiredSkills, string Reason);

/// <summary>The supervisor's or owner's verdict: the progress they enter becomes the task's progress.</summary>
public class AnalysisReviewDto : TaskProgressDto
{
    [MaxLength(300)] public string? Note { get; set; }
}

public record TaskAnalysisResponse(
    int Id, int TaskId, DateTime CreatedAt, string Status, int? SuggestedProgress, string Summary, string? Alignment,
    IReadOnlyList<Blocker> Blockers, IReadOnlyList<string> NextSteps, int ReportCount,
    DateTime? ReviewedAt, int? ReviewedByUserId, string? ReviewNote)
{
    public static TaskAnalysisResponse From(TaskAnalysis a) =>
        new(a.Id, a.TaskId, a.CreatedAt, a.Status.ToString(), a.SuggestedProgress, a.Summary, a.Alignment,
            a.Blockers, a.NextSteps, a.ReportCount, a.ReviewedAt, a.ReviewedByUserId, a.ReviewNote);
}
