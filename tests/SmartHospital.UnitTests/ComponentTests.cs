using Bunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Web.Components.Shared;
using SmartHospital.Web.Services;

namespace SmartHospital.UnitTests;

public class ComponentTests : BunitContext
{
    public ComponentTests() => Services.AddSingleton(new Display(new ConfigurationBuilder().Build()));

    [Fact]
    public void An_unrated_doctor_says_so()
    {
        var cut = Render<RatingBadge>(p => p.Add(x => x.Count, 0));

        Assert.Contains("Not yet rated", cut.Markup);
    }

    [Fact]
    public void A_rating_shows_its_average_and_count()
    {
        var cut = Render<RatingBadge>(p => p.Add(x => x.Value, 4.2).Add(x => x.Count, 12));

        Assert.Contains("4.2", cut.Markup);
        Assert.Contains("(12)", cut.Markup);
    }

    [Fact]
    public void Model_written_text_is_never_treated_as_html()
    {
        var cut = Render<DigestView>(p => p.Add(x => x.Markdown,
            "## Headline\n- **Waits** rose <script>alert(1)</script>\n<img src=x onerror=alert(1)>"));

        Assert.Empty(cut.FindAll("script"));
        Assert.Empty(cut.FindAll("img"));
        Assert.Equal("Waits", cut.Find("strong").TextContent);
        Assert.Equal("Headline", cut.Find("h3").TextContent);
    }
}
