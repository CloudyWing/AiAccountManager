using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using NUnit.Framework;
using CloudyWing.AiAccountManager.Desktop.Components.Claude;

namespace CloudyWing.AiAccountManager.Components.Tests.Claude;

[TestFixture]
public sealed class ClaudeAddAccountDialogTests : ComponentTestBase {
    [Test]
    public void AwaitingSignIn_RendersCancelBeforeComplete() {
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.AwaitingSignIn));

        provider.WaitForAssertion(() => {
            string[] labels = provider.FindAll(".aam-dialog-actions button")
                .Select(button => button.TextContent.Trim())
                .ToArray();
            Assert.Multiple(() => {
                Assert.That(labels, Is.EqualTo(new[] { "取消", "完成並保存" }));
                Assert.That(provider.Markup, Does.Contain("新增 Claude 帳號"));
                Assert.That(provider.Markup, Does.Contain("請在 Claude Desktop 登入要加入的帳號，完成後按「完成並保存」。"));
                Assert.That(provider.FindAll(".mud-progress-linear"), Is.Not.Empty);
            });
        });
    }

    [Test]
    public void ConfirmRelogin_ShowsWarningAndClearButton() {
        int confirmCount = 0;
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.ConfirmRelogin)
            .Add(p => p.ConfirmMessage, "a***@example.test 尚未保存或登入已失效，清除後要重新登入這個帳號。")
            .Add(p => p.OnConfirmRelogin, () => confirmCount++));

        provider.WaitForAssertion(() => provider.FindButton("清除並繼續"));
        IRenderedComponent<MudButton> clearButton = provider.FindComponents<MudButton>()
            .Single(button => button.Markup.Contains("清除並繼續"));
        provider.FindButton("清除並繼續").Click();

        Assert.Multiple(() => {
            Assert.That(clearButton.Instance.Color, Is.EqualTo(Color.Error));
            Assert.That(clearButton.Instance.Variant, Is.EqualTo(Variant.Text));
            Assert.That(provider.Markup, Does.Contain("尚未保存或登入已失效，清除後要重新登入這個帳號。"));
            Assert.That(provider.FindAll(".mud-alert-outlined-warning"), Is.Not.Empty);
            Assert.That(provider.FindAll(".mud-progress-linear"), Is.Empty);
            Assert.That(confirmCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void ConfirmRelogin_CancelButtonHasNoColor() {
        int cancelCount = 0;
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.ConfirmRelogin)
            .Add(p => p.OnCancel, () => cancelCount++));

        provider.WaitForAssertion(() => provider.FindButton("取消"));
        IRenderedComponent<MudButton> cancelButton = provider.FindComponents<MudButton>()
            .Single(button => button.Markup.Contains("取消"));
        provider.FindButton("取消").Click();

        Assert.Multiple(() => {
            Assert.That(cancelButton.Instance.Color, Is.EqualTo(Color.Default));
            Assert.That(cancelButton.Instance.Variant, Is.EqualTo(Variant.Text));
            Assert.That(cancelCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void Cancelling_ShowsProgressOnlyOnCancelAndDisablesBothButtons() {
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.AwaitingSignIn)
            .Add(p => p.IsSubmitting, true)
            .Add(p => p.IsCancelling, true));

        provider.WaitForAssertion(() => Assert.Multiple(() => {
            Assert.That(provider.FindButton("正在取消…").IsDisabled(), Is.True);
            Assert.That(provider.FindButton("完成並保存").IsDisabled(), Is.True);
            Assert.That(provider.Markup, Does.Not.Contain("正在保存…"));
        }));
    }

    [Test]
    public void Completing_ShowsProgressOnlyOnCompleteAndDisablesBothButtons() {
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.AwaitingSignIn)
            .Add(p => p.IsSubmitting, true)
            .Add(p => p.IsCompleting, true));

        provider.WaitForAssertion(() => Assert.Multiple(() => {
            Assert.That(provider.FindButton("正在保存…").IsDisabled(), Is.True);
            Assert.That(provider.FindButton("取消").IsDisabled(), Is.True);
            Assert.That(provider.Markup, Does.Not.Contain("正在取消…"));
        }));
    }

    [Test]
    public void Submitting_WithoutAction_KeepsDefaultLabelsAndDisablesBothButtons() {
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.AwaitingSignIn)
            .Add(p => p.IsSubmitting, true));

        provider.WaitForAssertion(() => Assert.Multiple(() => {
            Assert.That(provider.FindButton("取消").IsDisabled(), Is.True);
            Assert.That(provider.FindButton("完成並保存").IsDisabled(), Is.True);
            Assert.That(provider.Markup, Does.Not.Contain("正在取消…"));
            Assert.That(provider.Markup, Does.Not.Contain("正在保存…"));
        }));
    }

    [Test]
    public void EscapeKey_DoesNotClose() {
        int cancelCount = 0;
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.AwaitingSignIn)
            .Add(p => p.OnCancel, () => cancelCount++));

        provider.WaitForAssertion(() => provider.Find("[role='dialog']"));
        IElement dialog = provider.Find("[role='dialog']");

        // CloseOnEscapeKey 為 false 時 MudBlazor 不會掛上 keydown 處理常式，Escape 沒有任何作用。
        Assert.Throws<MissingEventHandlerException>(() => dialog.KeyDown(new KeyboardEventArgs { Key = "Escape" }));

        Assert.Multiple(() => {
            Assert.That(provider.Markup, Does.Contain("新增 Claude 帳號"));
            Assert.That(provider.FindAll("[role='dialog']"), Is.Not.Empty);
            Assert.That(cancelCount, Is.Zero);
        });
    }

    [Test]
    public void Interrupted_AllowsCancelAndDisablesComplete() {
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.Interrupted)
            .Add(p => p.StatusMessage, "取消沒有完成，請再按一次「取消」。")
            .Add(p => p.StatusSeverity, Severity.Error));

        provider.WaitForAssertion(() => Assert.Multiple(() => {
            Assert.That(provider.Markup, Does.Contain("新增帳號沒有完成。按「取消」還原 Claude Desktop 的登入資料。"));
            Assert.That(provider.Markup, Does.Contain("取消沒有完成，請再按一次「取消」。"));
            Assert.That(provider.FindButton("取消").IsDisabled(), Is.False);
            Assert.That(provider.FindButton("完成並保存").IsDisabled(), Is.True);
        }));
    }

    [Test]
    public void Working_ShowsProgressMessageAndDisablesBothButtons() {
        IRenderedComponent<MudDialogProvider> provider = RenderDialogProvider();
        Context.Render<ClaudeAddAccountDialog>(parameters => parameters
            .Add(p => p.Visible, true)
            .Add(p => p.Mode, ClaudeAddAccountDialog.DialogMode.Working)
            .Add(p => p.ProgressMessage, "正在關閉 Claude Desktop 並清除登入資料。"));

        provider.WaitForAssertion(() => Assert.Multiple(() => {
            Assert.That(provider.Markup, Does.Contain("正在關閉 Claude Desktop 並清除登入資料。"));
            Assert.That(provider.FindButton("取消").IsDisabled(), Is.True);
            Assert.That(provider.FindButton("完成並保存").IsDisabled(), Is.True);
            Assert.That(provider.FindAll(".mud-progress-linear"), Is.Not.Empty);
        }));
    }
}
