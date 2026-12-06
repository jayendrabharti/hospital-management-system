using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Application.Ai;
using SmartHospital.Application.Appointments;
using SmartHospital.Application.Common;
using SmartHospital.Application.Discovery;
using SmartHospital.Application.Inventory;
using SmartHospital.Application.Network;
using SmartHospital.Domain.Common;

namespace SmartHospital.IntegrationTests;

[Collection(AppCollection.Name)]
public class WorkflowTests(AppFixture app)
{
    [Fact]
    public async Task A_booking_that_stock_cannot_cover_drafts_a_suggestion_the_pharmacist_decides_on()
    {
        var world = await World.CreateAsync(app);
        await world.SetLevelsAsync(min: 10, par: 20, usePerVisit: 1);
        await world.ShelveAsync(world.DepartmentLocationId, 2, 300, "WARD");
        await world.ShelveAsync(world.CentralLocationId, 100, 300, "STORE");

        var booking = await world.BookAsync(0, World.NineAm);
        Assert.True(booking.Succeeded, booking.Error);

        var suggestion = await app.Db(db => db.AllocationRequests.SingleAsync(r => r.DepartmentId == world.DepartmentId));
        Assert.Equal(AllocationStatus.Suggested, suggestion.Status);
        Assert.Equal(18, suggestion.SuggestedQty);
        Assert.True(await app.Db(db => db.InventoryAlerts.AnyAsync(
            a => a.HospitalId == world.HospitalId && a.Type == AlertType.LowStock)));
        Assert.Equal(2, await world.StockAsync(world.DepartmentLocationId)); // nothing moves by itself

        await Assert.ThrowsAsync<ForbiddenException>(() => app.As(world.Patients[0].Identity,
            s => s.GetRequiredService<AllocationService>().ApproveAsync(world.HospitalId, suggestion.Id, 18, null)));
        var approved = await app.As(world.Pharmacist,
            s => s.GetRequiredService<AllocationService>().ApproveAsync(world.HospitalId, suggestion.Id, 18, null));

        Assert.True(approved.Succeeded, approved.Error);
        Assert.Equal(20, await world.StockAsync(world.DepartmentLocationId));
        Assert.Equal(82, await world.StockAsync(world.CentralLocationId));
        Assert.True(await app.Db(db => db.AuditLogs.AnyAsync(
            a => a.HospitalId == world.HospitalId && a.Action == "AI suggestion accepted")));
        Assert.False(await app.Db(db => db.InventoryAlerts.AnyAsync(a => a.HospitalId == world.HospitalId
            && a.LocationId == world.DepartmentLocationId && a.Status != AlertStatus.Resolved)));
    }

    [Fact]
    public async Task Transfers_take_the_earliest_expiry_and_cannot_overdraw()
    {
        var world = await World.CreateAsync(app);
        await world.ShelveAsync(world.CentralLocationId, 5, 300, "LATE");
        await world.ShelveAsync(world.CentralLocationId, 5, 40, "SOON");

        Task<Result> Transfer(int quantity) => app.As(world.Pharmacist, s => s.GetRequiredService<StockService>()
            .TransferAsync(world.HospitalId, world.CentralLocationId, world.DepartmentLocationId, world.ItemId, quantity));

        Assert.False((await Transfer(11)).Succeeded);
        var moved = await Transfer(6);

        Assert.True(moved.Succeeded, moved.Error);
        var left = await app.Db(db => db.StockBatches.Where(b => b.LocationId == world.CentralLocationId)
            .ToDictionaryAsync(b => b.BatchNo, b => b.QuantityOnHand));
        Assert.Equal(0, left["SOON"]);
        Assert.Equal(4, left["LATE"]);
    }

