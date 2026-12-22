using CloudyWing.AiAccountManager.Tests.Updates;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace CloudyWing.AiAccountManager.Components.Tests.Shared;

/// <summary>
/// 註冊使用假引擎的套件更新服務，供含更新元件的版面與頁面測試使用。
/// </summary>
internal static class TestUpdateServices {
    public static FakeUpdateEngine AddTestUpdates(this IServiceCollection services) {
        FakeUpdateEngine engine = new();
        services.AddSingleton<IUpdateEngine>(engine);
        services.AddSingleton<IPackageIdentity>(NoPackageIdentity.Instance);
        services.AddDesktopKitUpdates(
            "https://github.com/CloudyWing/AiAccountManager",
            options => options.DefaultDownloadMode = UpdateDownloadMode.Manual
        );
        return engine;
    }
}
