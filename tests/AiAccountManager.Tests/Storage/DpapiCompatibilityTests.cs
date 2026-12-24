using System.Security.Cryptography;
using CloudyWing.AiAccountManager.Windows.DependencyInjection;
using CloudyWing.DesktopKit.Security;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Storage;

[TestFixture]
public sealed class DpapiCompatibilityTests {
    [Test]
    public void Unprotect_DataProtectedByVersion060_ReturnsOriginalBytes() {
        byte[] secret = [1, 2, 3, 250, 251, 252];
        // 熵在此寫死，才能偵測產品端的熵被改動而使既有加密資料無法解開。
        byte[] protectedSecret = ProtectedData.Protect(
            secret, "AiAccountManager/identity-key/v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        DpapiSecretProtector protector = WindowsServiceCollectionExtensions.CreateSecretProtector();

        byte[] unprotected = protector.Unprotect(protectedSecret);

        Assert.That(unprotected, Is.EqualTo(secret));
    }
}
