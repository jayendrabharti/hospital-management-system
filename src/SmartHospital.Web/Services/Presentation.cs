using System.Globalization;
using MudBlazor;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;

namespace SmartHospital.Web.Services;

/// <summary>Consistent wording and formatting across pages.</summary>
public class Display(IConfiguration configuration)
{
    private readonly string _currency = configuration["Display:CurrencySymbol"] ?? "";

    public string Money(decimal amount) => $"{_currency}{amount:0.##}";

    public static string When(DateTime local) => local.ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture);
    public static string Day(DateOnly date) => date.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);
    public static string Time(DateTime local) => local.ToString("h:mm tt", CultureInfo.InvariantCulture);
    public static string Time(TimeOnly time) => time.ToString("h:mm tt", CultureInfo.InvariantCulture);
    public static string Minutes(double? minutes) => minutes is { } m ? $"{m:0} min" : "—";
    public static string Percent(double fraction) => $"{fraction * 100:0}%";

    /// <summary>"CheckedIn" becomes "Checked in".</summary>
    public static string Words(Enum value) => string.Concat(value.ToString()
        .Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    public static Color StatusColor(AppointmentStatus status) => status switch
    {
        AppointmentStatus.Confirmed => Color.Primary,
        AppointmentStatus.CheckedIn => Color.Warning,
        AppointmentStatus.InProgress => Color.Secondary,
        AppointmentStatus.Completed => Color.Success,
        AppointmentStatus.NoShow => Color.Error,
        _ => Color.Default,
    };

    public static Severity SeverityOf(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => Severity.Error,
        AlertSeverity.Warning => Severity.Warning,
        _ => Severity.Info,
    };
}

/// <summary>Colours carried over from the project presentation: navy, teal, blue and amber.</summary>
public static class AppTheme
{
    public const string Navy = "#10243F";
    public const string Teal = "#14857F";
    public const string Blue = "#2470B3";
    public const string Amber = "#C98A1B";

    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = Blue,
            Secondary = Teal,
            Tertiary = Amber,
            AppbarBackground = Navy,
            AppbarText = "#FFFFFF",
            Background = "#F2F6F9",
            Surface = "#FFFFFF",
            DrawerBackground = "#FFFFFF",
            TextPrimary = "#16263D",
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "10px" },
    };
}

public static class UiExtensions
{
    /// <summary>Shows the outcome of an operation and says whether it worked.</summary>
    public static bool Report(this ISnackbar snackbar, Result result, string success)
    {
        snackbar.Add(result.Succeeded ? success : result.Error!, result.Succeeded ? Severity.Success : Severity.Error);
        return result.Succeeded;
    }

    public static async Task<bool> ConfirmAsync(
        this IDialogService dialogs, string title, string message, string yes = "Confirm") =>
        await dialogs.ShowMessageBoxAsync(title, message, yesText: yes, cancelText: "Back") == true;
}
