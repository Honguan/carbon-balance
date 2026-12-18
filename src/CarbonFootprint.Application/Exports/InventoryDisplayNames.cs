using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Application.Exports;

/// <summary>Traditional Chinese labels shared by workspace messages and exports.</summary>
public static class InventoryDisplayNames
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

    public static string ReadinessSeverity(ReadinessSeverity severity) => severity switch
    {
        Readiness.ReadinessSeverity.BlockingError => "阻擋",
        Readiness.ReadinessSeverity.RequiredExplanation => "須說明",
        Readiness.ReadinessSeverity.Warning => "警告",
        _ => "建議"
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

    public static string Geography(string geography) => geography switch
    {
        "TW" => "台灣",
        "Global" => "全球",
        "East Asia" => "東亞",
        "EU" => "歐盟",
        "US" => "美國",
        "CN" => "中國",
        "JP" => "日本",
        _ => geography
    };

    public static string EvidenceCategory(string code) => code switch
    {
        "Invoice" => "發票／收據",
        "UtilityBill" => "水電燃料帳單",
        "MeterRecord" => "儀表紀錄",
        "SupplierDeclaration" => "供應商聲明",
        "TransportDocument" => "運輸單據",
        "LaboratoryReport" => "檢驗報告",
        "CalculationWorkbook" => "計算工作表",
        "Correspondence" => "往來文件",
        "FactorSource" => "係數來源文件",
        "VerificationStatement" => "簽署之查驗聲明",
        "Other" => "其他",
        _ => code
    };

    public static string WorkflowStatus(InventoryWorkflowStatus status) => status switch
    {
        InventoryWorkflowStatus.Draft => "草稿",
        InventoryWorkflowStatus.Submitted => "已提交",
        InventoryWorkflowStatus.ChangesRequested => "退回補正",
        InventoryWorkflowStatus.Approved => "內部核准",
        InventoryWorkflowStatus.InReview => "審查中",
        InventoryWorkflowStatus.Resubmitted => "補正後重新提交",
        InventoryWorkflowStatus.VerificationRequested => "已申請外部查驗",
        InventoryWorkflowStatus.UnderVerification => "查驗中",
        InventoryWorkflowStatus.Verified => "查驗通過",
        InventoryWorkflowStatus.Rejected => "查驗未通過",
        InventoryWorkflowStatus.Published => "已發布",
        InventoryWorkflowStatus.Superseded => "已被新版取代",
        InventoryWorkflowStatus.Expired => "已過有效期",
        InventoryWorkflowStatus.Revoked => "已撤銷",
        _ => "其他狀態"
    };
}
