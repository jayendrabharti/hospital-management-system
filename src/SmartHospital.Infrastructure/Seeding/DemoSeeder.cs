using Bogus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Ai;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Scheduling;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.Infrastructure.Seeding;

/// <summary>
/// Fills an empty database with four hospitals and six months of invented activity, dated relative to
/// today, so that search, forecasting, alerts and insights all have something to show.
/// </summary>
public class DemoSeeder(
    AppDbContext db,
    IUserAccountService accounts,
    ForecastService forecasting,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<DemoSeeder> logger)
{
    private const int HistoryDays = 182;
    private const int FutureDays = 14;
    /// <summary>Enough that no clinic runs out of people: one visit per patient per day at most.</summary>
    private const int PatientCount = 900;
    private const string SeedUser = "seed";

    private readonly Random _random = new(20260115);
    private readonly Dictionary<string, string> _userIds = [];
    private DateTime _now;
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;
    private DateOnly _today;

    public async Task SeedAsync()
    {
        if (await db.Hospitals.AnyAsync()) return;
        logger.LogInformation("Seeding demo data; this takes about a minute the first time");

        _now = clock.GetUtcNow().UtcDateTime;
        var timeZoneId = configuration["Seed:TimeZoneId"] ?? LocalIanaId();
        _zone = HospitalTime.Zone(timeZoneId);
        _today = HospitalTime.LocalDate(_now, _zone);
        await CreateDemoAccountsAsync();

        await using var transaction = await db.Database.BeginTransactionAsync();
        var (hospitals, departments, locations) = await SeedHospitalsAsync(timeZoneId);
        var items = await SeedItemsAsync();
        var faker = new Faker { Random = new Randomizer(20260115) };
        var affiliations = await SeedDoctorsAsync(faker, hospitals, departments);
        var patients = await SeedPatientsAsync(faker);
        var visits = await SeedAppointmentsAsync(affiliations, patients);
        await SeedWaitlistAsync(affiliations[0], patients);
        await SeedRatingAveragesAsync();
        await SeedStockAsync(hospitals, departments, locations, items, visits);
        await transaction.CommitAsync();

        db.ChangeTracker.Clear();
        logger.LogInformation("Running first forecasts on the demo data");
        await forecasting.RunAllAsync();
        logger.LogInformation("Demo data ready");
    }

    private async Task CreateDemoAccountsAsync()
    {
        var password = configuration["Seed:DemoPassword"] ?? DemoAccounts.DefaultPassword;
        var names = new Dictionary<string, string>
        {
            [DemoAccounts.Platform] = "Morgan Blake", [DemoAccounts.HospitalAdmin] = "Alex Morgan",
            [DemoAccounts.Receptionist] = "Riley Shaw", [DemoAccounts.Pharmacist] = "Casey Nolan",
            [DemoAccounts.Doctor] = "Dr. Sam Carter", [DemoAccounts.Patient] = "Jordan Lee",
        };

        foreach (var (email, role) in DemoAccounts.All)
        {
            var created = await accounts.CreateAsync(email, names[email], password, role);
            if (created.Succeeded)
            {
                _userIds[email] = created.Value;
                continue;
            }

            var existing = await accounts.ProvisionAsync(email, names[email], role);
            _userIds[email] = existing.Value.UserId;
        }
    }

    private async Task<(List<Hospital>, List<Department>, List<StockLocation>)> SeedHospitalsAsync(string timeZoneId)
    {
        var hospitals = DemoData.Hospitals.Select(h => new Hospital
        {
            Name = h.Name, City = h.City, Address = h.Address, Phone = h.Phone, Description = h.Description,
            TimeZoneId = timeZoneId, Status = HospitalStatus.Approved,
            CreatedAtUtc = _now.AddDays(-220), ApprovedAtUtc = _now.AddDays(-215),
        }).ToList();
        db.Hospitals.AddRange(hospitals);
        db.Hospitals.Add(new Hospital
        {
            Name = "Northgate Community Hospital", City = "Riverton", Address = "9 Northgate Street", Phone = "555-0163",
            Description = "Newly registered and awaiting approval.", TimeZoneId = timeZoneId, CreatedAtUtc = _now.AddDays(-1),
        });

        var departments = new List<Department>();
        var locations = new List<StockLocation>();
        foreach (var hospital in hospitals)
        {
            locations.Add(new StockLocation { Hospital = hospital, Type = StockLocationType.CentralPharmacy, Name = "Central pharmacy" });
            foreach (var seed in DemoData.Departments)
            {
                var department = new Department { Hospital = hospital, Name = seed.Name, Specialty = seed.Specialty };
                departments.Add(department);
                locations.Add(new StockLocation
                {
                    Hospital = hospital, Department = department, Type = StockLocationType.Department, Name = seed.Name,
                });
            }
        }

        db.Departments.AddRange(departments);
        db.StockLocations.AddRange(locations);

        foreach (var (email, role, name) in new[]
                 {
                     (DemoAccounts.HospitalAdmin, Roles.HospitalAdmin, "Alex Morgan"),
                     (DemoAccounts.Receptionist, Roles.Receptionist, "Riley Shaw"),
                     (DemoAccounts.Pharmacist, Roles.Pharmacist, "Casey Nolan"),
                 })
        {
            db.StaffMemberships.Add(new StaffMembership
            {
                Hospital = hospitals[0], UserId = _userIds[email], Role = role, FullName = name, Email = email,
                CreatedAtUtc = _now.AddDays(-215),
            });
        }

        await db.SaveChangesAsync();
        return (hospitals, departments, locations);
    }

    private async Task<List<InventoryItem>> SeedItemsAsync()
    {
        var items = DemoData.Items.Select(i => new InventoryItem
        {
            Name = i.Name, GenericName = i.Generic, Category = i.Category, Unit = i.Unit, Strength = i.Strength,
        }).ToList();
        db.InventoryItems.AddRange(items);
        await db.SaveChangesAsync();
        return items;
    }

    private async Task<List<DoctorAffiliation>> SeedDoctorsAsync(Faker faker, List<Hospital> hospitals, List<Department> departments)
    {
        // 24 departments, with a second doctor in the busiest units.
        var posts = departments.ToList();
        Department Post(int hospital, string name) => departments.First(d => d.Hospital == hospitals[hospital] && d.Name == name);
        posts.AddRange([Post(0, "General Medicine"), Post(0, "Dermatology"), Post(1, "General Medicine"), Post(1, "Orthopaedics")]);

        var affiliations = new List<DoctorAffiliation>();
        var names = new HashSet<string> { "Sam Carter" };

        Doctor NewDoctor(string specialty, bool demo)
        {
            string name;
            if (demo) name = "Sam Carter";
            else
            {
                do name = $"{faker.Name.FirstName()} {faker.Name.LastName()}";
                while (!names.Add(name));
            }

            return new Doctor
            {
                UserId = demo ? _userIds[DemoAccounts.Doctor] : null,
                FullName = $"Dr. {name}",
                Email = demo ? DemoAccounts.Doctor : $"{name.Replace(' ', '.').Replace("'", "").ToLowerInvariant()}@demo.local",
                Specialization = specialty,
                Qualifications = specialty == "General Medicine" ? "MBBS, MD" : $"MBBS, MD ({specialty})",
                YearsExperience = demo ? 11 : _random.Next(3, 28),
                Bio = $"{specialty} consultant with a focus on clear explanations and follow-up care.",
            };
        }

        DoctorAffiliation Affiliate(Doctor doctor, Department department)
        {
            var seed = DemoData.Departments.First(d => d.Name == department.Name);
            var minutes = department.Name switch { "General Medicine" => 15, "Cardiology" => 30, _ => 20 };
            var affiliation = new DoctorAffiliation
            {
                Doctor = doctor, Hospital = department.Hospital, Department = department, SlotMinutes = minutes,
                SlotCapacity = 1,
                ConsultationFee = Math.Round(seed.BaseFee * (decimal)(0.85 + _random.NextDouble() * 0.45) / 5) * 5,
            };
            affiliations.Add(affiliation);
            return affiliation;
        }

        var shared = new (int First, int Second, string Department)[]
        {
            (0, 1, "Dermatology"), (2, 3, "General Medicine"), (0, 1, "Orthopaedics"), (2, 3, "Paediatrics"),
            (0, 2, "Cardiology"), (1, 3, "ENT"), (0, 1, "General Medicine"), (1, 3, "Cardiology"),
        };
        for (var i = 0; i < shared.Length; i++)
        {
            var (first, second, name) = shared[i];
            var doctor = NewDoctor(name, demo: i == 0);
            var a = Affiliate(doctor, Post(first, name));
            var b = Affiliate(doctor, Post(second, name));
            posts.Remove(a.Department);
            posts.Remove(b.Department);
            AddSessions(a, [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Saturday],
                [DayOfWeek.Tuesday, DayOfWeek.Thursday]);
            AddSessions(b, [DayOfWeek.Tuesday, DayOfWeek.Thursday],
                [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday]);
        }

        foreach (var department in posts)
        {
            var affiliation = Affiliate(NewDoctor(department.Specialty, demo: false), department);
            DayOfWeek[] mornings =
                [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
            if (department.Name is "General Medicine" or "Paediatrics") mornings = [.. mornings, DayOfWeek.Saturday];
            AddSessions(affiliation, mornings, [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]);
            if (department.Name == "General Medicine") affiliation.SlotCapacity = 2;
        }

        // Make sure the demo doctor has a clinic today even on a day off.
        var demo = affiliations[0];
        if (!demo.Templates.Any(t => t.AppliesTo(_today)) && !affiliations[1].Templates.Any(t => t.AppliesTo(_today)))
        {
            demo.Exceptions.Add(new ScheduleException
            {
                Date = _today, StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(18, 0),
                Type = ScheduleExceptionType.ExtraSession, Reason = "Weekend clinic",
            });
        }

        db.Affiliations.AddRange(affiliations);
        await db.SaveChangesAsync();
        return affiliations;

        void AddSessions(DoctorAffiliation affiliation, DayOfWeek[] mornings, DayOfWeek[] afternoons)
        {
            foreach (var day in mornings)
                affiliation.Templates.Add(Session(day, new TimeOnly(9, 0), new TimeOnly(13, 0)));
            foreach (var day in afternoons)
                affiliation.Templates.Add(Session(day, new TimeOnly(14, 0), new TimeOnly(18, 0)));
        }

        ScheduleTemplate Session(DayOfWeek day, TimeOnly start, TimeOnly end) =>
            new() { DayOfWeek = day, StartTime = start, EndTime = end, EffectiveFrom = _today.AddDays(-HistoryDays - 20) };
    }

    private async Task<List<Patient>> SeedPatientsAsync(Faker faker)
    {
        var patients = new List<Patient>
        {
            new()
            {
                UserId = _userIds[DemoAccounts.Patient], FullName = "Jordan Lee", Phone = "555-0200",
                Email = DemoAccounts.Patient, DateOfBirth = new DateOnly(1994, 5, 17),
                PreferredTimeOfDay = TimeOfDayPreference.Morning, CreatedAtUtc = _now.AddDays(-200),
            },
        };
        for (var i = 1; i < PatientCount; i++)
        {
            patients.Add(new Patient
            {
                FullName = faker.Name.FullName(), Phone = $"555-{1000 + i:0000}",
                DateOfBirth = _today.AddDays(-_random.Next(365 * 2, 365 * 80)),
                PreferredTimeOfDay = (TimeOfDayPreference)_random.Next(0, 4),
                RegisteredByHospitalId = null, CreatedAtUtc = _now.AddDays(-_random.Next(1, 200)),
            });
        }

        db.Patients.AddRange(patients);
        await db.SaveChangesAsync();
        return patients;
    }

    private sealed record SeedVisit(int DepartmentId, DateOnly Date);

    private async Task<List<SeedVisit>> SeedAppointmentsAsync(List<DoctorAffiliation> affiliations, List<Patient> patients)
    {
        var visits = new List<SeedVisit>();
        var busy = new HashSet<(int Patient, DateOnly Date)>();
        var demoPatient = patients[0];
        var demoDoctor = affiliations[0].Doctor;
        var from = _today.AddDays(-HistoryDays);
        var to = _today.AddDays(FutureDays);

        // Dates on which the demo patient sees the demo doctor.
        var demoDates = new List<DateOnly>();
        foreach (var offset in new[] { -40, -21, -6, 2 })
        {
            var date = _today.AddDays(offset);
            while (!affiliations[0].Templates.Any(t => t.AppliesTo(date))) date = date.AddDays(1);
            if (date < _today || offset > 0) demoDates.Add(date);
        }

        var doctorQuality = affiliations.Select(a => a.Doctor).Distinct()
            .ToDictionary(d => d.Id, d => d == demoDoctor ? 4.7 : 3.5 + _random.NextDouble() * 1.4);

        var pending = new List<Appointment>();
        db.ChangeTracker.Clear();

        foreach (var affiliation in affiliations)
        {
            var hospital = DemoData.Hospitals.First(h => h.Name == affiliation.Hospital.Name);
            var department = DemoData.Departments.First(d => d.Name == affiliation.Department.Name);
            var input = new SlotEngineInput(affiliation.Id, affiliation.SlotMinutes, affiliation.SlotCapacity, _zone,
                affiliation.Templates, affiliation.Exceptions, new Dictionary<DateTime, int>(), from, to, _now);

            for (var date = from; date <= to; date = date.AddDays(1))
            {
                var daysAhead = date.DayNumber - _today.DayNumber;
                var slots = SlotEngine.SessionSlots(date, input);
                for (var index = 0; index < slots.Count; index++)
                {
                    var (startUtc, endUtc) = slots[index];
                    var local = HospitalTime.ToLocal(startUtc, _zone);
                    var fill = 0.46 * department.Popularity * WeekdayFactor(date.DayOfWeek) * HourFactor(local.Hour)
                               * (hospital.Quality / 4.2)
                               * (daysAhead <= 0 ? 0.92 + 0.16 * (HistoryDays + daysAhead) / HistoryDays : 1);
                    if (daysAhead > 0) fill *= Math.Max(0.12, 0.85 - daysAhead / 18.0);

                    for (var seat = 1; seat <= affiliation.SlotCapacity; seat++)
                    {
                        var isDemo = affiliation == affiliations[0] && index == 3 && seat == 1 && demoDates.Contains(date);
                        if (!isDemo && _random.NextDouble() > Math.Min(0.93, fill)) continue;

                        Patient patient;
                        if (isDemo) patient = demoPatient;
                        else
                        {
                            var tries = 0;
                            do patient = patients[_random.Next(1, patients.Count)];
                            while (busy.Contains((patient.Id, date)) && ++tries < 20);
                        }

                        if (!busy.Add((patient.Id, date))) continue;

                        var appointment = new Appointment
                        {
                            PatientId = patient.Id, AffiliationId = affiliation.Id, StartUtc = startUtc, EndUtc = endUtc,
                            SeatNo = seat, BookedByUserId = patient.UserId ?? SeedUser,
                            Source = _random.NextDouble() < 0.25 ? AppointmentSource.Reception : AppointmentSource.Patient,
                        };
                        var createdAt = startUtc.AddDays(-_random.Next(1, 14)).AddMinutes(-_random.Next(0, 600));
                        appointment.RecordCreated(SeedUser, createdAt < _now ? createdAt : _now.AddMinutes(-_random.Next(5, 600)));
                        Progress(appointment, hospital.MeanDelay, HourFactor(local.Hour), isDemo);

                        if (appointment.Status == AppointmentStatus.Completed)
                        {
                            visits.Add(new SeedVisit(affiliation.DepartmentId, date));
                            if (!isDemo && _random.NextDouble() < 0.22)
                                appointment.Rating = NewRating(appointment, patient, affiliation,
                                    doctorQuality[affiliation.DoctorId], hospital.Quality);
                        }

                        if (appointment.StartUtc < _now.AddDays(-1)) appointment.History.Clear();
                        pending.Add(appointment);
                    }
                }

                if (pending.Count >= 3000) await FlushAsync(pending);
            }
        }

        await FlushAsync(pending);
        logger.LogInformation("Seeded {Count} completed visits and the surrounding schedule", visits.Count);
        return visits;
    }

    /// <summary>Three patients waiting for the demo doctor at Riverside this week, so reception sees a waitlist.</summary>
    private async Task SeedWaitlistAsync(DoctorAffiliation demoPractice, List<Patient> patients)
    {
        db.ChangeTracker.Clear();
        for (var i = 1; i <= 3; i++)
        {
            db.WaitlistEntries.Add(new WaitlistEntry
            {
                PatientId = patients[i].Id, AffiliationId = demoPractice.Id,
                EarliestDate = _today.AddDays(1), LatestDate = _today.AddDays(4 + i),
                CreatedAtUtc = _now.AddDays(-4 + i).AddHours(-3),
            });
        }

        await db.SaveChangesAsync();
    }

    private async Task FlushAsync(List<Appointment> pending)
    {
        db.Appointments.AddRange(pending);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        pending.Clear();
    }

    /// <summary>Moves a seeded booking to a believable state for its time.</summary>
    private void Progress(Appointment a, double meanDelay, double hourFactor, bool isDemo)
    {
        var roll = isDemo ? 1 : _random.NextDouble();
        if (a.StartUtc < _now.AddMinutes(-45))
        {
            if (roll < 0.07)
            {
                a.TransitionTo(AppointmentStatus.NoShow, SeedUser, a.StartUtc.AddMinutes(30));
            }
            else if (roll < 0.15)
            {
                a.TransitionTo(AppointmentStatus.Cancelled, SeedUser, a.StartUtc.AddHours(-_random.Next(2, 48)));
            }
            else
            {
                var delay = Math.Max(0, meanDelay * hourFactor + (_random.NextDouble() - 0.5) * 12);
                var started = a.StartUtc.AddMinutes(delay);
                a.TransitionTo(AppointmentStatus.CheckedIn, SeedUser, a.StartUtc.AddMinutes(-_random.Next(2, 20)));
                a.TransitionTo(AppointmentStatus.InProgress, SeedUser, started);
                a.TransitionTo(AppointmentStatus.Completed, SeedUser, started.AddMinutes(_random.Next(8, 20)));
            }
        }
        else if (a.StartUtc < _now.AddMinutes(30))
        {
            // Around the present moment: people are sitting in the waiting room.
            a.TransitionTo(AppointmentStatus.CheckedIn, SeedUser, _now.AddMinutes(-_random.Next(3, 25)));
        }
        else if (roll < 0.05)
        {
            a.TransitionTo(AppointmentStatus.Cancelled, SeedUser, _now.AddMinutes(-_random.Next(10, 2000)));
        }
    }

    private Rating NewRating(Appointment a, Patient patient, DoctorAffiliation affiliation, double doctorQuality, double hospitalQuality)
    {
        var doctorStars = Stars(doctorQuality);
        var wait = AppointmentRules.WaitTime(a.StartUtc, a.CheckedInAtUtc, a.StartedAtUtc)?.TotalMinutes ?? 0;
        var hospitalStars = Stars(hospitalQuality - (wait > 20 ? 0.8 : 0));
        string? comment = null;
        if (_random.NextDouble() < 0.4)
        {
            var pool = doctorStars >= 4 && hospitalStars >= 4 ? DemoData.PraiseComments : DemoData.MixedComments;
            comment = pool[_random.Next(pool.Length)];
        }

        return new Rating
        {
            PatientId = patient.Id, DoctorId = affiliation.DoctorId, HospitalId = affiliation.HospitalId,
            DoctorStars = doctorStars, HospitalStars = hospitalStars, Comment = comment,
            CreatedAtUtc = Min(a.EndUtc.AddHours(_random.Next(2, 60)), _now),
        };
    }

    private int Stars(double mean) => (int)Math.Clamp(Math.Round(mean + (_random.NextDouble() - 0.5) * 2), 1, 5);

    private async Task SeedRatingAveragesAsync()
    {
        await db.Doctors.ExecuteUpdateAsync(s => s
            .SetProperty(d => d.RatingCount, d => db.Ratings.Count(r => r.DoctorId == d.Id))
            .SetProperty(d => d.AvgRating,
                d => db.Ratings.Where(r => r.DoctorId == d.Id).Average(r => (double?)r.DoctorStars) ?? 0));
        await db.Hospitals.ExecuteUpdateAsync(s => s
            .SetProperty(h => h.RatingCount, h => db.Ratings.Count(r => r.HospitalId == h.Id))
            .SetProperty(h => h.AvgRating,
                h => db.Ratings.Where(r => r.HospitalId == h.Id).Average(r => (double?)r.HospitalStars) ?? 0));
    }

    private async Task SeedStockAsync(
        List<Hospital> hospitals, List<Department> departments, List<StockLocation> locations,
        List<InventoryItem> items, List<SeedVisit> visits)
    {
        db.ChangeTracker.Clear();
        var pharmacist = _userIds[DemoAccounts.Pharmacist];
        InventoryItem Item(string name) => items.First(i => i.Name == name);
        Department Dept(int hospital, string name) =>
            departments.First(d => d.HospitalId == hospitals[hospital].Id && d.Name == name);
        StockLocation DeptLocation(Department d) => locations.First(l => l.DepartmentId == d.Id);
        StockLocation Central(Hospital h) =>
            locations.First(l => l.HospitalId == h.Id && l.Type == StockLocationType.CentralPharmacy);

        // Consumption history follows the completed visits, one ledger line per department, item and day.
        var used = new Dictionary<(int Department, int Item, DateOnly Date), int>();
        var visitsByDepartment = visits.Where(v => v.Date < _today).ToLookup(v => v.DepartmentId);
        foreach (var department in departments)
        {
            foreach (var usage in DemoData.Usage.Where(u => u.Department == department.Name))
            {
                var item = Item(usage.Item);
                foreach (var visit in visitsByDepartment[department.Id])
                {
                    if (_random.NextDouble() >= usage.UsePerVisit) continue;
                    var key = (department.Id, item.Id, visit.Date);
                    used[key] = used.GetValueOrDefault(key) + (_random.NextDouble() < 0.08 ? 2 : 1);
                }
            }
        }

        foreach (var (department, name, daysAgo, extra) in new[]
                 {
                     (Dept(0, "Dermatology"), "Mupirocin ointment", 3, 24),
                     (Dept(1, "Orthopaedics"), "Diclofenac gel", 2, 28),
                 })
        {
            var date = _today.AddDays(-daysAgo);
            var key = (department.Id, Item(name).Id, date);
            used[key] = used.GetValueOrDefault(key) + extra;
        }

        foreach (var ((departmentId, itemId, date), quantity) in used)
        {
            var location = locations.First(l => l.DepartmentId == departmentId);
            HospitalTime.TryToUtc(date, new TimeOnly(17, 30), _zone, out var at);
            db.StockMovements.Add(new StockMovement
            {
                HospitalId = location.HospitalId, Type = StockMovementType.Consumption, ItemId = itemId,
                FromLocationId = location.Id, Quantity = quantity, UserId = pharmacist, AtUtc = at,
            });
        }

        // Levels derived from that history, then today's shelves.
        var policies = new List<DepartmentItemPolicy>();
        foreach (var department in departments)
        {
            foreach (var usage in DemoData.Usage.Where(u => u.Department == department.Name))
            {
                var itemId = Item(usage.Item).Id;
                var daily = used.Where(u => u.Key.Department == department.Id && u.Key.Item == itemId).Sum(u => u.Value)
                            / (double)HistoryDays;
                policies.Add(new DepartmentItemPolicy
                {
                    DepartmentId = department.Id, ItemId = itemId, ExpectedUsePerAppointment = usage.UsePerVisit,
                    MinLevel = (int)Math.Ceiling(daily * 4) + 2, ParLevel = (int)Math.Ceiling(daily * 16) + 8,
                    LeadTimeDays = 3,
                });
            }
        }

        db.ItemPolicies.AddRange(policies);

        var batchNumber = 1000;
        var batches = new List<(StockBatch Batch, int HospitalId)>();
        void Shelve(StockLocation location, int itemId, int quantity, int expiresInDays)
        {
            if (quantity <= 0) return;
            batches.Add((new StockBatch
            {
                LocationId = location.Id, ItemId = itemId, BatchNo = $"B{++batchNumber}", QuantityOnHand = quantity,
                ExpiryDate = _today.AddDays(expiresInDays), ReceivedAtUtc = _now.AddDays(-30),
            }, location.HospitalId));
        }

        var derm = Dept(0, "Dermatology");
        foreach (var policy in policies)
        {
            var department = departments.First(d => d.Id == policy.DepartmentId);
            var location = DeptLocation(department);
            var item = items.First(i => i.Id == policy.ItemId);
            var quantity = (int)(policy.ParLevel * (0.85 + _random.NextDouble() * 0.5));

            if (department.Id == derm.Id && item.Name == "Hydrocortisone ointment") quantity = Math.Max(1, policy.MinLevel / 3);
            if (department.Id == derm.Id && item.Name == "Mupirocin ointment") quantity = policy.MinLevel + 1;
            if (department.Id == Dept(3, "Orthopaedics").Id && item.Name == "Diclofenac gel") quantity = 0;

            Shelve(location, item.Id, quantity, _random.Next(150, 420));
        }

        Shelve(DeptLocation(Dept(1, "Paediatrics")), Item("Zinc oxide ointment").Id, 90, 12);
        // General Medicine will not get through this before it expires, while Dermatology next door is short:
        // the rebalancing suggestion on the requests page.
        Shelve(DeptLocation(Dept(0, "General Medicine")), Item("Mupirocin ointment").Id, 60, 10);
        Shelve(DeptLocation(Dept(2, "Dermatology")), Item("Betamethasone ointment").Id, 6, -5);

        foreach (var hospital in hospitals)
        {
            var departmentIds = departments.Where(d => d.HospitalId == hospital.Id).Select(d => d.Id).ToHashSet();
            foreach (var group in policies.Where(p => departmentIds.Contains(p.DepartmentId)).GroupBy(p => p.ItemId))
            {
                var par = group.Sum(p => p.ParLevel);
                Shelve(Central(hospital), group.Key, par, _random.Next(120, 300));
                Shelve(Central(hospital), group.Key, par * 2, _random.Next(320, 600));
            }
        }

        Shelve(Central(hospitals[0]), Item("Clotrimazole cream").Id, 160, 18);

        db.StockBatches.AddRange(batches.Select(b => b.Batch));
        await db.SaveChangesAsync();
        db.StockMovements.AddRange(batches.Select(b => new StockMovement
        {
            HospitalId = b.HospitalId, Type = StockMovementType.Receipt, ItemId = b.Batch.ItemId, BatchId = b.Batch.Id,
            ToLocationId = b.Batch.LocationId, Quantity = b.Batch.QuantityOnHand, UserId = pharmacist,
            AtUtc = b.Batch.ReceivedAtUtc, Note = "Opening stock",
        }));

        var paediatrics = Dept(0, "Paediatrics");
        db.AllocationRequests.Add(new AllocationRequest
        {
            HospitalId = paediatrics.HospitalId, DepartmentId = paediatrics.Id,
            ItemId = Item("Silver sulfadiazine cream").Id, RequestedQty = 10, Status = AllocationStatus.Pending,
            Reason = "Extra cover for the weekend clinic.", RequestedByUserId = _userIds[DemoAccounts.HospitalAdmin],
            CreatedAtUtc = _now.AddHours(-5),
        });
        await db.SaveChangesAsync();
    }

    private static double WeekdayFactor(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => 1.28,
        DayOfWeek.Tuesday => 1.05,
        DayOfWeek.Wednesday => 0.95,
        DayOfWeek.Thursday => 0.92,
        DayOfWeek.Friday => 1.12,
        DayOfWeek.Saturday => 0.78,
        _ => 0.6,
    };

    private static double HourFactor(int hour) => hour switch
    {
        9 => 1.05,
        10 => 1.35,
        11 => 1.30,
        12 => 0.95,
        14 => 0.85,
        15 => 0.90,
        16 => 1.05,
        _ => 0.80,
    };

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static string LocalIanaId()
    {
        var id = TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
    }
}
