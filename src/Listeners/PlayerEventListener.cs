using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.ProtobufDefinitions;
using zAutoRestart7MC.Enums;
using zAutoRestart7MC.Services;

namespace zAutoRestart7MC.Listeners;

public class PlayerEventListener : IDisposable
{
  private readonly ISwiftlyCore _core;
  private readonly IVoteExtendManager _voteExtend;
  private readonly IRestartManager _restartManager;
  private readonly ILogger<PlayerEventListener> _logger;

  public PlayerEventListener(
      ISwiftlyCore core,
      IVoteExtendManager voteExtend,
      IRestartManager restartManager,
      ILogger<PlayerEventListener> logger)
  {
    _core = core;
    _voteExtend = voteExtend;
    _restartManager = restartManager;
    _logger = logger;

    _core.Event.OnClientDisconnected += HandleClientDisconnected;
    _core.Event.OnClientSteamAuthorize += HandleClientSteamAuthorize;
  }

  private void HandleClientSteamAuthorize(IOnClientSteamAuthorizeEvent @event)
  {
    if (_restartManager.State is not (RestartState.Restarting or RestartState.Stopping))
    {
      return;
    }

    var playerId = @event.PlayerId;
    _core.Scheduler.NextTick(() =>
    {
      if (_restartManager.State is not (RestartState.Restarting or RestartState.Stopping))
      {
        return;
      }

      var player = _core.PlayerManager.GetPlayer(playerId);
      if (player is { IsValid: true, IsFakeClient: false })
      {
        _logger.LogInformation("[AutoRestart] Rejecting late joiner {Name} ({PlayerId}) during shutdown.", player.Name, playerId);
        player.Kick("SERVER_SHUTDOWN", ENetworkDisconnectionReason.NETWORK_DISCONNECT_SERVER_SHUTDOWN);
      }
    });
  }

  private void HandleClientDisconnected(IOnClientDisconnectedEvent @event)
  {
    try
    {
      _voteExtend.OnClientDisconnected(@event.PlayerId);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error handling client disconnected event.");
    }
  }

  public void Dispose()
  {
    _core.Event.OnClientDisconnected -= HandleClientDisconnected;
    _core.Event.OnClientSteamAuthorize -= HandleClientSteamAuthorize;
  }
}
