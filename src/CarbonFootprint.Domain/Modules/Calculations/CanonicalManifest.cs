using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Domain.Modules.Calculations;

public static class CanonicalManifest
{
    public sealed record ReportingRules(string FunctionalUnit, decimal CutoffThresholdPercent,
        int RoundingDecimalPlaces, string ReportingRequirements);

    public static ReportingRules ReadReportingRules(string manifest, string sha256)
    {
        if (!HasValidSha256(manifest, sha256))
        {
            throw new InvalidOperationException("計算輸入快照雜湊不符，無法讀取報告規則。");
        }
        using var document = JsonDocument.Parse(manifest);
        var root = document.RootElement;
        return new ReportingRules(root.GetProperty("functionalUnit").GetString()!,
            root.GetProperty("cutoffThresholdPercent").GetDecimal(),
            root.GetProperty("roundingDecimalPlaces").GetInt32(),
            root.GetProperty("reportingRequirements").GetString()!);
    }

    public static IReadOnlyDictionary<Guid, string> ReadEvidenceReferences(string manifest, string sha256)
    {
        if (!HasValidSha256(manifest, sha256))
        {
            throw new InvalidOperationException("計算輸入快照雜湊不符，無法匯出證據索引。");
        }
        using var document = JsonDocument.Parse(manifest);
        return document.RootElement.GetProperty("activities").EnumerateArray()
            .Where(activity => activity.GetProperty("evidenceSha256").ValueKind == JsonValueKind.String)
            .ToDictionary(activity => activity.GetProperty("id").GetGuid(),
                activity => activity.GetProperty("evidenceSha256").GetString()!);
    }

