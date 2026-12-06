using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Application.Common;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.IntegrationTests;

public sealed class TestClock : TimeProvider
{
    /// <summary>A Monday morning, before clinics open.</summary>
    public static readonly DateTime Start = new(2027, 3, 1, 8, 0, 0, DateTimeKind.Utc);

    public DateTime Now { get; set; } = Start;

    public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
}

/// <summary>Who the current dependency-injection scope is signed in as.</summary>
public sealed class SignedIn
{
    public UserIdentity? User { get; set; }
}

public sealed class TestCurrentUser(SignedIn signedIn) : ICurrentUser
{
    public Task<UserIdentity?> GetAsync() => Task.FromResult(signedIn.User);
}

/// <summary>Hosts the real application against its own LocalDB database, dropped afterwards.</summary>
public class AppFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _database = $"SmartHospital_Test_{Guid.NewGuid():N}";

    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection",
            $"Server=(localdb)\\mssqllocaldb;Database={_database};Trusted_Connection=True;TrustServerCertificate=True");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jobs:Forecasting", "false");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddScoped<SignedIn>();
            services.AddScoped<ICurrentUser, TestCurrentUser>();
        });
    }

    /// <summary>Runs one operation in a fresh scope, signed in as the given user.</summary>
    public async Task<T> As<T>(UserIdentity? user, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SignedIn>().User = user;
        return await action(scope.ServiceProvider);
    }

    public Task<T> Db<T>(Func<AppDbContext, Task<T>> query) =>
        As(null, services => query(services.GetRequiredService<AppDbContext>()));

    public Task InitializeAsync()
    {
        _ = Server; // builds the host, which applies migrations and creates roles
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public class AppCollection : ICollectionFixture<AppFixture>
{
    public const string Name = "app";
}
