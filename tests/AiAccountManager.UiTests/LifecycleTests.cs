using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 驗證視窗關閉時會走完正常的結束流程。
/// </summary>
[TestFixture]
[Category(UiTestCategory.Name)]
[NonParallelizable]
public sealed class LifecycleTests {
    [Test]
    public void CloseMainWindow_ShutsDownGracefully() {
        using PackageSession session = DesktopAppSession.Launch();

        bool exited = session.CloseAndWaitForExit(TimeSpan.FromSeconds(30));

        Assert.Multiple(() => {
            Assert.That(exited, Is.True, "關閉主視窗後程式沒有在時限內結束。");
            Assert.That(session.ExitCode, Is.Zero);
        });
    }

    [Test]
    public void SessionEnding_ExitsWithoutPromptAndStartsAgain() {
        using PackageSession session = DesktopAppSession.Launch();
        int processId = session.ProcessId;

        SessionEndingMessages.SendLogoff(processId);
        bool dialogShown = false;
        bool exited = SpinWait.SpinUntil(
            () => {
                dialogShown |= !session.HasExited && SessionEndingMessages.HasVisibleDialog(processId);
                return session.HasExited;
            },
            TimeSpan.FromSeconds(30)
        );

        Assert.Multiple(() => {
            Assert.That(exited, Is.True, "收到工作階段結束訊息後程式沒有在時限內結束。");
            Assert.That(dialogShown, Is.False);
            Assert.That(session.ExitCode, Is.Zero);
        });

        using PackageSession next = DesktopAppSession.Launch(session.DataDirectory);
        next.WaitForAnyPageTitle();
        Assert.Multiple(() => {
            Assert.That(next.CloseAndWaitForExit(TimeSpan.FromSeconds(30)), Is.True);
            Assert.That(next.ExitCode, Is.Zero);
        });
    }
}
