using Sanctuary.Game.Entities;
using Sanctuary.Game.Helpers;

namespace Sanctuary.Game.ChatCommands;

public class ExperienceChatCommand : IChatCommand
{
    private readonly IChatCommandManager _chatCommandManager;
    private readonly IRewardManager _rewardManager;

    public string KeyWord => "exp";
    public string Usage => "<amount>";
    public string Description => "Grants experience (stars) to your current job, for testing.";
    public ChatCommandRole RequiredRole => ChatCommandRole.Admin;

    public ExperienceChatCommand(IChatCommandManager chatCommandManager, IRewardManager rewardManager)
    {
        _chatCommandManager = chatCommandManager;
        _rewardManager = rewardManager;
    }

    public bool Handle(Player invoker, string[] args)
    {
        if (args.Length != 1 || !int.TryParse(args[0], out var amount))
            return false;

        if (!_rewardManager.TryGrantExperience(invoker, invoker.ActiveProfileId, amount))
        {
            ChatHelper.SendSystemMessage(invoker, "Could not grant experience. The amount must be above 0 and the job below the highest level.");
            return true;
        }

        _chatCommandManager.LogAction(this, invoker, "Experience grant", invoker.Name.FullName, $"amount={amount}");
        ChatHelper.SendSystemMessage(invoker, $"Granted {amount} stars. Your job is level {invoker.ActiveProfile.Rank}.");

        return true;
    }
}
