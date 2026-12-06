using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.Infrastructure.Seeding;

/// <summary>Brings the database up to date and makes sure roles (and optionally demo data) exist.</summary>
public class DbInitializer(
    AppDbContext db,
    RoleManager<IdentityRole> roles,
    IUserAccountService accounts,
    DemoSeeder demo,
    IConfiguration configuration,
    ILogger<DbInitializer> logger)
{
    public async Task InitialiseAsync()
    {
        if (configuration.GetValue("Database:MigrateOnStartup", false)) await db.Database.MigrateAsync();

        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));
        }

        var email = configuration["Bootstrap:PlatformAdminEmail"];
        var password = configuration["Bootstrap:PlatformAdminPassword"];
        if (!string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(password)
            && (await accounts.UserIdsInRoleAsync(Roles.PlatformAdmin)).Count == 0)
        {
            var created = await accounts.CreateAsync(email, "Platform administrator", password, Roles.PlatformAdmin);
            if (created.Succeeded) logger.LogInformation("Created the first platform administrator");
            else logger.LogError("Could not create the platform administrator: {Error}", created.Error);
        }

        if (configuration.GetValue("Seed:Demo", false)) await demo.SeedAsync();
    }
}
