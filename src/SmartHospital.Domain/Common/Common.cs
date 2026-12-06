namespace SmartHospital.Domain.Common;

public abstract class Entity
{
    public int Id { get; set; }
}

/// <summary>A business rule was broken. The message is safe to show to users.</summary>
public class DomainException(string message) : Exception(message);

public static class Roles
{
    public const string PlatformAdmin = "PlatformAdmin";
    public const string HospitalAdmin = "HospitalAdmin";
    public const string Doctor = "Doctor";
    public const string Receptionist = "Receptionist";
    public const string Pharmacist = "Pharmacist";
    public const string Patient = "Patient";

    public static readonly string[] All = [PlatformAdmin, HospitalAdmin, Doctor, Receptionist, Pharmacist, Patient];

    /// <summary>Roles that a hospital admin hands out through a staff membership.</summary>
    public static readonly string[] HospitalStaff = [HospitalAdmin, Receptionist, Pharmacist];
}
