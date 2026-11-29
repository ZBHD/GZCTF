using GZCTF.AntiCheat;

namespace GZCTF.Hubs.Clients;

public interface IUserClient
{
    /// <summary>
    /// 接收到比赛通知信息
    /// </summary>
    public Task ReceivedGameNotice(GameNotice notice);

    /// <summary>
    /// 接收到反作弊隔离状态变更（进入/解除“风控核查中”）
    /// </summary>
    public Task ReceivedAntiCheatQuarantine(AcQuarantinePushDto status);

    /// <summary>
    /// 接收到反作弊小弹窗警告提醒（如高频错答限速、裁判警告）
    /// </summary>
    public Task ReceivedAntiCheatWarning(AcWarningPushDto warning);
}
