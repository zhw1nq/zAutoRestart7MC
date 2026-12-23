using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.ProtobufDefinitions;
using SwiftlyS2.Shared.Scheduler;
using zAutoRestart7MC.Config;
using zAutoRestart7MC.Cron;
using zAutoRestart7MC.Enums;

namespace zAutoRestart7MC.Services;

public class RestartManager : IRestartManager
{
  private const string PowerRestartSignal = "restart";
  private const string PowerStopSignal = "stop";
  private const int MaxVerifyChecks = 300;

  private readonly ISwiftlyCore _core;
  private readonly IOptionsMonitor<AutoRestartConfig> _config;
  private readonly IMessageFormatter _formatter;
  private readonly IWebhookService _webhook;
  private readonly IVoteExtendManager _voteExtend;
  private readonly ISoundService _soundService;
  private readonly IPanelServerService _panelServer;
  private readonly IPelicanApiClient _pelicanApi;
  private readonly ILogger<RestartManager> _logger;

  private RestartState _state = RestartState.Idle;
  private DateTime? _targetResetTime;
  private bool _isTemporarySchedule;
  private CancellationTokenSource? _timerCts;
  private CancellationTokenSource? _powerCts;

  private readonly HashSet<int> _notifiedIntervals = new();
  private int _countdownSecondsRemaining = 3;
  private string _restartReason = "Scheduled restart";
  private string _pendingSignal = PowerRestartSignal;
  private int _powerExecuting;
  private readonly IDisposable? _configChangeSubscription;

  public RestartState State => _state;
  public DateTime? TargetResetTime => _targetResetTime;

  public RestartManager(
      ISwiftlyCore core,
      IOptionsMonitor<AutoRestartConfig> config,
      IMessageFormatter formatter,
      IWebhookService webhook,
      IVoteExtendManager voteExtend,
      ISoundService soundService,
      IPanelServerService panelServer,
      IPelicanApiClient pelicanApi,
      ILogger<RestartManager> logger)
  {
    _core = core;
    _config = config;
    _formatter = formatter;
    _webhook = webhook;
    _voteExtend = voteExtend;
    _soundService = soundService;
    _panelServer = panelServer;
    _pelicanApi = pelicanApi;
    _logger = logger;

    _voteExtend.GetRemainingTimeFunc = GetRemainingTime;
    _voteExtend.GetScheduledTimeFunc = () => _targetResetTime;
    _voteExtend.OnExtendApproved += ExtendSchedule;

    _configChangeSubscription = _config.OnChange(_ =>
    {
      _core.Scheduler.NextTick(() =>
      {
        _logger.LogInformation("Configuration changed. Re-evaluating schedule...");
        if (!_isTemporarySchedule && _state == RestartState.Scheduled)
        {
          ComputeNextCronSchedule();
        }
      });
    });
  }

  public TimeSpan? GetRemainingTime()
  {
    if (_targetResetTime == null) return null;
    var diff = _targetResetTime.Value - DateTime.Now;
    return diff > TimeSpan.Zero ? diff : TimeSpan.Zero;
  }

  public void Initialize()
  {
    _logger.LogInformation("Initializing RestartManager...");
    _powerCts = new CancellationTokenSource();
    ComputeNextCronSchedule();
    StartMainLoop();
  }

  public void Shutdown()
  {
    _logger.LogInformation("Shutting down RestartManager...");
    _configChangeSubscription?.Dispose();
    _voteExtend.OnExtendApproved -= ExtendSchedule;
    _voteExtend.GetRemainingTimeFunc = null;
    _voteExtend.GetScheduledTimeFunc = null;

    _timerCts?.Cancel();
    _timerCts?.Dispose();
    _timerCts = null;

    _powerCts?.Cancel();
    _powerCts?.Dispose();
    _powerCts = null;

    _state = RestartState.Idle;
  }

