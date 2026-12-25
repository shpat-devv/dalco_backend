using DalcoBackend.Dtos;
using DalcoBackend.Models;
using DalcoBackend.Services;

namespace DalcoBackend.Tests.Infrastructure;

/// <summary>Stands in for Claude: records what it was asked and returns (or throws) what the test sets.</summary>
public sealed class FakeProjectAi : IProjectAi
{
    public static readonly AnalysisResult DefaultAnalysis = new(
        AnalysisStatus.OnTrack, 40, "Half of the inspection is done.", "Fits the goal.", [], ["Inspect the roof."]);

    public Func<SuggestionInput, IReadOnlyList<TaskSuggestion>> Suggest { get; set; } = _ => [];
    public Func<AnalysisInput, AnalysisResult> Analyse { get; set; } = _ => DefaultAnalysis;

    public List<SuggestionInput> SuggestionInputs { get; } = [];
    public List<(AnalysisInput Input, PreviousAnalysis? Previous)> AnalysisInputs { get; } = [];

    public Task<IReadOnlyList<TaskSuggestion>> SuggestTasksAsync(SuggestionInput input, CancellationToken cancellationToken)
    {
        SuggestionInputs.Add(input);
        return Task.FromResult(Suggest(input));
    }

    public Task<AnalysisResult> AnalyseTaskAsync(
        AnalysisInput input, DateTime now, PreviousAnalysis? previous, CancellationToken cancellationToken)
    {
        AnalysisInputs.Add((input, previous));
        return Task.FromResult(Analyse(input));
    }
}
