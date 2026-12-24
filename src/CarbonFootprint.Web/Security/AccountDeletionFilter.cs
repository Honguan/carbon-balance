using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Security;

/// <summary>Keeps accounts that belong, or belonged, to an organization from being deleted by their owner.</summary>
public sealed class AccountDeletionFilter(CarbonFootprintDbContext db, UserManager<ApplicationUser> userManager) : IAsyncPageFilter
{
    public const string BlockedKey = "AccountDeletionBlocked";

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var userId = userManager.GetUserId(context.HttpContext.User);
        if (Guid.TryParse(userId, out var id)
            && await db.OrganizationMemberships.IgnoreQueryFilters().AnyAsync(item => item.UserId == id, context.HttpContext.RequestAborted))
        {
            var page = (PageModel)context.HandlerInstance;
            page.ViewData[BlockedKey] = true;
            context.Result = page.Page();
            return;
        }
        await next();
    }
}
