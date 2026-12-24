using System.Text;
using CarbonFootprint.Application.Imports;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Unit.Tests;

public sealed class ActivityImportTemplateTests
{
    [Fact]
    public void ExportedActivitiesImportUnchanged()
    {
        var project = Guid.NewGuid();
        ActivityInput[] activities =
        [
            new(project, LifecycleStage.RawMaterial, ActivityDataKind.Material, "鋼材, \"A\"", null, "-10°C 供應商", "", null, "一級數據－直接量測", null,
                "供應商", null, "直接量測", null, "=INV-1", 12.345678901234m, null, null, null, null, null, "g", "kg", Guid.NewGuid(), 0.25m, true, "以去年推估", "estimated"),
            new(project, LifecycleStage.Distribution, ActivityDataKind.DistributionTransport, "公路運輸", null, "", "", null, "二級數據", null,
                "物流", null, "計算", null, "T-1", null, 100m, 2.5m, null, null, null, "tonne-km", "tonne-km", Guid.NewGuid(), 1m, false, "", "primary"),
            new(project, LifecycleStage.Manufacturing, ActivityDataKind.Energy, "用電", null, "", "", null, "二級數據", null, "電表", null, "計算", null, "T-2",
                null, null, null, null, null, null, "kWh", "kWh", Guid.NewGuid(), 1m, false, "", "primary",
                ManagedFormulaId: Guid.NewGuid(), ManagedInputs: new Dictionary<string, decimal?> { ["pieces"] = 1200m, ["perPiece"] = 0.35m })
        ];

        var (table, error) = ActivityImportTemplate.ReadTable(Encoding.UTF8.GetBytes(ActivityImportTemplate.ToCsv(activities)), "activities.csv");
        Assert.Null(error);
        var (rows, errors) = ActivityImportTemplate.Parse(table, project);

        Assert.Empty(errors);
        Assert.Equal(activities.Select(Comparable), rows.Select(item => Comparable(item.Input)));
        Assert.Equal(activities[2].ManagedInputs, rows[2].Input.ManagedInputs);

        table[3][^1] = "pieces=1;pieces=2";
        Assert.Equal("IMP-MANAGED-INPUTS", Assert.Single(ActivityImportTemplate.Parse(table, project).Errors).Code);
    }

    // Blank and missing text mean the same to the activity service.
    private static ActivityInput Comparable(ActivityInput input) => input with
    {
        SupplierOrScenario = input.SupplierOrScenario ?? "",
        EquipmentCategory = input.EquipmentCategory ?? "",
        EstimationReason = input.EstimationReason ?? "",
        ManagedInputs = null
    };
}
