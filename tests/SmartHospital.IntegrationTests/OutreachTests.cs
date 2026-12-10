using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Application.Ai;
using SmartHospital.Application.Appointments;
using SmartHospital.Application.Common;
using SmartHospital.Application.Discovery;
using SmartHospital.Domain.Common;

namespace SmartHospital.IntegrationTests;

/// <summary>Reminders, the waitlist, the patient's place in the queue, and time zones west of UTC.</summary>
[Collection(AppCollection.Name)]
public class OutreachTests(AppFixture app)
{
    private const string ReminderTitle = "Reminder: your visit is coming up";

    [Fact]
    public async Task A_reminder_goes_out_once_a_day_ahead_and_not_for_last_minute_bookings()
    {
        var world = await World.CreateAsync(app);
        var ahead = await world.BookAsync(0, World.NineAm.AddDays(2));
        var lastMinute = await world.BookAsync(1, World.NineAm.AddHours(1));
        Assert.True(ahead.Succeeded && lastMinute.Succeeded);

        Task SendAsync() => app.As(null, s => s.GetRequiredService<ReminderService>().SendDueAsync());
        Task<DateTime?> SentAt(int id) => app.Db(db =>
            db.Appointments.Where(a => a.Id == id).Select(a => a.ReminderSentAtUtc).SingleAsync());
        Task<int> Reminders(int patient) => app.Db(db => db.Notifications.CountAsync(
            n => n.UserId == world.Patients[patient].Identity.UserId && n.Title == ReminderTitle));

        await SendAsync();
        Assert.Null(await SentAt(ahead.Value));      // still two days away
        Assert.Null(await SentAt(lastMinute.Value)); // booked an hour ahead: the confirmation is enough

        app.Clock.Now = World.NineAm.AddDays(1).AddHours(10); // 23 hours before the visit
        await SendAsync();
        await SendAsync();

        Assert.NotNull(await SentAt(ahead.Value));
        Assert.Equal(1, await Reminders(0));
        Assert.Equal(0, await Reminders(1));
    }

    [Fact]
    public async Task Freed_places_go_to_the_longest_waiting_patients_one_place_each()
    {
        var world = await World.CreateAsync(app, patients: 3);
        var day = World.NineAm.AddDays(1);
        var date = DateOnly.FromDateTime(day);
        var ids = new List<int>();
        for (var slot = 0; slot < 16; slot++) // 09:00 to 16:30: the whole day
        {
            var booked = await world.BookAsync(0, day.AddMinutes(30 * slot));
            Assert.True(booked.Succeeded, booked.Error);
            ids.Add(booked.Value);
        }

        Task<Result<int>> JoinAsync(int patient, DateOnly to) => app.As(world.Patients[patient].Identity,
            s => s.GetRequiredService<WaitlistService>().JoinAsync(world.AffiliationId, date, to));
        Task CancelAsync(int id) => app.As(world.Patients[0].Identity,
            s => s.GetRequiredService<BookingService>().CancelAsync(id));
        Task<List<Domain.Appointments.WaitlistEntry>> EntriesAsync() => app.Db(db => db.WaitlistEntries.AsNoTracking()
            .Where(w => w.AffiliationId == world.AffiliationId).OrderBy(w => w.Id).ToListAsync());

        Assert.False((await JoinAsync(1, date.AddDays(1))).Succeeded); // the next day has room: book it instead
        Assert.True((await JoinAsync(1, date)).Succeeded);
        Assert.True((await JoinAsync(2, date)).Succeeded);

        await CancelAsync(ids[4]); // 11:00
        var entries = await EntriesAsync();
        Assert.Equal(day.AddHours(2), entries[0].LastOfferedSlotUtc);
        Assert.Null(entries[1].LastOfferedSlotUtc);
        Assert.True(await app.Db(db => db.Notifications.AnyAsync(
            n => n.UserId == world.Patients[1].Identity.UserId && n.Title == "A place has opened up")));

        await CancelAsync(ids[6]); // 12:00: the first patient's offer still holds, so the next one hears of this
        entries = await EntriesAsync();
        Assert.Equal(day.AddHours(2), entries[0].LastOfferedSlotUtc);
        Assert.Equal(day.AddHours(3), entries[1].LastOfferedSlotUtc);

        var taken = await world.BookAsync(1, day.AddHours(2));
        Assert.True(taken.Succeeded, taken.Error);
        entries = await EntriesAsync();
        Assert.Equal(WaitlistStatus.Booked, entries[0].Status);
        Assert.Equal(WaitlistStatus.Waiting, entries[1].Status);

        var forReception = await app.As(world.Reception,
            s => s.GetRequiredService<WaitlistService>().ListForHospitalAsync(world.HospitalId));
        Assert.Equal(world.Patients[2].Id, Assert.Single(forReception).PatientId);
        await Assert.ThrowsAsync<ForbiddenException>(() => app.As(world.Patients[1].Identity,
            s => s.GetRequiredService<WaitlistService>().ListForHospitalAsync(world.HospitalId)));
    }

