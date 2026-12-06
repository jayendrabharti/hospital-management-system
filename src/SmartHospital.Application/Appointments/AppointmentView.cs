using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Appointments;

public sealed record AppointmentView(
    int Id,
    int PatientId, string PatientName, string PatientPhone, string? PatientUserId,
    int DoctorId, string DoctorName, string? DoctorUserId, string Specialization,
    int HospitalId, string HospitalName, string City, string TimeZoneId,
    int DepartmentId, string DepartmentName,
    int AffiliationId, decimal Fee,
    DateTime StartUtc, DateTime EndUtc, AppointmentStatus Status, AppointmentSource Source,
    string? Reason, bool NeedsReschedule, bool HasRating,
    DateTime? CheckedInAtUtc, DateTime? StartedAtUtc, DateTime? CompletedAtUtc)
{
    public DateTime LocalStart => HospitalTime.ToLocal(StartUtc, TimeZoneId);
    public DateTime LocalEnd => HospitalTime.ToLocal(EndUtc, TimeZoneId);
    public TimeSpan? WaitTime => AppointmentRules.WaitTime(StartUtc, CheckedInAtUtc, StartedAtUtc);
}

public static class AppointmentProjections
{
    public static IQueryable<AppointmentView> ToView(this IQueryable<Appointment> query) =>
        query.Select(a => new AppointmentView(
            a.Id,
            a.PatientId, a.Patient.FullName, a.Patient.Phone, a.Patient.UserId,
            a.Affiliation.DoctorId, a.Affiliation.Doctor.FullName, a.Affiliation.Doctor.UserId,
            a.Affiliation.Doctor.Specialization,
            a.Affiliation.HospitalId, a.Affiliation.Hospital.Name, a.Affiliation.Hospital.City,
            a.Affiliation.Hospital.TimeZoneId,
            a.Affiliation.DepartmentId, a.Affiliation.Department.Name,
            a.AffiliationId, a.Affiliation.ConsultationFee,
            a.StartUtc, a.EndUtc, a.Status, a.Source,
            a.Reason, a.NeedsReschedule, a.Rating != null,
            a.CheckedInAtUtc, a.StartedAtUtc, a.CompletedAtUtc));
}
