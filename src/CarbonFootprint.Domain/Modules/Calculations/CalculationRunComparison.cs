using System.Text.Json;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Domain.Modules.Calculations;

/// <summary>One immutable calculation run as compared: its canonical manifest and persisted results.</summary>
public sealed record ComparedRun(
    Guid RunId,
    string CanonicalManifest,
    IReadOnlyDictionary<Guid, decimal> ActivityEmissions,
    IReadOnlyList<string> WarningCodes);

public enum RecordChangeKind
{
    Added,
    Removed,
    Changed
}

/// <param name="Area">Project, Stage, Activity or Validation.</param>
public sealed record RecordChange(RecordChangeKind Kind, string Area, string Key, string? Field, string? Before, string? After);

/// <param name="Percent">Relative change in percent of the baseline; null when the baseline is zero.</param>
public sealed record ResultDelta(string Key, string Label, decimal Baseline, decimal Candidate, decimal Delta, decimal? Percent);

public sealed record RunComparison(
    Guid BaselineRunId,
    Guid CandidateRunId,
    IReadOnlyList<RecordChange> Changes,
    ResultDelta Product,
    IReadOnlyList<ResultDelta> Stages,
    IReadOnlyList<ResultDelta> Hotspots);

/// <summary>
/// Compares two calculation runs from their immutable manifests and line results only, never from current project data.
/// Activities are matched by id, then across inventory versions by stage, kind, name and supplier/scenario.
/// </summary>
public static class CalculationRunComparison
{
    private static readonly string[] ProjectFields =
    [
        "functionalUnit", "declaredUnit", "systemBoundary", "allocationMethod", "allocationReason", "exclusions", "assumptions",
        "estimationReason", "pcrVersion", "ruleSetVersion", "gwpVersion", "unitCatalogueVersion", "cutoffThresholdPercent",
        "roundingDecimalPlaces", "periodStart", "periodEnd"
    ];

    private static readonly string[] ActivityFields =
    [
        "rawValue", "rawUnitCode", "canonicalValue", "canonicalUnitCode", "conversionRuleVersion", "amountFormulaId", "formulaInputs",
        "factorVersionId", "factorValue", "factorNumeratorUnit", "factorDenominatorUnit", "allocationFactor", "isEstimated",
        "estimationReason", "dataQuality", "evidenceSha256", "periodStart", "periodEnd", "dataSourceType", "sourceReference"
    ];

    public static RunComparison Compare(ComparedRun baseline, ComparedRun candidate)
    {
        using var before = JsonDocument.Parse(baseline.CanonicalManifest);
        using var after = JsonDocument.Parse(candidate.CanonicalManifest);
        var changes = new List<RecordChange>();

        foreach (var field in ProjectFields)
        {
            var (left, right) = (Text(before.RootElement, field), Text(after.RootElement, field));
            if (left != right) changes.Add(new(RecordChangeKind.Changed, "Project", "project", field, left, right));
        }

        var beforeStages = before.RootElement.GetProperty("stages").EnumerateArray().ToDictionary(item => item.GetProperty("stage").GetString()!);
        var afterStages = after.RootElement.GetProperty("stages").EnumerateArray().ToDictionary(item => item.GetProperty("stage").GetString()!);
        foreach (var stage in beforeStages.Keys.Union(afterStages.Keys).Order(StringComparer.Ordinal))
        {
            Diff("Stage", stage, beforeStages.GetValueOrDefault(stage), afterStages.GetValueOrDefault(stage), ["isApplicable", "reason"]);
        }

        var beforeActivities = before.RootElement.GetProperty("activities").EnumerateArray().ToArray();
        var afterActivities = after.RootElement.GetProperty("activities").EnumerateArray().ToArray();
        var pairs = Match(beforeActivities, afterActivities);
        foreach (var (left, right) in pairs)
        {
            Diff("Activity", Label(left ?? right!.Value), left, right, ActivityFields);
        }

        foreach (var code in baseline.WarningCodes.Except(candidate.WarningCodes).Order(StringComparer.Ordinal))
            changes.Add(new(RecordChangeKind.Removed, "Validation", code, null, code, null));
        foreach (var code in candidate.WarningCodes.Except(baseline.WarningCodes).Order(StringComparer.Ordinal))
            changes.Add(new(RecordChangeKind.Added, "Validation", code, null, null, code));

        var stageDeltas = Enum.GetValues<LifecycleStage>().Select(stage => Delta(stage.ToString(), stage.ToString(),
                StageTotal(beforeActivities, baseline.ActivityEmissions, stage), StageTotal(afterActivities, candidate.ActivityEmissions, stage)))
            .ToArray();
        var hotspots = pairs.Select(pair => Delta(
                Label(pair.Before ?? pair.After!.Value), Label(pair.Before ?? pair.After!.Value),
                pair.Before is { } left ? baseline.ActivityEmissions.GetValueOrDefault(left.GetProperty("id").GetGuid()) : 0m,
                pair.After is { } right ? candidate.ActivityEmissions.GetValueOrDefault(right.GetProperty("id").GetGuid()) : 0m))
            .Where(item => item.Delta != 0m)
            .OrderByDescending(item => Math.Abs(item.Delta)).ThenBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();
        var product = Delta("product", "product", baseline.ActivityEmissions.Values.Sum(), candidate.ActivityEmissions.Values.Sum());
        return new RunComparison(baseline.RunId, candidate.RunId, changes, product, stageDeltas, hotspots);

        void Diff(string area, string key, JsonElement? left, JsonElement? right, IEnumerable<string> fields)
        {
            if (left is null) { changes.Add(new(RecordChangeKind.Added, area, key, null, null, key)); return; }
            if (right is null) { changes.Add(new(RecordChangeKind.Removed, area, key, null, key, null)); return; }
            foreach (var field in fields)
            {
                var (from, to) = (Text(left.Value, field), Text(right.Value, field));
                if (from != to) changes.Add(new(RecordChangeKind.Changed, area, key, field, from, to));
            }
        }
    }

