using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Domain.Modules.Inventories;
using Microsoft.VisualBasic.FileIO;

namespace CarbonFootprint.Application.Imports;

/// <summary>A row or file problem with a stable machine-readable code. Row 1 is the header; Row 0 means the whole file.</summary>
public sealed record ImportError(int Row, string? Column, string Code, string Message);

/// <summary>One data row parsed into the same input interactive entry uses.</summary>
public sealed record ImportRow(int Row, ActivityInput Input);

/// <summary>
/// Activity import template <see cref="Version"/>. Column names are stable; new optional columns may be appended, and a
/// breaking change gets a new version. Values use invariant culture (decimal point) and enum names for stage and kind;
/// <c>managed_inputs</c> lists an organization formula's inputs as <c>name=value;name=value</c>.
/// </summary>
public static class ActivityImportTemplate
{
    public const string Version = "activity-import-v1";
    public const int MaxRows = 10_000;
    public const long MaxBytes = 10 * 1024 * 1024;

    /// <summary>Limits on expanded workbook content: characters per XML part, and columns per row.</summary>
    private const long MaxWorkbookPartCharacters = 64 * 1024 * 1024;
    private const int MaxWorkbookColumns = 256;

    public static readonly IReadOnlyList<string> Columns =
    [
        "stage", "activity_kind", "activity_name", "supplier_or_scenario", "equipment_category", "data_source_type", "data_provider",
        "collection_method", "source_reference", "raw_value", "raw_unit", "canonical_unit", "transport_distance_km", "transport_weight_kg",
        "use_lifetime", "use_frequency", "use_consumption_per_use", "factor_version_id", "allocation_factor", "is_estimated",
        "estimation_reason", "data_quality", "managed_formula_id", "managed_inputs"
    ];

    private static readonly string[] Required =
    [
        "stage", "activity_kind", "activity_name", "data_source_type", "data_provider", "collection_method", "source_reference",
        "raw_unit", "factor_version_id", "allocation_factor", "data_quality"
    ];

    public static string TemplateCsv() =>
        string.Join(',', Columns) + "\n"
        + "RawMaterial,Material,鋼材,供應商 A,,供應商提供,供應商,發票,INV-2026-001,100,kg,kg,,,,,,00000000-0000-0000-0000-000000000000,1,false,,measured,,\n";

    /// <summary>Activities as template rows, so existing data can be adjusted in a spreadsheet and imported again.</summary>
    public static string ToCsv(IEnumerable<ActivityInput> activities)
    {
        var builder = new StringBuilder(string.Join(',', Columns)).Append('\n');
        foreach (var item in activities)
        {
            builder.AppendJoin(',', new object?[]
            {
                item.LifecycleStage, item.ActivityKind, item.ActivityName, item.SupplierOrScenario, item.EquipmentCategory, item.DataSourceType, item.DataProviderType,
                item.CollectionMethod, item.SourceReference, item.RawValue, item.RawUnitCode, item.CanonicalUnitCode, item.TransportDistanceKm,
                item.TransportWeightKg, item.UseLifetime, item.UseFrequency, item.UseConsumptionPerUse, item.FactorVersionId,
                item.AllocationFactor, item.IsEstimated ? "true" : "false", item.EstimationReason, item.DataQuality,
                item.ManagedFormulaId, item.ManagedInputs is null ? null : string.Join(';', item.ManagedInputs.Select(input => string.Create(CultureInfo.InvariantCulture, $"{input.Key}={input.Value}")))
            }.Select(value => SpreadsheetCsv.Encode(value, value is decimal ? "0.############################" : null))).Append('\n');
        }
        return builder.ToString();
    }

    /// <summary>Reads CSV (UTF-8) or XLSX (first sheet) into header-keyed rows.</summary>
    public static (IReadOnlyList<string[]> Rows, ImportError? Error) ReadTable(byte[] content, string fileName)
    {
        if (content.LongLength > MaxBytes) return ([], new(0, null, "IMP-FILE-TOO-LARGE", $"檔案超過 {MaxBytes / 1024 / 1024} MB。"));
        try
        {
            return fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? (ReadXlsx(content), null) : (ReadCsv(content), null);
        }
        catch (Exception exception) when (exception is DecoderFallbackException or InvalidDataException or XmlException or MalformedLineException)
        {
            return ([], new(0, null, "IMP-FILE-FORMAT", "無法讀取檔案；請使用 UTF-8 CSV 或 XLSX 範本。"));
        }
    }

