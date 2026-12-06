using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Translation;

namespace zAutoRestart7MC.Services;

public class MessageFormatter : IMessageFormatter
{
  private readonly ISwiftlyCore _core;

  public MessageFormatter(ISwiftlyCore core)
  {
    _core = core;
  }

  public string GetPrefix()
  {
    return ResolvePrefix(_core.Localizer);
  }

  public string FormatChat(string key, params object[] args)
  {
    return FormatChatWith(_core.Localizer, key, args);
  }

  public string FormatHtml(string key, params object[] args)
  {
    return FormatHtmlWith(_core.Localizer, key, args);
  }

  public void BroadcastChat(string key, params object[] args)
  {
    foreach (var player in _core.PlayerManager.GetAllValidPlayers())
    {
      if (player.IsValid && !player.IsFakeClient)
      {
        SendPlayerChat(player, key, args);
      }
    }
  }

  public void BroadcastCenterHtml(string key, int durationSeconds, params object[] args)
  {
    int durationMs = Math.Max(1000, durationSeconds * 1000);
    foreach (var player in _core.PlayerManager.GetAllValidPlayers())
    {
      if (player.IsValid && !player.IsFakeClient)
      {
        var localizer = _core.Translation.GetPlayerLocalizer(player);
        player.SendCenterHTML(FormatHtmlWith(localizer, key, args), durationMs);
      }
    }
  }

  public void SendPlayerChat(IPlayer player, string key, params object[] args)
  {
    if (!player.IsValid) return;

    var localizer = _core.Translation.GetPlayerLocalizer(player);
    player.SendChat(FormatChatWith(localizer, key, args));
  }

  public void Reply(ICommandContext context, string key, params object[] args)
  {
    if (context.IsSentByPlayer && context.Sender is { IsValid: true } player)
    {
      var localizer = _core.Translation.GetPlayerLocalizer(player);
      context.Reply(FormatChatWith(localizer, key, args));
      return;
    }

    context.Reply(FormatChat(key, args));
  }

  private string ResolvePrefix(ILocalizer localizer)
  {
    var prefix = localizer["prefix"];
    if (!string.IsNullOrEmpty(prefix) && !string.Equals(prefix, "prefix", StringComparison.Ordinal))
    {
      return prefix;
    }

    var serverPrefix = _core.Localizer["prefix"];
    if (!string.IsNullOrEmpty(serverPrefix) && !string.Equals(serverPrefix, "prefix", StringComparison.Ordinal))
    {
      return serverPrefix;
    }

    return string.Empty;
  }

  private string FormatChatWith(ILocalizer localizer, string key, object[] args)
  {
    var msg = args.Length > 0 ? localizer[key, args] : localizer[key];
    return CombineWithPrefix(ResolvePrefix(localizer), msg);
  }

  private static string CombineWithPrefix(string prefix, string message)
  {
    if (string.IsNullOrEmpty(prefix)) return message;
    if (string.IsNullOrEmpty(message)) return prefix;
    if (message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return message;

    return HasTrailingSpace(prefix) || char.IsWhiteSpace(message[0])
      ? $"{prefix}{message}"
      : $"{prefix} {message}";
  }

  private static bool HasTrailingSpace(string prefix)
  {
    if (char.IsWhiteSpace(prefix[^1])) return true;

    if (prefix.EndsWith(']'))
    {
      var openIndex = prefix.LastIndexOf('[');
      if (openIndex > 0 && char.IsWhiteSpace(prefix[openIndex - 1])) return true;
    }

    return false;
  }

  private static string FormatHtmlWith(ILocalizer localizer, string key, object[] args)
  {
    return args.Length > 0 ? localizer[key, args] : localizer[key];
  }
}

