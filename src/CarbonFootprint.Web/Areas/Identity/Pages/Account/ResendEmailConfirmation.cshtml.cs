using System.ComponentModel.DataAnnotations;
using System.Text;
using CarbonFootprint.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace CarbonFootprint.Web.Areas.Identity.Pages.Account;

[AllowAnonymous]
public sealed class ResendEmailConfirmationModel : PageModel
{
    /// <summary>Shown for every address, so the page does not tell whether an account exists.</summary>
    private const string SentMessage = "若此 Email 已註冊且尚未確認，確認信已寄出，請前往信箱開啟連結。幾分鐘內沒收到時，請檢查垃圾信件匣或聯絡系統管理者。";

    private readonly ILogger<ResendEmailConfirmationModel> _logger;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IEmailSender<ApplicationUser> _emailSender;

    public ResendEmailConfirmationModel(
        UserManager<ApplicationUser> userManager,
        IEmailSender<ApplicationUser> emailSender,
        ILogger<ResendEmailConfirmationModel> logger)
    {
        _logger = logger;
        _userManager = userManager;
        _emailSender = emailSender;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string? StatusMessage { get; private set; }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var email = Input.Email.Trim();
        var user = await _userManager.FindByEmailAsync(email);
        if (user is null || await _userManager.IsEmailConfirmedAsync(user))
        {
            StatusMessage = SentMessage;
            return Page();
        }

        var confirmationCode = await _userManager.GenerateEmailConfirmationTokenAsync(user);
        confirmationCode = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(confirmationCode));
        var confirmationLink = Url.Page(
            "/Account/ConfirmEmail",
            pageHandler: null,
            values: new { area = "Identity", userId = user.Id, code = confirmationCode },
            protocol: Request.Scheme)
            ?? throw new InvalidOperationException("無法產生確認連結。");

        try
        {
            await _emailSender.SendConfirmationLinkAsync(user, email, confirmationLink);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "Confirmation email delivery failed.");
        }

        StatusMessage = SentMessage;
        return Page();
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "請輸入 Email。")]
        [EmailAddress(ErrorMessage = "Email 格式不正確。")]
        [Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;
    }
}
