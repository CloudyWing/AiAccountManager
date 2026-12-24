namespace CloudyWing.AiAccountManager.Application.Operations;

/// <summary>
/// 提供 Windows 工作階段是否正在結束的唯讀狀態。
/// </summary>
public interface ISessionEndingState {
    /// <summary>
    /// 取得 Windows 是否正在登出或關機。成立時作業收尾不得重新啟動桌面程式。
    /// </summary>
    /// <value>工作階段結束要求仍有效時為 <see langword="true"/>。</value>
    bool IsSessionEnding { get; }
}
