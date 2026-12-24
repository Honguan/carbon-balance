using System.ComponentModel.DataAnnotations;
using System.Text;
using CarbonFootprint.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace CarbonFootprint.Web.Areas.Identity.Pages.Account;

[AllowAnonymous]
public sealed class RegisterModel : PageModel
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SystemAdministratorService _systemAdministratorService;
    private const string AcceptedMessage = "註冊已受理。請至信箱查看確認信，完成 Email 確認後即可登入；若此 Email 已有帳號，信中會說明。";

    private readonly SmtpEmailSender _emailSender;
    private readonly ILogger<RegisterModel> _logger;
    private readonly IdentityOptions _identityOptions;

    public RegisterModel(
        UserManager<ApplicationUser> userManager,
        SystemAdministratorService systemAdministratorService,
        SmtpEmailSender emailSender,
        IOptions<IdentityOptions> identityOptions,
        ILogger<RegisterModel> logger)
    {
        _logger = logger;
        _userManager = userManager;
        _systemAdministratorService = systemAdministratorService;
        _emailSender = emailSender;
        _identityOptions = identityOptions.Value;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool BootstrapOpen { get; private set; }
    public int MinimumPasswordLength => _identityOptions.Password.RequiredLength;

    public async Task OnGetAsync()
    {
        BootstrapOpen = await _systemAdministratorService.IsBootstrapOpenAsync(HttpContext.RequestAborted);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        BootstrapOpen = await _systemAdministratorService.IsBootstrapOpenAsync(cancellationToken);

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var email = Input.Email.Trim();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = false,
            DisplayName = Input.DisplayName.Trim()
        };

        var registration = await _systemAdministratorService.RegisterAsync(
            user,
            Input.Password,
            Input.BootstrapToken,
            HttpContext.TraceIdentifier,
            cancellationToken);
        if (!registration.Succeeded)
        {
            if (registration.Outcome == AccountRegistrationOutcome.InvalidBootstrapToken)
            {
                ModelState.AddModelError(nameof(Input.BootstrapToken), "Bootstrap token 無效。");
            }
            else if (registration.Outcome == AccountRegistrationOutcome.BootstrapClosed)
            {
                BootstrapOpen = false;
                ModelState.AddModelError(nameof(Input.BootstrapToken), "初始管理者 bootstrap 已永久關閉。");
            }
            else if (string.IsNullOrWhiteSpace(Input.BootstrapToken)
                && registration.Errors.Any() && registration.Errors.All(error => error.Code is "DuplicateUserName" or "DuplicateEmail"))
            {
                return await AnswerExistingAccountAsync(email);
            }
            else
            {
                AddIdentityErrors(IdentityResult.Failed(registration.Errors.ToArray()));
            }
            return Page();
        }

        await SendRegistrationMailAsync(() => SendConfirmationAsync(user, email), registration.IsAdministrator
            ? "初始管理者已建立。請先至信箱完成 Email 確認，再登入系統。"
            : AcceptedMessage);
        return RedirectToPage("./Login");
    }

    /// <summary>Answers a registration for an existing account like a new one; the mailbox owner learns which it was.</summary>
    private async Task<IActionResult> AnswerExistingAccountAsync(string email)
    {
        var existing = await _userManager.FindByEmailAsync(email) ?? await _userManager.FindByNameAsync(email);
        if (existing?.Email is { } address)
        {
            var loginLink = Url.Page("/Account/Login", pageHandler: null, values: new { area = "Identity" }, protocol: Request.Scheme)
                ?? throw new InvalidOperationException("無法產生登入連結。");
            await SendRegistrationMailAsync(() => existing.EmailConfirmed
                ? _emailSender.SendAccountExistsAsync(address, loginLink)
                : SendConfirmationAsync(existing, address), AcceptedMessage);
        }
        return RedirectToPage("./Login");
    }

    private async Task SendRegistrationMailAsync(Func<Task> send, string successMessage)
    {
        try
        {
            await send();
            TempData["AccountMessage"] = successMessage;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "Registration email delivery failed.");
            TempData["AccountMessage"] = "註冊已受理，但通知信寄送失敗。請稍後使用重寄確認信功能。";
        }
    }

    private async Task SendConfirmationAsync(ApplicationUser user, string email)
    {
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await _userManager.GenerateEmailConfirmationTokenAsync(user)));
        var confirmationLink = Url.Page(
            "/Account/ConfirmEmail",
            pageHandler: null,
            values: new { area = "Identity", userId = user.Id, code },
            protocol: Request.Scheme)
            ?? throw new InvalidOperationException("無法產生確認連結。");
        await _emailSender.SendConfirmationLinkAsync(user, email, confirmationLink);
    }

    private void AddIdentityErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
        {
            var message = error.Code switch
            {
                "DuplicateUserName" or "DuplicateEmail" => "此 Email 已註冊；若尚未確認，請使用重寄確認信功能。",
                "PasswordTooShort" => $"密碼至少需要 {MinimumPasswordLength} 個字元。",
                _ => error.Description
            };
            ModelState.AddModelError(string.Empty, message);
        }
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "請輸入顯示名稱。")]
        [StringLength(80, ErrorMessage = "顯示名稱不可超過 80 個字元。")]
        [Display(Name = "顯示名稱")]
        public string DisplayName { get; set; } = string.Empty;

        [Required(ErrorMessage = "請輸入 Email。")]
        [EmailAddress(ErrorMessage = "Email 格式不正確。")]
        [Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "請輸入密碼。")]
        [StringLength(128, ErrorMessage = "密碼不可超過 128 個字元。")]
        [DataType(DataType.Password)]
        [Display(Name = "密碼")]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "請再次輸入密碼。")]
        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "兩次輸入的密碼不相同。")]
        [Display(Name = "確認密碼")]
        public string ConfirmPassword { get; set; } = string.Empty;

        [StringLength(128, ErrorMessage = "Bootstrap token 不可超過 128 個字元。")]
        [DataType(DataType.Password)]
        [Display(Name = "初始管理者 Bootstrap token（選填）")]
        public string? BootstrapToken { get; set; }
    }
}