    [Fact]
    public async Task On_the_day_a_patient_sees_how_many_are_ahead_and_how_late_the_doctor_is_running()
    {
        var world = await World.CreateAsync(app);
        var first = await world.BookAsync(0, World.NineAm);
        var second = await world.BookAsync(1, World.NineAm.AddMinutes(30));
        Assert.True(first.Succeeded && second.Succeeded);

        app.Clock.Now = World.NineAm.AddMinutes(-5);
        foreach (var id in new[] { first.Value, second.Value })
            Assert.True((await app.As(world.Reception, s => s.GetRequiredService<QueueService>().CheckInAsync(id))).Succeeded);

        app.Clock.Now = World.NineAm.AddMinutes(20);
        Assert.True((await app.As(world.Doctor.Identity,
            s => s.GetRequiredService<QueueService>().StartAsync(first.Value))).Succeeded);

        var mine = await app.As(world.Patients[1].Identity, s => s.GetRequiredService<QueueService>().GetMyQueueStatusAsync());
        var place = mine[second.Value];
        Assert.Equal(1, place.PeopleAhead);
        Assert.True(place.DelayIsLive);
        Assert.Equal(20, place.DelayMinutes);
        Assert.Equal(World.NineAm.AddMinutes(50), place.ExpectedStartUtc);

        var theirs = await app.As(world.Patients[0].Identity, s => s.GetRequiredService<QueueService>().GetMyQueueStatusAsync());
        Assert.Empty(theirs); // already with the doctor, and never shown someone else's visit
    }

    [Fact]
    public async Task Stock_about_to_expire_in_one_department_is_suggested_for_another_and_moved_by_a_pharmacist()
    {
        var world = await World.CreateAsync(app);
        await world.SetLevelsAsync(min: 5, par: 10, usePerVisit: 0);
        var burnsLocationId = await app.Db(async db =>
        {
            var burns = new Domain.Network.Department { HospitalId = world.HospitalId, Name = "Burns", Specialty = "Burns" };
            var shelf = new Domain.Inventory.StockLocation
            {
                HospitalId = world.HospitalId, Department = burns, Type = StockLocationType.Department, Name = "Burns",
            };
            db.AddRange(burns, shelf, new Domain.Inventory.DepartmentItemPolicy
            {
                Department = burns, ItemId = world.ItemId, MinLevel = 5, ParLevel = 20, LeadTimeDays = 3,
            });
            await db.SaveChangesAsync();
            return shelf.Id;
        });
        await world.ShelveAsync(world.DepartmentLocationId, 40, 10, "SOON"); // Dermatology barely uses it

        var plan = await app.As(world.Admin,
            s => s.GetRequiredService<Application.Inventory.StockService>().GetRebalancingAsync(world.HospitalId));
        var move = Assert.Single(plan).Move;
        Assert.Equal((world.DepartmentLocationId, burnsLocationId, 20), (move.FromLocationId, move.ToLocationId, move.Quantity));
        Assert.Equal(Domain.Inventory.RebalanceReason.ExpiringStock, move.Reason);

        Task<Result> MoveAsync(UserIdentity who, int from, int quantity) => app.As(who,
            s => s.GetRequiredService<Application.Inventory.StockService>()
                .RebalanceAsync(world.HospitalId, from, burnsLocationId, world.ItemId, quantity, move.Quantity));

        await Assert.ThrowsAsync<ForbiddenException>(() => MoveAsync(world.Admin, world.DepartmentLocationId, 20));
        Assert.False((await MoveAsync(world.Pharmacist, world.CentralLocationId, 20)).Succeeded); // departments only
        var moved = await MoveAsync(world.Pharmacist, world.DepartmentLocationId, 20);

        Assert.True(moved.Succeeded, moved.Error);
        Assert.Equal(20, await world.StockAsync(burnsLocationId));
        Assert.Equal(20, await world.StockAsync(world.DepartmentLocationId));
        Assert.True(await app.Db(db => db.AuditLogs.AnyAsync(
            a => a.HospitalId == world.HospitalId && a.Action == "Rebalancing suggestion accepted")));
    }

    [Fact]
    public async Task West_of_utc_this_evenings_slots_still_appear_after_the_utc_date_has_changed()
    {
        var world = await World.CreateAsync(app);
        await app.Db(db => db.Hospitals.Where(h => h.Id == world.HospitalId)
            .ExecuteUpdateAsync(s => s.SetProperty(h => h.TimeZoneId, "America/Los_Angeles")));
        // 00:10 UTC on 2 March is 16:10 on 1 March in Los Angeles; the 16:30 slot is still to come.
        app.Clock.Now = new DateTime(2027, 3, 2, 0, 10, 0, DateTimeKind.Utc);
        var evening = new DateTime(2027, 3, 1, 16, 30, 0);

        var card = Assert.Single(await app.As(null,
            s => s.GetRequiredService<DiscoveryService>().GetCardsAsync([world.AffiliationId])));
        var suggestions = await app.As(world.Patients[0].Identity, s => s.GetRequiredService<RecommendationService>()
            .RecommendAsync(new RecommendationQuery([world.AffiliationId], world.Patients[0].Id)));

        Assert.Equal(evening, card.NextSlotLocal);
        Assert.Contains(suggestions, r => r.Candidate.LocalStart == evening);
    }
}
