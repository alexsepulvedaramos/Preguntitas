using VayaPreguntita.API.DTOs.Streaks;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Enums;

namespace VayaPreguntita.API.Services;

// Per-group voting streaks (rama 19, §13). The unit is the daily cycle: a streak grows
// with each activated daily question the member votes on and resets only when an
// activated question closes without their vote. Cycles with no active question
// (group below 2 members) leave it frozen.
public interface IStreakService
{
    // Called right after a vote is stored. Returns the before/after streak for the celebration.
    Task<StreakUpdateDto> RegisterVoteAsync(int groupId, int userId, DailyEntry openEntry);

    // userId → the streak the viewer is shown for every member of the group: below 3 days
    // only the member themself sees it, and on a day with anonymous votes today's vote shows
    // to others only once the cycle closes.
    Task<Dictionary<int, VisibleStreak>> GetVisibleStreaksAsync(int groupId, int viewerId);

    // groupId → the user's effective current streak, for every group they belong to.
    Task<Dictionary<int, int>> GetMyEffectiveStreaksByGroupAsync(int userId);

    // The member holding the group's best current streak, from 3 days (ties: whoever reached
    // it first); null when nobody has one. Counts streaks as others see them.
    Task<int?> GetCrownHolderAsync(int groupId);

    Task<MyStreakDto> GetMyStreakAsync(int groupId, int userId);

    // Acknowledges the "lost streak" notice so it isn't shown again.
    Task DismissLostStreakAsync(int groupId, int userId);

    // Acknowledge the "your freeze saved your streak" and "X gave you a freeze" notices (§17.9).
    Task DismissFreezeNoticeAsync(int groupId, int userId);
    Task DismissGiftNoticeAsync(int groupId, int userId);

    // Close-of-cycle tick, right after the entry dated `openedDate` activates: members who
    // missed the cycle that just closed spend a freeze, or their loss is recorded for repair.
    Task CloseCycleAsync(int groupId, DateOnly openedDate);

    // Buys a freeze for the receiver (the buyer themself, or a gift to another member).
    // useOwned: takes one from the buyer's inventory instead of paying (rama 45).
    Task<StreakPurchaseResult> BuyFreezeAsync(int groupId, int buyerId, int receiverId, bool useOwned = false);

    // Buys back a streak lost in the last closed cycle (or uses an owned repair).
    Task<StreakPurchaseResult> RepairAsync(int groupId, int userId, bool useOwned = false);

    // A member's card as the viewer sees it (see GetVisibleStreaksAsync).
    Task<MemberStatsDto?> GetMemberStatsAsync(int groupId, int userId, int viewerId);

    // The user's own stats in each of their groups (profile card).
    Task<List<MemberStatsDto>> GetUserGroupStatsAsync(int userId);

    // Highest current streak across the user's groups (ring outside a group).
    Task<int> GetHighestStreakAsync(int userId);

    // Rebuilds a member's streak from vote history (rejoin after leaving).
    Task RecalculateMemberAsync(int groupId, int userId);

    // Startup backfill: computes streaks from history for members that were never
    // computed, and applies the one-time switch to the streak frame.
    Task BackfillAsync();

    // Background tick: the pushes before the cycle closes, to members who haven't voted —
    // "streak in danger" for a streak of 3+ days, the plain vote reminder (rama 61) otherwise.
    Task SendPreCloseRemindersAsync();
}
