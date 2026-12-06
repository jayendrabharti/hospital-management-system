using FluentValidation;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Network;

public class HospitalProfile
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? Description { get; set; }
    public string TimeZoneId { get; set; } = "UTC";
}

public class RegisterHospitalRequest
{
    public HospitalProfile Hospital { get; set; } = new();
    public string AdminName { get; set; } = "";
    public string AdminEmail { get; set; } = "";
    public string Password { get; set; } = "";
}

public class DepartmentInput
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Specialty { get; set; } = "";
}

public class StaffInput
{
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = Roles.Receptionist;
}

public class AffiliationSettings
{
    public int DepartmentId { get; set; }
    public int SlotMinutes { get; set; } = 20;
    public int SlotCapacity { get; set; } = 1;
    public decimal ConsultationFee { get; set; }
}

public class AddDoctorRequest
{
    public string Email { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Specialization { get; set; } = "";
    public string Qualifications { get; set; } = "";
    public int YearsExperience { get; set; }
    public string? Bio { get; set; }
    public AffiliationSettings Settings { get; set; } = new();
}

public class HospitalProfileValidator : AbstractValidator<HospitalProfile>
{
    public HospitalProfileValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(250);
        RuleFor(x => x.City).NotEmpty().MaximumLength(80);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.TimeZoneId).Must(id => TimeZoneInfo.TryFindSystemTimeZoneById(id ?? "", out _))
            .WithMessage("Choose a valid time zone.");
    }
}

public class RegisterHospitalValidator : AbstractValidator<RegisterHospitalRequest>
{
    public RegisterHospitalValidator()
    {
        RuleFor(x => x.Hospital).SetValidator(new HospitalProfileValidator());
        RuleFor(x => x.AdminName).NotEmpty().MaximumLength(120).WithName("Administrator name");
        RuleFor(x => x.AdminEmail).NotEmpty().EmailAddress().MaximumLength(200).WithName("Administrator email");
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8);
    }
}

public class DepartmentValidator : AbstractValidator<DepartmentInput>
{
    public DepartmentValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Specialty).NotEmpty().MaximumLength(100);
    }
}

public class StaffValidator : AbstractValidator<StaffInput>
{
    public StaffValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(200);
        RuleFor(x => x.Role).Must(r => Roles.HospitalStaff.Contains(r)).WithMessage("Choose a staff role.");
    }
}

public class AffiliationSettingsValidator : AbstractValidator<AffiliationSettings>
{
    public AffiliationSettingsValidator()
    {
        RuleFor(x => x.DepartmentId).GreaterThan(0).WithMessage("Choose a department.");
        RuleFor(x => x.SlotMinutes).InclusiveBetween(5, 120).WithName("Slot length");
        RuleFor(x => x.SlotCapacity).InclusiveBetween(1, 20).WithName("Patients per slot");
        RuleFor(x => x.ConsultationFee).InclusiveBetween(0, 1_000_000).WithName("Consultation fee");
    }
}

public class AddDoctorValidator : AbstractValidator<AddDoctorRequest>
{
    public AddDoctorValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(200);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Specialization).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Qualifications).MaximumLength(200);
        RuleFor(x => x.YearsExperience).InclusiveBetween(0, 70);
        RuleFor(x => x.Bio).MaximumLength(1500);
        RuleFor(x => x.Settings).SetValidator(new AffiliationSettingsValidator());
    }
}
