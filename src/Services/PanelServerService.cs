using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;

namespace zAutoRestart7MC.Services;

public sealed class PanelServerService : IPanelServerService
{
  private const string UuidFileName = "server_id.txt";

  private readonly ISwiftlyCore _core;
  private readonly IPelicanApiClient _pelicanApi;
  private readonly ILogger<PanelServerService> _logger;

  private volatile string _serverUuid = string.Empty;
  private volatile string _serverName = string.Empty;

  private CancellationTokenSource? _resolveCts;
  private int _resolving;
  private bool _mapEventHooked;
  private bool _disposed;

  public PanelServerService(
      ISwiftlyCore core,
      IPelicanApiClient pelicanApi,
      ILogger<PanelServerService> logger)
  {
    _core = core;
    _pelicanApi = pelicanApi;
    _logger = logger;

    LoadCachedUuid();
  }

  public string ServerUuid => _serverUuid;
  public string ServerName => _serverName;
  public bool HasServerUuid => !string.IsNullOrWhiteSpace(_serverUuid);

  private string UuidPath => Path.Combine(_core.PluginDataDirectory, UuidFileName);

  public void Start()
  {
    if (!_mapEventHooked)
    {
      _core.Event.OnMapLoad += OnMapLoad;
      _mapEventHooked = true;
    }

    _resolveCts?.Cancel();
    _resolveCts?.Dispose();
    _resolveCts = new CancellationTokenSource();

    var ct = _resolveCts.Token;
    _ = Task.Run(() => ResolveLoopAsync(ct), ct);
  }

  private void OnMapLoad(IOnMapLoadEvent @event)
  {
    if (_disposed) return;

    _ = Task.Run(async () =>
    {
      try
      {
        await ResolveServerIdentityAsync().ConfigureAwait(false);
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "[Pelican] Error resolving server UUID on map load.");
      }
    });
  }

  private async Task ResolveLoopAsync(CancellationToken ct)
  {
    var retryDelaysSeconds = new[] { 1, 2, 3, 5, 5, 10, 15, 30 };
    var attempt = 0;

    while (!ct.IsCancellationRequested)
    {
      try
      {
        var matched = await ResolveServerIdentityAsync(ct).ConfigureAwait(false);
        if (matched)
        {
          return;
        }
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
        return;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "[Pelican] Error during server UUID resolution attempt {Attempt}.", attempt + 1);
      }

      var delaySec = attempt < retryDelaysSeconds.Length ? retryDelaysSeconds[attempt] : 30;
      attempt++;

      try
      {
        await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        return;
      }
    }
  }

  public async Task<bool> ResolveServerIdentityAsync(CancellationToken ct = default)
  {
    if (_disposed) return false;
    if (Interlocked.CompareExchange(ref _resolving, 1, 0) != 0)
    {
      return !string.IsNullOrWhiteSpace(_serverUuid);
    }

    try
    {
      var hostnameTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
      _core.Scheduler.NextTick(() =>
      {
        try
        {
          hostnameTcs.TrySetResult(_core.ConVar.FindAsString("hostname")?.ValueAsString?.Trim() ?? string.Empty);
        }
        catch (Exception ex)
        {
          hostnameTcs.TrySetException(ex);
        }
      });
      var hostname = await hostnameTcs.Task.ConfigureAwait(false);

      if (string.IsNullOrWhiteSpace(hostname))
      {
        _logger.LogDebug("[Pelican] CS2 convar 'hostname' is currently empty. Will retry resolution...");
        return false;
      }

      var servers = await _pelicanApi.GetServersAsync(ct).ConfigureAwait(false);
      if (servers is null || servers.Count == 0)
      {
        _logger.LogDebug("[Pelican] Panel API returned no servers or request failed. Will retry...");
        return false;
      }

      var match = servers.FirstOrDefault(s =>
          !string.IsNullOrWhiteSpace(s.Name) &&
          string.Equals(s.Name.Trim(), hostname, StringComparison.OrdinalIgnoreCase));

      if (match is null || string.IsNullOrWhiteSpace(match.Uuid) || !Guid.TryParse(match.Uuid.Trim(), out _))
      {
        _logger.LogDebug("[Pelican] Could not match CS2 hostname '{Hostname}' against {Count} Pelican server(s). Will retry...",
            hostname, servers.Count);
        return false;
      }

      var resolvedUuid = match.Uuid.Trim();
      var resolvedName = match.Name.Trim();
      var changed = !string.Equals(_serverUuid, resolvedUuid, StringComparison.OrdinalIgnoreCase);

      _serverUuid = resolvedUuid;
      _serverName = resolvedName;

      if (changed || !File.Exists(UuidPath))
      {
        WriteUuid(resolvedUuid);
      }

      _logger.LogInformation("[Pelican] Resolved server identity by name '{Name}' -> UUID='{Uuid}'.",
          resolvedName, resolvedUuid);
      return true;
    }
    finally
    {
      Interlocked.Exchange(ref _resolving, 0);
    }
  }

  public async Task<string?> EnsureServerUuidAsync(CancellationToken ct = default)
  {
    if (!string.IsNullOrWhiteSpace(_serverUuid))
    {
      return _serverUuid;
    }

    await ResolveServerIdentityAsync(ct).ConfigureAwait(false);
    return string.IsNullOrWhiteSpace(_serverUuid) ? null : _serverUuid;
  }

  private void LoadCachedUuid()
  {
    try
    {
      if (File.Exists(UuidPath))
      {
        var text = File.ReadAllText(UuidPath).Trim();
        if (Guid.TryParse(text, out _))
        {
          _serverUuid = text;
          _logger.LogInformation("[Pelican] Loaded cached server UUID from disk: '{Uuid}'.", _serverUuid);
          return;
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "[Pelican] Failed to read cached server UUID from {Path}.", UuidPath);
    }

    _serverUuid = string.Empty;
  }

  private void WriteUuid(string uuid)
  {
    try
    {
      Directory.CreateDirectory(_core.PluginDataDirectory);
      File.WriteAllText(UuidPath, uuid);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "[Pelican] Failed to write server UUID to {Path}.", UuidPath);
    }
  }

  public void Dispose()
  {
    _disposed = true;
    if (_mapEventHooked)
    {
      _core.Event.OnMapLoad -= OnMapLoad;
      _mapEventHooked = false;
    }

    _resolveCts?.Cancel();
    _resolveCts?.Dispose();
    _resolveCts = null;
  }
}