  private void ComputeNextCronSchedule()
  {
    _voteExtend.ResetVotes();
    _pendingSignal = PowerRestartSignal;

    var cronStr = _config.CurrentValue.CronSchedule;
    if (CronExpression.TryParse(cronStr, out var cron))
    {
      var next = cron!.GetNextOccurrence(DateTime.Now);
      if (next.HasValue)
      {
        _targetResetTime = next.Value;
        _isTemporarySchedule = false;
        SyncNotifiedIntervals(_targetResetTime.Value - DateTime.Now);
        _state = RestartState.Scheduled;
        _logger.LogInformation("Next restart scheduled for: {Time} (cron: {Cron})", next.Value, cronStr);
        return;
      }
    }

    _logger.LogWarning("Invalid or unfulfillable cron expression: '{Cron}'. Defaulting to +4 hours.", cronStr);
    _targetResetTime = DateTime.Now.AddHours(4);
    _isTemporarySchedule = false;
    SyncNotifiedIntervals(_targetResetTime.Value - DateTime.Now);
    _state = RestartState.Scheduled;
  }

  private void SyncNotifiedIntervals(TimeSpan remaining)
  {
    _notifiedIntervals.Clear();
    var intervals = _config.CurrentValue.WarningIntervalsMinutes;
    foreach (var interval in intervals)
    {
      if (interval > remaining.TotalMinutes + 0.1)
      {
        _notifiedIntervals.Add(interval);
      }
    }
  }

  private void StartMainLoop()
  {
    _timerCts?.Cancel();
    _timerCts?.Dispose();

    _timerCts = _core.Scheduler.AddTimer(ctx =>
    {
      try
      {
        OnTick();
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Error in RestartManager timer tick.");
      }

      return _state is RestartState.Restarting or RestartState.Stopping
          ? TimerStep.Stop()
          : TimerStep.WaitForSeconds(1.0f);
    });
  }

  private void OnTick()
  {
    if (_state == RestartState.Countdown)
    {
      ProcessCountdownTick();
      return;
    }

    if (_state is RestartState.WaitingForMatchEnd or RestartState.Restarting or RestartState.Stopping or RestartState.Idle)
    {
      return;
    }

    if (_targetResetTime == null) return;

    var remaining = _targetResetTime.Value - DateTime.Now;
    int countdownThreshold = Math.Max(1, _config.CurrentValue.CountdownSeconds);

    if (remaining.TotalSeconds <= countdownThreshold)
    {
      OnScheduledTimeReached();
      return;
    }

    var intervals = _config.CurrentValue.WarningIntervalsMinutes;
    foreach (var interval in intervals.OrderByDescending(x => x))
    {
      if (remaining.TotalMinutes <= interval && !_notifiedIntervals.Contains(interval))
      {
        _notifiedIntervals.Add(interval);
        TriggerWarningAlert(interval);
        break;
      }
    }
  }

  private void OnScheduledTimeReached()
  {
    var gameRules = _core.EntitySystem.GetGameRules();
    bool isWarmup = gameRules?.WarmupPeriod ?? false;
    int playerCount = _core.PlayerManager.GetAllValidPlayers().Count(p => p.IsValid && !p.IsFakeClient);

    if (_config.CurrentValue.WaitForMatchEnd && !isWarmup && playerCount > 0)
    {
      _state = RestartState.WaitingForMatchEnd;
      _logger.LogInformation("Scheduled restart time reached, but a match is in progress. Postponing until match end.");

      _soundService.PlayNotificationSound();
      _formatter.BroadcastChat("chat.match_in_progress");

      _ = _webhook.SendWaitingForMatchEndAsync(_targetResetTime ?? DateTime.Now);
      return;
    }

    StartCountdown("Scheduled restart", PowerRestartSignal);
  }

  public void OnMatchEnd()
  {
    if (_state == RestartState.WaitingForMatchEnd)
    {
      _logger.LogInformation("Match ended! Starting restart countdown.");
      StartCountdown("Match concluded", PowerRestartSignal);
    }
  }

