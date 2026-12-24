namespace CarbonFootprint.Domain.Modules.Inventories;

/// <summary>Traditional Chinese names of inventory concepts, shared by rule messages, pages and exports.</summary>
public static class InventoryLabels
{
    public static string Stage(LifecycleStage stage) => stage switch
    {
        LifecycleStage.RawMaterial => "原料取得階段",
        LifecycleStage.Manufacturing => "製造階段",
        LifecycleStage.Distribution => "配送與銷售階段",
        LifecycleStage.Use => "使用階段",
        LifecycleStage.EndOfLife => "廢棄處理階段",
        _ => "未定義階段"
    };

    public static string ActivityKind(ActivityDataKind kind) => kind switch
    {
        ActivityDataKind.Material => "原物料投入",
        ActivityDataKind.MaterialTransport => "原物料運輸",
        ActivityDataKind.Energy => "能資源使用",
        ActivityDataKind.ManufacturingWaste => "製造廢棄物",
        ActivityDataKind.OutsourcedTreatmentTransport => "委外處理運輸",
        ActivityDataKind.DistributionTransport => "配送銷售運輸",
        ActivityDataKind.UseEnergy => "使用能源",
        ActivityDataKind.UseConsumable => "使用耗材",
        ActivityDataKind.EndOfLifeTreatment => "廢棄處理",
        ActivityDataKind.EndOfLifeTransport => "廢棄處理運輸",
        _ => "其他活動"
    };

    /// <summary>Activity fields a PCR may require, by stored field name.</summary>
    public static readonly IReadOnlyDictionary<string, string> ActivityFields = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SourceReference"] = "來源參照",
        ["DataProvider"] = "資料提供者",
        ["DataQuality"] = "資料品質",
        ["DataSourceType"] = "資料來源類型",
        ["CollectionMethod"] = "取得方式",
        ["EvidenceSha256"] = "佐證文件",
        ["SupplierOrScenario"] = "供應商或情境說明",
        ["EquipmentCategory"] = "設備類別",
        ["Name"] = "活動名稱",
        ["RawValue"] = "活動量",
        ["RawUnitCode"] = "原始單位",
        ["PeriodStart"] = "期間起日",
        ["PeriodEnd"] = "期間迄日",
        ["FactorVersionId"] = "排放係數",
        ["AllocationFactor"] = "分配比例"
    };

    public static string ActivityField(string field) => ActivityFields.GetValueOrDefault(field, field);
}
