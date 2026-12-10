using zAutoRestart7MC.Enums;

namespace zAutoRestart7MC.Services;

public interface IRestartManager
{
  RestartState State { get; }
  DateTime? TargetResetTime { get; }
  TimeSpan? GetRemainingTime();

  void Initialize();
  void Shutdown();

  void SetTemporarySchedule(TimeSpan duration, string adminName, ulong adminSteamId);
  bool RemoveTemporarySchedule(string adminName, ulong adminSteamId);

  void TriggerHardReset(string adminName, ulong adminSteamId);
  void TriggerHardStop(string adminName, ulong adminSteamId);
  void StartCountdown(string reason = "Scheduled restart", string powerSignal = "restart");
  void OnMatchEnd();
}
