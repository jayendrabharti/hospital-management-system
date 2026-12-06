using SmartHospital.Domain.Common;

namespace SmartHospital.Infrastructure.Seeding;

public static class DemoAccounts
{
    public const string DefaultPassword = "Demo!Pass123";
    public const string Platform = "platform@demo.local";
    public const string HospitalAdmin = "admin@demo.local";
    public const string Receptionist = "reception@demo.local";
    public const string Pharmacist = "pharmacy@demo.local";
    public const string Doctor = "doctor@demo.local";
    public const string Patient = "patient@demo.local";

    public static readonly (string Email, string Role)[] All =
    [
        (Platform, Roles.PlatformAdmin), (HospitalAdmin, Roles.HospitalAdmin), (Receptionist, Roles.Receptionist),
        (Pharmacist, Roles.Pharmacist), (Doctor, Roles.Doctor), (Patient, Roles.Patient),
    ];
}

/// <summary>All names, places and figures here are invented for demonstration.</summary>
internal static class DemoData
{
    /// <param name="MeanDelay">Typical minutes a session runs late; drives wait-time differences.</param>
    public sealed record HospitalSeed(
        string Name, string City, string Address, string Phone, string Description, double MeanDelay, double Quality);

    public static readonly HospitalSeed[] Hospitals =
    [
        new("Riverside General Hospital", "Riverton", "12 Embankment Road", "555-0101",
            "Multi-speciality general hospital with a busy dermatology unit.", 9, 4.4),
        new("Lakeview Medical Centre", "Riverton", "48 Lakeshore Avenue", "555-0142",
            "Community medical centre focused on family and bone health.", 16, 4.0),
        new("Hillcrest Care Hospital", "Brookfield", "3 Hillcrest Drive", "555-0187",
            "Specialist care with short clinic queues.", 5, 4.6),
        new("Meadowbrook Clinic", "Brookfield", "220 Meadow Lane", "555-0119",
            "Neighbourhood clinic with affordable consultations.", 22, 3.7),
    ];

    public static readonly (string Name, string Specialty, double Popularity, decimal BaseFee)[] Departments =
    [
        ("General Medicine", "General Medicine", 1.20, 30),
        ("Dermatology", "Dermatology", 1.10, 45),
        ("Orthopaedics", "Orthopaedics", 1.00, 55),
        ("Paediatrics", "Paediatrics", 1.05, 40),
        ("Cardiology", "Cardiology", 0.80, 70),
        ("ENT", "ENT", 0.85, 40),
    ];

    public static readonly (string Name, string Generic, ItemCategory Category, string Unit, string Strength)[] Items =
    [
        ("Mupirocin ointment", "Mupirocin", ItemCategory.Ointment, "tube", "2%"),
        ("Hydrocortisone ointment", "Hydrocortisone", ItemCategory.Ointment, "tube", "1%"),
        ("Betamethasone ointment", "Betamethasone", ItemCategory.Ointment, "tube", "0.05%"),
        ("Clotrimazole cream", "Clotrimazole", ItemCategory.Ointment, "tube", "1%"),
        ("Silver sulfadiazine cream", "Silver sulfadiazine", ItemCategory.Ointment, "tube", "1%"),
        ("Diclofenac gel", "Diclofenac", ItemCategory.Ointment, "tube", "1%"),
        ("Zinc oxide ointment", "Zinc oxide", ItemCategory.Ointment, "tube", "15%"),
        ("Fusidic acid ointment", "Fusidic acid", ItemCategory.Ointment, "tube", "2%"),
        ("Paracetamol tablets", "Paracetamol", ItemCategory.Tablet, "strip", "500 mg"),
        ("Amoxicillin syrup", "Amoxicillin", ItemCategory.Syrup, "bottle", "250 mg/5 ml"),
        ("Lidocaine injection", "Lidocaine", ItemCategory.Injection, "vial", "2%"),
        ("Sterile gauze", "Gauze", ItemCategory.Consumable, "pack", "10 cm"),
    ];

    /// <summary>Department, item, and the average units one visit uses.</summary>
    public static readonly (string Department, string Item, double UsePerVisit)[] Usage =
    [
        ("General Medicine", "Paracetamol tablets", 0.70),
        ("General Medicine", "Mupirocin ointment", 0.12),
        ("General Medicine", "Sterile gauze", 0.20),
        ("Dermatology", "Mupirocin ointment", 0.35),
        ("Dermatology", "Hydrocortisone ointment", 0.45),
        ("Dermatology", "Betamethasone ointment", 0.25),
        ("Dermatology", "Clotrimazole cream", 0.30),
        ("Orthopaedics", "Diclofenac gel", 0.50),
        ("Orthopaedics", "Sterile gauze", 0.45),
        ("Orthopaedics", "Lidocaine injection", 0.20),
        ("Paediatrics", "Zinc oxide ointment", 0.30),
        ("Paediatrics", "Amoxicillin syrup", 0.25),
        ("Paediatrics", "Silver sulfadiazine cream", 0.08),
        ("Cardiology", "Sterile gauze", 0.12),
        ("ENT", "Fusidic acid ointment", 0.28),
        ("ENT", "Amoxicillin syrup", 0.18),
    ];

    public static readonly string[] PraiseComments =
    [
        "Explained everything clearly and did not rush.",
        "Short wait and a very helpful consultation.",
        "Friendly staff and a well organised clinic.",
        "The doctor listened carefully.",
        "Booking was easy and the visit started on time.",
    ];

    public static readonly string[] MixedComments =
    [
        "Good consultation but the waiting area was crowded.",
        "Had to wait longer than expected.",
        "Fine overall, though the visit felt short.",
        "The session started late.",
    ];
}
