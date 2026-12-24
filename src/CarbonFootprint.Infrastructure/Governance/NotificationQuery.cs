using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public enum NotificationKind
{
    VerificationAssigned,
    FindingAssigned,
    InventoryReturned,
    VerificationPassed,
    VerificationRejected
}

/// <param name="Since">When the matter reached the user.</param>
public sealed record NotificationRow(
    NotificationKind Kind, Guid ProjectVersionId, string ProductName, int InventoryVersion, string Detail, DateOnly? DueDate, DateTimeOffset Since);

/// <summary>
/// What currently waits for one member, derived from workflow records. Nothing is stored or marked as read: an entry
/// disappears once the matter itself is handled.
/// </summary>
public static class NotificationQuery
{
    private static readonly string[] FindingStates =
        Enum.GetValues<InventoryWorkflowStatus>()
            .Where(item => InventoryWorkflow.AllowsEditing(item) || InventoryWorkflow.IsUnderReview(item) || item == InventoryWorkflowStatus.UnderVerification)
            .Select(item => item.ToString()).ToArray();

    /// <summary>Entries with a due date come first, earliest due first; the rest follow newest first.</summary>
    public static async Task<IReadOnlyList<NotificationRow>> ListAsync(CarbonFootprintDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var projects = from project in db.InventoryProjectVersions.AsNoTracking()
                       join product in db.ProductVersions.AsNoTracking() on project.ProductVersionId equals product.Id
                       select new { project.Id, project.VersionNumber, project.WorkflowStatus, project.CreatedAt, product.ProductId, product.NameZhTw };

        var findings = await (from finding in db.InventoryReviewFindings.AsNoTracking()
                              join project in projects on finding.InventoryProjectVersionId equals project.Id
                              where finding.OwnerUserId == userId && finding.Status == ReviewFindingCodes.Open && FindingStates.Contains(project.WorkflowStatus)
                              select new NotificationRow(NotificationKind.FindingAssigned, project.Id, project.NameZhTw, project.VersionNumber,
                                  finding.Description, finding.DueDate, finding.CreatedAt)).ToArrayAsync(cancellationToken);

        const string returned = nameof(InventoryWorkflowStatus.ChangesRequested);
        var returnedRows = await (from cycle in db.InventoryReviewCycles.AsNoTracking()
                                  join project in projects on cycle.InventoryProjectVersionId equals project.Id
                                  where cycle.SubmittedBy == userId && project.WorkflowStatus == returned
                                      && !db.InventoryReviewCycles.Any(later => later.InventoryProjectVersionId == project.Id && later.CycleNumber > cycle.CycleNumber)
                                  select new NotificationRow(NotificationKind.InventoryReturned, project.Id, project.NameZhTw, project.VersionNumber,
                                      cycle.DecisionComment ?? string.Empty, null, cycle.DecidedAt ?? cycle.SubmittedAt)).ToArrayAsync(cancellationToken);

        // A version the verifier returned keeps its approved cycle; the reason and time are those of the verification.
        var returnedIds = returnedRows.Select(item => item.ProjectVersionId).ToArray();
        var returnedByVerifier = (await db.InventoryVerifications.AsNoTracking()
                .Where(item => returnedIds.Contains(item.InventoryProjectVersionId) && item.Conclusion == returned)
                .Select(item => new { item.InventoryProjectVersionId, item.ConclusionStatement, item.ConcludedAt }).ToArrayAsync(cancellationToken))
            .GroupBy(item => item.InventoryProjectVersionId).ToDictionary(group => group.Key, group => group.MaxBy(item => item.ConcludedAt)!);
        returnedRows = returnedRows.Select(row => returnedByVerifier.TryGetValue(row.ProjectVersionId, out var source) && source.ConcludedAt > row.Since
            ? row with { Detail = source.ConclusionStatement ?? string.Empty, Since = source.ConcludedAt.Value }
            : row).ToArray();

        const string verified = nameof(InventoryWorkflowStatus.Verified);
        const string rejected = nameof(InventoryWorkflowStatus.Rejected);
        var verifications = await (from verification in db.InventoryVerifications.AsNoTracking()
                                   join project in projects on verification.InventoryProjectVersionId equals project.Id
                                   where (verification.VerifierUserId == userId && verification.ConcludedAt == null)
                                       || (verification.RequestedBy == userId && verification.Conclusion == project.WorkflowStatus
                                           && (project.WorkflowStatus == verified
                                               || (project.WorkflowStatus == rejected
                                                   && !projects.Any(newer => newer.ProductId == project.ProductId && newer.CreatedAt > project.CreatedAt))))
                                   select new
                                   {
                                       project.Id,
                                       project.NameZhTw,
                                       project.VersionNumber,
                                       project.WorkflowStatus,
                                       verification.EngagementReference,
                                       verification.ConclusionStatement,
                                       verification.RequestedAt,
                                       verification.ConcludedAt
                                   }).ToArrayAsync(cancellationToken);

        return findings.Concat(returnedRows).Concat(verifications.Select(item => new NotificationRow(
                item.ConcludedAt is null ? NotificationKind.VerificationAssigned
                    : item.WorkflowStatus == verified ? NotificationKind.VerificationPassed : NotificationKind.VerificationRejected,
                item.Id, item.NameZhTw, item.VersionNumber, item.ConclusionStatement ?? item.EngagementReference, null,
                item.ConcludedAt ?? item.RequestedAt)))
            .OrderBy(item => item.DueDate ?? DateOnly.MaxValue).ThenByDescending(item => item.Since).ToArray();
    }
}
