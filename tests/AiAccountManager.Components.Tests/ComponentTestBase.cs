using AngleSharp.Dom;
using Bunit;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests;

/// <summary>
/// 以套件的 bUnit 基底為每個測試建立獨立環境，並提供本 App 專屬的斷言。
/// </summary>
public abstract class ComponentTestBase : DesktopKit.Testing.Components.ComponentTestBase {
    /// <summary>
    /// 建立目前測試的 bUnit 環境。
    /// </summary>
    [SetUp]
    public void SetUpBunit() => SetUpContext();

    /// <summary>
    /// 釋放目前測試的 bUnit 環境。
    /// </summary>
    [TearDown]
    public async Task TearDownBunitAsync() => await TearDownContextAsync();

    protected static void AssertTitleInTitleSlot(IRenderedComponent<MudDialogProvider> provider, string expectedTitle) {
        string? titleId = provider.Find("[role='dialog']").GetAttribute("aria-labelledby");
        Assert.That(titleId, Is.Not.Null.And.Not.Empty);
        IElement title = provider.Find($"[id='{titleId}']");
        IElement content = provider.Find(".aam-dialog-content");

        Assert.Multiple(() => {
            Assert.That(title.TextContent.Trim(), Is.EqualTo(expectedTitle));
            Assert.That(title.ClassList, Does.Contain("aam-dialog-title"));
            Assert.That(title.QuerySelectorAll("h6"), Has.Count.EqualTo(1));
            Assert.That(content.QuerySelectorAll("h6"), Is.Empty);
            Assert.That(content.TextContent, Does.Not.Contain(expectedTitle));
        });
    }
}
