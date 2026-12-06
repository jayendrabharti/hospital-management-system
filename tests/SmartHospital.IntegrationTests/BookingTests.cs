using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Application.Appointments;
using SmartHospital.Application.Common;
using SmartHospital.Application.Scheduling;
using SmartHospital.Domain.Common;

namespace SmartHospital.IntegrationTests;

[Collection(AppCollection.Name)]
public class BookingTests(AppFixture app)
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Simultaneous_bookings_never_exceed_a_slots_capacity(int capacity)
    {
        var world = await World.CreateAsync(app, patients: 10, capacity: capacity);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => world.BookAsync(i, World.NineAm)));

        Assert.Equal(capacity, results.Count(r => r.Succeeded));
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(BookingService.SlotJustFilled, r.Error));
        var seats = await app.Db(db => db.Appointments
            .Where(a => a.AffiliationId == world.AffiliationId && a.IsActive).Select(a => a.SeatNo).ToListAsync());
        Assert.Equal(Enumerable.Range(1, capacity), seats.Order());
    }

    [Fact]
    public async Task Cancelling_frees_the_seat_for_someone_else()
    {
        var world = await World.CreateAsync(app);
        var first = await world.BookAsync(0, World.NineAm);
        Assert.False((await world.BookAsync(1, World.NineAm)).Succeeded);

        var cancelled = await app.As(world.Patients[0].Identity,
            s => s.GetRequiredService<BookingService>().CancelAsync(first.Value));

        Assert.True(cancelled.Succeeded, cancelled.Error);
        var second = await world.BookAsync(1, World.NineAm);
        Assert.True(second.Succeeded, second.Error);
    }

    [Fact]
    public async Task Rescheduling_moves_the_booking_and_keeps_the_trail()
    {
        var world = await World.CreateAsync(app);
        var original = await world.BookAsync(0, World.NineAm);

        var moved = await app.As(world.Patients[0].Identity, s => s.GetRequiredService<BookingService>()
            .RescheduleAsync(original.Value, world.AffiliationId, World.NineAm.AddHours(2)));

        Assert.True(moved.Succeeded, moved.Error);
        var rows = await app.Db(db => db.Appointments.Where(a => a.AffiliationId == world.AffiliationId)
            .OrderBy(a => a.Id).ToListAsync());
        Assert.Equal(AppointmentStatus.Rescheduled, rows[0].Status);
        Assert.False(rows[0].IsActive);
        Assert.Equal(original.Value, rows[1].RescheduledFromId);
        Assert.True((await world.BookAsync(1, World.NineAm)).Succeeded);
    }

    [Fact]
    public async Task A_patient_cannot_be_in_two_places_at_once()
    {
        var world = await World.CreateAsync(app, capacity: 2);
        await world.BookAsync(0, World.NineAm);

        var again = await world.BookAsync(0, World.NineAm);

        Assert.Contains("already has an appointment", again.Error);
    }

    [Theory]
    [InlineData(-24)] // yesterday
    [InlineData(10)] // 19:00, after the clinic closes
    public async Task Only_offered_future_slots_can_be_booked(int hoursFromNine)
    {
        var world = await World.CreateAsync(app);

        Assert.False((await world.BookAsync(0, World.NineAm.AddHours(hoursFromNine))).Succeeded);
    }

    [Fact]
    public async Task Leave_flags_affected_bookings_and_tells_the_patient()
    {
        var world = await World.CreateAsync(app);
        var booking = await world.BookAsync(0, World.NineAm.AddDays(1));
        var day = DateOnly.FromDateTime(World.NineAm.AddDays(1));
        var leave = new LeaveInput { AffiliationIds = [world.AffiliationId], From = day, To = day };

        var preview = await app.As(world.Doctor.Identity, s => s.GetRequiredService<ScheduleService>().PreviewLeaveAsync(leave));
        Assert.Single(preview.Value);
        Assert.False(await app.Db(db => db.Appointments.AnyAsync(a => a.Id == booking.Value && a.NeedsReschedule)));

        var saved = await app.As(world.Doctor.Identity, s => s.GetRequiredService<ScheduleService>().AddLeaveAsync(leave));

        Assert.True(saved.Succeeded, saved.Error);
        Assert.True(await app.Db(db => db.Appointments.AnyAsync(a => a.Id == booking.Value && a.NeedsReschedule)));
        var message = await app.Db(db => db.Notifications
            .Where(n => n.UserId == world.Patients[0].Identity.UserId && n.Title == "Your appointment needs a new time")
            .Select(n => n.Body).SingleAsync());
        Assert.Contains("Suggested alternative", message);
    }

    [Fact]
    public async Task A_doctor_cannot_hold_overlapping_sessions()
    {
        var world = await World.CreateAsync(app);

        var result = await app.As(world.Doctor.Identity, s => s.GetRequiredService<ScheduleService>().AddTemplateAsync(
            new TemplateInput
            {
                AffiliationId = world.AffiliationId, Day = DayOfWeek.Tuesday, Start = new TimeOnly(12, 0),
                End = new TimeOnly(14, 0), EffectiveFrom = DateOnly.FromDateTime(TestClock.Start),
            }));

        Assert.Contains("overlaps", result.Error);
    }

    [Fact]
    public async Task One_hospitals_staff_cannot_see_anothers_board()
    {
        var mine = await World.CreateAsync(app);
        var theirs = await World.CreateAsync(app);

        await Assert.ThrowsAsync<ForbiddenException>(() => app.As(mine.Reception,
            s => s.GetRequiredService<QueueService>().GetBoardAsync(theirs.HospitalId)));
    }

    [Fact]
    public async Task A_patient_cannot_touch_someone_elses_appointment()
    {
        var world = await World.CreateAsync(app);
        var booking = await world.BookAsync(0, World.NineAm);
        var stranger = world.Patients[1].Identity;

        var cancel = await app.As(stranger, s => s.GetRequiredService<BookingService>().CancelAsync(booking.Value));
        var view = await app.As(stranger, s => s.GetRequiredService<BookingService>().GetAsync(booking.Value));

        Assert.False(cancel.Succeeded);
        Assert.Null(view);
    }
}