    /// <summary>
    /// A what-if result: the same run with one factor version's value replaced, using the official emission formula.
    /// It is never stored and must be shown apart from official results.
    /// </summary>
    public static IReadOnlyDictionary<Guid, decimal> ScenarioWithFactor(
        IEnumerable<(Guid ActivityId, Guid FactorVersionId, decimal CanonicalActivityValue, decimal AllocationFactor, decimal Emissions)> lines,
        Guid replacedFactorVersionId, decimal substituteFactorValue) =>
        lines.ToDictionary(line => line.ActivityId, line => line.FactorVersionId == replacedFactorVersionId
            ? ActivityEmissionFormula.Calculate(line.CanonicalActivityValue, substituteFactorValue, line.AllocationFactor)
            : line.Emissions);

    private static List<(JsonElement? Before, JsonElement? After)> Match(JsonElement[] before, JsonElement[] after)
    {
        var pairs = new List<(JsonElement?, JsonElement?)>();
        var unmatched = after.ToList();
        foreach (var left in before)
        {
            var id = left.GetProperty("id").GetGuid();
            var index = unmatched.FindIndex(item => item.GetProperty("id").GetGuid() == id);
            if (index < 0) index = unmatched.FindIndex(item => NaturalKey(item) == NaturalKey(left));
            if (index < 0) { pairs.Add((left, null)); continue; }
            pairs.Add((left, unmatched[index]));
            unmatched.RemoveAt(index);
        }
        pairs.AddRange(unmatched.Select(item => ((JsonElement?)null, (JsonElement?)item)));
        return pairs;
    }

    private static string NaturalKey(JsonElement activity) => string.Join('\u001f',
        Text(activity, "stage"), Text(activity, "kind"), Text(activity, "name"), Text(activity, "supplierOrScenario"));

    private static string Label(JsonElement activity) =>
        $"{Text(activity, "stage")}／{Text(activity, "name")}" + (Text(activity, "supplierOrScenario") is { Length: > 0 } supplier ? $"（{supplier}）" : string.Empty);

    private static decimal StageTotal(JsonElement[] activities, IReadOnlyDictionary<Guid, decimal> emissions, LifecycleStage stage) =>
        activities.Where(item => Text(item, "stage") == stage.ToString())
            .Sum(item => emissions.GetValueOrDefault(item.GetProperty("id").GetGuid()));

    private static ResultDelta Delta(string key, string label, decimal baseline, decimal candidate) =>
        new(key, label, baseline, candidate, candidate - baseline,
            baseline == 0m ? null : decimal.Round((candidate - baseline) / baseline * 100m, 4, MidpointRounding.AwayFromZero));

    private static string? Text(JsonElement element, string property) =>
        !element.TryGetProperty(property, out var value) ? null : value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => value.GetRawText()
        };
}
