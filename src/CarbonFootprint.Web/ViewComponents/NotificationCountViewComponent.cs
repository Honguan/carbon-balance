using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CarbonFootprint.Web.ViewComponents;

/// <summary>Number of entries on the notifications page, shown in the main navigation.</summary>
public sealed class NotificationCountViewComponent(CarbonFootprintDbContext db, UserManager<ApplicationUser> users) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() => View(
        Guid.TryParse(users.GetUserId(HttpContext.User), out var userId)
            ? (await NotificationQuery.ListAsync(db, userId, HttpContext.RequestAborted)).Count
            : 0);
}
