namespace DalcoBackend.Dtos;

/// <summary>TasksBehind: open tasks whose last update period ended without a report. AverageProgress: 0 to 100.</summary>
public record ProjectProgressResponse(
    int ProjectId, int TaskCount, int TasksCompleted, int TasksBehind, int AverageProgress,
    IReadOnlyList<TaskProgressResponse> Tasks);

/// <summary>LastReportAt is null without reports, or when they all predate report dates.</summary>
public record TaskProgressResponse(
    int TaskId, string Name, int Progress, bool Completed, DateTime? NextUpdateDueAt, int MissedUpdates,
    int ReportCount, DateTime? LastReportAt, LatestAnalysis? LatestAnalysis);

public record LatestAnalysis(int Id, string Status, int? SuggestedProgress, DateTime CreatedAt, bool Reviewed);