  public void StartCountdown(string reason = "Scheduled restart", string powerSignal = PowerRestartSignal)
  {
    if (_state is RestartState.Restarting or RestartState.Stopping)
    {
      _logger.LogWarning("Ignoring StartCountdown('{Reason}', '{Signal}') because server power sequence is already running.",
          reason, powerSignal);
      return;
    }

    int seconds = _config.CurrentValue.CountdownSeconds;
    if (seconds <= 0) seconds = 3;

    _pendingSignal = string.Equals(powerSignal, PowerStopSignal, StringComparison.OrdinalIgnoreCase)
        ? PowerStopSignal
        : PowerRestartSignal;
    _state = RestartState.Countdown;
    _countdownSecondsRemaining = seconds;
    _restartReason = reason;

    _logger.LogInformation("Starting {Seconds}-second countdown. Signal: {Signal}, Reason: {Reason}",
        seconds, _pendingSignal, reason);
  }

  private void ProcessCountdownTick()
  {
    var isStop = string.Equals(_pendingSignal, PowerStopSignal, StringComparison.OrdinalIgnoreCase);

    if (_countdownSecondsRemaining > 0)
    {
      _soundService.PlayNotificationSound();
      _formatter.BroadcastChat(isStop ? "chat.countdown.stop_seconds" : "chat.countdown.seconds", _countdownSecondsRemaining);
      _formatter.BroadcastCenterHtml(isStop ? "center.countdown.stop_seconds" : "center.countdown.seconds", 2, _countdownSecondsRemaining);
      _countdownSecondsRemaining--;
      return;
    }

    _state = isStop ? RestartState.Stopping : RestartState.Restarting;
    _formatter.BroadcastChat(isStop ? "chat.stopping_now" : "chat.restarting_now");
    _formatter.BroadcastCenterHtml(isStop ? "center.stopping_now" : "center.restarting_now", 3);

    _ = _webhook.SendRestartingNowAsync(_restartReason, _pendingSignal);

    if (Interlocked.CompareExchange(ref _powerExecuting, 1, 0) == 0)
    {
      var ct = _powerCts?.Token ?? CancellationToken.None;
      var signalToSend = _pendingSignal;
      _ = Task.Run(() => ExecuteGracefulPowerSequenceAsync(signalToSend, ct), ct);
    }
  }

