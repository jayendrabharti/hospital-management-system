using Microsoft.AspNetCore.Identity;
using SmartHospital.Application.Common;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.Web.Components.Account;

/// <summary>Routes Identity mail through the application's email sender.</summary>
internal sealed class IdentityEmailSender(IAppEmailSender sender) : IEmailSender<ApplicationUser>
{
    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        sender.SendAsync(email, "Confirm your email", $"Confirm your account: {confirmationLink}");

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        sender.SendAsync(email, "Reset your password", $"Reset your password: {resetLink}");

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        sender.SendAsync(email, "Reset your password", $"Your password reset code: {resetCode}");
}
