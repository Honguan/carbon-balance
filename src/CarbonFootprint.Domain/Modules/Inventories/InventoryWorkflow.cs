using CarbonFootprint.Domain.Modules.Organizations;

namespace CarbonFootprint.Domain.Modules.Inventories;

/// <summary>
/// Persisted workflow states (stored by name). "Readiness failure" and "ready for review" are derived from the
/// readiness report of a Draft/ChangesRequested version and are not stored.
/// </summary>
public enum InventoryWorkflowStatus
{
    Draft,
    Submitted,
    ChangesRequested,
    Approved,
    InReview,
    Resubmitted,
    VerificationRequested,
    UnderVerification,
    Verified,
    Rejected,
    Published,
    Superseded,
    Expired,
    Revoked
}

/// <summary>One allowed state change and what it demands of the actor.</summary>
/// <param name="RequiresIndependence">The actor must not have created or materially edited the inventory version.</param>
public sealed record InventoryTransition(
    InventoryWorkflowStatus From,
    InventoryWorkflowStatus To,
    string Action,
    OrganizationPermission Permission,
    bool RequiresMfa,
    bool RequiresIndependence);

/// <summary>The single definition of inventory workflow transitions; operations look a transition up here before applying it.</summary>
public static class InventoryWorkflow
{
    private const OrganizationPermission Edit = OrganizationPermission.EditInventory;
    private const OrganizationPermission Review = OrganizationPermission.ReviewInventory;
    private const OrganizationPermission Verify = OrganizationPermission.VerifyInventory;
    private const OrganizationPermission Manage = OrganizationPermission.ManageOrganization;

    public static readonly IReadOnlyList<InventoryTransition> Transitions =
    [
        new(InventoryWorkflowStatus.Draft, InventoryWorkflowStatus.Submitted, "inventory.submitted", Edit, true, false),
        new(InventoryWorkflowStatus.ChangesRequested, InventoryWorkflowStatus.Resubmitted, "inventory.submitted", Edit, true, false),
        new(InventoryWorkflowStatus.Submitted, InventoryWorkflowStatus.InReview, "inventory.review.started", Review, true, true),
        new(InventoryWorkflowStatus.Resubmitted, InventoryWorkflowStatus.InReview, "inventory.review.started", Review, true, true),
        new(InventoryWorkflowStatus.Submitted, InventoryWorkflowStatus.ChangesRequested, "inventory.changes-requested", Review, true, true),
        new(InventoryWorkflowStatus.Resubmitted, InventoryWorkflowStatus.ChangesRequested, "inventory.changes-requested", Review, true, true),
        new(InventoryWorkflowStatus.InReview, InventoryWorkflowStatus.ChangesRequested, "inventory.changes-requested", Review, true, true),
        new(InventoryWorkflowStatus.Submitted, InventoryWorkflowStatus.Approved, "inventory.approved", Review, true, true),
        new(InventoryWorkflowStatus.Resubmitted, InventoryWorkflowStatus.Approved, "inventory.approved", Review, true, true),
        new(InventoryWorkflowStatus.InReview, InventoryWorkflowStatus.Approved, "inventory.approved", Review, true, true),
        new(InventoryWorkflowStatus.Approved, InventoryWorkflowStatus.VerificationRequested, "inventory.verification.requested", Manage, true, false),
        new(InventoryWorkflowStatus.VerificationRequested, InventoryWorkflowStatus.UnderVerification, "inventory.verification.started", Verify, true, true),
        new(InventoryWorkflowStatus.UnderVerification, InventoryWorkflowStatus.Verified, "inventory.verification.verified", Verify, true, true),
        new(InventoryWorkflowStatus.UnderVerification, InventoryWorkflowStatus.Rejected, "inventory.verification.rejected", Verify, true, true),
        new(InventoryWorkflowStatus.UnderVerification, InventoryWorkflowStatus.ChangesRequested, "inventory.verification.returned", Verify, true, true),
        new(InventoryWorkflowStatus.Verified, InventoryWorkflowStatus.Published, "inventory.publication.published", Manage, true, false),
        new(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Superseded, "inventory.publication.superseded", Manage, true, false),
        new(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Expired, "inventory.publication.expired", Manage, false, false),
        new(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Revoked, "inventory.publication.revoked", Manage, true, false),
        new(InventoryWorkflowStatus.Verified, InventoryWorkflowStatus.Revoked, "inventory.publication.revoked", Manage, true, false)
    ];

    public static InventoryTransition? Find(InventoryWorkflowStatus current, InventoryWorkflowStatus next) =>
        Transitions.FirstOrDefault(item => item.From == current && item.To == next);

    public static bool CanTransition(InventoryWorkflowStatus current, InventoryWorkflowStatus next) => Find(current, next) is not null;

    public static void EnsureTransition(InventoryWorkflowStatus current, InventoryWorkflowStatus next)
    {
        if (!CanTransition(current, next))
        {
            throw new InvalidOperationException($"盤查狀態不可由 {current} 轉為 {next}。");
        }
    }

    /// <summary>A published version stays valid through its end date; without an end date it never passes validity.</summary>
    public static bool IsPastValidity(DateOnly? validUntil, DateOnly today) => validUntil < today;

    /// <summary>Governed inputs can only change before submission; every later state forces a new inventory version.</summary>
    public static bool AllowsEditing(InventoryWorkflowStatus status) =>
        status is InventoryWorkflowStatus.Draft or InventoryWorkflowStatus.ChangesRequested;

    /// <summary>States in which reviewers may raise or close findings.</summary>
    public static bool IsUnderReview(InventoryWorkflowStatus status) =>
        status is InventoryWorkflowStatus.Submitted or InventoryWorkflowStatus.Resubmitted or InventoryWorkflowStatus.InReview;

    /// <summary>Audit actions that make their actor an author of the version, and so not independent of it.</summary>
    public static bool IsAuthoringAction(string action) =>
        action is "inventory.version.created" or "inventory.submitted" or "calculation.run.created"
            or "inventory.declarations.changed"
            or "evidence.uploaded" or "evidence.linked" or "evidence.unlinked" or "evidence.version.created"
        || action.StartsWith("inventory.stage.", StringComparison.Ordinal)
        || action.StartsWith("activity.", StringComparison.Ordinal);
}

/// <summary>Controlled vocabularies for review findings.</summary>
public static class ReviewFindingCodes
{
    public const string Review = "Review";
    public const string Verification = "Verification";
    public const string Open = "Open";
    public const string Responded = "Responded";
    public const string Resolved = "Resolved";
    public const string Accepted = "Accepted";

    public static readonly IReadOnlyList<string> Severities = ["Major", "Minor", "Observation"];

    public static readonly IReadOnlyList<string> Categories =
        ["Boundary", "ActivityData", "Factor", "Allocation", "Evidence", "Calculation", "Documentation", "Other"];

    /// <summary>Record types a finding can point at; each must belong to the inventory version.</summary>
    public static readonly IReadOnlyList<string> TargetTypes =
        ["InventoryProjectVersion", "StageDeclaration", "Activity", "Factor", "EvidenceDocumentVersion", "CalculationRun"];

    public static bool IsOpen(string status) => status is Open or Responded;
}
