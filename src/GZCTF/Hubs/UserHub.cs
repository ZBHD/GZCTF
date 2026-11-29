using System.Diagnostics.CodeAnalysis;
using GZCTF.Hubs.Clients;
using GZCTF.Repositories.Interface;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;

namespace GZCTF.Hubs;

[ExcludeFromCodeCoverage]
public class UserHub : Hub<IUserClient>
{
    public override async Task OnConnectedAsync()
    {
        var context = Context.GetHttpContext();

        if (context is null
            || !context.Request.Query.TryGetValue("game", out var gameId)
            || !int.TryParse(gameId, out var gId))
        {
            Context.Abort();
            return;
        }

        var gameRepository = context.RequestServices.GetRequiredService<IGameRepository>();
        if (!await gameRepository.HasGameAsync(gId))
        {
            Context.Abort();
            return;
        }

        await base.OnConnectedAsync();

        await Groups.AddToGroupAsync(Context.ConnectionId, $"Game_{gId}");

        // 已登录选手额外加入队伍分组，用于接收反作弊实时隔离与小弹窗警告
        try
        {
            if (context.User.Identity?.IsAuthenticated == true)
            {
                var userManager = context.RequestServices.GetRequiredService<UserManager<UserInfo>>();
                var user = await userManager.GetUserAsync(context.User);
                if (user is not null)
                {
                    var partRepo = context.RequestServices.GetRequiredService<IParticipationRepository>();
                    var part = await partRepo.GetParticipation(user.Id, gId);
                    if (part is not null)
                        await Groups.AddToGroupAsync(Context.ConnectionId, $"Game_{gId}_Team_{part.TeamId}");
                }
            }
        }
        catch
        {
            // ignored
        }
    }
}
