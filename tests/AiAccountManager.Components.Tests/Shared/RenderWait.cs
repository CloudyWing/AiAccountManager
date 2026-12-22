using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Shared;

/// <summary>
/// 等待背景工作造成的狀態改變。
/// </summary>
/// <remarks>
/// bUnit 的 <c>WaitForAssertion</c> 重試時，失敗過的 NUnit 斷言仍會記入測試結果，因此這裡只輪詢條件。
/// </remarks>
internal static class RenderWait {
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    public static async Task UntilAsync(Func<bool> condition, string description) {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Limit;
        while (!condition()) {
            if (DateTimeOffset.UtcNow >= deadline) {
                Assert.Fail("逾時仍未達成：" + description);
            }

            await Task.Delay(10);
        }
    }
}
