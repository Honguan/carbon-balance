using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Application.Governance;

/// <summary>A review or verification finding. TargetId is null for a finding about the whole inventory version.</summary>
public sealed record ReviewFindingInput(
    string? Severity, string? Category, string? TargetType, Guid? TargetId, string? Description, Guid? OwnerUserId, DateOnly? DueDate);

/// <summary>Who verifies, under which engagement and scope. The verifier must be an active member with the verifier role.</summary>
public sealed record VerificationRequest(
    string? VerificationOrganization, string? VerifierQualification, string? EngagementReference, string? Scope, Guid VerifierUserId);

/// <summary>The verifier's working record and conclusion. The signed statement itself is an evidence document linked to the verification.</summary>
public sealed record VerificationConclusion(
    InventoryWorkflowStatus Decision, string? SamplingPlan, string? ChecklistSummary, string? Statement);

/// <summary>One sampled record: why it was chosen, how it was checked and what was found. Supporting files are evidence linked to the sample.</summary>
public sealed record VerificationSampleInput(string? TargetType, Guid? TargetId, string? Reason, string? Procedure, string? Result);

/// <summary>
/// Every inventory state change, finding and verification step. Transitions come from <see cref="InventoryWorkflow.Transitions"/>,
/// which defines the permission, MFA and independence each one demands.
/// </summary>
public interface IInventoryWorkflow
{
    Task<OperationResult> SubmitAsync(
        OperationContext context, Guid projectVersionId, uint rowVersion,
        IReadOnlyList<ReadinessAcknowledgement> acknowledgements, CancellationToken cancellationToken);

    Task<OperationResult> StartReviewAsync(OperationContext context, Guid projectVersionId, uint rowVersion, CancellationToken cancellationToken);

    /// <summary>Approves or returns the version; approval needs every review finding resolved or accepted.</summary>
    Task<OperationResult> ReviewAsync(
        OperationContext context, Guid projectVersionId, InventoryWorkflowStatus decision, string? reviewComment,
        uint rowVersion, CancellationToken cancellationToken);

    Task<OperationResult> AddFindingAsync(OperationContext context, Guid projectVersionId, ReviewFindingInput input, CancellationToken cancellationToken);

    Task<OperationResult> RespondToFindingAsync(OperationContext context, Guid findingId, string? response, uint rowVersion, CancellationToken cancellationToken);

    /// <summary>Closes a finding as resolved, or as explicitly accepted with a justification.</summary>
    Task<OperationResult> CloseFindingAsync(
        OperationContext context, Guid findingId, bool accept, string? resolution, uint rowVersion, CancellationToken cancellationToken);

    Task<OperationResult> RequestVerificationAsync(
        OperationContext context, Guid projectVersionId, VerificationRequest request, uint rowVersion, CancellationToken cancellationToken);

    Task<OperationResult> StartVerificationAsync(OperationContext context, Guid projectVersionId, uint rowVersion, CancellationToken cancellationToken);

    Task<OperationResult> AddSampleAsync(OperationContext context, Guid projectVersionId, VerificationSampleInput input, CancellationToken cancellationToken);

    /// <summary>Withdraws a sample recorded by mistake; the row stays on record.</summary>
    Task<OperationResult> RemoveSampleAsync(OperationContext context, Guid projectVersionId, Guid sampleId, CancellationToken cancellationToken);

    /// <summary>
    /// Concludes the verification; passing or failing needs at least one recorded sample. ChangesRequested returns the version for correction and
    /// needs only a reason in the statement; a later verification is a new record.
    /// </summary>
    Task<OperationResult> ConcludeVerificationAsync(
        OperationContext context, Guid projectVersionId, VerificationConclusion conclusion, uint rowVersion, CancellationToken cancellationToken);

    /// <summary>Publishes a verified version until <paramref name="validUntil"/>; earlier published versions of the product are superseded.</summary>
    Task<OperationResult> PublishAsync(OperationContext context, Guid projectVersionId, DateOnly validUntil, uint rowVersion, CancellationToken cancellationToken);

    Task<OperationResult> ExpireAsync(OperationContext context, Guid projectVersionId, uint rowVersion, CancellationToken cancellationToken);

    Task<OperationResult> RevokeAsync(OperationContext context, Guid projectVersionId, string? reason, uint rowVersion, CancellationToken cancellationToken);

    /// <summary>False when the actor created or materially edited the version (separation of duties).</summary>
    Task<bool> IsIndependentAsync(Guid? actorId, Guid projectVersionId, CancellationToken cancellationToken);
}
