using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartHospital.Application.Common;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.Infrastructure.Identity;

public static class AppClaims
{
    public const string FullName = "full_name";
}

/// <summary>Adds the person's name to the sign-in cookie.</summary>
public class AppClaimsPrincipalFactory(
    UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(AppClaims.FullName, string.IsNullOrWhiteSpace(user.FullName) ? user.Email ?? "" : user.FullName));
        return identity;
    }
}

/// <summary>Each call gets its own scope, so a long-lived circuit never reuses a stale Identity context.</summary>
public class UserAccountService(IServiceScopeFactory scopes) : IUserAccountService
{
    public async Task<Result<string>> CreateAsync(string email, string fullName, string password, string role)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(email) is not null)
            return Result.Fail<string>("An account with this email already exists. Sign in or use another email.");

        var user = NewUser(email, fullName);
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) return Result.Fail<string>(Describe(created));
        var granted = await users.AddToRoleAsync(user, role);
        return granted.Succeeded ? Result.Ok(user.Id) : Result.Fail<string>(Describe(granted));
    }

    public async Task<Result<ProvisionedAccount>> ProvisionAsync(string email, string fullName, string role)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(email);
        string? password = null;
        if (user is null)
        {
            user = NewUser(email, fullName);
            password = TemporaryPassword();
            var created = await users.CreateAsync(user, password);
            if (!created.Succeeded) return Result.Fail<ProvisionedAccount>(Describe(created));
        }

        if (!await users.IsInRoleAsync(user, role))
        {
            var granted = await users.AddToRoleAsync(user, role);
            if (!granted.Succeeded) return Result.Fail<ProvisionedAccount>(Describe(granted));
        }

        return Result.Ok(new ProvisionedAccount(user.Id, password is not null, password));
    }

    public async Task RemoveRoleAsync(string userId, string role)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByIdAsync(userId) is not { } user || !await users.IsInRoleAsync(user, role)) return;
        await users.RemoveFromRoleAsync(user, role);
        await users.UpdateSecurityStampAsync(user);
    }

    public async Task<IReadOnlyList<string>> UserIdsInRoleAsync(string role)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GetUsersInRoleAsync(role)).Select(u => u.Id).ToList();
    }

    private static ApplicationUser NewUser(string email, string fullName) =>
        new() { UserName = email, Email = email, FullName = fullName, EmailConfirmed = true };

    private static string Describe(IdentityResult result) => string.Join(" ", result.Errors.Select(e => e.Description));

    private static string TemporaryPassword()
    {
        const string letters = "abcdefghijkmnpqrstuvwxyz";
        const string capitals = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "23456789";
        const string symbols = "!@#$%*?";
        var characters = new List<char>
        {
            Pick(capitals), Pick(digits), Pick(symbols),
        };
        while (characters.Count < 14) characters.Add(Pick(letters + capitals + digits));
        var shuffled = characters.ToArray();
        RandomNumberGenerator.Shuffle<char>(shuffled);
        return new string(shuffled) + Pick(letters);

        static char Pick(string from) => from[RandomNumberGenerator.GetInt32(from.Length)];
    }
}
