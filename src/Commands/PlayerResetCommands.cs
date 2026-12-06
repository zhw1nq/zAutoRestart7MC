using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using zAutoRestart7MC.Config;
using zAutoRestart7MC.Services;

namespace zAutoRestart7MC.Commands;

public class PlayerResetCommands
{
  private readonly ISwiftlyCore _core;
  private readonly IVoteExtendManager _voteExtend;
  private readonly IMessageFormatter _formatter;
  private readonly IOptionsMonitor<AutoRestartConfig> _config;
  private readonly ILogger<PlayerResetCommands> _logger;

  public PlayerResetCommands(
      ISwiftlyCore core,
      IVoteExtendManager voteExtend,
      IMessageFormatter formatter,
      IOptionsMonitor<AutoRestartConfig> config,
      ILogger<PlayerResetCommands> logger)
  {
    _core = core;
    _voteExtend = voteExtend;
    _formatter = formatter;
    _config = config;
    _logger = logger;
  }

  [Command("ereset", registerRaw: true)]
  public void ExtendResetCommand(ICommandContext context)
  {
    if (!context.IsSentByPlayer)
    {
      _logger.LogDebug("Console attempted to run player-only command !ereset.");
      _formatter.Reply(context, "error.player_only");
      return;
    }

    var requiredPerm = _config.CurrentValue.Permissions.ExtendReset;
    if (!string.IsNullOrWhiteSpace(requiredPerm) && !PermissionHelper.HasPermissionOrWildcard(_core, context.Sender, requiredPerm))
    {
      _logger.LogWarning("Player {Name} ({SteamId}) denied permission for !ereset.", context.Sender!.Name, context.Sender.SteamID);
      _formatter.Reply(context, "error.no_permission");
      return;
    }

    var player = context.Sender!;
    if (!_voteExtend.TryVote(player, out var feedbackKey, out var feedbackArgs))
    {
      _formatter.Reply(context, feedbackKey, feedbackArgs);
    }
  }
}

