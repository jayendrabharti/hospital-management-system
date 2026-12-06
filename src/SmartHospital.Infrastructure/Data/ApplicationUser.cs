using Microsoft.AspNetCore.Identity;

namespace SmartHospital.Infrastructure.Data;

public class ApplicationUser : IdentityUser
{
    [PersonalData]
    public string FullName { get; set; } = "";
}
