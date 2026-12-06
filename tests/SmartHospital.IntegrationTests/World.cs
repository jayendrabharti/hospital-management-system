using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Application.Appointments;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Scheduling;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.IntegrationTests;

public sealed record Person(UserIdentity Identity, int Id);

/// <summary>One self-contained hospital: staff, a doctor with clinics every day, and some patients.</summary>
public sealed class World
{
    private readonly AppFixture _app;

    private World(AppFixture app) => _app = app;

    public int HospitalId { get; private set; }
    public int DepartmentId { get; private set; }
    public int AffiliationId { get; private set; }
    public int CentralLocationId { get; private set; }
    public int DepartmentLocationId { get; private set; }
    public int ItemId { get; private set; }
    public UserIdentity Admin { get; private set; } = null!;
    public UserIdentity Reception { get; private set; } = null!;
    public UserIdentity Pharmacist { get; private set; } = null!;
    public Person Doctor { get; private set; } = null!;
    public List<Person> Patients { get; } = [];

    /// <summary>09:00 on the clock's first day, which is bookable.</summary>
    public static DateTime NineAm => TestClock.Start.Date.AddHours(9);

    public static async Task<World> CreateAsync(AppFixture app, int patients = 2, int capacity = 1)
    {
        app.Clock.Now = TestClock.Start;
        var world = new World(app);
        var tag = Guid.NewGuid().ToString("N")[..8];

        world.Admin = await world.UserAsync($"admin-{tag}", Roles.HospitalAdmin);
        world.Reception = await world.UserAsync($"reception-{tag}", Roles.Receptionist);
        world.Pharmacist = await world.UserAsync($"pharmacy-{tag}", Roles.Pharmacist);
        var doctorUser = await world.UserAsync($"doctor-{tag}", Roles.Doctor);
        var patientUsers = new List<UserIdentity>();
        for (var i = 0; i < patients; i++) patientUsers.Add(await world.UserAsync($"patient{i}-{tag}", Roles.Patient));

        await app.Db(async db =>
        {
            var hospital = new Hospital
            {
                Name = $"Test Hospital {tag}", City = "Testville", Address = "1 Test Road", Phone = "000",
                TimeZoneId = "UTC", Status = HospitalStatus.Approved, CreatedAtUtc = TestClock.Start,
            };
            var department = new Department { Hospital = hospital, Name = "Dermatology", Specialty = "Dermatology" };
            var doctor = new Doctor
            {
                UserId = doctorUser.UserId, Email = doctorUser.Email, FullName = $"Dr. {tag}", Specialization = "Dermatology",
            };
            var affiliation = new DoctorAffiliation
            {
                Hospital = hospital, Department = department, Doctor = doctor, SlotMinutes = 30, SlotCapacity = capacity,
            };
            foreach (var day in Enum.GetValues<DayOfWeek>())
            {
                affiliation.Templates.Add(new ScheduleTemplate
                {
                    DayOfWeek = day, StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(17, 0),
                    EffectiveFrom = DateOnly.FromDateTime(TestClock.Start.AddDays(-30)),
                });
            }

            var central = new StockLocation { Hospital = hospital, Type = StockLocationType.CentralPharmacy, Name = "Central" };
            var ward = new StockLocation
            {
                Hospital = hospital, Department = department, Type = StockLocationType.Department, Name = "Dermatology",
            };
            var item = new InventoryItem { Name = $"Ointment {tag}", Category = ItemCategory.Ointment, Unit = "tube" };
            db.AddRange(hospital, department, affiliation, central, ward, item);
            foreach (var (user, role) in new[]
                     {
                         (world.Admin, Roles.HospitalAdmin), (world.Reception, Roles.Receptionist),
                         (world.Pharmacist, Roles.Pharmacist),
                     })
            {
                db.StaffMemberships.Add(new StaffMembership
                {
                    Hospital = hospital, UserId = user.UserId, Role = role, Email = user.Email, FullName = user.DisplayName,
                });
            }

            var records = patientUsers.Select(u => new Patient { UserId = u.UserId, FullName = u.DisplayName, Phone = "111" }).ToList();
            db.Patients.AddRange(records);
            await db.SaveChangesAsync();

            world.HospitalId = hospital.Id;
            world.DepartmentId = department.Id;
            world.AffiliationId = affiliation.Id;
            world.CentralLocationId = central.Id;
            world.DepartmentLocationId = ward.Id;
            world.ItemId = item.Id;
            world.Doctor = new Person(doctorUser, doctor.Id);
            world.Patients.AddRange(records.Select((p, i) => new Person(patientUsers[i], p.Id)));
            return true;
        });

        return world;
    }

    public Task<Result<int>> BookAsync(int patient, DateTime start) =>
        _app.As(Patients[patient].Identity, s =>
            s.GetRequiredService<BookingService>().BookAsync(new BookingRequest(AffiliationId, start)));

    public Task<int> StockAsync(int locationId) => _app.Db(db => Task.FromResult(
        db.StockBatches.Where(b => b.LocationId == locationId && b.ItemId == ItemId).Sum(b => b.QuantityOnHand)));

    public Task<bool> ShelveAsync(int locationId, int quantity, int expiresInDays, string batch) => _app.Db(async db =>
    {
        db.StockBatches.Add(new StockBatch
        {
            LocationId = locationId, ItemId = ItemId, BatchNo = batch, QuantityOnHand = quantity,
            ExpiryDate = DateOnly.FromDateTime(TestClock.Start.AddDays(expiresInDays)), ReceivedAtUtc = TestClock.Start,
        });
        await db.SaveChangesAsync();
        return true;
    });

    public Task<bool> SetLevelsAsync(int min, int par, double usePerVisit) => _app.Db(async db =>
    {
        db.ItemPolicies.Add(new DepartmentItemPolicy
        {
            DepartmentId = DepartmentId, ItemId = ItemId, MinLevel = min, ParLevel = par,
            ExpectedUsePerAppointment = usePerVisit, LeadTimeDays = 3,
        });
        await db.SaveChangesAsync();
        return true;
    });

    private async Task<UserIdentity> UserAsync(string name, string role)
    {
        var email = $"{name}@test.local";
        var created = await _app.As(null, s =>
            s.GetRequiredService<IUserAccountService>().CreateAsync(email, name, "Test!Pass123", role));
        return new UserIdentity(created.Value, name, email, [role]);
    }
}
