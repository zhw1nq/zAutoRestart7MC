using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Plugins;
using zAutoRestart7MC.Commands;
using zAutoRestart7MC.Config;
using zAutoRestart7MC.Listeners;
using zAutoRestart7MC.Services;

namespace zAutoRestart7MC;

[PluginMetadata(
    Id = "zAutoRestart7MC",
    Version = "1.0.0",
    Name = "zAutoRestart7MC",
    Author = "vhming",
    Description = "Advanced server auto-restart plugin with crontab, HTML/chat warnings, 80% vote extend, and Discord webhook.")]
public partial class zAutoRestart7MC : BasePlugin
{
  private ServiceProvider? _serviceProvider;
  private IPanelServerService? _panelServer;
  private IRestartManager? _restartManager;
  private PlayerEventListener? _playerEventListener;
  private MatchEventListener? _matchEventListener;

  public zAutoRestart7MC(ISwiftlyCore core) : base(core)
  {
  }

  public override void ConfigureSharedInterface(IInterfaceManager interfaceManager)
  {
  }

  public override void UseSharedInterface(IInterfaceManager interfaceManager)
  {
  }

  public override void Load(bool hotReload)
  {
    Core.Logger.LogInformation("Loading zAutoRestart7MC (hotReload: {HotReload})...", hotReload);

    Core.Configuration
        .InitializeWithTemplate("config.jsonc", "template.jsonc")
        .Configure(builder =>
        {
          builder.AddJsonFile("config.jsonc", optional: false, reloadOnChange: true);
        });

    var services = new ServiceCollection();
    services.AddSwiftly(Core);
    services.AddOptionsWithValidateOnStart<AutoRestartConfig>().BindConfiguration("AutoRestart");

    services.AddSingleton<ISoundService, SoundService>();
    services.AddSingleton<IMessageFormatter, MessageFormatter>();
    services.AddSingleton<IWebhookService, WebhookService>();
    services.AddSingleton<IPelicanApiClient, PelicanApiClient>();
    services.AddSingleton<IPanelServerService, PanelServerService>();
    services.AddSingleton<IVoteExtendManager, VoteExtendManager>();
    services.AddSingleton<IRestartManager, RestartManager>();

    services.AddSingleton<PlayerEventListener>();
    services.AddSingleton<MatchEventListener>();

    services.AddSingleton<AdminResetCommands>();
    services.AddSingleton<PlayerResetCommands>();

    _serviceProvider = services.BuildServiceProvider();

    Core.Registrator.Register(_serviceProvider.GetRequiredService<AdminResetCommands>());
    Core.Registrator.Register(_serviceProvider.GetRequiredService<PlayerResetCommands>());

    _panelServer = _serviceProvider.GetRequiredService<IPanelServerService>();
    _panelServer.Start();

    _playerEventListener = _serviceProvider.GetRequiredService<PlayerEventListener>();
    _matchEventListener = _serviceProvider.GetRequiredService<MatchEventListener>();

    _restartManager = _serviceProvider.GetRequiredService<IRestartManager>();
    _restartManager.Initialize();

    Core.Logger.LogInformation("zAutoRestart7MC loaded successfully.");
  }

  public override void Unload()
  {
    Core.Logger.LogInformation("Unloading zAutoRestart7MC...");

    _restartManager?.Shutdown();
    _panelServer?.Dispose();
    _playerEventListener?.Dispose();
    _matchEventListener?.Dispose();

    _serviceProvider?.Dispose();
    _serviceProvider = null;

    Core.Logger.LogInformation("zAutoRestart7MC unloaded successfully.");
  }
}
