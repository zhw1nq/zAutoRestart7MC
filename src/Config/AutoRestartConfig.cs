namespace zAutoRestart7MC.Config;

public class AutoRestartConfig
{
  public string CronSchedule { get; set; } = "0 */4 * * *";
  public List<int> WarningIntervalsMinutes { get; set; } = [30, 15, 10, 5, 1];
  public int CountdownSeconds { get; set; } = 3;
  public int KickIntervalMs { get; set; } = 100;
  public string NotificationSound { get; set; } = "zUI.Success";
  public bool WaitForMatchEnd { get; set; } = true;
  public PanelConfig Panel { get; set; } = new();
  public ExtendConfig Extend { get; set; } = new();
  public PermissionsConfig Permissions { get; set; } = new();
  public WebhookConfig Webhook { get; set; } = new();
}