    /// <summary>Maps table rows to activity inputs. Rows with errors are reported and left out.</summary>
    public static (IReadOnlyList<ImportRow> Rows, IReadOnlyList<ImportError> Errors) Parse(IReadOnlyList<string[]> table, Guid projectVersionId)
    {
        var errors = new List<ImportError>();
        if (table.Count == 0) return ([], [new(0, null, "IMP-EMPTY", "檔案沒有內容。")]);
        var header = table[0].Select(item => item.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToArray();
        foreach (var unknown in header.Where(item => item.Length > 0 && !Columns.Contains(item)))
            errors.Add(new(1, unknown, "IMP-HEADER-UNKNOWN", $"未知欄位 {unknown}；請使用 {Version} 範本。"));
        foreach (var missing in Required.Where(item => !header.Contains(item)))
            errors.Add(new(1, missing, "IMP-HEADER-MISSING", $"缺少必要欄位 {missing}。"));
        if (errors.Count > 0) return ([], errors);
        if (table.Count - 1 > MaxRows) return ([], [new(0, null, "IMP-ROW-LIMIT", $"單次最多匯入 {MaxRows} 列。")]);

        var rows = new List<ImportRow>();
        for (var index = 1; index < table.Count; index++)
        {
            var rowNumber = index + 1;
            var cells = table[index];
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            var rowErrors = new List<ImportError>();
            string? Get(string column)
            {
                var position = Array.IndexOf(header, column);
                return position < 0 || position >= cells.Length || string.IsNullOrWhiteSpace(cells[position]) ? null : SpreadsheetCsv.Decode(cells[position].Trim());
            }
            foreach (var column in Required.Where(column => Get(column) is null))
                rowErrors.Add(new(rowNumber, column, "IMP-REQUIRED", $"{column} 為必填。"));
            decimal? Number(string column)
            {
                if (Get(column) is not { } text) return null;
                if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)) return value;
                rowErrors.Add(new(rowNumber, column, "IMP-NUMBER", $"{column} 必須是數字（小數點使用 .）。"));
                return null;
            }
            var stage = Enum.TryParse<LifecycleStage>(Get("stage"), ignoreCase: true, out var parsedStage) && Enum.IsDefined(parsedStage) ? parsedStage : (LifecycleStage?)null;
            if (Get("stage") is not null && stage is null)
                rowErrors.Add(new(rowNumber, "stage", "IMP-STAGE", $"stage 必須是 {string.Join("、", Enum.GetNames<LifecycleStage>())} 之一。"));
            var kind = Enum.TryParse<ActivityDataKind>(Get("activity_kind"), ignoreCase: true, out var parsedKind) && Enum.IsDefined(parsedKind) ? parsedKind : (ActivityDataKind?)null;
            if (Get("activity_kind") is not null && kind is null)
                rowErrors.Add(new(rowNumber, "activity_kind", "IMP-KIND", "activity_kind 不是受控的活動類型。"));
            var factorId = Guid.Empty;
            if (Get("factor_version_id") is { } factorText && !Guid.TryParse(factorText, out factorId))
                rowErrors.Add(new(rowNumber, "factor_version_id", "IMP-GUID", "factor_version_id 必須是係數版本識別碼。"));
            Guid? formulaId = null;
            if (Get("managed_formula_id") is { } formulaText)
            {
                if (Guid.TryParse(formulaText, out var parsedFormula)) formulaId = parsedFormula;
                else rowErrors.Add(new(rowNumber, "managed_formula_id", "IMP-GUID", "managed_formula_id 必須是組織公式識別碼。"));
            }
            Dictionary<string, decimal?>? managedInputs = null;
            foreach (var pair in Get("managed_inputs")?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [])
            {
                var parts = pair.Split('=', StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || !decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
                    || !(managedInputs ??= []).TryAdd(parts[0], number))
                {
                    rowErrors.Add(new(rowNumber, "managed_inputs", "IMP-MANAGED-INPUTS", "managed_inputs 的格式為「代號=數值;代號=數值」，代號不可重複。"));
                    break;
                }
            }
            var estimated = false;
            if (Get("is_estimated") is { } estimatedText && !bool.TryParse(estimatedText, out estimated))
                rowErrors.Add(new(rowNumber, "is_estimated", "IMP-BOOLEAN", "is_estimated 必須是 true 或 false。"));
            var input = new ActivityInput(
                projectVersionId, stage ?? default, kind ?? default, Get("activity_name"), null, Get("supplier_or_scenario"),
                Get("equipment_category"), null, Get("data_source_type"), null, Get("data_provider"), null, Get("collection_method"), null,
                Get("source_reference"), Number("raw_value"), Number("transport_distance_km"), Number("transport_weight_kg"),
                Number("use_lifetime"), Number("use_frequency"), Number("use_consumption_per_use"), Get("raw_unit"), Get("canonical_unit"),
                factorId, Number("allocation_factor"), estimated, Get("estimation_reason"), Get("data_quality"),
                ManagedFormulaId: formulaId, ManagedInputs: managedInputs);
            if (rowErrors.Count == 0) rows.Add(new ImportRow(rowNumber, input));
            errors.AddRange(rowErrors);
        }
        if (rows.Count == 0 && errors.Count == 0) errors.Add(new(0, null, "IMP-EMPTY", "檔案沒有資料列。"));
        return (rows, errors);
    }

    private static List<string[]> ReadCsv(byte[] content)
    {
        var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        using var parser = new TextFieldParser(new StringReader(text)) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!parser.EndOfData && rows.Count <= MaxRows + 1) rows.Add(parser.ReadFields() ?? []);
        return rows;
    }

    /// <summary>Minimal OOXML reader: first worksheet, shared and inline strings, cell values as text; formulas are not evaluated.</summary>
    private static List<string[]> ReadXlsx(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } sharedEntry)
        {
            using var reader = OpenPart(sharedEntry);
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si") shared.Add(TextOf(reader.ReadSubtree()));
        }
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml") ?? throw new InvalidDataException("找不到第一個工作表。");
        var rows = new List<string[]>();
        using var sheetReader = OpenPart(sheet);
        var current = new SortedDictionary<int, string>();
        while (rows.Count <= MaxRows + 1 && sheetReader.Read())
        {
            if (sheetReader.NodeType == XmlNodeType.Element && sheetReader.LocalName == "row") current = [];
            else if (sheetReader.NodeType == XmlNodeType.EndElement && sheetReader.LocalName == "row")
                rows.Add(Enumerable.Range(0, current.Count == 0 ? 0 : current.Keys.Max() + 1).Select(index => current.GetValueOrDefault(index, string.Empty)).ToArray());
            else if (sheetReader.NodeType == XmlNodeType.Element && sheetReader.LocalName == "c")
            {
                var column = ColumnIndex(sheetReader.GetAttribute("r") ?? "A1");
                var type = sheetReader.GetAttribute("t");
                var cell = sheetReader.IsEmptyElement ? string.Empty : TextOf(sheetReader.ReadSubtree(), valueOnly: type != "inlineStr");
                if (column is < 0 or >= MaxWorkbookColumns)
                {
                    if (cell.Length > 0) throw new InvalidDataException("工作表欄位過多。");
                    continue;
                }
                current[column] = type == "s" && int.TryParse(cell, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index < shared.Count
                    ? shared[index] : cell;
            }
        }
        return rows;
    }

    private static XmlReader OpenPart(ZipArchiveEntry entry) => XmlReader.Create(entry.Open(), new XmlReaderSettings
    {
        CloseInput = true,
        DtdProcessing = DtdProcessing.Prohibit,
        MaxCharactersInDocument = MaxWorkbookPartCharacters
    });

    private static string TextOf(XmlReader subtree, bool valueOnly = false)
    {
        var builder = new StringBuilder();
        using (subtree)
        {
            while (subtree.Read())
                if (subtree.NodeType == XmlNodeType.Element && subtree.LocalName == (valueOnly ? "v" : "t")) builder.Append(subtree.ReadElementContentAsString());
        }
        return builder.ToString();
    }

    private static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var character in reference.TakeWhile(char.IsLetter)) index = index * 26 + (char.ToUpperInvariant(character) - 'A' + 1);
        return index - 1;
    }
}
