using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Unit.Tests;

public sealed class InventoryWorkflowTests
{
    [Theory]
    [InlineData(InventoryWorkflowStatus.Draft, InventoryWorkflowStatus.Submitted, true)]
    [InlineData(InventoryWorkflowStatus.Submitted, InventoryWorkflowStatus.Approved, true)]
    [InlineData(InventoryWorkflowStatus.Submitted, InventoryWorkflowStatus.ChangesRequested, true)]
    [InlineData(InventoryWorkflowStatus.ChangesRequested, InventoryWorkflowStatus.Submitted, false)]
    [InlineData(InventoryWorkflowStatus.ChangesRequested, InventoryWorkflowStatus.Resubmitted, true)]
    [InlineData(InventoryWorkflowStatus.Resubmitted, InventoryWorkflowStatus.InReview, true)]
    [InlineData(InventoryWorkflowStatus.InReview, InventoryWorkflowStatus.Approved, true)]
    [InlineData(InventoryWorkflowStatus.Approved, InventoryWorkflowStatus.VerificationRequested, true)]
    [InlineData(InventoryWorkflowStatus.VerificationRequested, InventoryWorkflowStatus.UnderVerification, true)]
    [InlineData(InventoryWorkflowStatus.UnderVerification, InventoryWorkflowStatus.Verified, true)]
    [InlineData(InventoryWorkflowStatus.UnderVerification, InventoryWorkflowStatus.Rejected, true)]
    [InlineData(InventoryWorkflowStatus.UnderVerification, InventoryWorkflowStatus.ChangesRequested, true)]
    [InlineData(InventoryWorkflowStatus.VerificationRequested, InventoryWorkflowStatus.ChangesRequested, false)]
    [InlineData(InventoryWorkflowStatus.Verified, InventoryWorkflowStatus.ChangesRequested, false)]
    [InlineData(InventoryWorkflowStatus.Verified, InventoryWorkflowStatus.Published, true)]
    [InlineData(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Superseded, true)]
    [InlineData(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Expired, true)]
    [InlineData(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Revoked, true)]
    [InlineData(InventoryWorkflowStatus.Draft, InventoryWorkflowStatus.Approved, false)]
    [InlineData(InventoryWorkflowStatus.Approved, InventoryWorkflowStatus.Draft, false)]
    [InlineData(InventoryWorkflowStatus.Approved, InventoryWorkflowStatus.Published, false)]
    [InlineData(InventoryWorkflowStatus.Rejected, InventoryWorkflowStatus.Verified, false)]
    [InlineData(InventoryWorkflowStatus.Revoked, InventoryWorkflowStatus.Published, false)]
    [InlineData(InventoryWorkflowStatus.Expired, InventoryWorkflowStatus.Published, false)]
    public void TransitionMatrix_IsExplicit(
        InventoryWorkflowStatus current,
        InventoryWorkflowStatus next,
        bool expected)
    {
        Assert.Equal(expected, InventoryWorkflow.CanTransition(current, next));
    }

    [Theory]
    [InlineData(InventoryWorkflowStatus.Draft, true)]
    [InlineData(InventoryWorkflowStatus.ChangesRequested, true)]
    [InlineData(InventoryWorkflowStatus.Submitted, false)]
    [InlineData(InventoryWorkflowStatus.Approved, false)]
    [InlineData(InventoryWorkflowStatus.Resubmitted, false)]
    [InlineData(InventoryWorkflowStatus.InReview, false)]
    [InlineData(InventoryWorkflowStatus.VerificationRequested, false)]
    [InlineData(InventoryWorkflowStatus.UnderVerification, false)]
    [InlineData(InventoryWorkflowStatus.Verified, false)]
    [InlineData(InventoryWorkflowStatus.Rejected, false)]
    [InlineData(InventoryWorkflowStatus.Published, false)]
    [InlineData(InventoryWorkflowStatus.Superseded, false)]
    [InlineData(InventoryWorkflowStatus.Expired, false)]
    [InlineData(InventoryWorkflowStatus.Revoked, false)]
    public void AllowsEditing_OnlyForEditableStates(InventoryWorkflowStatus status, bool expected)
    {
        Assert.Equal(expected, InventoryWorkflow.AllowsEditing(status));
    }

    [Fact]
    public void EveryReviewAndVerificationDecision_RequiresIndependenceAndMfa()
    {
        foreach (var transition in InventoryWorkflow.Transitions.Where(item =>
                     item.Permission is Domain.Modules.Organizations.OrganizationPermission.ReviewInventory
                         or Domain.Modules.Organizations.OrganizationPermission.VerifyInventory))
        {
            Assert.True(transition.RequiresIndependence, $"{transition.From}->{transition.To}");
            Assert.True(transition.RequiresMfa, $"{transition.From}->{transition.To}");
        }
        Assert.Equal(InventoryWorkflow.Transitions.Count,
            InventoryWorkflow.Transitions.Select(item => (item.From, item.To)).Distinct().Count());
    }

    [Theory]
    [InlineData("2026-06-29", true)]
    [InlineData("2026-06-30", false)]
    [InlineData("2026-07-01", false)]
    [InlineData(null, false)]
    public void Validity_IncludesTheEndDateItself(string? validUntil, bool past) =>
        Assert.Equal(past, InventoryWorkflow.IsPastValidity(validUntil is null ? null : DateOnly.Parse(validUntil), new DateOnly(2026, 6, 30)));

    [Theory]
    [InlineData("activity.version.created", true)]
    [InlineData("evidence.uploaded", true)]
    [InlineData("inventory.stage.applicability.changed", true)]
    [InlineData("inventory.declarations.changed", true)]
    [InlineData("calculation.run.created", true)]
    [InlineData("inventory.submitted", true)]
    [InlineData("inventory.approved", false)]
    [InlineData("finding.created", false)]
    [InlineData("evidence.downloaded", false)]
    public void AuthoringActions_AreTheOnlyOnesThatRemoveIndependence(string action, bool authoring) =>
        Assert.Equal(authoring, InventoryWorkflow.IsAuthoringAction(action));
}
