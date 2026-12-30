using System.Collections.Generic;

namespace ProjectManagement.Models.Analytics;

/// <summary>
/// One step printed above a stage chart, over the stages it spans: how many projects stand in it, its name
/// and a line beneath. The short hint is for a step as narrow as one bar, and for phones.
/// AlsoOpens names a row the step counts although its bar stands elsewhere; when only some of that row's
/// projects belong to the step, AlsoCounts says how many, by parent category.
/// </summary>
public sealed record AnalyticsStepVm(
    string Key,
    string Name,
    int Count,
    string Hint,
    string ShortHint,
    IReadOnlyList<string> StageCodes,
    string? AlsoOpens = null,
    IReadOnlyDictionary<string, int>? AlsoCounts = null);
