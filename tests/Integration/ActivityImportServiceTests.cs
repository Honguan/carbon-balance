using System.Diagnostics;
using System.Text;
using CarbonFootprint.Application.Imports;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

public sealed class ActivityImportServiceTests(ITestOutputHelper output)
{
    private static string Row(Guid factorId, string value = "2", string stage = "RawMaterial") =>
        $"{stage},Material,Steel,supplier,,measured,supplier,meter,invoice-1,{value},kg,kg,,,,,,{factorId},1,false,,primary\n";

    private static byte[] Csv(params string[] rows) => Encoding.UTF8.GetBytes(string.Join(',', ActivityImportTemplate.Columns) + "\n" + string.Concat(rows));

    [Fact]
    public async Task DryRun_ValidatesEveryRowWithoutWriting_AndCommitWritesTheSameRecordsAsManualEntry()
    {
        var fixture = await SeedAsync("Draft");
        var file = Csv(Enumerable.Range(1, 1500).Select(index => Row(fixture.FactorId, $"{index}.5")).ToArray());

        var dryRun = await ImportAsync(fixture, file, commit: false);
        Assert.Equal(OperationStatus.Succeeded, dryRun.Status);
        Assert.Equal((1500, 1500, false), (dryRun.DataRows, dryRun.AcceptedRows, dryRun.Committed));
        await using (var db = Db(fixture.OrganizationId))
        {
            Assert.False(await db.ActivityData.AnyAsync());
            Assert.False(await db.AuditEvents.AnyAsync(item => item.Action == "activity.version.created"));
        }

        var committed = await ImportAsync(fixture, file, commit: true);
        Assert.True(committed.Committed);
        var duplicate = await ImportAsync(fixture, file, commit: true);
        Assert.Equal("IMP-DUPLICATE-FILE", Assert.Single(duplicate.Errors).Code);

        await using var verify = Db(fixture.OrganizationId);
        Assert.Equal(1500, await verify.ActivityData.CountAsync());
        Assert.Equal(1500, await verify.AuditEvents.CountAsync(item => item.Action == "activity.version.created"));
        var batches = await verify.ActivityImportBatches.AsNoTracking().OrderBy(item => item.CreatedAt).ToArrayAsync();
        Assert.Equal(["Validated", "Committed", "Rejected"], batches.Select(item => item.Status));
        Assert.All(batches, batch => Assert.Equal(committed.SourceSha256, batch.SourceFileSha256));
        Assert.Equal(["activity.import.committed", "activity.import.rejected", "activity.import.validated"],
            await verify.AuditEvents.Where(item => item.Action.StartsWith("activity.import.")).Select(item => item.Action).OrderBy(item => item).ToArrayAsync());

        // Same input by hand: identical governed fields.
        await using (var db = Db(fixture.OrganizationId))
        {
            var manual = new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!);
            var table = ActivityImportTemplate.ReadTable(Csv(Row(fixture.FactorId, "1.5")), "row.csv").Rows;
            Assert.True((await manual.SaveAsync(Context(), ActivityImportTemplate.Parse(table, fixture.ProjectId).Rows[0].Input, null, default)).Succeeded);
        }
        var pair = await verify.ActivityData.AsNoTracking().Where(item => item.RawValue == 1.5m).ToArrayAsync();
        Assert.Equal(2, pair.Length);
        Assert.Equal(
            (pair[0].CanonicalValue, pair[0].CanonicalUnitCode, pair[0].AmountFormulaId, pair[0].FormulaInputsJson, pair[0].ConversionRuleVersion, pair[0].SupplierOrScenario),
            (pair[1].CanonicalValue, pair[1].CanonicalUnitCode, pair[1].AmountFormulaId, pair[1].FormulaInputsJson, pair[1].ConversionRuleVersion, pair[1].SupplierOrScenario));
    }

    [Fact]
    public async Task FullSizeFile_CommitsInsideTheMultipartDeadline()
    {
        var fixture = await SeedAsync("Draft");
        var file = Csv(Enumerable.Range(1, ActivityImportTemplate.MaxRows).Select(index => Row(fixture.FactorId, $"{index}.5")).ToArray());

        // Same limit as MultipartRequestDeadline in the web host.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var elapsed = Stopwatch.StartNew();
        var outcome = await ImportAsync(fixture, file, commit: true, cancellationToken: deadline.Token);
        output.WriteLine($"{ActivityImportTemplate.MaxRows} rows committed in {elapsed.Elapsed.TotalSeconds:F1} s");

        Assert.Equal((ActivityImportTemplate.MaxRows, true), (outcome.AcceptedRows, outcome.Committed));
        await using var verify = Db(fixture.OrganizationId);
        Assert.Equal(ActivityImportTemplate.MaxRows, await verify.ActivityData.CountAsync());
        Assert.Equal(ActivityImportTemplate.MaxRows, await verify.AuditEvents.Where(item => item.Action == "activity.version.created")
            .Select(item => item.ResourceId).Distinct().CountAsync());
    }

    [Fact]
    public async Task OneBadRow_RejectsTheWholeBatch_WithStableCodesPerRowAndField()
    {
        var fixture = await SeedAsync("Draft");
        var file = Csv(
            Row(fixture.FactorId),
            Row(fixture.FactorId, value: "ten"),
            Row(fixture.FactorId, stage: "Moon"),
            Row(fixture.FactorId, stage: "Distribution"),
            Row(Guid.NewGuid()));

        var outcome = await ImportAsync(fixture, file, commit: true);

        Assert.False(outcome.Committed);
        Assert.Equal(OperationStatus.Invalid, outcome.Status);
        Assert.Equal(
            [(3, "raw_value", "IMP-NUMBER"), (4, "stage", "IMP-STAGE"), (5, null, "IMP-ROW-REJECTED"), (6, null, "IMP-ROW-REJECTED")],
            outcome.Errors.Select(item => (item.Row, item.Column, item.Code)).ToArray());
        await using var verify = Db(fixture.OrganizationId);
        Assert.False(await verify.ActivityData.AnyAsync());
        Assert.Equal("Rejected", (await verify.ActivityImportBatches.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task OneBadRowInALaterSaveBatch_RollsBackTheEarlierBatches()
    {
        var fixture = await SeedAsync("Draft");
        var rows = Enumerable.Range(1, 250).Select(index => Row(fixture.FactorId, $"{index}")).ToArray();
        rows[149] = Row(fixture.FactorId, stage: "Distribution");

        var outcome = await ImportAsync(fixture, Csv(rows), commit: true);

        Assert.Equal((151, null, "IMP-ROW-REJECTED", "不適用階段不可新增活動數據。"),
            (Assert.Single(outcome.Errors).Row, outcome.Errors[0].Column, outcome.Errors[0].Code, outcome.Errors[0].Message));
        await using var verify = Db(fixture.OrganizationId);
        Assert.False(await verify.ActivityData.AnyAsync());
        Assert.Equal("activity.import.rejected", (await verify.AuditEvents.AsNoTracking().SingleAsync()).Action);
    }

    [Fact]
    public async Task HeaderProblems_LockedInventory_AndPermissions_AreReportedBeforeAnyRowIsTouched()
    {
        var fixture = await SeedAsync("Draft");
        var badHeader = Encoding.UTF8.GetBytes("stage,mystery\nRawMaterial,x\n");
        Assert.Contains((await ImportAsync(fixture, badHeader, commit: false)).Errors, item => item.Code == "IMP-HEADER-MISSING");
        Assert.Contains((await ImportAsync(fixture, badHeader, commit: false)).Errors, item => item is { Code: "IMP-HEADER-UNKNOWN", Column: "mystery" });
        Assert.Equal("IMP-FILE-FORMAT", Assert.Single((await ImportAsync(fixture, [0xff, 0xfe, 0x00], commit: false)).Errors).Code);
        Assert.Equal(OperationStatus.Forbidden, (await ImportAsync(fixture, Csv(Row(fixture.FactorId)), commit: true, allowed: false)).Status);

        var locked = await SeedAsync("Submitted");
        Assert.Equal("IMP-PROJECT-LOCKED", Assert.Single((await ImportAsync(locked, Csv(Row(locked.FactorId)), commit: true)).Errors).Code);
    }

    [Fact]
    public void Xlsx_TheTemplateExportedAsAWorkbook_ParsesLikeTheCsv()
    {
        var factorId = Guid.NewGuid();
        var csvTable = ActivityImportTemplate.ReadTable(Csv(Row(factorId)), "a.csv").Rows;
        var workbook = CarbonFootprint.Application.Exports.ExcelWorkbook.Create(
            [new("activities", csvTable.Select(row => (IReadOnlyList<object?>)row.Cast<object?>().ToArray()).ToArray())]);

        var (xlsxTable, error) = ActivityImportTemplate.ReadTable(workbook, "a.xlsx");

        Assert.Null(error);
        Assert.Equal(ActivityImportTemplate.Parse(csvTable, Guid.Empty).Rows[0].Input, ActivityImportTemplate.Parse(xlsxTable, Guid.Empty).Rows[0].Input);
    }

    [Theory]
    [InlineData("<row><c r=\"ZZZZZZ1\" t=\"inlineStr\"><is><t>x</t></is></c></row>", 1)]
    [InlineData("<row><c r=\"A1\" t=\"inlineStr\"><is><t>AAAAAAAAAAAAAAAA</t></is></c></row>", 5_000_000)]
    public void Xlsx_OversizedExpandedContentIsRefused(string row, int repeat)
    {
        using var file = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(repeat > 1 ? "xl/sharedStrings.xml" : "xl/worksheets/sheet1.xml").Open());
            writer.Write("<r>");
            for (var index = 0; index < repeat; index++) writer.Write(repeat > 1 ? "<si><t>AAAA</t></si>" : row);
            writer.Write("</r>");
        }

        var (rows, error) = ActivityImportTemplate.ReadTable(file.ToArray(), "a.xlsx");

        Assert.Empty(rows);
        Assert.Equal("IMP-FILE-FORMAT", error?.Code);
    }

    [Fact]
    public void Tables_AreReadOnlyPastTheRowLimit()
    {
        var csv = Encoding.UTF8.GetBytes("stage\n" + string.Concat(Enumerable.Repeat("RawMaterial\n", ActivityImportTemplate.MaxRows + 50)));

        Assert.Equal(ActivityImportTemplate.MaxRows + 2, ActivityImportTemplate.ReadTable(csv, "a.csv").Rows.Count);
    }

    private static async Task<ActivityImportOutcome> ImportAsync(Fixture fixture, byte[] file, bool commit, bool allowed = true, CancellationToken cancellationToken = default)
    {
        await using var db = Db(fixture.OrganizationId);
        var scope = new Scope(fixture.OrganizationId);
        var activities = new ActivityDataService(db, new Authorizer(allowed), scope, null!);
        return await new ActivityImportService(db, new Authorizer(allowed), scope, activities)
            .ImportAsync(Context(), fixture.ProjectId, file, "activities.csv", commit, cancellationToken);
    }
}
