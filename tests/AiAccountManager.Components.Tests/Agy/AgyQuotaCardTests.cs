using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Desktop.Components.Agy;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Agy;

[TestFixture]
public sealed class AgyQuotaCardTests : ComponentTestBase {
    private static readonly DateTimeOffset GeminiWeeklyReset = new(2026, 12, 8, 14, 39, 8, TimeSpan.Zero);
    private static readonly DateTimeOffset GeminiFiveHourReset = new(2026, 12, 5, 20, 35, 58, TimeSpan.Zero);

    [Test]
    public void Render_DocumentedSample_ShowsTwoGroupsAndFourQuotaBars() {
        IRenderedComponent<AgyQuotaCard> cut = RenderCard(CreateSampleSnapshot());

        IReadOnlyList<IElement> bars = cut.FindAll(".quota-bar");
        Assert.Multiple(() => {
            Assert.That(cut.Find("[data-provider='agy']"), Is.Not.Null);
            Assert.That(cut.Markup, Does.Contain("Gemini Models"));
            Assert.That(cut.Markup, Does.Contain("Claude and GPT models"));
            Assert.That(bars, Has.Count.EqualTo(4));
        });
    }

    [Test]
    public void Render_DocumentedSample_ShowsFiveHourAndWeeklyWindowInEachGroup() {
        IRenderedComponent<AgyQuotaCard> cut = RenderCard(CreateSampleSnapshot());

        IReadOnlyList<IElement> groups = cut.FindAll(".agy-quota-group");
        Assert.That(groups, Has.Count.EqualTo(2));
        using (Assert.EnterMultipleScope()) {
            foreach (IElement group in groups) {
                Assert.That(
                    group.QuerySelectorAll(".quota-bar").Select(bar => bar.GetAttribute("aria-label")!.Split('，')[0]),
                    Is.EqualTo(new[] { "5 小時", "每週" }),
                    group.GetAttribute("aria-label")
                );
            }
        }
    }

    [Test]
    public void Render_DocumentedSample_ShowsResetOnlyForNonFullWindow() {
        IRenderedComponent<AgyQuotaCard> cut = RenderCard(CreateSampleSnapshot());

        IElement geminiWeekly = cut.FindAll(".quota-bar").Single(bar => bar.GetAttribute("aria-label")!.Contains("86%"));
        string expectedReset = GeminiWeeklyReset.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
        IReadOnlyList<IElement> fullBars = cut.FindAll(".quota-bar")
            .Where(bar => bar.GetAttribute("aria-label")!.Contains("100%"))
            .ToArray();
        Assert.Multiple(() => {
            Assert.That(geminiWeekly.TextContent, Does.Contain($"重設：{expectedReset}"));
            Assert.That(geminiWeekly.TextContent, Does.Not.Contain("額度充足"));
            Assert.That(fullBars, Has.Count.EqualTo(3));
            Assert.That(fullBars.All(bar => bar.TextContent.Contains("額度充足")), Is.True);
            Assert.That(fullBars.Any(bar => bar.TextContent.Contains("重設：")), Is.False);
            Assert.That(cut.Markup, Does.Not.Contain("1970"));
            Assert.That(cut.Markup, Does.Not.Contain("重設：額度充足"));
        });
    }

    [Test]
    public void Render_BelowFullWithoutResetTime_ShowsUnknownResetInsteadOfSufficientOrEpoch() {
        AgyQuotaSnapshot snapshot = new(
            DateTimeOffset.UtcNow,
            [
                new AgyQuotaSnapshot.Group(
                    "Gemini Models",
                    new AgyQuotaSnapshot.Window(90, false, null),
                    new AgyQuotaSnapshot.Window(42, false, null)
                )
            ]
        );

        IRenderedComponent<AgyQuotaCard> cut = RenderCard(snapshot);

        Assert.Multiple(() => {
            Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(2));
            Assert.That(cut.Markup, Does.Contain("重設：未知"));
            Assert.That(cut.Markup, Does.Not.Contain("額度充足"));
            Assert.That(cut.Markup, Does.Not.Contain("1970"));
        });
    }

    [Test]
    public void Render_UsesNeutralProviderNameInsteadOfOtherProviders() {
        IRenderedComponent<AgyQuotaCard> cut = RenderCard(CreateSampleSnapshot());

        Assert.Multiple(() => {
            Assert.That(cut.Markup, Does.Contain("Antigravity"));
            Assert.That(cut.Markup, Does.Not.Contain("已對應已保存帳號"));
            Assert.That(cut.Markup, Does.Not.Contain("Codex"));
        });
    }

    private IRenderedComponent<AgyQuotaCard> RenderCard(AgyQuotaSnapshot snapshot) {
        return Context.Render<AgyQuotaCard>(parameters => parameters.Add(p => p.Snapshot, snapshot));
    }

    internal static AgyQuotaSnapshot CreateSampleSnapshot() {
        return new AgyQuotaSnapshot(
            DateTimeOffset.UtcNow,
            [
                new AgyQuotaSnapshot.Group(
                    "Gemini Models",
                    new AgyQuotaSnapshot.Window(100, true, GeminiFiveHourReset),
                    new AgyQuotaSnapshot.Window(86, false, GeminiWeeklyReset)
                ),
                new AgyQuotaSnapshot.Group(
                    "Claude and GPT models",
                    new AgyQuotaSnapshot.Window(100, true, null),
                    new AgyQuotaSnapshot.Window(100, true, null)
                )
            ]
        );
    }
}
