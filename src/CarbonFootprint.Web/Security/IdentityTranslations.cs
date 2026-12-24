using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CarbonFootprint.Web.Security;

/// <summary>Traditional Chinese texts for the messages produced by the ASP.NET Core Identity Default UI.</summary>
public static class IdentityText
{
    private static readonly Dictionary<string, string> Table = new(StringComparer.Ordinal)
    {
        ["Invalid authenticator code."] = "驗證碼不正確。請輸入驗證器目前顯示的 6 位數字。",
        ["Verification code is invalid."] = "驗證碼不正確。請輸入驗證器目前顯示的 6 位數字。",
        ["Invalid recovery code entered."] = "復原碼不正確或已使用過。",
        ["Incorrect password."] = "密碼不正確。",

        ["The Authenticator code field is required."] = "請輸入驗證碼。",
        ["The Authenticator code must be at least 6 and at max 7 characters long."] = "驗證碼長度須為 6 至 7 個字元。",
        ["The Verification Code field is required."] = "請輸入驗證碼。",
        ["The Verification Code must be at least 6 and at max 7 characters long."] = "驗證碼長度須為 6 至 7 個字元。",
        ["The Recovery Code field is required."] = "請輸入復原碼。",
        ["The Current password field is required."] = "請輸入目前密碼。",
        ["The New password field is required."] = "請輸入新密碼。",
        ["The New password must be at least 6 and at max 100 characters long."] = "新密碼長度須為 6 至 100 個字元。",
        ["The new password and confirmation password do not match."] = "兩次輸入的新密碼不一致。",
        ["The Password field is required."] = "請輸入密碼。",
        ["The Password must be at least 6 and at max 100 characters long."] = "密碼長度須為 6 至 100 個字元。",
        ["The password and confirmation password do not match."] = "兩次輸入的密碼不一致。",
        ["The Code field is required."] = "重設密碼連結不完整，請重新申請忘記密碼。",
        ["The Email field is required."] = "請輸入 Email。",
        ["The Email field is not a valid e-mail address."] = "Email 格式不正確。",
        ["The New email field is required."] = "請輸入新的 Email。",
        ["The New email field is not a valid e-mail address."] = "Email 格式不正確。",
        ["The Phone number field is not a valid phone number."] = "電話號碼格式不正確。",

        ["Your password has been changed."] = "密碼已變更。",
        ["Your password has been set."] = "密碼已設定。",
        ["Your profile has been updated"] = "帳號資料已更新。",
        ["Unexpected error when trying to set phone number."] = "無法儲存電話號碼，請稍後再試。",
        ["Your authenticator app has been verified."] = "驗證器已啟用。",
        ["Your authenticator app key has been reset, you will need to configure your authenticator app using the new key."] = "驗證器金鑰已重設，請用新的 QR code 重新設定驗證器。",
        ["2fa has been disabled. You can reenable 2fa when you setup an authenticator app"] = "兩步驟驗證已停用。重新設定驗證器即可再次啟用。",
        ["You have generated new recovery codes."] = "已產生新的復原碼。",
        ["The current browser has been forgotten. When you login again from this browser you will be prompted for your 2fa code."] = "已忘記這台裝置，下次登入時會要求輸入驗證碼。",
        ["Your email is unchanged."] = "Email 未變更。",
        ["Confirmation link to change email sent. Please check your email."] = "變更 Email 的確認信已寄出，請查看信箱。",
        ["Verification email sent. Please check your email."] = "確認信已寄出，請查看信箱。",
        ["A code must be supplied for password reset."] = "重設密碼連結不完整，請重新申請忘記密碼。"
    };

    public static string Translate(string message) => Table.GetValueOrDefault(message, message);
}

