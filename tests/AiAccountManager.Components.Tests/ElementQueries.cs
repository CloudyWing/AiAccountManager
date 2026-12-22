using AngleSharp.Dom;

namespace CloudyWing.AiAccountManager.Components.Tests;

/// <summary>
/// 消除套件元素查詢與 AngleSharp 同名擴充方法的模稜兩可。其他元素查詢一律使用套件提供者。
/// </summary>
internal static class ElementQueries {
    /// <summary>
    /// 判斷元素是否帶有停用屬性。
    /// </summary>
    public static bool IsDisabled(this IElement element)
        => CloudyWing.DesktopKit.Testing.Components.ElementQueries.IsDisabled(element);
}
