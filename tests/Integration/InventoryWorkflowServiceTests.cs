using System.IO.Compression;
using System.Security.Claims;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Inventory submit/review run without any Razor PageModel; readiness is stubbed so only the workflow rules are under test.</summary>
public sealed class InventoryWorkflowServiceTests
{
    [Fact]
    public async Task Submit_DeniedCallerChangesNothing()
    {
        var (organizationId, projectId, _) = await SeedAsync();
        await using var db = Db(organizationId);

        var result = await Service(db, organizationId, allowed: false, new StubReadiness())
            .SubmitAsync(Context(Guid.NewGuid()), projectId, Version(organizationId, projectId), [], default);

        Assert.Equal(OperationStatus.Forbidden, result.Status);
        await using var verify = Db(organizationId);
        Assert.Equal("Draft", (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).WorkflowStatus);
        Assert.False(await verify.AuditEvents.AnyAsync());
    }

    [Fact]
    public async Task Submit_BlockingFindingsAreReturnedAsDetailsAndNothingChanges()
    {
        var (organizationId, projectId, _) = await SeedAsync();
        await using var db = Db(organizationId);
        var blocking = new ReadinessFinding("RDY-TEST", ReadinessSeverity.BlockingError, "InventoryProjectVersion", projectId.ToString(),
            null, string.Empty, "blocked", "fix it");

        var result = await Service(db, organizationId, allowed: true, new StubReadiness(new ReadinessReport([blocking], [], DateOnly.FromDateTime(DateTime.UtcNow))))
            .SubmitAsync(Context(Guid.NewGuid()), projectId, Version(organizationId, projectId), [], default);

        Assert.Equal(OperationStatus.Invalid, result.Status);
        Assert.Contains("RDY-TEST：blocked", result.Details!);
        await using var verify = Db(organizationId);
        Assert.Equal("Draft", (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).WorkflowStatus);
    }

    [Fact]
    public async Task Export_IncludesReadinessFindingsWithSubmittedAcknowledgementAndReportHash()
    {
        var (organizationId, projectId, _) = await SeedAsync();
        await using (var seed = Db(organizationId))
        {
            // The snapshot behind an export without a run needs a bound PCR.
            var pcrId = Guid.NewGuid();
            seed.PcrVersions.Add(new PcrVersionRecord
            {
                Id = pcrId,
                OrganizationId = organizationId,
                RuleSetId = Guid.NewGuid(),
                RegistrationNumber = $"PCR-{pcrId:N}",
                VersionNumber = 1,
                Title = "Export PCR",
                PublicationStatus = "Draft",
                SourceReference = "https://example.test/pcr"
            });
            (await seed.InventoryProjectVersions.SingleAsync()).PcrVersionId = pcrId;
            await seed.SaveChangesAsync();
        }
        var explanation = new ReadinessFinding("RDY-ACTIVITY-AGE", ReadinessSeverity.RequiredExplanation, "ActivityData", "activity-1",
            LifecycleStage.Manufacturing, "supplier", "old data", "explain");
        var readiness = new StubReadiness(new ReadinessReport([explanation], [], new DateOnly(2026, 12, 1)));
        await using (var db = Db(organizationId))
        {
            Assert.True((await Service(db, organizationId, allowed: true, readiness).SubmitAsync(Context(Guid.NewGuid()), projectId,
                Version(organizationId, projectId), [new ReadinessAcknowledgement("RDY-ACTIVITY-AGE", "activity-1", "still representative")], default)).Succeeded);
        }

        await using var exportDb = Db(organizationId);
        var outcome = await new InventoryExportService(exportDb, new Authorizer(true), new InventorySnapshotReader(exportDb),
                CalculationBuildProvenance.Create("readiness-export-test", new string('c', 40)), readiness)
            .ExportExcelAsync(Context(Guid.NewGuid()), projectId, null, default);

        Assert.Equal(OperationStatus.Succeeded, outcome.Status);
        using var archive = new ZipArchive(new MemoryStream(outcome.File!.Content));
        var summary = await new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEndAsync();
        var sheet = await new StreamReader(archive.GetEntry("xl/worksheets/sheet6.xml")!.Open()).ReadToEndAsync();
        Assert.Contains(new ReadinessReport([explanation], [], new DateOnly(2026, 12, 1)).Sha256(), summary, StringComparison.Ordinal);
        Assert.DoesNotContain("尚未送審", summary, StringComparison.Ordinal);
        Assert.Contains("RDY-ACTIVITY-AGE", sheet, StringComparison.Ordinal);
        Assert.Contains("須說明", sheet, StringComparison.Ordinal);
        Assert.Contains("still representative", sheet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Submit_ThenApprove_RecordsReviewerAndAuditsBothTransitions()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync();
        await using (var db = Db(organizationId))
        {
            var submitted = await Service(db, organizationId, allowed: true, new StubReadiness())
                .SubmitAsync(Context(Guid.NewGuid()), projectId, Version(organizationId, projectId), [], default);
            Assert.True(submitted.Succeeded);
        }
        await using (var db = Db(organizationId))
        {
            var approved = await Service(db, organizationId, allowed: true, new StubReadiness())
                .ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, " ok ", Version(organizationId, projectId), default);
            Assert.True(approved.Succeeded);
        }

        await using var verify = Db(organizationId);
        var stored = await verify.InventoryProjectVersions.AsNoTracking().SingleAsync();
        Assert.Equal("Approved", stored.WorkflowStatus);
        Assert.Equal(reviewer, stored.ReviewedBy);
        Assert.Equal("ok", stored.ReviewComment);
        Assert.Equal(1, await verify.AuditEvents.CountAsync(item => item.Action == "inventory.submitted"));
        Assert.Equal(1, await verify.AuditEvents.CountAsync(item => item.Action == "inventory.approved"));
    }

