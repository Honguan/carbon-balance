using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Organizations;
using CarbonFootprint.Application.Products;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Organization entry page of the workspace: onboarding, members, facilities and mail settings.</summary>
public sealed class WorkspaceModel(
    WorkspaceShell shell,
    OrganizationOnboardingService onboarding,
    SignInManager<ApplicationUser> signInManager,
    IOrganizationAdministration organization,
    IProductCatalogue products) : WorkspacePageModel(shell, "governance")
{
    private static readonly string[] FeatureSections = ["product", "pcr", "inventory", "factors", "lifecycle", "calculation"];

    [BindProperty(SupportsGet = true, Name = "section")]
    public string? RequestedSection { get; set; }

    public IReadOnlyList<OrganizationMembershipRecord> Memberships { get; private set; } = [];
    public IReadOnlyDictionary<Guid, string> MemberNames { get; private set; } = new Dictionary<Guid, string>();

    public IReadOnlyList<OrganizationInvitationRecord> Invitations { get; private set; } = [];

    public OrganizationMailSettingsRecord? MailSettings { get; private set; }

    public string MailHost => MailSettings?.Host ?? "localhost";

    public int MailPort => MailSettings?.Port ?? 1025;

    public bool MailEnableSsl => MailSettings?.EnableSsl ?? false;

    public string MailUsername => MailSettings?.Username ?? string.Empty;

    public string MailFromAddress => MailSettings?.FromAddress ?? "no-reply@carbon-footprint.local";

    public string MailFromName => MailSettings?.FromName ?? "碳足跡系統";

    public bool MailPasswordConfigured => !string.IsNullOrWhiteSpace(MailSettings?.EncryptedPassword);

    public override async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // Feature sections have their own pages; only paths their routes do not match arrive here.
        var requested = RequestedSection?.Trim().ToLowerInvariant();
        if (requested == "setup" || FeatureSections.Contains(requested))
        {
            return RedirectToPage("/Workspace", new
            {
                section = requested == "setup" ? "inventory" : requested,
                stage = (string?)null,
                projectVersionId = ProjectVersionId
            });
        }
        SelectTab(requested == "settings");
        return await base.OnGetAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostCreateOrganizationAsync(string organizationName, CancellationToken cancellationToken)
    {
        var user = await Users.GetUserAsync(User)
            ?? throw new InvalidOperationException("找不到目前使用者。");
        var stampResult = await Users.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            ModelState.AddModelError(string.Empty, "無法更新登入安全狀態，請稍後再試。");
            await LoadAsync(cancellationToken);
            return Page();
        }
        try
        {
            await onboarding.CreateAsync(user, organizationName, cancellationToken,
                HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));
            await signInManager.RefreshSignInAsync(user);
            StatusMessage = "組織已建立。";
            return RedirectToPage(new { section = Section });
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            await signInManager.RefreshSignInAsync(user);
            ModelState.AddModelError("organizationName", exception.Message);
            await LoadAsync(cancellationToken);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostSaveMailSettingsAsync(
        string host,
        int port,
        bool enableSsl,
        string? username,
        string? password,
        string fromAddress,
        string fromName,
        uint rowVersion,
        CancellationToken cancellationToken)
    {
        var result = await organization.SaveMailSettingsAsync(Operation(),
            new MailSettingsInput(host, port, enableSsl, username, password, fromAddress, fromName), rowVersion, cancellationToken);
        return await CompleteMailAsync(result, cancellationToken);
    }

    public async Task<IActionResult> OnPostTestMailAsync(string recipient, CancellationToken cancellationToken) =>
        await CompleteMailAsync(await organization.SendTestMailAsync(Operation(), recipient, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostCreateFacilityAsync(
        string facilityCode,
        string facilityName,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await products.CreateFacilityAsync(Operation(), facilityCode, facilityName, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostInviteMemberAsync(
        string invitationEmail,
        OrganizationRole invitationRole,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await organization.InviteMemberAsync(Operation(), invitationEmail, invitationRole,
                token => Url.Page("/AcceptInvitation", pageHandler: null, values: new { token }, protocol: Request.Scheme)
                    ?? throw new InvalidOperationException("無法建立邀請連結。"),
                cancellationToken),
            cancellationToken);

    public async Task<IActionResult> OnPostRevokeInvitationAsync(Guid invitationId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await organization.RevokeInvitationAsync(Operation(), invitationId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRevokeMemberAsync(Guid membershipId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await organization.RevokeMemberAsync(Operation(), membershipId, rowVersion, cancellationToken), cancellationToken);

    private async Task<IActionResult> CompleteMailAsync(OperationResult result, CancellationToken cancellationToken)
    {
        SelectTab(settings: true);
        return await CompleteAsync(result, cancellationToken);
    }

    private void SelectTab(bool settings) => (Section, Stage) = settings ? ("settings", "mail") : ("governance", null);

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken)
    {
        if (Section == "settings")
        {
            MailSettings = await Db.OrganizationMailSettings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            return;
        }

        Memberships = await Db.OrganizationMemberships.AsNoTracking().OrderBy(item => item.CreatedAt).ToArrayAsync(cancellationToken);
        var memberIds = Memberships.Select(item => item.UserId).ToArray();
        MemberNames = await Db.Users.AsNoTracking().Where(item => memberIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id,
                item => string.IsNullOrWhiteSpace(item.DisplayName) ? item.UserName ?? string.Empty : item.DisplayName,
                cancellationToken);
        Invitations = await Db.OrganizationInvitations.AsNoTracking().OrderByDescending(item => item.CreatedAt).ToArrayAsync(cancellationToken);
    }
}
