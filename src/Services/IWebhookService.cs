namespace zAutoRestart7MC.Services;

public interface IWebhookService
{
  Task SendWarningAsync(int minutesRemaining, DateTime scheduledTime);
  Task SendWaitingForMatchEndAsync(DateTime scheduledTime);
  Task SendHardResetAsync(string adminName, ulong adminSteamId);
  Task SendHardStopAsync(string adminName, ulong adminSteamId);
  Task SendExtendVoteAsync(int extendedMinutes, DateTime newScheduledTime, int currentVotes, int totalPlayers);
  Task SendSetScheduleAsync(string adminName, ulong adminSteamId, string duration, DateTime scheduledTime);
  Task SendRemoveScheduleAsync(string adminName, ulong adminSteamId);
  Task SendRestartingNowAsync(string reason, string powerSignal = "restart");
  Task SendPowerActionFailedAsync(string powerSignal, string errorDetail);
  Task SendTestWebhookAsync();
}
