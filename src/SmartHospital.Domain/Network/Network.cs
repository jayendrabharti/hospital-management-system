using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Domain.Network;

public class Hospital : Entity
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? Description { get; set; }
    public string TimeZoneId { get; set; } = "UTC";
    public HospitalStatus Status { get; set; } = HospitalStatus.Pending;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public double AvgRating { get; set; }
    public int RatingCount { get; set; }

    public List<Department> Departments { get; set; } = [];
    public List<DoctorAffiliation> Affiliations { get; set; } = [];
}

public class Department : Entity
{
    public int HospitalId { get; set; }
    public Hospital Hospital { get; set; } = null!;
    public string Name { get; set; } = "";
    public string Specialty { get; set; } = "";
}

/// <summary>One record per real person; a doctor practises at several hospitals through affiliations.</summary>
public class Doctor : Entity
{
    public string? UserId { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Specialization { get; set; } = "";
    public string Qualifications { get; set; } = "";
    public int YearsExperience { get; set; }
    public string? Bio { get; set; }
    public double AvgRating { get; set; }
    public int RatingCount { get; set; }

    public List<DoctorAffiliation> Affiliations { get; set; } = [];
}

public class DoctorAffiliation : Entity
{
    public int DoctorId { get; set; }
    public Doctor Doctor { get; set; } = null!;
    public int HospitalId { get; set; }
    public Hospital Hospital { get; set; } = null!;
    public int DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public int SlotMinutes { get; set; } = 20;
    public int SlotCapacity { get; set; } = 1;
    public decimal ConsultationFee { get; set; }
    public bool IsActive { get; set; } = true;

    public List<ScheduleTemplate> Templates { get; set; } = [];
    public List<ScheduleException> Exceptions { get; set; } = [];
}

public class Patient : Entity
{
    /// <summary>Null for walk-in patients registered at reception without an account.</summary>
    public string? UserId { get; set; }
    public string FullName { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public string Phone { get; set; } = "";
    public string? Email { get; set; }
    public TimeOfDayPreference PreferredTimeOfDay { get; set; } = TimeOfDayPreference.Any;
    /// <summary>The hospital whose reception registered this walk-in; null for self-registered patients.</summary>
    public int? RegisteredByHospitalId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Scopes a staff user (hospital admin, receptionist, pharmacist) to one hospital.</summary>
public class StaffMembership : Entity
{
    public string UserId { get; set; } = "";
    public int HospitalId { get; set; }
    public Hospital Hospital { get; set; } = null!;
    public string Role { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}
