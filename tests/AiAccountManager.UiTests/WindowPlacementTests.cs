using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FlaUI.Core.Tools;
using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 驗證主視窗的位置與大小跨次啟動保留，且畫面外的座標不會讓視窗開在看不到的地方。
/// </summary>
[TestFixture]
[Category(UiTestCategory.Name)]
[NonParallelizable]
public sealed class WindowPlacementTests {
    private string dataDirectory = "";

    [SetUp]
    public void SetUp() {
        dataDirectory = Path.Combine(Path.GetTempPath(), "AiAccountManager.UiTests", "placement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
    }

    [TearDown]
    public void TearDown() {
        // WebView2 子程序可能在主程序結束後短暫持有檔案，稍候重試。
        for (int attempt = 0; attempt < 10 && Directory.Exists(dataDirectory); attempt++) {
            try {
                Directory.Delete(dataDirectory, recursive: true);
            } catch (IOException) {
                Thread.Sleep(500);
            } catch (UnauthorizedAccessException) {
                Thread.Sleep(500);
            }
        }
    }

    [Test]
    public void Reopen_RestoresPositionAndSize() {
        Rectangle expected;
        using (PackageSession session = DesktopAppSession.Launch(dataDirectory)) {
            var transform = session.MainWindow.Patterns.Transform.Pattern;
            transform.Move(120, 90);
            transform.Resize(940, 700);
            Retry.WhileFalse(
                () => Math.Abs(session.MainWindow.BoundingRectangle.X - 120) <= 16,
                TimeSpan.FromSeconds(5),
                TimeSpan.FromMilliseconds(100));
            expected = session.MainWindow.BoundingRectangle;
            Assert.That(session.CloseAndWaitForExit(), Is.True);
        }

        using PackageSession reopened = DesktopAppSession.Launch(dataDirectory);
        Rectangle actual = reopened.MainWindow.BoundingRectangle;

        Assert.Multiple(() => {
            Assert.That(actual.X, Is.EqualTo(expected.X).Within(2));
            Assert.That(actual.Y, Is.EqualTo(expected.Y).Within(2));
            Assert.That(actual.Width, Is.EqualTo(expected.Width).Within(2));
            Assert.That(actual.Height, Is.EqualTo(expected.Height).Within(2));
        });
    }

    [Test]
    public void Reopen_WithOffScreenCoordinates_ShowsWindowInsideWorkArea() {
        using (PackageSession session = DesktopAppSession.Launch(dataDirectory)) {
            session.MainWindow.Patterns.Transform.Pattern.Move(150, 100);
            Assert.That(session.CloseAndWaitForExit(), Is.True);
        }

        string path = Path.Combine(dataDirectory, "window.json");
        JsonNode placement = JsonNode.Parse(File.ReadAllText(path))!;
        placement["Left"] = -30000;
        placement["Top"] = -30000;
        File.WriteAllText(path, placement.ToJsonString());

        using PackageSession reopened = DesktopAppSession.Launch(dataDirectory);
        Rectangle actual = reopened.MainWindow.BoundingRectangle;

        Assert.That(IntersectsWorkArea(actual), Is.True, $"視窗位於所有螢幕工作區之外：{actual}");
    }

    private static bool IntersectsWorkArea(Rectangle bounds) {
        NativeRect rect = new() { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
        // 旗標 0 表示矩形未與任何螢幕相交時回傳 0。
        nint monitor = MonitorFromRect(ref rect, 0);
        MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) {
            return false;
        }

        return bounds.IntersectsWith(
            Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom));
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref NativeRect rect, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
