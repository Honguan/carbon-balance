using System.ComponentModel.DataAnnotations;
using System.Reflection;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI;
using Microsoft.AspNetCore.Razor.Hosting;

namespace CarbonFootprint.Security.Tests;

public sealed class IdentityTextTests
{
    private const string Models = "Microsoft.AspNetCore.Identity.UI.V5.Pages.Account.";

    [Theory]
    [InlineData("Internal.LoginWith2faModel")]
    [InlineData("Internal.LoginWithRecoveryCodeModel")]
    [InlineData("Internal.ResetPasswordModel")]
    [InlineData("Manage.Internal.ChangePasswordModel")]
    [InlineData("Manage.Internal.DeletePersonalDataModel")]
    [InlineData("Manage.Internal.EmailModel")]
    [InlineData("Manage.Internal.EnableAuthenticatorModel")]
    [InlineData("Manage.Internal.IndexModel")]
    [InlineData("Manage.Internal.SetPasswordModel")]
    public void DefaultUiValidationMessages_AreTranslated(string model)
    {
        var input = typeof(IdentityBuilderUIExtensions).Assembly.GetType($"{Models}{model}+InputModel", throwOnError: true)!;

        foreach (var property in input.GetProperties())
        {
            var name = property.GetCustomAttribute<DisplayAttribute>()?.GetName() ?? property.Name;
            foreach (var rule in property.GetCustomAttributes<ValidationAttribute>().Where(rule => rule is not DataTypeAttribute
                || rule is EmailAddressAttribute or PhoneAttribute))
            {
                var message = rule.FormatErrorMessage(name);
                Assert.NotEqual(message, IdentityText.Translate(message));
            }
        }
    }

    [Fact]
    public void UnknownText_IsUnchanged() => Assert.Equal("未知訊息", IdentityText.Translate("未知訊息"));

    [Fact]
    public void ErrorDescriber_OverridesEveryMessage()
    {
        var methods = typeof(IdentityErrorDescriber)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);

        Assert.All(methods, method => Assert.Equal(
            typeof(ZhTwIdentityErrorDescriber),
            typeof(ZhTwIdentityErrorDescriber).GetMethod(method.Name)!.DeclaringType));
    }

    [Theory]
    [InlineData("AccessDenied", "ForgotPasswordConfirmation", "Lockout", "LoginWith2fa", "LoginWithRecoveryCode", "Logout",
        "RegisterConfirmation", "ResetPassword", "ResetPasswordConfirmation")]
    [InlineData("Manage/_Layout", "Manage/_ManageNav", "Manage/_StatusMessage", "Manage/Index", "Manage/Email",
        "Manage/ChangePassword", "Manage/SetPassword", "Manage/TwoFactorAuthentication", "Manage/EnableAuthenticator")]
    [InlineData("Manage/ShowRecoveryCodes", "Manage/GenerateRecoveryCodes", "Manage/Disable2fa", "Manage/ResetAuthenticator",
        "Manage/PersonalData", "Manage/DeletePersonalData")]
    public void DefaultUiPages_AreOverridden(params string[] pages)
    {
        var views = typeof(Program).Assembly.GetCustomAttributes<RazorCompiledItemAttribute>()
            .Select(item => item.Identifier)
            .ToHashSet(StringComparer.Ordinal);

        Assert.All(pages, page => Assert.Contains($"/Areas/Identity/Pages/Account/{page}.cshtml", views));
    }
}
