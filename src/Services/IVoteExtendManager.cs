using SwiftlyS2.Shared.Players;

namespace zAutoRestart7MC.Services;

public interface IVoteExtendManager
{
  event Action<int>? OnExtendApproved;
  Func<TimeSpan?>? GetRemainingTimeFunc { get; set; }
  Func<DateTime?>? GetScheduledTimeFunc { get; set; }

  bool CanVoteNow(out string reasonKey, out object[] reasonArgs);
  bool TryVote(IPlayer player, out string feedbackKey, out object[] feedbackArgs);
  void OnClientDisconnected(int playerId);
  void ResetVotes();
}