    [Fact]
    public async Task Simultaneous_transfers_never_spend_the_same_units()
    {
        var world = await World.CreateAsync(app);
        await world.ShelveAsync(world.CentralLocationId, 10, 300, "ONLY");

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => app.As(world.Pharmacist, s =>
            s.GetRequiredService<StockService>().TransferAsync(
                world.HospitalId, world.CentralLocationId, world.DepartmentLocationId, world.ItemId, 4))));

        var moved = results.Count(r => r.Succeeded) * 4;
        Assert.True(moved <= 8);
        Assert.Equal(10 - moved, await world.StockAsync(world.CentralLocationId));
        Assert.Equal(moved, await world.StockAsync(world.DepartmentLocationId));
    }

    [Fact]
    public async Task A_visit_runs_from_check_in_to_rating()
    {
        var world = await World.CreateAsync(app);
        await world.ShelveAsync(world.DepartmentLocationId, 10, 300, "WARD");
        await world.SetLevelsAsync(min: 1, par: 5, usePerVisit: 1);
        var booking = (await world.BookAsync(0, World.NineAm)).Value;
        var patient = world.Patients[0].Identity;
        Task<Result> Rate() => app.As(patient, s => s.GetRequiredService<RatingService>().RateAsync(booking, 5, 4, "Good"));
        Assert.False((await Rate()).Succeeded);

        app.Clock.Now = World.NineAm.AddMinutes(-5);
        var checkIn = await app.As(world.Reception, s => s.GetRequiredService<QueueService>().CheckInAsync(booking));
        Assert.True(checkIn.Succeeded, checkIn.Error);
        app.Clock.Now = World.NineAm.AddMinutes(12);
        var start = await app.As(world.Doctor.Identity, s => s.GetRequiredService<QueueService>().StartAsync(booking));
        Assert.True(start.Succeeded, start.Error);
        var done = await app.As(world.Doctor.Identity,
            s => s.GetRequiredService<QueueService>().CompleteAsync(booking, [new ItemUse(world.ItemId, 2)]));

        Assert.True(done.Succeeded, done.Error);
        Assert.Empty(done.Value);
        Assert.Equal(8, await world.StockAsync(world.DepartmentLocationId));
        Assert.True(await app.Db(db => db.StockMovements.AnyAsync(
            m => m.AppointmentId == booking && m.Type == StockMovementType.Consumption)));

        var rated = await Rate();
        Assert.True(rated.Succeeded, rated.Error);
        Assert.False((await Rate()).Succeeded);
        var doctor = await app.Db(db => db.Doctors.SingleAsync(d => d.Id == world.Doctor.Id));
        Assert.Equal((5d, 1), (doctor.AvgRating, doctor.RatingCount));

        var insights = await app.As(world.Admin, s => s.GetRequiredService<InsightsService>().GetAsync(world.HospitalId));
        Assert.Equal(12, insights.AvgWaitMinutes);
        await app.As(world.Admin, async s =>
        {
            await s.GetRequiredService<ForecastService>().RecomputeAsync(world.HospitalId);
            return true;
        });
    }

    [Fact]
    public async Task A_new_hospital_is_listed_only_after_approval()
    {
        var name = $"Fresh Hospital {Guid.NewGuid():N}"[..30];
        var registered = await app.As(null, s => s.GetRequiredService<HospitalService>().RegisterAsync(
            new RegisterHospitalRequest
            {
                Hospital = { Name = name, City = "Newtown", Address = "2 New Road", Phone = "222", TimeZoneId = "UTC" },
                AdminName = "New Admin", AdminEmail = $"{Guid.NewGuid():N}@test.local", Password = "Test!Pass123",
            }));
        Assert.True(registered.Succeeded, registered.Error);
        Task<List<HospitalCard>> Listed() => app.As(null, s => s.GetRequiredService<DiscoveryService>().ListHospitalsAsync("Newtown"));
        Assert.DoesNotContain(await Listed(), h => h.Id == registered.Value);

        // Until it is approved, its administrator cannot create accounts for other people.
        var adminId = await app.Db(db => db.StaffMemberships.Where(m => m.HospitalId == registered.Value)
            .Select(m => m.UserId).SingleAsync());
        var admin = new UserIdentity(adminId, "New Admin", "admin@test.local", [Roles.HospitalAdmin]);
        var tooSoon = await app.As(admin, s => s.GetRequiredService<OrganisationService>().AddStaffAsync(
            registered.Value, new StaffInput { FullName = "Someone Else", Email = "someone@test.local" }));
        Assert.Equal(OrganisationService.AwaitingApproval, tooSoon.Error);

        var platform = new UserIdentity("platform-test", "Platform", "p@test.local", [Roles.PlatformAdmin]);
        await app.As(platform, s => s.GetRequiredService<HospitalService>().SetStatusAsync(registered.Value, HospitalStatus.Approved));

        Assert.Contains(await Listed(), h => h.Id == registered.Value);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/compare")]
    [InlineData("/register-hospital")]
    [InlineData("/Account/Login")]
    public async Task Public_pages_load(string path)
    {
        var response = await app.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/pharmacy/stock")]
    [InlineData("/reception/today")]
    [InlineData("/admin/insights")]
    [InlineData("/platform/hospitals")]
    public async Task Staff_pages_send_visitors_to_sign_in(string path)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString());
    }
}
