using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;

namespace zAutoRestart7MC.Commands;

public static class PermissionHelper
{
  public static bool HasPermissionOrWildcard(ISwiftlyCore core, IPlayer? player, string requiredPermission)
  {
    if (player == null) return true;

    if (string.IsNullOrWhiteSpace(requiredPermission)) return true;

    ulong steamId = player.SteamID;

    if (core.Permission.PlayerHasPermission(steamId, requiredPermission)) return true;

    if (core.Permission.PlayerHasPermission(steamId, "*")) return true;

    var parts = requiredPermission.Split('.');
    string currentPrefix = "";
    for (int i = 0; i < parts.Length - 1; i++)
    {
      currentPrefix += parts[i] + ".";
      if (core.Permission.PlayerHasPermission(steamId, currentPrefix + "*"))
      {
        return true;
      }
    }

    return false;
  }
}

