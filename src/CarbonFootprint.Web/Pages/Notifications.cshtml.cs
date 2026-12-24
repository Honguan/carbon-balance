using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CarbonFootprint.Web.Pages;

/// <summary>Read-only list of what waits for the signed-in member in the current organization.</summary>
[Authorize]
public sealed class NotificationsModel(CarbonFootprintDbContext db, UserManager<ApplicationUser> users) : PageModel
{
    public IReadOnlyList<NotificationRow> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        if (Guid.TryParse(users.GetUserId(User), out var userId)) Items = await NotificationQuery.ListAsync(db, userId, cancellationToken);
    }
}