    [Fact]
    public async Task Review_ApprovalIsRefusedWhenCalculationIsNotCurrent_AndChangesRequestedNeedsComment()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync(status: "Submitted");
        await using var db = Db(organizationId);
        var service = Service(db, organizationId, allowed: true, new StubReadiness(runError: "stale run"));

        var approve = await service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default);
        var noComment = await service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.ChangesRequested, " ", Version(organizationId, projectId), default);
        var wrongDecision = await service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Submitted, null, Version(organizationId, projectId), default);

        Assert.Equal(OperationStatus.Invalid, approve.Status);
        Assert.Equal("stale run", approve.Message);
        Assert.Equal(OperationStatus.Invalid, noComment.Status);
        Assert.Equal(OperationStatus.BadRequest, wrongDecision.Status);
        await using var verify = Db(organizationId);
        Assert.Equal("Submitted", (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).WorkflowStatus);
    }

    [Fact]
    public async Task Review_StaleVersionIsRejectedAsConflictAndAudited()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync(status: "Submitted");
        var stale = Version(organizationId, projectId);
        await using (var editor = Db(organizationId))
        {
            (await editor.InventoryProjectVersions.SingleAsync()).FunctionalUnit = "edited elsewhere";
            await editor.SaveChangesAsync();
        }

        await using var db = Db(organizationId);
        var result = await Service(db, organizationId, allowed: true, new StubReadiness())
            .ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.ChangesRequested, "fix", stale, default);

        Assert.Equal(OperationStatus.Conflict, result.Status);
        await using var verify = Db(organizationId);
        Assert.Equal("Submitted", (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).WorkflowStatus);
        Assert.Equal("concurrency.rejected", (await verify.AuditEvents.AsNoTracking().SingleAsync()).Action);
    }

    [Fact]
    public async Task SeparationOfDuties_TheSubmitterCannotReviewOrApprove_ButAnIndependentReviewerCan()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync();
        var submitter = await AddUserAsync(organizationId, OrganizationRole.Owner);
        await using (var db = Db(organizationId))
        {
            Assert.True((await Service(db, organizationId, allowed: true, new StubReadiness())
                .SubmitAsync(Context(submitter), projectId, Version(organizationId, projectId), [], default)).Succeeded);
        }

        await using (var db = Db(organizationId))
        {
            var service = Service(db, organizationId, allowed: true, new StubReadiness());
            Assert.False(await service.IsIndependentAsync(submitter, projectId, default));
            foreach (var attempt in new[]
                     {
                         await service.StartReviewAsync(Context(submitter), projectId, Version(organizationId, projectId), default),
                         await service.ReviewAsync(Context(submitter), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default),
                         await service.ReviewAsync(Context(submitter), projectId, InventoryWorkflowStatus.ChangesRequested, "x", Version(organizationId, projectId), default),
                         await service.AddFindingAsync(Context(submitter), projectId, Finding(), default)
                     })
            {
                Assert.Equal(OperationStatus.Invalid, attempt.Status);
                Assert.Contains("職責分離", attempt.Message ?? string.Join("", attempt.Details ?? []), StringComparison.Ordinal);
            }
            Assert.True(await service.IsIndependentAsync(reviewer, projectId, default));
            Assert.True((await service.StartReviewAsync(Context(reviewer), projectId, Version(organizationId, projectId), default)).Succeeded);
        }
        await using var verify = Db(organizationId);
        Assert.Equal("InReview", (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).WorkflowStatus);
    }

    [Fact]
    public async Task OpenFindings_BlockApproval_AndAResubmissionStartsANewCycleKeepingTheFirstDecision()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync();
        var editor = await AddUserAsync(organizationId, OrganizationRole.Contributor);
        Task<OperationResult> Run(Func<InventoryWorkflowService, Task<OperationResult>> action)
        {
            var db = Db(organizationId);
            return action(Service(db, organizationId, allowed: true, new StubReadiness())).ContinueWith(task => { db.Dispose(); return task.Result; });
        }

        Assert.True((await Run(service => service.SubmitAsync(Context(editor), projectId, Version(organizationId, projectId), [], default))).Succeeded);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.AddFindingAsync(Context(reviewer), projectId,
            Finding() with { TargetType = "Activity", TargetId = Guid.NewGuid() }, default))).Status);
        Assert.True((await Run(service => service.AddFindingAsync(Context(reviewer), projectId, Finding(), default))).Succeeded);
        var blocked = await Run(service => service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default));
        Assert.Equal(OperationStatus.Invalid, blocked.Status);
        Assert.Contains("1 項審查發現", string.Join("", blocked.Details ?? [blocked.Message]), StringComparison.Ordinal);
        Assert.True((await Run(service => service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.ChangesRequested, "see finding",
            Version(organizationId, projectId), default))).Succeeded);

        var finding = await FindingAsync(organizationId);
        Assert.True((await Run(service => service.RespondToFindingAsync(Context(editor), finding.Id, "boundary corrected", finding.RowVersion, default))).Succeeded);
        Assert.True((await Run(service => service.SubmitAsync(Context(editor), projectId, Version(organizationId, projectId), [], default))).Succeeded);
        await using (var db = Db(organizationId))
        {
            Assert.Equal("Resubmitted", (await db.InventoryProjectVersions.AsNoTracking().SingleAsync()).WorkflowStatus);
        }
        finding = await FindingAsync(organizationId);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.CloseFindingAsync(Context(reviewer), finding.Id, accept: true, " ", finding.RowVersion, default))).Status);
        Assert.True((await Run(service => service.CloseFindingAsync(Context(reviewer), finding.Id, accept: false, "verified fix", finding.RowVersion, default))).Succeeded);
        Assert.True((await Run(service => service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default))).Succeeded);

        await using var verify = Db(organizationId);
        var cycles = await verify.InventoryReviewCycles.AsNoTracking().OrderBy(item => item.CycleNumber).ToArrayAsync();
        Assert.Equal(["ChangesRequested", "Approved"], cycles.Select(item => item.Outcome));
        Assert.All(cycles, cycle => Assert.Equal(reviewer, cycle.DecidedBy));
        Assert.Equal("Resolved", (await verify.InventoryReviewFindings.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(["finding.created", "finding.resolved", "finding.responded"],
            await verify.AuditEvents.Where(item => item.Action.StartsWith("finding.")).Select(item => item.Action).OrderBy(item => item).ToArrayAsync());
        // Decided cycles and findings are retained by the database itself.
        var cycleId = cycles[0].Id;
        var update = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            verify.Database.ExecuteSqlInterpolatedAsync($"UPDATE app.inventory_review_cycles SET outcome = 'Approved' WHERE id = {cycleId}"));
        Assert.Equal("55000", update.SqlState);
        var delete = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            verify.Database.ExecuteSqlRawAsync("DELETE FROM app.inventory_review_findings"));
        Assert.Equal("55000", delete.SqlState);
    }

    [Fact]
    public async Task Verification_NeedsTheAssignedIndependentVerifierAndASignedStatement_ThenPublicationSupersedesAndCanBeRevoked()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync(status: "Approved");
        var verifier = await AddUserAsync(organizationId, OrganizationRole.Verifier);
        var otherVerifier = await AddUserAsync(organizationId, OrganizationRole.Verifier);
        var manager = await AddUserAsync(organizationId, OrganizationRole.Owner);
        Task<OperationResult> Run(Func<InventoryWorkflowService, Task<OperationResult>> action)
        {
            var db = Db(organizationId);
            return action(Service(db, organizationId, allowed: true, new StubReadiness())).ContinueWith(task => { db.Dispose(); return task.Result; });
        }
        var request = new VerificationRequest("Verifier Ltd", "Lead verifier", "ENG-1", "Cradle-to-gate", verifier);

        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.RequestVerificationAsync(Context(manager), projectId,
            request with { VerifierUserId = reviewer }, Version(organizationId, projectId), default))).Status);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.RequestVerificationAsync(Context(manager), projectId,
            request with { Scope = " " }, Version(organizationId, projectId), default))).Status);
        Assert.True((await Run(service => service.RequestVerificationAsync(Context(manager), projectId, request, Version(organizationId, projectId), default))).Succeeded);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.StartVerificationAsync(Context(otherVerifier), projectId, Version(organizationId, projectId), default))).Status);
        Assert.True((await Run(service => service.StartVerificationAsync(Context(verifier), projectId, Version(organizationId, projectId), default))).Succeeded);

        var conclusion = new VerificationConclusion(InventoryWorkflowStatus.Verified, "10% sample", "all items checked", "Reasonable assurance");
        var unsampled = await Run(service => service.ConcludeVerificationAsync(Context(verifier), projectId, conclusion, Version(organizationId, projectId), default));
        Assert.Contains("抽樣項目", string.Join("", unsampled.Details ?? [unsampled.Message]), StringComparison.Ordinal);
        var sample = new VerificationSampleInput("InventoryProjectVersion", null, "Largest contributor", "Traced to invoice", "No deviation");
        foreach (var (actor, input) in new[]
                 {
                     (otherVerifier, sample), (verifier, sample with { Result = " " }),
                     (verifier, sample with { TargetType = "Activity", TargetId = Guid.NewGuid() })
                 })
            Assert.Equal(OperationStatus.Invalid, (await Run(service => service.AddSampleAsync(Context(actor), projectId, input, default))).Status);
        Assert.True((await Run(service => service.AddSampleAsync(Context(verifier), projectId, sample with { Reason = "Recorded by mistake" }, default))).Succeeded);
        Assert.True((await Run(service => service.AddSampleAsync(Context(verifier), projectId, sample, default))).Succeeded);
        Guid withdrawnSample;
        await using (var db = Db(organizationId))
            withdrawnSample = (await db.InventoryVerificationSamples.SingleAsync(item => item.Reason == "Recorded by mistake")).Id;
        Assert.True((await Run(service => service.RemoveSampleAsync(Context(verifier), projectId, withdrawnSample, default))).Succeeded);
        Assert.Equal(OperationStatus.NotFound, (await Run(service => service.RemoveSampleAsync(Context(verifier), projectId, withdrawnSample, default))).Status);
        var unsigned = await Run(service => service.ConcludeVerificationAsync(Context(verifier), projectId, conclusion, Version(organizationId, projectId), default));
        Assert.Contains("簽署查驗聲明", string.Join("", unsigned.Details ?? [unsigned.Message]), StringComparison.Ordinal);
        var statementSha = new string('5', 64);
        await using (var db = Db(organizationId))
        {
            var verificationId = (await db.InventoryVerifications.SingleAsync()).Id;
            InventoryServices.AddEvidence(db, organizationId, verificationId, statementSha, "statement.pdf", "Verification", category: "VerificationStatement");
            await db.SaveChangesAsync();
        }
        Assert.True((await Run(service => service.ConcludeVerificationAsync(Context(verifier), projectId, conclusion, Version(organizationId, projectId), default))).Succeeded);

        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.AddSampleAsync(Context(verifier), projectId, sample, default))).Status);
        await using (var db = Db(organizationId))
        {
            Assert.Equal(2, await db.InventoryVerificationSamples.CountAsync());
            foreach (var sql in new FormattableString[]
                     {
                         $"DELETE FROM app.inventory_verification_samples WHERE id = {withdrawnSample}",
                         $"UPDATE app.inventory_verification_samples SET removed_at = NULL WHERE id = {withdrawnSample}",
                         $"UPDATE app.inventory_verification_samples SET result = 'changed' WHERE verification_id IS NOT NULL AND organization_id = {organizationId}"
                     })
                Assert.Equal("55000", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync(sql))).SqlState);
        }

        // An earlier published footprint of the same product.
        Guid earlierId;
        await using (var db = Db(organizationId))
        {
            var current = await db.InventoryProjectVersions.AsNoTracking().SingleAsync();
            earlierId = Guid.NewGuid();
            db.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
            {
                Id = earlierId,
                OrganizationId = organizationId,
                ProductVersionId = current.ProductVersionId,
                VersionNumber = 0,
                PeriodStart = new DateOnly(2025, 1, 1),
                PeriodEnd = new DateOnly(2025, 12, 31),
                FunctionalUnit = "1 kg product",
                PcrVersion = "none",
                WorkflowStatus = "Published"
            });
            await db.SaveChangesAsync();
        }
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.PublishAsync(Context(manager), projectId, today, Version(organizationId, projectId), default))).Status);
        Assert.True((await Run(service => service.PublishAsync(Context(manager), projectId, today.AddYears(1), Version(organizationId, projectId), default))).Succeeded);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.ExpireAsync(Context(manager), projectId, Version(organizationId, projectId), default))).Status);
        Assert.Equal(OperationStatus.Invalid, (await Run(service => service.RevokeAsync(Context(manager), projectId, " ", Version(organizationId, projectId), default))).Status);
        Assert.True((await Run(service => service.RevokeAsync(Context(manager), projectId, "factor error found", Version(organizationId, projectId), default))).Succeeded);

        await using var verify = Db(organizationId);
        var stored = await verify.InventoryProjectVersions.AsNoTracking().SingleAsync(item => item.Id == projectId);
        Assert.Equal("Revoked", stored.WorkflowStatus);
        Assert.Equal("factor error found", stored.RevocationReason);
        Assert.Equal("Superseded", (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync(item => item.Id == earlierId)).WorkflowStatus);
        var verification = await verify.InventoryVerifications.AsNoTracking().SingleAsync();
        Assert.Equal("Verified", verification.Conclusion);
        Assert.Equal(statementSha, verification.StatementSha256);
        Assert.NotNull((await verify.EvidenceDocumentVersions.AsNoTracking().SingleAsync()).RetentionLockedAt);
        Assert.Equal(
            ["inventory.publication.published", "inventory.publication.revoked", "inventory.publication.superseded",
                "inventory.verification.requested", "inventory.verification.started", "inventory.verification.verified"],
            await verify.AuditEvents.Where(item => item.Action.StartsWith("inventory.") && !item.Action.EndsWith(".related")).Select(item => item.Action).OrderBy(item => item).ToArrayAsync());
    }

    [Fact]
    public async Task Verification_CanReturnForCorrection_KeepingItsRecord_AndANewVerificationFollowsReview()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync();
        var editor = await AddUserAsync(organizationId, OrganizationRole.Contributor);
        var manager = await AddUserAsync(organizationId, OrganizationRole.Owner);
        var verifier = await AddUserAsync(organizationId, OrganizationRole.Verifier);
        async Task<OperationResult> As(OrganizationRole role, Func<InventoryWorkflowService, uint, Task<OperationResult>> action)
        {
            await using var db = Db(organizationId);
            return await action(new InventoryWorkflowService(db, new RoleAuthorizer(role, true), new Scope(organizationId), new StubReadiness()), Version(organizationId, projectId));
        }
        async Task<IReadOnlyList<NotificationRow>> For(Guid user)
        {
            await using var db = Db(organizationId);
            return await NotificationQuery.ListAsync(db, user, default);
        }
        Task<OperationResult> Conclude(InventoryWorkflowStatus decision, string? statement) => As(OrganizationRole.Verifier, (service, version) =>
            service.ConcludeVerificationAsync(Context(verifier), projectId, new(decision, decision == InventoryWorkflowStatus.ChangesRequested ? null : "plan",
                decision == InventoryWorkflowStatus.ChangesRequested ? null : "checked", statement), version, default));
        async Task ReachVerificationAsync()
        {
            Assert.True((await As(OrganizationRole.Contributor, (service, version) => service.SubmitAsync(Context(editor), projectId, version, [], default))).Succeeded);
            Assert.Equal(OperationStatus.Invalid, (await Conclude(InventoryWorkflowStatus.ChangesRequested, "not in verification")).Status);
            Assert.True((await As(OrganizationRole.Reviewer, (service, version) => service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, version, default))).Succeeded);
            Assert.True((await As(OrganizationRole.Owner, (service, version) => service.RequestVerificationAsync(Context(manager), projectId,
                new("Verifier Ltd", "Lead verifier", "ENG-1", "Cradle-to-gate", verifier), version, default))).Succeeded);
            Assert.True((await As(OrganizationRole.Verifier, (service, version) => service.StartVerificationAsync(Context(verifier), projectId, version, default))).Succeeded);
        }

        await ReachVerificationAsync();
        Assert.True((await As(OrganizationRole.Verifier, (service, _) => service.AddFindingAsync(Context(verifier), projectId, Finding(), default))).Succeeded);
        foreach (var statement in new[] { " ", new string('x', 2001) })
            Assert.Equal(OperationStatus.Invalid, (await Conclude(InventoryWorkflowStatus.ChangesRequested, statement)).Status);
        // A reviewer cannot end a verification, although reviewers may return a version under review.
        Assert.Equal(OperationStatus.Invalid, (await As(OrganizationRole.Reviewer, (service, version) =>
            service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.ChangesRequested, "stop", version, default))).Status);
        Assert.Equal(OperationStatus.Forbidden, (await As(OrganizationRole.Reviewer, (service, version) =>
            service.ConcludeVerificationAsync(Context(verifier), projectId, new(InventoryWorkflowStatus.ChangesRequested, null, null, "stop"), version, default))).Status);
        Assert.True((await Conclude(InventoryWorkflowStatus.ChangesRequested, "Transport distance is wrong")).Succeeded);

        var notice = Assert.Single(await For(editor));
        Assert.Equal((NotificationKind.InventoryReturned, "Transport distance is wrong"), (notice.Kind, notice.Detail));
        Assert.Empty(await For(verifier));
        var finding = await FindingAsync(organizationId);
        Assert.True((await As(OrganizationRole.Contributor, (service, _) => service.RespondToFindingAsync(Context(editor), finding.Id, "fixed", finding.RowVersion, default))).Succeeded);

        await ReachVerificationAsync();
        Assert.Empty(await For(editor));
        await As(OrganizationRole.Verifier, (service, _) => service.AddSampleAsync(Context(verifier), projectId, new("InventoryProjectVersion", null, "reason", "procedure", "ok"), default));
        Assert.Contains("查驗發現", (await Conclude(InventoryWorkflowStatus.Verified, "assured")).Message ?? string.Empty);
        finding = await FindingAsync(organizationId);
        Assert.True((await As(OrganizationRole.Verifier, (service, _) => service.CloseFindingAsync(Context(verifier), finding.Id, false, "ok", finding.RowVersion, default))).Succeeded);
        await using (var db = Db(organizationId))
        {
            var current = (await db.InventoryVerifications.SingleAsync(item => item.ConcludedAt == null)).Id;
            InventoryServices.AddEvidence(db, organizationId, current, new string('b', 64), "statement.pdf", "Verification", category: "VerificationStatement");
            await db.SaveChangesAsync();
        }
        Assert.True((await Conclude(InventoryWorkflowStatus.Verified, "assured")).Succeeded);

        Assert.Equal([NotificationKind.VerificationPassed], (await For(manager)).Select(item => item.Kind));
        await using var verify = Db(organizationId);
        var records = await verify.InventoryVerifications.AsNoTracking().OrderBy(item => item.RequestedAt).ToArrayAsync();
        Assert.Equal(["ChangesRequested", "Verified"], records.Select(item => item.Conclusion!));
        Assert.Equal("Transport distance is wrong", records[0].ConclusionStatement);
        Assert.Equal(["Approved", "Approved"], await verify.InventoryReviewCycles.OrderBy(item => item.CycleNumber).Select(item => item.Outcome!).ToArrayAsync());
        Assert.True(await verify.AuditEvents.AnyAsync(item => item.Action == "inventory.verification.returned" && item.ActorId == verifier));
    }

    [Fact]
    public async Task Notifications_FollowTheWorkflow_ReachOnlyTheirRecipient_AndDisappearWhenHandled()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync();
        var editor = await AddUserAsync(organizationId, OrganizationRole.Contributor);
        var owner = await AddUserAsync(organizationId, OrganizationRole.Contributor);
        var manager = await AddUserAsync(organizationId, OrganizationRole.Owner);
        var verifier = await AddUserAsync(organizationId, OrganizationRole.Verifier);
        async Task Run(Func<InventoryWorkflowService, Task<OperationResult>> action)
        {
            await using var db = Db(organizationId);
            Assert.True((await action(Service(db, organizationId, allowed: true, new StubReadiness()))).Succeeded);
        }
        async Task<NotificationKind[]> For(Guid user, Guid? scope = null)
        {
            await using var db = Db(scope ?? organizationId);
            return (await NotificationQuery.ListAsync(db, user, default)).Select(item => item.Kind).ToArray();
        }
        async Task AssertOnly(Guid recipient, NotificationKind kind)
        {
            foreach (var user in new[] { reviewer, editor, owner, manager, verifier })
                Assert.Equal(user == recipient ? [kind] : [], await For(user));
        }

        await Run(service => service.SubmitAsync(Context(editor), projectId, Version(organizationId, projectId), [], default));
        var due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        await Run(service => service.AddFindingAsync(Context(reviewer), projectId, Finding() with { OwnerUserId = owner, DueDate = due }, default));
        await AssertOnly(owner, NotificationKind.FindingAssigned);
        Assert.Empty(await For(owner, Guid.NewGuid()));
        await using (var db = Db(organizationId)) Assert.Equal(due, Assert.Single(await NotificationQuery.ListAsync(db, owner, default)).DueDate);
        await Run(service => service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.ChangesRequested, "fix", Version(organizationId, projectId), default));
        Assert.Equal([NotificationKind.InventoryReturned], await For(editor));
        var finding = await FindingAsync(organizationId);
        await Run(service => service.RespondToFindingAsync(Context(owner), finding.Id, "done", finding.RowVersion, default));
        await AssertOnly(editor, NotificationKind.InventoryReturned);

        await Run(service => service.SubmitAsync(Context(editor), projectId, Version(organizationId, projectId), [], default));
        Assert.Empty(await For(editor));
        finding = await FindingAsync(organizationId);
        await Run(service => service.CloseFindingAsync(Context(reviewer), finding.Id, accept: false, "ok", finding.RowVersion, default));
        await Run(service => service.ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default));
        await Run(service => service.RequestVerificationAsync(Context(manager), projectId,
            new VerificationRequest("Verifier Ltd", "Lead verifier", "ENG-1", "Cradle-to-gate", verifier), Version(organizationId, projectId), default));
        await AssertOnly(verifier, NotificationKind.VerificationAssigned);
        await Run(service => service.StartVerificationAsync(Context(verifier), projectId, Version(organizationId, projectId), default));
        await Run(service => service.AddSampleAsync(Context(verifier), projectId,
            new VerificationSampleInput("InventoryProjectVersion", null, "reason", "procedure", "deviation"), default));
        await Run(service => service.ConcludeVerificationAsync(Context(verifier), projectId,
            new VerificationConclusion(InventoryWorkflowStatus.Rejected, "plan", "checked", "not verified"), Version(organizationId, projectId), default));
        await AssertOnly(manager, NotificationKind.VerificationRejected);

        // A newer inventory of the same product answers the rejection.
        await using (var db = Db(organizationId))
        {
            var rejected = await db.InventoryProjectVersions.AsNoTracking().SingleAsync();
            db.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                ProductVersionId = rejected.ProductVersionId,
                VersionNumber = 2,
                PeriodStart = rejected.PeriodStart,
                PeriodEnd = rejected.PeriodEnd,
                FunctionalUnit = rejected.FunctionalUnit,
                PcrVersion = "none",
                WorkflowStatus = "Draft",
                CreatedAt = rejected.CreatedAt.AddMinutes(1)
            });
            await db.SaveChangesAsync();
        }
        Assert.Empty(await For(manager));
    }

    [Fact]
    public async Task RolesAndMfa_AreEnforcedPerTransition()
    {
        var (organizationId, projectId, reviewer) = await SeedAsync(status: "Submitted");
        await using var db = Db(organizationId);
        InventoryWorkflowService As(OrganizationRole role, bool mfa) => new(db, new RoleAuthorizer(role, mfa), new Scope(organizationId), new StubReadiness());

        Assert.Equal(OperationStatus.Forbidden, (await As(OrganizationRole.Reviewer, mfa: false)
            .ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default)).Status);
        Assert.Equal(OperationStatus.Forbidden, (await As(OrganizationRole.Verifier, mfa: true)
            .ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default)).Status);
        Assert.Equal(OperationStatus.Forbidden, (await As(OrganizationRole.Contributor, mfa: true)
            .AddFindingAsync(Context(reviewer), projectId, Finding(), default)).Status);
        Assert.Equal(OperationStatus.Forbidden, (await As(OrganizationRole.Reviewer, mfa: true)
            .PublishAsync(Context(reviewer), projectId, DateOnly.MaxValue, Version(organizationId, projectId), default)).Status);
        Assert.Equal(OperationStatus.Invalid, (await As(OrganizationRole.Owner, mfa: true)
            .PublishAsync(Context(reviewer), projectId, DateOnly.MaxValue, Version(organizationId, projectId), default)).Status);
        Assert.True((await As(OrganizationRole.Reviewer, mfa: true)
            .ReviewAsync(Context(reviewer), projectId, InventoryWorkflowStatus.Approved, null, Version(organizationId, projectId), default)).Succeeded);
    }

    private static ReviewFindingInput Finding() =>
        new("Major", "Boundary", "InventoryProjectVersion", null, "Boundary excludes packaging", null, null);

    private static async Task<InventoryReviewFindingRecord> FindingAsync(Guid organizationId)
    {
        await using var db = Db(organizationId);
        return await db.InventoryReviewFindings.AsNoTracking().SingleAsync();
    }

    private static async Task<Guid> AddUserAsync(Guid organizationId, OrganizationRole role)
    {
        var id = Guid.NewGuid();
        await using var db = Db(organizationId);
        db.Users.Add(new CarbonFootprint.Infrastructure.Identity.ApplicationUser { Id = id, UserName = $"wf-{id:N}@example.test", Email = $"wf-{id:N}@example.test" });
        db.OrganizationMemberships.Add(new OrganizationMembershipRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            UserId = id,
            Role = role.ToString(),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static InventoryWorkflowService Service(CarbonFootprintDbContext db, Guid organizationId, bool allowed, IInventoryReadiness readiness) =>
        new(db, new Authorizer(allowed), new Scope(organizationId), readiness);

    private static uint Version(Guid organizationId, Guid projectId)
    {
        using var db = Db(organizationId);
        return db.InventoryProjectVersions.AsNoTracking().Single(item => item.Id == projectId).RowVersion;
    }

    private static async Task<(Guid OrganizationId, Guid ProjectId, Guid Reviewer)> SeedAsync(string status = "Draft")
    {
        var organizationId = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var productVersionId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        await using var seed = Db(organizationId);
        seed.Users.Add(new CarbonFootprint.Infrastructure.Identity.ApplicationUser { Id = reviewer, UserName = $"wf-{reviewer:N}@example.test", Email = $"wf-{reviewer:N}@example.test" });
        seed.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "Workflow fixture" });
        seed.Products.Add(new ProductRecord { Id = productId, OrganizationId = organizationId, Name = "Workflow" });
        seed.ProductVersions.Add(new ProductVersionRecord
        {
            Id = productVersionId,
            OrganizationId = organizationId,
            ProductId = productId,
            VersionNumber = 1,
            NameZhTw = "Workflow"
        });
        seed.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
        {
            Id = projectId,
            OrganizationId = organizationId,
            ProductVersionId = productVersionId,
            VersionNumber = 1,
            PeriodStart = new DateOnly(2026, 1, 1),
            PeriodEnd = new DateOnly(2026, 12, 31),
            FunctionalUnit = "1 kg product",
            PcrVersion = "none",
            WorkflowStatus = status
        });
        await seed.SaveChangesAsync();
        return (organizationId, projectId, reviewer);
    }

    private static OperationContext Context(Guid actor) =>
        new(new ClaimsPrincipal(new ClaimsIdentity()), actor, "wf-" + Guid.NewGuid().ToString("N"), null);

    private static DbContextOptions<CarbonFootprintDbContext> Options() => new DbContextOptionsBuilder<CarbonFootprintDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION") ?? throw new InvalidOperationException("Isolated database required"))
        .UseSnakeCaseNamingConvention().Options;
    private static CarbonFootprintDbContext Db(Guid organizationId) => new(Options(), new Scope(organizationId));
    private sealed record Scope(Guid Id) : IOrganizationScope { public Guid? OrganizationId => Id; }
    private sealed class Authorizer(bool allowed) : IOperationAuthorizer
    {
        public Task<bool> IsAllowedAsync(OperationContext context, OrganizationPermission permission, bool requireMfa) => Task.FromResult(allowed);
    }
    private sealed class RoleAuthorizer(OrganizationRole role, bool mfa) : IOperationAuthorizer
    {
        public Task<bool> IsAllowedAsync(OperationContext context, OrganizationPermission permission, bool requireMfa) =>
            Task.FromResult(OrganizationPermissions.IsAllowed(role, permission) && (mfa || !requireMfa));
    }
    private sealed class StubReadiness(ReadinessReport? report = null, string? runError = null) : IInventoryReadiness
    {
        public Task<ReadinessReport> BuildReportAsync(Guid projectVersionId, IReadOnlyList<ReadinessAcknowledgement> acknowledgements, CancellationToken cancellationToken) =>
            Task.FromResult(report ?? new ReadinessReport([], [], DateOnly.FromDateTime(DateTime.UtcNow)));
        public Task<ReadinessAssessment> AssessAsync(Guid projectVersionId, IReadOnlyList<ReadinessAcknowledgement> acknowledgements, CancellationToken cancellationToken) =>
            Task.FromResult(new ReadinessAssessment(report ?? new ReadinessReport([], [], DateOnly.FromDateTime(DateTime.UtcNow)), runError));
        public Task<string?> GetCurrentRunErrorAsync(Guid projectVersionId, CancellationToken cancellationToken) => Task.FromResult(runError);
        public Task<IReadOnlyList<PcrRuleViolation>> ValidatePcrAsync(Guid projectVersionId, bool requireCompleteInventory, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PcrRuleViolation>>([]);
    }
}
