using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;

namespace SmartHospital.Application.Appointments;

public class PatientInput
{
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? Email { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public TimeOfDayPreference PreferredTimeOfDay { get; set; } = TimeOfDayPreference.Any;
}

public class PatientValidator : AbstractValidator<PatientInput>
{
    public PatientValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120).WithName("Full name");
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(200).When(x => !string.IsNullOrWhiteSpace(x.Email));
    }
}

public class PatientService(IAppDbContextFactory dbFactory, AccessGuard access, TimeProvider clock)
{
    private static readonly string[] FrontDesk = [Roles.Receptionist, Roles.HospitalAdmin];

    /// <summary>The signed-in patient's profile, created from the account on first use.</summary>
    public async Task<Patient?> GetOrCreateMineAsync()
    {
        if (await access.FindUserAsync() is not { } user || !user.IsInRole(Roles.Patient)) return null;
        await using var db = await dbFactory.CreateAsync();
        var patient = await db.Patients.FirstOrDefaultAsync(p => p.UserId == user.UserId);
        if (patient is not null) return patient;

        patient = new Patient
        {
            UserId = user.UserId, FullName = user.DisplayName, Email = user.Email,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.Patients.Add(patient);
        try
        {
            await db.SaveChangesAsync();
            return patient;
        }
        catch (DbUpdateException)
        {
            // Another tab created it first.
            await using var retry = await dbFactory.CreateAsync();
            return await retry.Patients.FirstOrDefaultAsync(p => p.UserId == user.UserId);
        }
    }

    public async Task<Result> UpdateMineAsync(PatientInput input)
    {
        if (new PatientValidator().ErrorFor(input) is { } error) return Result.Fail(error);
        if (await GetOrCreateMineAsync() is not { } mine) return Result.Fail("Only patients have a patient profile.");

        await using var db = await dbFactory.CreateAsync();
        var patient = await db.Patients.SingleAsync(p => p.Id == mine.Id);
        Apply(patient, input);
        await db.SaveChangesAsync();
        return Result.Ok();
    }

    /// <summary>
    /// Front-desk lookup. Partial matches are limited to patients this hospital already knows;
    /// anyone else is found only by their exact phone number or email.
    /// </summary>
    public async Task<List<Patient>> SearchForHospitalAsync(int hospitalId, string term)
    {
        await access.RequireHospitalAsync(hospitalId, FrontDesk);
        term = term.Trim();
        if (term.Length < 2) return [];

        var lowered = term.ToLower(); // PostgreSQL compares text case-sensitively
        await using var db = await dbFactory.CreateAsync();
        return await db.Patients.AsNoTracking()
            .Where(p => p.Phone == term || p.Email!.ToLower() == lowered
                        || ((p.FullName.ToLower().Contains(lowered) || p.Phone.Contains(term))
                            && (p.RegisteredByHospitalId == hospitalId
                                || db.Appointments.Any(a => a.PatientId == p.Id && a.Affiliation.HospitalId == hospitalId))))
            .OrderBy(p => p.FullName).Take(20).ToListAsync();
    }

    public async Task<Result<int>> RegisterWalkInAsync(int hospitalId, PatientInput input)
    {
        await access.RequireHospitalAsync(hospitalId, FrontDesk);
        if (new PatientValidator().ErrorFor(input) is { } error) return Result.Fail<int>(error);

        await using var db = await dbFactory.CreateAsync();
        var patient = new Patient { RegisteredByHospitalId = hospitalId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
        Apply(patient, input);
        db.Patients.Add(patient);
        await db.SaveChangesAsync();
        return Result.Ok(patient.Id);
    }

    private static void Apply(Patient patient, PatientInput input)
    {
        patient.FullName = input.FullName.Trim();
        patient.Phone = input.Phone.Trim();
        patient.Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        patient.DateOfBirth = input.DateOfBirth;
        patient.PreferredTimeOfDay = input.PreferredTimeOfDay;
    }
}

public class RatingService(IAppDbContextFactory dbFactory, AccessGuard access, TimeProvider clock)
{
    public async Task<Result> RateAsync(int appointmentId, int doctorStars, int hospitalStars, string? comment)
    {
        if (doctorStars is < 1 or > 5 || hospitalStars is < 1 or > 5) return Result.Fail("Give between 1 and 5 stars.");
        if (comment is { Length: > 1000 }) return Result.Fail("Keep the comment under 1000 characters.");
        if (await access.FindPatientIdAsync() is not { } patientId) throw new ForbiddenException();

        await using var db = await dbFactory.CreateAsync();
        var appointment = await db.Appointments.AsNoTracking().Include(a => a.Affiliation)
            .FirstOrDefaultAsync(a => a.Id == appointmentId && a.PatientId == patientId);
        if (appointment is null) return Result.Fail("Appointment not found.");
        if (appointment.Status != AppointmentStatus.Completed) return Result.Fail("You can rate a visit once it is completed.");
        if (await db.Ratings.AnyAsync(r => r.AppointmentId == appointmentId)) return Result.Fail("You have already rated this visit.");

        var doctorId = appointment.Affiliation.DoctorId;
        var hospitalId = appointment.Affiliation.HospitalId;
        db.Ratings.Add(new Rating
        {
            AppointmentId = appointmentId, PatientId = patientId, DoctorId = doctorId, HospitalId = hospitalId,
            DoctorStars = doctorStars, HospitalStars = hospitalStars, Comment = comment?.Trim(),
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
        });

        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Result.Fail("You have already rated this visit."); }

        await RefreshAveragesAsync(doctorId, hospitalId);
        return Result.Ok();
    }

    /// <summary>Recomputed from the ratings table in single statements, so concurrent ratings cannot drift it.</summary>
    private async Task RefreshAveragesAsync(int doctorId, int hospitalId)
    {
        await using var db = await dbFactory.CreateAsync();
        await db.Doctors.Where(d => d.Id == doctorId).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.AvgRating, d => db.Ratings.Where(r => r.DoctorId == d.Id).Average(r => (double)r.DoctorStars))
            .SetProperty(d => d.RatingCount, d => db.Ratings.Count(r => r.DoctorId == d.Id)));
        await db.Hospitals.Where(h => h.Id == hospitalId).ExecuteUpdateAsync(s => s
            .SetProperty(h => h.AvgRating, h => db.Ratings.Where(r => r.HospitalId == h.Id).Average(r => (double)r.HospitalStars))
            .SetProperty(h => h.RatingCount, h => db.Ratings.Count(r => r.HospitalId == h.Id)));
    }
}
