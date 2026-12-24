using System.Text.Json;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Persistence;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>Turns a stored activity back into the values a user entered, for correction and for reuse through the import template.</summary>
public static class ActivityInputs
{
    public static ActivityInput From(ActivityDataRecord activity)
    {
        var kind = Enum.Parse<ActivityDataKind>(activity.ActivityKind);
        using var inputs = JsonDocument.Parse(activity.FormulaInputsJson);
        decimal? Input(string name) => inputs.RootElement.TryGetProperty(name, out var value) ? value.GetDecimal() : null;
        var isDirect = activity.ManagedFormulaId is null && !ActivityAmountFormula.IsTransport(kind) && !ActivityAmountFormula.IsUseScenario(kind);
        return new ActivityInput(
            activity.InventoryProjectVersionId, (LifecycleStage)activity.LifecycleStage, kind, activity.Name, null,
            // The saved text ends with the calculation basis, which is derived again on saving.
            activity.SupplierOrScenario.Split("計算基礎：", 2, StringSplitOptions.None)[0].TrimEnd('｜'),
            activity.EquipmentCategory, null, activity.DataSourceType, null, activity.DataProvider, null, activity.CollectionMethod, null,
            activity.SourceReference, isDirect ? activity.RawValue : null, Input("distanceKm"), Input("weightKg"), Input("lifetime"),
            Input("frequency"), Input("consumptionPerUse"), activity.RawUnitCode, activity.CanonicalUnitCode, activity.FactorVersionId,
            activity.AllocationFactor, activity.IsEstimated, activity.EstimationReason, activity.DataQuality,
            ManagedFormulaId: activity.ManagedFormulaId,
            ManagedInputs: activity.ManagedFormulaId is null ? null
                : inputs.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => (decimal?)item.Value.GetDecimal()));
    }
}
