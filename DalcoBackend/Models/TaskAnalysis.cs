using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Models;

public enum AnalysisStatus { OnTrack, AtRisk, OffTrack, NotEnoughInformation }

/// <summary>Something holding the task up, and the reports that say so.</summary>
public record Blocker(string Text, int[] ReportIds);

/// <summary>
/// What AI made of a task's reports at one moment. Advice only: the task's progress changes when the
/// supervisor or owner reviews it (TaskAnalysisController). Times are UTC.
/// </summary>
public class TaskAnalysis
{
    public int Id { get; set; }
    // Foreign key to Tasks (cascade delete).
    public required int TaskId { get; set; }
    public required DateTime CreatedAt { get; set; }
    public required AnalysisStatus Status { get; set; }
    // 0 to 100, or null when the reports don't support a number.
    public int? SuggestedProgress { get; set; }
    public required string Summary { get; set; }
    // How the work fits the project's goal. Null when the project is hidden from supervisors.
    public string? Alignment { get; set; }
    public required List<Blocker> Blockers { get; set; }
    public required List<string> NextSteps { get; set; }
    public required int ReportCount { get; set; }
    // SHA-256 of what AI was shown, so asking again without changes returns this row.
    [MaxLength(64)]
    public required string InputHash { get; set; }
    // Null when that account was deleted.
    public int? RequestedByUserId { get; set; }

    public DateTime? ReviewedAt { get; set; }
    public int? ReviewedByUserId { get; set; }
    [MaxLength(300)]
    public string? ReviewNote { get; set; }
}