    public static (string Json, string Sha256) Create(
        InventoryProjectSnapshot snapshot,
        CalculationBuildProvenance buildProvenance)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("manifestSchemaVersion", buildProvenance.ManifestSchemaVersion);
            writer.WriteString("archiveFormatVersion", buildProvenance.ArchiveFormatVersion);
            writer.WriteString("applicationVersion", buildProvenance.ApplicationVersion);
            writer.WriteString("sourceRevision", buildProvenance.SourceRevision);
            writer.WriteString("engineBuild", buildProvenance.EngineBuild);
            writer.WriteString("organizationId", snapshot.OrganizationId);
            writer.WriteString("projectVersionId", snapshot.ProjectVersionId);
            writer.WriteString("productVersionId", snapshot.ProductVersionId);
            writer.WriteString("periodStart", snapshot.PeriodStart.ToString("yyyy-MM-dd", null));
            writer.WriteString("periodEnd", snapshot.PeriodEnd.ToString("yyyy-MM-dd", null));
            writer.WriteString("functionalUnit", snapshot.FunctionalUnit);
            writer.WriteString("declaredUnit", snapshot.DeclaredUnit);
            writer.WriteString("systemBoundary", snapshot.SystemBoundary);
            writer.WriteString("allocationMethod", snapshot.AllocationMethod);
            writer.WriteString("allocationReason", snapshot.AllocationReason);
            writer.WriteString("exclusions", snapshot.Exclusions);
            writer.WriteString("assumptions", snapshot.Assumptions);
            writer.WriteString("estimationReason", snapshot.EstimationReason);
            writer.WriteString("pcrVersion", snapshot.PcrVersion);
            writer.WriteString("ruleSetVersion", snapshot.RuleSetVersion);
            writer.WriteNumber("cutoffThresholdPercent", snapshot.CutoffThresholdPercent);
            writer.WriteNumber("roundingDecimalPlaces", snapshot.RoundingDecimalPlaces);
            writer.WriteString("reportingRequirements", snapshot.ReportingRequirements);
            writer.WriteString("gwpVersion", snapshot.GwpVersion);
            writer.WriteString("unitCatalogueVersion", snapshot.UnitCatalogueVersion);
            writer.WriteStartArray("stages");
            foreach (var stage in snapshot.Stages.OrderBy(item => item.Stage))
            {
                writer.WriteStartObject();
                writer.WriteString("stage", stage.Stage.ToString());
                writer.WriteBoolean("isApplicable", stage.IsApplicable);
                if (stage.Reason is null)
                {
                    writer.WriteNull("reason");
                }
                else
                {
                    writer.WriteString("reason", stage.Reason);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("activities");
            foreach (var activity in snapshot.Activities.OrderBy(item => item.Id))
            {
                writer.WriteStartObject();
                writer.WriteString("id", activity.Id);
                writer.WriteString("stage", activity.Stage.ToString());
                writer.WriteString("name", activity.Name);
                writer.WriteString("kind", activity.Kind.ToString());
                writer.WriteString("supplierOrScenario", activity.SupplierOrScenario);
                writer.WriteString("equipmentCategory", activity.EquipmentCategory);
                writer.WriteString("dataSourceType", activity.DataSourceType);
                writer.WriteString("dataProvider", activity.DataProvider);
                writer.WriteString("collectionMethod", activity.CollectionMethod);
                writer.WriteString("sourceReference", activity.SourceReference);
                writer.WriteNumber("rawValue", activity.RawValue);
                writer.WriteString("rawUnitCode", activity.RawUnitCode);
                writer.WriteNumber("canonicalValue", activity.CanonicalValue);
                writer.WriteString("canonicalUnitCode", activity.CanonicalUnitCode);
                writer.WriteString("conversionRuleVersion", activity.ConversionRuleVersion);
                writer.WriteString("amountFormulaId", activity.AmountFormulaId);
                writer.WritePropertyName("formulaInputs");
                using (var formulaInputs = JsonDocument.Parse(activity.FormulaInputsJson))
                {
                    formulaInputs.RootElement.WriteTo(writer);
                }
                writer.WriteString("periodStart", activity.PeriodStart.ToString("yyyy-MM-dd", null));
                writer.WriteString("periodEnd", activity.PeriodEnd.ToString("yyyy-MM-dd", null));
                writer.WriteString("factorVersionId", activity.FactorVersion.Id);
                writer.WriteNumber("factorValue", activity.FactorVersion.Value);
                writer.WriteString("factorNumeratorUnit", activity.FactorVersion.NumeratorUnitCode);
                writer.WriteString("factorDenominatorUnit", activity.FactorVersion.DenominatorUnitCode);
                writer.WriteNumber("allocationFactor", activity.AllocationFactor);
                // Written only when present so manifests of activities without a pool keep their original bytes and hash.
                if (activity.TransportLeg is { } leg)
                {
                    writer.WriteStartObject("transportLeg");
                    writer.WriteString("chainName", leg.ChainName);
                    writer.WriteNumber("sequence", leg.Sequence);
                    writer.WriteString("origin", leg.Origin);
                    writer.WriteString("destination", leg.Destination);
                    writer.WriteString("mode", leg.Mode.ToString());
                    writer.WriteString("vehicleClass", leg.VehicleClass);
                    writer.WriteString("fuelType", leg.FuelType);
                    writer.WriteString("distanceSource", leg.DistanceSource);
                    if (leg.LoadFactor is { } loadFactor) writer.WriteNumber("loadFactor", loadFactor); else writer.WriteNull("loadFactor");
                    if (leg.EmptyReturnRatio is { } emptyReturn) writer.WriteNumber("emptyReturnRatio", emptyReturn); else writer.WriteNull("emptyReturnRatio");
                    writer.WriteBoolean("refrigerated", leg.Refrigerated);
                    writer.WriteString("transshipment", leg.Transshipment);
                    writer.WriteString("customModeDescription", leg.CustomModeDescription);
                    writer.WriteEndObject();
                }
                if (activity.QualityAssessment is { } quality)
                {
                    writer.WriteStartObject("qualityAssessment");
                    writer.WriteString("rulesVersion", quality.RulesVersion);
                    writer.WriteNumber("reliability", quality.Reliability);
                    writer.WriteNumber("completeness", quality.Completeness);
                    writer.WriteNumber("temporal", quality.Temporal);
                    writer.WriteNumber("geographical", quality.Geographical);
                    writer.WriteNumber("technological", quality.Technological);
                    writer.WriteString("category", quality.Category.ToString());
                    if (quality.ActivityUncertainty is { } ua) writer.WriteNumber("activityUncertainty", ua); else writer.WriteNull("activityUncertainty");
                    if (quality.FactorUncertainty is { } uf) writer.WriteNumber("factorUncertainty", uf); else writer.WriteNull("factorUncertainty");
                    writer.WriteEndObject();
                }
                if (activity.ManagedFormula is { } managed)
                {
                    writer.WriteStartObject("managedFormula");
                    writer.WriteString("id", managed.FormulaId);
                    writer.WriteNumber("version", managed.VersionNumber);
                    writer.WriteString("name", managed.Name);
                    writer.WriteString("expression", managed.Expression);
                    writer.WriteStartArray("inputs");
                    foreach (var input in managed.Inputs)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", input.Name);
                        writer.WriteString("label", input.Label);
                        writer.WriteString("unitCode", input.UnitCode);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteString("outputUnitCode", managed.OutputUnitCode);
                    writer.WriteNumber("resultDecimals", Calculations.ManagedFormula.ResultDecimals);
                    writer.WriteEndObject();
                }
                if (activity.AllocationPool is { } pool)
                {
                    writer.WriteStartObject("allocationPool");
                    writer.WriteString("poolId", pool.PoolId);
                    writer.WriteNumber("poolVersion", pool.PoolVersion);
                    writer.WriteString("method", pool.Method);
                    writer.WriteString("basisUnitCode", pool.BasisUnitCode);
                    writer.WriteNumber("basisValue", pool.BasisValue);
                    writer.WriteNumber("totalBasis", pool.TotalBasis);
                    writer.WriteNumber("share", pool.Share);
                    writer.WriteEndObject();
                }
                writer.WriteBoolean("isEstimated", activity.IsEstimated);
                writer.WriteString("estimationReason", activity.EstimationReason);
                writer.WriteString("dataQuality", activity.DataQuality);
                if (activity.EvidenceSha256 is null)
                {
                    writer.WriteNull("evidenceSha256");
                }
                else
                {
                    writer.WriteString("evidenceSha256", activity.EvidenceSha256);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var bytes = stream.ToArray();
        return (Encoding.UTF8.GetString(bytes), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public static string ComputeSha256(string canonicalManifest) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalManifest)));

    public static bool HasValidSha256(string canonicalManifest, string expectedSha256) =>
        string.Equals(ComputeSha256(canonicalManifest), expectedSha256, StringComparison.Ordinal);

    public static CalculationBuildProvenance ReadBuildProvenance(string canonicalManifest)
    {
        if (!TryReadBuildProvenance(canonicalManifest, out var buildProvenance))
        {
            throw new InvalidOperationException("Canonical manifest 缺少受支援的 build provenance。");
        }

        return buildProvenance;
    }

    public static bool TryReadBuildProvenance(
        string canonicalManifest,
        out CalculationBuildProvenance buildProvenance)
    {
        buildProvenance = null!;
        try
        {
            using var document = JsonDocument.Parse(canonicalManifest);
            var root = document.RootElement;
            if (root.GetProperty("manifestSchemaVersion").GetString()
                    != CalculationBuildProvenance.CurrentManifestSchemaVersion
                || root.GetProperty("archiveFormatVersion").GetString()
                    != CalculationBuildProvenance.CurrentArchiveFormatVersion)
            {
                return false;
            }

            var applicationVersion = root.GetProperty("applicationVersion").GetString();
            var sourceRevision = root.GetProperty("sourceRevision").GetString();
            buildProvenance = CalculationBuildProvenance.Create(
                applicationVersion,
                sourceRevision,
                allowDevelopment: sourceRevision == "dev");
            return root.GetProperty("engineBuild").GetString() == buildProvenance.EngineBuild;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    public static bool Matches(
        InventoryProjectSnapshot snapshot,
        string canonicalManifest,
        string expectedSha256) =>
        HasValidSha256(canonicalManifest, expectedSha256)
        && TryReadBuildProvenance(canonicalManifest, out var buildProvenance)
        && string.Equals(Create(snapshot, buildProvenance).Sha256, expectedSha256, StringComparison.Ordinal);
}
