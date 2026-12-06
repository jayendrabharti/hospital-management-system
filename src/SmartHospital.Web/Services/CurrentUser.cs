using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using SmartHospital.Application.Common;
using SmartHospital.Infrastructure.Identity;

namespace SmartHospital.Web.Services;

public class CurrentUser(AuthenticationStateProvider authentication) : ICurrentUser
{
    public async Task<UserIdentity?> GetAsync()
    {
        ClaimsPrincipal principal;
        try
        {
            principal = (await authentication.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException)
        {
            return null; // background work has no signed-in user
        }

        if (principal.Identity?.IsAuthenticated != true
            || principal.FindFirstValue(ClaimTypes.NameIdentifier) is not { } id) return null;

        var email = principal.FindFirstValue(ClaimTypes.Email) ?? principal.Identity.Name ?? "";
        return new UserIdentity(id, principal.FindFirstValue(AppClaims.FullName) ?? email, email,
            principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToHashSet());
    }
}