/// <summary>Applies <see cref="IdentityText"/> to model errors and plain-text error results of the Identity area.</summary>
public sealed class IdentityTextPageFilter : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(
        PageHandlerExecutingContext context,
        PageHandlerExecutionDelegate next)
    {
        var executed = await next();
        Translate(context.ModelState);
        executed.Result = executed.Result switch
        {
            NotFoundObjectResult { Value: string text } when text.StartsWith("Unable to load user", StringComparison.Ordinal)
                => new NotFoundObjectResult("找不到帳號資料，請重新登入。"),
            BadRequestObjectResult { Value: string text } => new BadRequestObjectResult(IdentityText.Translate(text)),
            var result => result
        };
    }

    private static void Translate(ModelStateDictionary modelState)
    {
        foreach (var errors in modelState.Values.Select(entry => entry.Errors))
        {
            for (var index = 0; index < errors.Count; index++)
            {
                errors[index] = new ModelError(IdentityText.Translate(errors[index].ErrorMessage));
            }
        }
    }
}

public sealed class ZhTwIdentityErrorDescriber : IdentityErrorDescriber
{
    private static IdentityError Error(string code, string description) => new() { Code = code, Description = description };

    public override IdentityError DefaultError() => Error(nameof(DefaultError), "發生未知的錯誤，請稍後再試。");
    public override IdentityError ConcurrencyFailure() => Error(nameof(ConcurrencyFailure), "資料已被其他操作修改，請重新整理後再試。");
    public override IdentityError PasswordMismatch() => Error(nameof(PasswordMismatch), "目前密碼不正確。");
    public override IdentityError InvalidToken() => Error(nameof(InvalidToken), "連結無效或已過期，請重新申請。");
    public override IdentityError RecoveryCodeRedemptionFailed() => Error(nameof(RecoveryCodeRedemptionFailed), "復原碼不正確或已使用過。");
    public override IdentityError LoginAlreadyAssociated() => Error(nameof(LoginAlreadyAssociated), "此登入方式已連結其他帳號。");
    public override IdentityError InvalidUserName(string? userName) => Error(nameof(InvalidUserName), $"帳號「{userName}」含有不允許的字元。");
    public override IdentityError InvalidEmail(string? email) => Error(nameof(InvalidEmail), $"Email「{email}」格式不正確。");
    public override IdentityError DuplicateUserName(string userName) => Error(nameof(DuplicateUserName), $"帳號「{userName}」已被使用。");
    public override IdentityError DuplicateEmail(string email) => Error(nameof(DuplicateEmail), $"Email「{email}」已被使用。");
    public override IdentityError InvalidRoleName(string? role) => Error(nameof(InvalidRoleName), $"角色名稱「{role}」無效。");
    public override IdentityError DuplicateRoleName(string role) => Error(nameof(DuplicateRoleName), $"角色名稱「{role}」已存在。");
    public override IdentityError UserAlreadyHasPassword() => Error(nameof(UserAlreadyHasPassword), "此帳號已設定密碼。");
    public override IdentityError UserLockoutNotEnabled() => Error(nameof(UserLockoutNotEnabled), "此帳號未啟用鎖定功能。");
    public override IdentityError UserAlreadyInRole(string role) => Error(nameof(UserAlreadyInRole), $"帳號已具有角色「{role}」。");
    public override IdentityError UserNotInRole(string role) => Error(nameof(UserNotInRole), $"帳號沒有角色「{role}」。");
    public override IdentityError PasswordTooShort(int length) => Error(nameof(PasswordTooShort), $"密碼至少需要 {length} 個字元。");
    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => Error(nameof(PasswordRequiresUniqueChars), $"密碼至少需要 {uniqueChars} 種不同字元。");
    public override IdentityError PasswordRequiresNonAlphanumeric() => Error(nameof(PasswordRequiresNonAlphanumeric), "密碼至少需要一個符號。");
    public override IdentityError PasswordRequiresDigit() => Error(nameof(PasswordRequiresDigit), "密碼至少需要一個數字。");
    public override IdentityError PasswordRequiresLower() => Error(nameof(PasswordRequiresLower), "密碼至少需要一個小寫英文字母。");
    public override IdentityError PasswordRequiresUpper() => Error(nameof(PasswordRequiresUpper), "密碼至少需要一個大寫英文字母。");
}
