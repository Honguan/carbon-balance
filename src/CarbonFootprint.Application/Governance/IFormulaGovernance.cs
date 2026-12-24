using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Application.Governance;

/// <param name="Basis">Source of the method, for example a PCR clause, regulation or published method.</param>
/// <param name="SupersedesId">Published version the draft replaces; null for a new formula.</param>
public sealed record FormulaDraftInput(
    string? Name, ActivityDataKind Kind, string? Expression, IReadOnlyList<ManagedFormulaInput> Inputs, string? OutputUnitCode,
    string? Basis, IReadOnlyList<ManagedFormulaTestCase> TestCases, Guid? SupersedesId);

/// <summary>
/// Organization formulas: a draft is saved only when its test cases pass, a different member reviews it, and publishing a new
/// version withdraws the previous one. Versions never change; activities and calculations keep the version they used.
/// </summary>
public interface IFormulaGovernance
{
    Task<OperationResult> DraftAsync(OperationContext context, FormulaDraftInput input, CancellationToken cancellationToken);

    /// <summary>Publishes or rejects a draft; a rejection needs a comment.</summary>
    Task<OperationResult> ReviewAsync(OperationContext context, Guid formulaId, uint rowVersion, bool approve, string? comment, CancellationToken cancellationToken);

    Task<OperationResult> WithdrawAsync(OperationContext context, Guid formulaId, uint rowVersion, string? reason, CancellationToken cancellationToken);
}
