namespace zAutoRestart7MC.Config;

public class PanelConfig
{
  public string BaseUrl { get; set; } = "https://sys.vhming.com";
  public string ApplicationToken { get; set; } = "";
  public string ClientToken { get; set; } = "";
  public int TimeoutSeconds { get; set; } = 10;
}
