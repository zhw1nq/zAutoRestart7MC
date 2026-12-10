using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using zAutoRestart7MC.Config;
using zAutoRestart7MC.Models;

namespace zAutoRestart7MC.Services;

public sealed class PelicanApiClient : IPelicanApiClient
{
  private const int MaxPages = 50;

  private static readonly JsonSerializerOptions JsonOptions = new()
  {
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
  };

  private readonly IOptionsMonitor<AutoRestartConfig> _config;
  private readonly ILogger<PelicanApiClient> _logger;
  private readonly IDisposable? _configSubscription;
  private readonly object _clientLock = new();

  private HttpClient _httpClient;
  private string _currentBaseUrl;
  private int _currentTimeoutSeconds;

  public PelicanApiClient(
      IOptionsMonitor<AutoRestartConfig> config,
      ILogger<PelicanApiClient> logger)
  {
    _config = config;
    _logger = logger;

    var panel = config.CurrentValue.Panel;
    _currentBaseUrl = panel.BaseUrl ?? string.Empty;
    _currentTimeoutSeconds = Math.Max(2, panel.TimeoutSeconds);
    _httpClient = CreateHttpClient(_currentBaseUrl, _currentTimeoutSeconds);

    _configSubscription = config.OnChange(newConfig =>
    {
      var updated = newConfig.Panel;
      var newUrl = updated.BaseUrl ?? string.Empty;
      var newTimeout = Math.Max(2, updated.TimeoutSeconds);

      if (!string.Equals(newUrl, _currentBaseUrl, StringComparison.Ordinal) || newTimeout != _currentTimeoutSeconds)
      {
        lock (_clientLock)
        {
          _logger.LogInformation("[Pelican] Panel API config changed, rebuilding HttpClient.");
          _currentBaseUrl = newUrl;
          _currentTimeoutSeconds = newTimeout;
          _httpClient = CreateHttpClient(newUrl, newTimeout);
        }
      }
    });
  }

  private HttpClient GetClient()
  {
    lock (_clientLock)
    {
      return _httpClient;
    }
  }

  private HttpClient CreateHttpClient(string baseUrl, int timeoutSeconds)
  {
    var client = new HttpClient
    {
      Timeout = TimeSpan.FromSeconds(Math.Max(2, timeoutSeconds))
    };

    var trimmedUrl = baseUrl?.Trim();
    if (!string.IsNullOrEmpty(trimmedUrl) && Uri.TryCreate(trimmedUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
    {
      client.BaseAddress = baseUri;
    }
    else
    {
      _logger.LogWarning("[Pelican] Invalid or empty Panel.BaseUrl configured: '{BaseUrl}'.", baseUrl);
    }

    client.DefaultRequestHeaders.Accept.Clear();
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    return client;
  }

  public async Task<IReadOnlyList<PelicanServerAttributes>?> GetServersAsync(CancellationToken ct = default)
  {
    var panel = _config.CurrentValue.Panel;
    var token = panel.ApplicationToken?.Trim();
    if (string.IsNullOrEmpty(token))
    {
      _logger.LogWarning("[Pelican] Panel.ApplicationToken is empty. Cannot fetch servers from /api/application/servers.");
      return null;
    }

    var client = GetClient();
    if (client.BaseAddress is null)
    {
      _logger.LogWarning("[Pelican] Panel.BaseUrl is not configured properly.");
      return null;
    }

    var results = new List<PelicanServerAttributes>();
    var page = 1;
    var totalPages = 1;

    try
    {
      do
      {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/application/servers?page={page}&per_page=100");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
          _logger.LogWarning("[Pelican] GET /api/application/servers (page {Page}) failed with {StatusCode}: {Body}",
              page, (int)response.StatusCode, body);
          return null;
        }

        var parsed = JsonSerializer.Deserialize<PelicanServerListResponse>(body, JsonOptions);
        if (parsed?.Data is null)
        {
          _logger.LogWarning("[Pelican] Unexpected response payload from GET /api/application/servers.");
          return null;
        }

        foreach (var item in parsed.Data)
        {
          if (item.Attributes is { } attrs)
          {
            results.Add(attrs);
          }
        }

        totalPages = parsed.Meta?.Pagination?.TotalPages ?? 1;
        page++;
      }
      while (page <= totalPages && page <= MaxPages && !ct.IsCancellationRequested);

      return results;
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      return null;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "[Pelican] Exception calling GET /api/application/servers.");
      return null;
    }
  }

  public async Task<bool> SendPowerActionAsync(string serverUuid, string signal, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(serverUuid))
    {
      _logger.LogError("[Pelican] Cannot send power action '{Signal}': Server UUID is empty.", signal);
      return false;
    }

    var panel = _config.CurrentValue.Panel;
    var token = panel.ClientToken?.Trim();
    if (string.IsNullOrEmpty(token))
    {
      _logger.LogError("[Pelican] Panel.ClientToken is empty. Cannot send power action '{Signal}' to server '{Uuid}'.",
          signal, serverUuid);
      return false;
    }

    var client = GetClient();
    if (client.BaseAddress is null)
    {
      _logger.LogError("[Pelican] Panel.BaseUrl is not configured properly.");
      return false;
    }

    var endpoint = $"api/client/servers/{Uri.EscapeDataString(serverUuid.Trim())}/power";
    var payloadJson = JsonSerializer.Serialize(new PelicanPowerRequest { Signal = signal }, JsonOptions);
    var retryDelaysMs = new[] { 500, 1000 };

    for (var attempt = 0; attempt <= retryDelaysMs.Length; attempt++)
    {
      try
      {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
          _logger.LogInformation("[Pelican] Successfully sent power signal '{Signal}' to server '{Uuid}' (HTTP {StatusCode}).",
              signal, serverUuid, (int)response.StatusCode);
          return true;
        }

        var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var isTransient = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;

        if (!isTransient || attempt == retryDelaysMs.Length)
        {
          _logger.LogError("[Pelican] POST {Endpoint} (signal='{Signal}') failed with HTTP {StatusCode}: {Body}",
              endpoint, signal, (int)response.StatusCode, errorBody);
          return false;
        }

        _logger.LogWarning("[Pelican] Transient error ({StatusCode}) calling {Endpoint}. Retrying in {Delay}ms...",
            (int)response.StatusCode, endpoint, retryDelaysMs[attempt]);
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
        return false;
      }
      catch (Exception ex) when (attempt < retryDelaysMs.Length)
      {
        _logger.LogWarning(ex, "[Pelican] Error calling {Endpoint} (attempt {Attempt}). Retrying in {Delay}ms...",
            endpoint, attempt + 1, retryDelaysMs[attempt]);
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "[Pelican] Failed to send power signal '{Signal}' to '{Uuid}'.", signal, serverUuid);
        return false;
      }

      await Task.Delay(retryDelaysMs[attempt], ct).ConfigureAwait(false);
    }

    return false;
  }

  public void Dispose()
  {
    _configSubscription?.Dispose();
    lock (_clientLock)
    {
      _httpClient.Dispose();
    }
  }
}
