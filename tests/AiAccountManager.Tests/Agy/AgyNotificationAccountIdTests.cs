using CloudyWing.AiAccountManager.Application.Agy;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class AgyNotificationAccountIdTests {
    [Test]
    public void ForGroup_SameName_ReturnsSameId() {
        Guid first = AgyNotificationAccountId.ForGroup("Gemini Models");
        Guid second = AgyNotificationAccountId.ForGroup("Gemini Models");

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void ForGroup_DifferentNames_ReturnDifferentIds() {
        Guid gemini = AgyNotificationAccountId.ForGroup("Gemini Models");
        Guid claudeAndGpt = AgyNotificationAccountId.ForGroup("Claude and GPT models");

        Assert.That(claudeAndGpt, Is.Not.EqualTo(gemini));
    }

    [TestCase("Gemini Models")]
    [TestCase("Claude and GPT models")]
    [TestCase("")]
    [TestCase("組別 A")]
    public void ForGroup_AnyName_ReturnsNonEmptyId(string name) {
        Guid id = AgyNotificationAccountId.ForGroup(name);

        Assert.That(id, Is.Not.EqualTo(Guid.Empty));
    }

    [Test]
    public void ForGroup_NameDiffersOnlyByCase_ReturnsDifferentIds() {
        Guid lower = AgyNotificationAccountId.ForGroup("gemini models");
        Guid original = AgyNotificationAccountId.ForGroup("Gemini Models");

        Assert.That(lower, Is.Not.EqualTo(original));
    }

    [Test]
    public void ForGroup_NullName_ThrowsArgumentNullException() {
        Assert.Throws<ArgumentNullException>(() => AgyNotificationAccountId.ForGroup(null!));
    }
}
