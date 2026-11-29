using System.Diagnostics.CodeAnalysis;
using GZCTF.Hubs.Clients;
using GZCTF.Repositories.Interface;
using Microsoft.AspNetCore.SignalR;

namespace GZCTF.Hubs;

[ExcludeFromCodeCoverage]
public class MonitorHub : Hub<IMonitorClient>
{
    public override async Task OnConnectedAsync()
    {
        var context = Context.GetHttpContext();

        if (context is null
            || (!await ContextHelper.HasMonitor(context) && !await ContextHelper.HasValidToken(context)))
        {
            Context.Abort();
            return;
        }

        var hasGame = context.Request.Query.TryGetValue("game", out var gameId) &&
                      int.TryParse(gameId, out var gId) && gId > 0;

        if (hasGame)
        {
            var gameRepository = context.RequestServices.GetRequiredService<IGameRepository>();
            if (!await gameRepository.HasGameAsync(int.Parse(gameId!)))
            {
                Context.Abort();
                return;
            }
        }

        await base.OnConnectedAsync();

        await Groups.AddToGroupAsync(Context.ConnectionId, "Monitors_Global");
        if (hasGame)
            await Groups.AddToGroupAsync(Context.ConnectionId, $"Game_{int.Parse(gameId!)}");
    }
}
