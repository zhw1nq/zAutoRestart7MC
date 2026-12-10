using zAutoRestart7MC.Models;

namespace zAutoRestart7MC.Services;

public interface IPelicanApiClient : IDisposable
{
  Task<IReadOnlyList<PelicanServerAttributes>?> GetServersAsync(CancellationToken ct = default);
  Task<bool> SendPowerActionAsync(string serverUuid, string signal, CancellationToken ct = default);
}
