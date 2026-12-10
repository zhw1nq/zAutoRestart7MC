namespace zAutoRestart7MC.Services;

public interface IPanelServerService : IDisposable
{
  string ServerUuid { get; }
  string ServerName { get; }
  bool HasServerUuid { get; }

  void Start();
  Task<bool> ResolveServerIdentityAsync(CancellationToken ct = default);
  Task<string?> EnsureServerUuidAsync(CancellationToken ct = default);
}
