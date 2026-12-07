using System.Globalization;
using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class AgyUsageParserTests {
    private static readonly DateTimeOffset Retrieved = AgyTestData.Now;

    [Test]
    public void Parse_SuccessFixture_ReturnsFourWindowsWithDocumentedValues() {
        AgyUsageParser.ParseResult result = ParseFixture("usage-success.json");

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Complete));
        AgyQuotaSnapshot snapshot = result.Snapshot!;
        AgyQuotaSnapshot.Group gemini = snapshot.Groups[0];
        AgyQuotaSnapshot.Group thirdParty = snapshot.Groups[1];
        using (Assert.EnterMultipleScope()) {
            Assert.That(snapshot.RetrievedAtUtc, Is.EqualTo(Retrieved));
            Assert.That(snapshot.Groups, Has.Count.EqualTo(2));
            Assert.That(gemini.Name, Is.EqualTo("Gemini Models"));
            Assert.That(gemini.Weekly.RemainingPercent, Is.EqualTo(86));
            Assert.That(gemini.Weekly.IsFull, Is.False);
            Assert.That(
                gemini.Weekly.ResetsAtUtc,
                Is.EqualTo(new DateTimeOffset(2026, 12, 8, 14, 39, 8, TimeSpan.Zero))
            );
            Assert.That(gemini.FiveHour.RemainingPercent, Is.EqualTo(100));
            Assert.That(gemini.FiveHour.IsFull, Is.True);
            Assert.That(
                gemini.FiveHour.ResetsAtUtc,
                Is.EqualTo(new DateTimeOffset(2026, 12, 5, 20, 35, 58, TimeSpan.Zero))
            );
            Assert.That(thirdParty.Name, Is.EqualTo("Claude and GPT models"));
            Assert.That(thirdParty.Weekly.RemainingPercent, Is.EqualTo(100));
            Assert.That(thirdParty.Weekly.IsFull, Is.True);
            Assert.That(thirdParty.Weekly.ResetsAtUtc, Is.Null);
            Assert.That(thirdParty.FiveHour.RemainingPercent, Is.EqualTo(100));
            Assert.That(thirdParty.FiveHour.IsFull, Is.True);
            Assert.That(thirdParty.FiveHour.ResetsAtUtc, Is.Null);
        }
    }

    [TestCase("0.8516", 85)]
    [TestCase("0.9699", 97)]
    [TestCase("0.995", 99)]
    [TestCase("0.9999", 99)]
    [TestCase("0", 0)]
    public void Parse_NonFullFraction_RoundsAndKeepsResetTime(string fraction, int expectedPercent) {
        AgyUsageParser.ParseResult result = Parse(BuildDocument(fraction, "2026-12-08T14:39:08Z"));

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Complete));
        AgyQuotaSnapshot.Window weekly = result.Snapshot!.Groups[0].Weekly;
        using (Assert.EnterMultipleScope()) {
            Assert.That(weekly.RemainingPercent, Is.EqualTo(expectedPercent));
            Assert.That(weekly.IsFull, Is.False);
            Assert.That(
                weekly.ResetsAtUtc,
                Is.EqualTo(new DateTimeOffset(2026, 12, 8, 14, 39, 8, TimeSpan.Zero))
            );
        }
    }

    [TestCase("1")]
    [TestCase("1.0")]
    public void Parse_FullFraction_IsFullWithHundredPercent(string fraction) {
        AgyUsageParser.ParseResult result = Parse(BuildDocument(fraction, "2026-12-08T14:39:08Z"));

        AgyQuotaSnapshot.Window weekly = result.Snapshot!.Groups[0].Weekly;
        using (Assert.EnterMultipleScope()) {
            Assert.That(weekly.RemainingPercent, Is.EqualTo(100));
            Assert.That(weekly.IsFull, Is.True);
            Assert.That(weekly.ResetsAtUtc, Is.Not.Null);
        }
    }

    [TestCase("1.0000001")]
    [TestCase("1.5")]
    [TestCase("-0.1")]
    [TestCase("\"0.5\"")]
    [TestCase("\"NaN\"")]
    [TestCase("null")]
    public void Parse_InvalidFraction_ReturnsIncomplete(string fraction) {
        AgyUsageParser.ParseResult result = Parse(BuildDocument(fraction, "2026-12-08T14:39:08Z"));

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Incomplete));
        Assert.That(result.Snapshot, Is.Null);
    }

    [TestCase("usage-missing-weekly.json")]
    [TestCase("usage-fraction-out-of-range.json")]
    [TestCase("usage-fraction-string.json")]
    [TestCase("usage-no-groups.json")]
    [TestCase("usage-duplicate-group.json")]
    public void Parse_IncompleteFixtures_ReturnIncomplete(string fixture) {
        AgyUsageParser.ParseResult result = ParseFixture(fixture);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Incomplete));
        Assert.That(result.Snapshot, Is.Null);
    }

    [Test]
    public void Parse_StatusNotSuccess_ReturnsCliReportedFailure() {
        AgyUsageParser.ParseResult result = ParseFixture("usage-status-failed.json");

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.CliReportedFailure));
        Assert.That(result.Snapshot, Is.Null);
    }

    [Test]
    public void Parse_BelowFullWithoutValidReset_KeepsNullResetAndPercent() {
        AgyUsageParser.ParseResult result = ParseFixture("usage-below-full-no-reset.json");

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Complete));
        AgyQuotaSnapshot.Group group = result.Snapshot!.Groups[0];
        using (Assert.EnterMultipleScope()) {
            Assert.That(group.Weekly.RemainingPercent, Is.EqualTo(42));
            Assert.That(group.Weekly.IsFull, Is.False);
            Assert.That(group.Weekly.ResetsAtUtc, Is.Null);
            Assert.That(group.FiveHour.RemainingPercent, Is.EqualTo(90));
            Assert.That(group.FiveHour.ResetsAtUtc, Is.Null);
        }
    }

    [TestCase("\"not-a-time\"")]
    [TestCase("\"\"")]
    [TestCase("null")]
    [TestCase("123")]
    [TestCase("\"1970-01-01T00:00:00Z\"")]
    [TestCase("\"1969-12-31T23:59:59Z\"")]
    public void Parse_UnusableResetTime_ResetsAtIsNullAndStillComplete(string resetLiteral) {
        string json = """
            {"status":"SUCCESS","command":{"data":{"groups":[{"name":"G","buckets":[
              {"window":"weekly","remaining_fraction":0.5,"reset_time":__RESET__},
              {"window":"5h","remaining_fraction":0.5,"reset_time":"2026-12-05T20:35:58Z"}]}]}}}
            """.Replace("__RESET__", resetLiteral);

        AgyUsageParser.ParseResult result = Parse(json);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Complete));
        Assert.That(result.Snapshot!.Groups[0].Weekly.ResetsAtUtc, Is.Null);
    }

    [Test]
    public void Parse_ResetTimeWithOffset_NormalizesToUtc() {
        AgyUsageParser.ParseResult result = Parse(BuildDocument("0.5", "2026-12-08T22:39:08+08:00"));

        DateTimeOffset reset = result.Snapshot!.Groups[0].Weekly.ResetsAtUtc!.Value;
        using (Assert.EnterMultipleScope()) {
            Assert.That(reset, Is.EqualTo(new DateTimeOffset(2026, 12, 8, 14, 39, 8, TimeSpan.Zero)));
            Assert.That(reset.Offset, Is.EqualTo(TimeSpan.Zero));
        }
    }

    [Test]
    public void Parse_UnknownWindowBucket_IsIgnored() {
        string json = """
            {"status":"SUCCESS","command":{"data":{"groups":[{"name":"G","buckets":[
              {"window":"monthly","remaining_fraction":0.1,"reset_time":"2026-12-30T00:00:00Z"},
              {"window":"weekly","remaining_fraction":0.5,"reset_time":"2026-12-08T14:39:08Z"},
              {"window":"5h","remaining_fraction":0.25,"reset_time":"2026-12-05T20:35:58Z"}]}]}}}
            """;

        AgyUsageParser.ParseResult result = Parse(json);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Complete));
        Assert.That(result.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(50));
        Assert.That(result.Snapshot.Groups[0].FiveHour.RemainingPercent, Is.EqualTo(25));
    }

    [Test]
    public void Parse_DuplicateBucketWindow_ReturnsIncomplete() {
        string json = """
            {"status":"SUCCESS","command":{"data":{"groups":[{"name":"G","buckets":[
              {"window":"weekly","remaining_fraction":0.5},
              {"window":"weekly","remaining_fraction":0.6},
              {"window":"5h","remaining_fraction":0.25}]}]}}}
            """;

        AgyUsageParser.ParseResult result = Parse(json);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Incomplete));
    }

    [TestCase(8, AgyUsageParser.ParseOutcome.Complete)]
    [TestCase(9, AgyUsageParser.ParseOutcome.Incomplete)]
    public void Parse_GroupCount_EnforcesUpperBound(int count, AgyUsageParser.ParseOutcome expected) {
        IEnumerable<string> groups = Enumerable.Range(1, count).Select(index => """
            {"name":"G__INDEX__","buckets":[
              {"window":"weekly","remaining_fraction":0.5},{"window":"5h","remaining_fraction":0.5}]}
            """.Replace("__INDEX__", index.ToString(CultureInfo.InvariantCulture)));
        string json = """{"status":"SUCCESS","command":{"data":{"groups":[__GROUPS__]}}}"""
            .Replace("__GROUPS__", string.Join(",", groups));

        AgyUsageParser.ParseResult result = Parse(json);

        Assert.That(result.Outcome, Is.EqualTo(expected));
    }

    [TestCase("""{"status":"SUCCESS"}""")]
    [TestCase("""{"status":"SUCCESS","command":{"data":{}}}""")]
    [TestCase("""{"status":"SUCCESS","command":{"data":{"groups":{}}}}""")]
    [TestCase("""{"status":"SUCCESS","command":{"data":{"groups":[{"name":" ","buckets":[]}]}}}""")]
    [TestCase("""[]""")]
    [TestCase("\"text\"")]
    public void Parse_UnexpectedShape_ReturnsIncomplete(string json) {
        AgyUsageParser.ParseResult result = Parse(json);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Incomplete));
    }

    [Test]
    public void Parse_MissingStatus_StillParsesGroups() {
        string json = BuildDocument("0.5", "2026-12-08T14:39:08Z").Replace("\"status\":\"SUCCESS\",", "");

        AgyUsageParser.ParseResult result = Parse(json);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageParser.ParseOutcome.Complete));
    }

    private static AgyUsageParser.ParseResult ParseFixture(string name) {
        return Parse(AgyTestData.ReadFixture(name));
    }

    private static AgyUsageParser.ParseResult Parse(string json) {
        using JsonDocument document = JsonDocument.Parse(json);
        return AgyUsageParser.Parse(document.RootElement, Retrieved);
    }

    private static string BuildDocument(string weeklyFractionLiteral, string weeklyReset) {
        return """
            {"status":"SUCCESS","command":{"data":{"groups":[{"name":"Gemini Models","buckets":[
              {"window":"weekly","remaining_fraction":__FRACTION__,"reset_time":"__RESET__"},
              {"window":"5h","remaining_fraction":0.5,"reset_time":"2026-12-05T20:35:58Z"}]}]}}}
            """.Replace("__FRACTION__", weeklyFractionLiteral).Replace("__RESET__", weeklyReset);
    }
}
