using GZCTF.AntiCheat;

namespace GZCTF.Hubs.Clients;

public interface IMonitorClient
{
    /// <summary>
    /// 接收到比赛事件信息
    /// </summary>
    public Task ReceivedGameEvent(GameEvent gameEvent);

    /// <summary>
    /// 接收到比赛提交信息
    /// </summary>
    public Task ReceivedSubmissions(Submission submission);

    /// <summary>
    /// 接收到反作弊实时告警
    /// </summary>
    public Task ReceivedAntiCheatAlert(AcAlertPushDto alert);
}