  private async Task ExecuteGracefulPowerSequenceAsync(string signal, CancellationToken ct)
  {
    try
    {
      var clientToken = _config.CurrentValue.Panel.ClientToken?.Trim();
      if (string.IsNullOrEmpty(clientToken))
      {
        const string err = "Panel.ClientToken is empty in config.jsonc.";
        _logger.LogError("[AutoRestart] {Error} Aborting '{Signal}' without kicking players.", err, signal);
        _ = _webhook.SendPowerActionFailedAsync(signal, err);
        RecoverFromPowerFailure();
        return;
      }

      var uuid = await _panelServer.EnsureServerUuidAsync(ct).ConfigureAwait(false);
      if (string.IsNullOrWhiteSpace(uuid))
      {
        const string err = "Could not resolve server UUID from Pelican API (hostname mismatch or API unavailable).";
        _logger.LogError("[AutoRestart] {Error} Aborting '{Signal}' without kicking players.", err, signal);
        _ = _webhook.SendPowerActionFailedAsync(signal, err);
        RecoverFromPowerFailure();
        return;
      }

      int kickIntervalMs = Math.Max(16, _config.CurrentValue.KickIntervalMs);
      var initialTargets = await GetHumanPlayerSnapshotsAsync().ConfigureAwait(false);

      _logger.LogInformation("[AutoRestart] Sequentially kicking {Count} human player(s) every {IntervalMs}ms before '{Signal}'...",
          initialTargets.Count, kickIntervalMs, signal);

      foreach (var target in initialTargets)
      {
        ct.ThrowIfCancellationRequested();

        var kicked = await KickPlayerBySnapshotAsync(target).ConfigureAwait(false);
        if (kicked)
        {
          await Task.Delay(kickIntervalMs, ct).ConfigureAwait(false);
        }
      }

      var checkCount = 0;
      while (!ct.IsCancellationRequested && checkCount < MaxVerifyChecks)
      {
        checkCount++;
        var remaining = await GetHumanPlayerSnapshotsAsync().ConfigureAwait(false);
        if (remaining.Count == 0)
        {
          _logger.LogInformation("[AutoRestart] Verified 0 human players remaining. Sending Pelican signal '{Signal}' (UUID: {Uuid})...",
              signal, uuid);
          break;
        }

        await KickPlayerBySnapshotAsync(remaining[0]).ConfigureAwait(false);
        await Task.Delay(kickIntervalMs, ct).ConfigureAwait(false);
      }

      var sent = await _pelicanApi.SendPowerActionAsync(uuid, signal, ct).ConfigureAwait(false);
      if (!sent)
      {
        _ = _webhook.SendPowerActionFailedAsync(signal, $"Pelican Client API returned failure for server '{uuid}'.");
        RecoverFromPowerFailure();
      }
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      _logger.LogInformation("[AutoRestart] Power sequence '{Signal}' cancelled during plugin shutdown.", signal);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "[AutoRestart] Unhandled exception during graceful power sequence '{Signal}'.", signal);
      _ = _webhook.SendPowerActionFailedAsync(signal, ex.Message);
      RecoverFromPowerFailure();
    }
    finally
    {
      Interlocked.Exchange(ref _powerExecuting, 0);
    }
  }

  private void RecoverFromPowerFailure()
  {
    _core.Scheduler.NextTick(() =>
    {
      if (_powerCts is null || _powerCts.IsCancellationRequested)
      {
        return;
      }

      ComputeNextCronSchedule();
      StartMainLoop();
      _logger.LogWarning("[AutoRestart] Reverted schedule after Pelican API failure so admins can retry.");
    });
  }

  private Task<List<PlayerSnapshot>> GetHumanPlayerSnapshotsAsync()
  {
    var tcs = new TaskCompletionSource<List<PlayerSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
    _core.Scheduler.NextTick(() =>
    {
      try
      {
        tcs.TrySetResult(_core.PlayerManager.GetAllValidPlayers()
            .Where(p => p.IsValid && !p.IsFakeClient)
            .Select(p => new PlayerSnapshot(p.PlayerID, p.SessionId, p.Name))
            .ToList());
      }
      catch (Exception ex)
      {
        tcs.TrySetException(ex);
      }
    });
    return tcs.Task;
  }

  private Task<bool> KickPlayerBySnapshotAsync(PlayerSnapshot snapshot)
  {
    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    _core.Scheduler.NextTick(() =>
    {
      try
      {
        var player = _core.PlayerManager.GetPlayer(snapshot.PlayerId);
        if (player is not { IsValid: true, IsFakeClient: false } || player.SessionId != snapshot.SessionId)
        {
          tcs.TrySetResult(false);
          return;
        }

        _logger.LogDebug("[AutoRestart] Kicking player {Name} (ID={PlayerId}) before '{Signal}'...",
            snapshot.Name, snapshot.PlayerId, _pendingSignal);
        player.Kick("SERVER_SHUTDOWN", ENetworkDisconnectionReason.NETWORK_DISCONNECT_SERVER_SHUTDOWN);
        tcs.TrySetResult(true);
      }
      catch (Exception ex)
      {
        tcs.TrySetException(ex);
      }
    });
    return tcs.Task;
  }

  public void TriggerHardReset(string adminName, ulong adminSteamId)
  {
    if (_state is RestartState.Restarting or RestartState.Stopping)
    {
      _logger.LogWarning("Admin {Admin} invoked !hreset, but a power action is already in progress.", adminName);
      return;
    }

    _logger.LogWarning("Admin {Admin} ({SteamId}) triggered a hard reset (Pelican restart).", adminName, adminSteamId);

    int countdownSeconds = Math.Max(1, _config.CurrentValue.CountdownSeconds);
    _voteExtend.ResetVotes();
    _soundService.PlayNotificationSound();
    _formatter.BroadcastChat("chat.hreset.executed", adminName, countdownSeconds);

    _ = _webhook.SendHardResetAsync(adminName, adminSteamId);

    StartCountdown($"Hard reset by {adminName}", PowerRestartSignal);
  }

  public void TriggerHardStop(string adminName, ulong adminSteamId)
  {
    if (_state is RestartState.Restarting or RestartState.Stopping)
    {
      _logger.LogWarning("Admin {Admin} invoked !hstop, but a power action is already in progress.", adminName);
      return;
    }

    _logger.LogWarning("Admin {Admin} ({SteamId}) triggered a hard stop (Pelican stop).", adminName, adminSteamId);

    int countdownSeconds = Math.Max(1, _config.CurrentValue.CountdownSeconds);
    _voteExtend.ResetVotes();
    _soundService.PlayNotificationSound();
    _formatter.BroadcastChat("chat.hstop.executed", adminName, countdownSeconds);

    _ = _webhook.SendHardStopAsync(adminName, adminSteamId);

    StartCountdown($"Hard stop by {adminName}", PowerStopSignal);
  }

  public void SetTemporarySchedule(TimeSpan duration, string adminName, ulong adminSteamId)
  {
    if (_state is RestartState.Restarting or RestartState.Stopping)
    {
      return;
    }

    _voteExtend.ResetVotes();
    _pendingSignal = PowerRestartSignal;
    _targetResetTime = DateTime.Now.Add(duration);
    _isTemporarySchedule = true;
    SyncNotifiedIntervals(duration);
    _state = RestartState.Scheduled;

    var formattedTarget = _targetResetTime.Value.ToString("HH:mm:ss");
    var durationStr = duration.TotalMinutes >= 1
        ? $"{duration.TotalMinutes:0}m"
        : $"{duration.TotalSeconds:0}s";

    _logger.LogInformation("Admin {Admin} scheduled temporary restart in {Duration} at {Time}",
        adminName, durationStr, formattedTarget);

    _soundService.PlayNotificationSound();
    _formatter.BroadcastChat("chat.sreset.scheduled", adminName, durationStr, formattedTarget);

    _ = _webhook.SendSetScheduleAsync(adminName, adminSteamId, durationStr, _targetResetTime.Value);
  }

  public bool RemoveTemporarySchedule(string adminName, ulong adminSteamId)
  {
    if (!_isTemporarySchedule)
    {
      return false;
    }

    _logger.LogInformation("Admin {Admin} removed temporary schedule. Reverting to crontab.", adminName);
    ComputeNextCronSchedule();

    _soundService.PlayNotificationSound();
    _formatter.BroadcastChat("chat.sreset.removed", adminName);

    _ = _webhook.SendRemoveScheduleAsync(adminName, adminSteamId);
    return true;
  }

  private void ExtendSchedule(int minutes)
  {
    if (_targetResetTime.HasValue)
    {
      _targetResetTime = _targetResetTime.Value.AddMinutes(minutes);
    }
    else
    {
      _targetResetTime = DateTime.Now.AddMinutes(minutes);
    }

    SyncNotifiedIntervals(_targetResetTime.Value - DateTime.Now);
    _state = RestartState.Scheduled;
  }

  public void TriggerWarningAlert(int minutes)
  {
    var formattedTarget = _targetResetTime?.ToString("HH:mm:ss") ?? "Soon";
    _logger.LogInformation("Server restart warning: {Minutes} minute(s) remaining (at {Time}).", minutes, formattedTarget);

    _soundService.PlayNotificationSound();
    _formatter.BroadcastChat("chat.warning.minutes", minutes, formattedTarget);

    if (_targetResetTime.HasValue)
    {
      _ = _webhook.SendWarningAsync(minutes, _targetResetTime.Value);
    }
  }

  private readonly record struct PlayerSnapshot(int PlayerId, ulong SessionId, string Name);
}
