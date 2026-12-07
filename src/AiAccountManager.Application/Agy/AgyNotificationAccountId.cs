using System.Security.Cryptography;
using System.Text;

namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 由 Antigravity 額度組別名稱產生低額度通知使用的固定識別碼。
/// </summary>
public static class AgyNotificationAccountId {
    private const string Prefix = "agy-group:";

    /// <summary>
    /// 取得指定組別的通知識別碼。
    /// </summary>
    /// <param name="groupName">額度組別名稱。</param>
    /// <returns>同名稱恆為相同值、不同名稱互異且非空的識別碼。</returns>
    /// <remarks>
    /// 通知去重鍵以此識別碼區分組別，因此名稱不同的組別即使重置時間相同也不會互相覆蓋。
    /// </remarks>
    public static Guid ForGroup(string groupName) {
        ArgumentNullException.ThrowIfNull(groupName);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Prefix + groupName));
        byte[] bytes = hash[..16];
        Guid id = new(bytes);
        if (id == Guid.Empty) {
            bytes[15] = 1;
            id = new Guid(bytes);
        }

        return id;
    }
}
