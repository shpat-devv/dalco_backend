using DalcoBackend.Dtos;
using DalcoBackend.Models;

namespace DalcoBackend.Services;

/// <summary>The AI provider. Only sees what is in these records: no names, emails or user ids.</summary>
public interface IProjectAi
{
    /// <summary>Drafts as the model wrote them; the caller checks lengths and ranges.</summary>
    Task<IReadOnlyList<TaskSuggestion>> SuggestTasksAsync(SuggestionInput input, CancellationToken cancellationToken);

    Task<AnalysisResult> AnalyseTaskAsync(
        AnalysisInput input, DateTime now, PreviousAnalysis? previous, CancellationToken cancellationToken);
}

public record ProjectContext(string Name, string Type, string Goal, string? Description);
public record ExistingTask(string Name, string Goal, int Progress, bool Completed);
public record SuggestionInput(ProjectContext Project, IReadOnlyList<ExistingTask> ExistingTasks, string? OwnerInstructions, int Count);

public record TaskContext(string Name, string Goal, int RecordedProgress, bool Completed, int ReportExpectedEveryDays, int MissedUpdates);
/// <summary>Worker is a label such as "Worker 1". Date is null when unknown.</summary>
public record ReportContext(int Id, DateTime? Date, string Worker, string Message, string Difficulties);
/// <summary>Project is null when supervisors may not see it. Everything here is part of TaskAnalysis.InputHash.</summary>
public record AnalysisInput(ProjectContext? Project, TaskContext Task, IReadOnlyList<ReportContext> Reports);
public record PreviousAnalysis(DateTime Date, AnalysisStatus Status, int? SuggestedProgress, string Summary);

public record AnalysisResult(
    AnalysisStatus Status, int? SuggestedProgress, string Summary, string? Alignment,
    IReadOnlyList<Blocker> Blockers, IReadOnlyList<string> NextSteps);

public class AiOptions
{
    public const string SectionName = "Ai";
    [System.ComponentModel.DataAnnotations.Required] public string Model { get; set; } = "";
    /// <summary>For the whole call, retries included. Azure App Service cuts requests off after about 230 seconds.</summary>
    [System.ComponentModel.DataAnnotations.Range(5, 200)] public int TimeoutSeconds { get; set; } = 90;
}

/// <summary>No usable answer. AiExceptionFilter returns Status with the message, so keep the message fit for users.</summary>
public class AiException(int status, string message, Exception? inner = null) : Exception(message, inner)
{
    public int Status => status;

    public static AiException Unavailable(Exception? inner = null) => new(
        StatusCodes.Status503ServiceUnavailable, "AI is not available right now. Try again later.", inner);

    public static AiException BadAnswer(Exception? inner = null) => new(
        StatusCodes.Status502BadGateway, "AI did not give a usable answer. Try again.", inner);
}
