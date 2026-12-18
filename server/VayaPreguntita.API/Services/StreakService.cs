using Microsoft.EntityFrameworkCore;
using VayaPreguntita.API.Data;
using VayaPreguntita.API.DTOs.Notifications;
using VayaPreguntita.API.DTOs.Streaks;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Enums;
using VayaPreguntita.API.Helpers;
using VayaPreguntita.API.Localization;

namespace VayaPreguntita.API.Services;

public class StreakService(
    AppDbContext context,
    INotificationService notificationService,
    ICoinService coinService,
    IInventoryService inventoryService,
    TimeProvider clock,
    ILogger<StreakService> logger
) : IStreakService
{
    // Losing a 1-day streak isn't worth a notice.
    private const int MinLostStreakToNotify = StreakFreezeRules.MinLostStreak;

    // Only members at or above the first ring get the "streak in danger" push.
    private const int MinStreakForDangerPush = 3;

    // The vote reminder (rama 61) only follows members who opened the group this recently.
    private static readonly TimeSpan VoteReminderActiveWindow = TimeSpan.FromDays(7);

    private sealed record EntryRow(int Id, int QuestionId, DateOnly Date, DateTime ActivatedAt, int SelectorUserId);

    // ==========================================
    // VOTE
    // ==========================================
    public async Task<StreakUpdateDto> RegisterVoteAsync(int groupId, int userId, DailyEntry openEntry)
    {
        var member = await context
            .GroupMembers.Include(m => m.User)
            .FirstAsync(m => m.GroupId == groupId && m.UserId == userId);

        var previousEntryId = await GetPreviousActivatedEntryIdAsync(groupId, openEntry.Date);

        if (member.LastStreakEntryId == openEntry.Id)
        {
            // Defensive: the vote endpoint already rejects a second vote on the same question.
            if (member.FreezeUsedEntryId != openEntry.Id)
                return BuildUpdate(member.CurrentStreak, member.CurrentStreak, member.BestStreak);

            // The close-of-cycle tick froze this cycle while the vote was on its way: give
            // the freeze back and count the vote instead.
            member.StreakFreezes = Math.Min(StreakFreezeRules.MaxHeld, member.StreakFreezes + 1);
            member.FreezeUsedEntryId = null;
            member.LastStreakEntryId = previousEntryId;
        }
        if (member.LostStreakEntryId == openEntry.Id)
        {
            // Same race when the tick recorded the cycle as lost.
            member.LostStreakValue = null;
            member.LostStreakEntryId = null;
        }
        var previous = Effective(member, openEntry.Id, previousEntryId);
        var current = previous + 1;

        member.CurrentStreak = current;
        member.BestStreak = Math.Max(member.BestStreak, current);
        member.LastStreakEntryId = openEntry.Id;

        // A personal record across all groups: titles unlock forever, and the one-off tier and
        // milestone coins are paid, only the first time a streak is reached (§17.15).
        var isNewRecord = current > member.User.HighestStreakEver;
        member.User.HighestStreakEver = Math.Max(member.User.HighestStreakEver, current);

        // With anonymous votes (§17.20) nothing others can see changes before the cycle
        // closes: the frame switch waits for CloseCycleAsync, and there's no chat message.
        var anonymousVotes = openEntry.Question?.Metadata.AnonymousVotes == true;
        if (current >= StreakTiers.All[0].MinDays && !anonymousVotes)
            ApplyStreakFrameOnce(member.User);

        // Body keeps the Spanish text; readers get it in their own language (ChatService).
        var chatBody = anonymousVotes
            ? null
            : StreakTiers.ChatMessage(AppLanguages.Default, member.User.Username, current);
        if (chatBody != null)
            context.ChatMessages.Add(
                new ChatMessage
                {
                    Body = chatBody,
                    StreakUsername = member.User.Username,
                    StreakDays = current,
                    DailyEntryId = openEntry.Id,
                    UserId = null,
                    CreatedAt = DailyClock.UtcNow(clock),
                }
            );

        await context.SaveChangesAsync();
        return BuildUpdate(previous, current, member.BestStreak, isNewRecord);
    }

    // ==========================================
    // READS
    // ==========================================
    public async Task<Dictionary<int, VisibleStreak>> GetVisibleStreaksAsync(int groupId, int viewerId)
    {
        var open = await GetOpenCycleAsync(groupId);
        var members = await context.GroupMembers.Where(m => m.GroupId == groupId).ToListAsync();
        return members.ToDictionary(m => m.UserId, m => Visible(m, open, viewerId));
    }

    public async Task<Dictionary<int, int>> GetMyEffectiveStreaksByGroupAsync(int userId)
    {
        var memberships = await context.GroupMembers
            .Where(m => m.UserId == userId && m.CurrentStreak > 0)
            .ToListAsync();
        if (memberships.Count == 0)
            return [];

        // The last two activated entries of each group in one query (see Effective).
        var groupIds = memberships.Select(m => m.GroupId).ToList();
        var lastTwo = await context
            .DailyEntries.Where(d => groupIds.Contains(d.GroupId) && d.ActivatedAt != null)
            .GroupBy(d => d.GroupId)
            .Select(g => new
            {
                GroupId = g.Key,
                Ids = g.OrderByDescending(d => d.Date).Select(d => d.Id).Take(2).ToList(),
            })
            .ToDictionaryAsync(x => x.GroupId, x => x.Ids);

        return memberships.ToDictionary(
            m => m.GroupId,
            m =>
            {
                var ids = lastTwo.GetValueOrDefault(m.GroupId) ?? [];
                return Effective(m, ids.Count > 0 ? ids[0] : null, ids.Count > 1 ? ids[1] : null);
            }
        );
    }

    public async Task<int?> GetCrownHolderAsync(int groupId)
    {
        // The crown is the same for everyone, so it goes by the streaks as others see them
        // (from 3 days, today's anonymous votes not counted yet, §17.20).
        var open = await GetOpenCycleAsync(groupId);
        var members = await context.GroupMembers.Where(m => m.GroupId == groupId).ToListAsync();
        var streaks = members
            .Select(m => (member: m, visible: Visible(m, open, viewerId: null)))
            .Where(x => x.visible.Current > 0)
            .ToList();
        if (streaks.Count == 0)
            return null;

        var top = streaks.Max(x => x.visible.Current);
        var tiedRows = streaks.Where(x => x.visible.Current == top).ToList();
        if (tiedRows.Count == 1)
            return tiedRows[0].member.UserId;

        // Tie: whoever reached that streak first, i.e. cast the vote that got them there earliest.
        // A hidden vote of today's didn't get them there: the previous cycle's did.
        var reachedAt = tiedRows.ToDictionary(
            x => x.member.UserId,
            x => x.visible.HidesTodaysVote ? open.PreviousId!.Value : x.member.LastStreakEntryId!.Value
        );
        var tied = tiedRows.Select(x => x.member).ToList();
        var entryIds = reachedAt.Values.Distinct().ToList();
        var questionByEntry = await context
            .DailyEntries.Where(d => entryIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.QuestionId);
        var userIds = tied.Select(m => m.UserId).ToList();
        var questionIds = questionByEntry.Values.Distinct().ToList();
        var voteTimes = await context
            .Votes.Where(v => !v.IsLate && userIds.Contains(v.UserId) && questionIds.Contains(v.QuestionId))
            .GroupBy(v => new { v.UserId, v.QuestionId })
            .Select(g => new { g.Key.UserId, g.Key.QuestionId, At = g.Min(v => v.DateResponded) })
            .ToListAsync();

        return tied
            .OrderBy(m =>
                voteTimes.FirstOrDefault(v =>
                    v.UserId == m.UserId && v.QuestionId == questionByEntry[reachedAt[m.UserId]]
                )?.At ?? DateTime.MaxValue
            )
            .ThenBy(m => m.JoinedAt)
            .First()
            .UserId;
    }

    public async Task<MyStreakDto> GetMyStreakAsync(int groupId, int userId)
    {
        var member = await context.GroupMembers.FirstOrDefaultAsync(m =>
            m.GroupId == groupId && m.UserId == userId
        );
        if (member == null)
            return WithPrices(new MyStreakDto());

        var month = CurrentMonthKey();
        if (StreakFreezeRules.GrantMonthlyFreeze(member, month))
            await context.SaveChangesAsync();

        var (openId, previousId) = await GetLastTwoActivatedEntryIdsAsync(groupId);
        var current = Effective(member, openId, previousId);

        var giftFrom = member.FreezeGiftFromUserId is int giverId
            ? await context.Users.Where(u => u.Id == giverId).Select(u => u.Username).FirstOrDefaultAsync()
            : null;

        return WithPrices(
            new MyStreakDto
            {
                Current = current,
                Best = member.BestStreak,
                // The stored counter keeps the lost value until the notice is dismissed.
                LostStreak =
                    current == 0 && member.CurrentStreak >= MinLostStreakToNotify
                        ? member.CurrentStreak
                        : null,
                Freezes = member.StreakFreezes,
                FreezeSavedStreak = member.FreezeUsedEntryId != null && current > 0 ? current : null,
                FreezeGiftFrom = giftFrom,
                RepairableStreak = RepairableStreak(member, previousId, month),
            }
        );
    }

    public async Task DismissFreezeNoticeAsync(int groupId, int userId) =>
        await context
            .GroupMembers.Where(m => m.GroupId == groupId && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.FreezeUsedEntryId, (int?)null));

    public async Task DismissGiftNoticeAsync(int groupId, int userId) =>
        await context
            .GroupMembers.Where(m => m.GroupId == groupId && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.FreezeGiftFromUserId, (int?)null));

    // ==========================================
    // CLOSE OF CYCLE (rama 35, §17.9)
    // ==========================================
    public async Task CloseCycleAsync(int groupId, DateOnly openedDate)
    {
        var closedIds = await context
            .DailyEntries.Where(d => d.GroupId == groupId && d.ActivatedAt != null && d.Date < openedDate)
            .OrderByDescending(d => d.Date)
            .Select(d => d.Id)
            .Take(2)
            .ToListAsync();
        if (closedIds.Count == 0)
            return;
        await ApplyDeferredFramesAsync(groupId, closedIds[0]);
        if (closedIds.Count < 2)
            return; // no streak can span the closed cycle yet

        var (closedId, beforeClosedId) = (closedIds[0], closedIds[1]);

        // Alive until now and not extended by the closed cycle = missed it.
        var missed = await context
            .GroupMembers.Where(m =>
                m.GroupId == groupId && m.LastStreakEntryId == beforeClosedId && m.CurrentStreak > 0
            )
            .ToListAsync();
        if (missed.Count == 0)
            return;

        var month = CurrentMonthKey();
        foreach (var member in missed)
        {
            StreakFreezeRules.GrantMonthlyFreeze(member, month);
            if (member.StreakFreezes > 0)
            {
                // Kept, but the frozen cycle doesn't add to it.
                member.StreakFreezes--;
                member.LastStreakEntryId = closedId;
                member.FreezeUsedEntryId = closedId;
            }
            else
            {
                member.LostStreakValue = member.CurrentStreak;
                member.LostStreakEntryId = closedId;
            }
        }
        await context.SaveChangesAsync();
    }

    // The switch to the streak frame that a vote on a question with anonymous votes held back
    // (RegisterVoteAsync) happens once that cycle closes, together for everyone (§17.20).
    private async Task ApplyDeferredFramesAsync(int groupId, int closedId)
    {
        var anonymous = await context
            .DailyEntries.Where(d => d.Id == closedId)
            .Select(d => d.Question.Metadata.AnonymousVotes)
            .FirstOrDefaultAsync();
        if (!anonymous)
            return;

        var reached = await context
            .GroupMembers.Include(m => m.User)
            .Where(m =>
                m.GroupId == groupId
                && m.LastStreakEntryId == closedId
                && m.CurrentStreak >= StreakTiers.All[0].MinDays
                && !m.User.StreakFrameAutoApplied
            )
            .ToListAsync();
        if (reached.Count == 0)
            return;
        reached.ForEach(m => ApplyStreakFrameOnce(m.User));
        await context.SaveChangesAsync();
    }

    // ==========================================
    // PURCHASES (rama 35, §17.9)
    // ==========================================
    public async Task<StreakPurchaseResult> BuyFreezeAsync(int groupId, int buyerId, int receiverId, bool useOwned = false)
    {
        if (buyerId != receiverId && !await IsMemberAsync(groupId, buyerId))
            return StreakPurchaseResult.InvalidTarget;

        await using var transaction = await context.Database.BeginTransactionAsync();
        var receiver = await LockMemberAsync(groupId, receiverId);
        if (receiver == null)
            return StreakPurchaseResult.InvalidTarget;

        StreakFreezeRules.GrantMonthlyFreeze(receiver, CurrentMonthKey());
        if (receiver.StreakFreezes >= StreakFreezeRules.MaxHeld)
        {
            // Keep the free freeze just granted.
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return StreakPurchaseResult.FreezeLimitReached;
        }

        var isGift = buyerId != receiverId;
        // From the inventory (rama 45) or paid in place.
        var paid = useOwned
            ? await inventoryService.TryConsumeAsync(buyerId, InventoryItem.StreakFreeze)
            : await coinService.SpendAsync(
                buyerId,
                isGift ? CoinReason.StreakFreezeGift : CoinReason.StreakFreeze,
                StreakFreezeRules.FreezePrice,
                groupId,
                null
            );
        if (!paid)
            return useOwned ? StreakPurchaseResult.NoneOwned : StreakPurchaseResult.NotEnoughCoins;

        receiver.StreakFreezes++;
        if (isGift)
            receiver.FreezeGiftFromUserId = buyerId;
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        return StreakPurchaseResult.Success;
    }

    public async Task<StreakPurchaseResult> RepairAsync(int groupId, int userId, bool useOwned = false)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        var member = await LockMemberAsync(groupId, userId);
        if (member == null)
            return StreakPurchaseResult.InvalidTarget;

        var month = CurrentMonthKey();
        var (openId, previousId) = await GetLastTwoActivatedEntryIdsAsync(groupId);
        if (RepairableStreak(member, previousId, month) is not int lost)
            return member.LostStreakEntryId == previousId && member.LastRepairMonth >= month
                ? StreakPurchaseResult.RepairLimitReached
                : StreakPurchaseResult.NotRepairable;

        // From the inventory (rama 45) or paid in place. The window and the monthly limit
        // above apply either way.
        var paid = useOwned
            ? await inventoryService.TryConsumeAsync(userId, InventoryItem.StreakRepair)
            : await coinService.SpendAsync(
                userId,
                CoinReason.StreakRepair,
                StreakFreezeRules.RepairPrice,
                groupId,
                member.LostStreakEntryId
            );
        if (!paid)
            return useOwned ? StreakPurchaseResult.NoneOwned : StreakPurchaseResult.NotEnoughCoins;

        // Back to the lost value, plus today's vote if it already started a new streak.
        // The missed cycle itself isn't added.
        var current = Effective(member, openId, previousId);
        member.CurrentStreak = lost + current;
        member.LastStreakEntryId = current > 0 ? openId : previousId;
        member.BestStreak = Math.Max(member.BestStreak, member.CurrentStreak);
        member.LostStreakValue = null;
        member.LostStreakEntryId = null;
        member.LastRepairMonth = month;

        var user = await context.Users.FirstAsync(u => u.Id == userId);
        user.HighestStreakEver = Math.Max(user.HighestStreakEver, member.CurrentStreak);

        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        return StreakPurchaseResult.Success;
    }

    public async Task DismissLostStreakAsync(int groupId, int userId)
    {
        var member = await context.GroupMembers.FirstOrDefaultAsync(m =>
            m.GroupId == groupId && m.UserId == userId
        );
        if (member == null)
            return;

        var (openId, previousId) = await GetLastTwoActivatedEntryIdsAsync(groupId);
        if (Effective(member, openId, previousId) > 0)
            return; // not lost — nothing to acknowledge

        member.CurrentStreak = 0;
        member.LastStreakEntryId = null;
        await context.SaveChangesAsync();
    }

    public async Task<MemberStatsDto?> GetMemberStatsAsync(int groupId, int userId, int viewerId)
    {
        var member = await context
            .GroupMembers.Include(m => m.User)
            .Include(m => m.Group)
            .FirstOrDefaultAsync(m => m.GroupId == groupId && m.UserId == userId);
        if (member == null)
            return null;

        var entries = await LoadActivatedEntriesAsync(groupId);
        var votedQuestionIds = await context
            .Votes.Where(v => !v.IsLate && v.UserId == userId && v.Question.GroupId == groupId)
            .Select(v => v.QuestionId)
            .Distinct()
            .ToListAsync();
        var voted = votedQuestionIds.ToHashSet();

        // Today's vote on a question with anonymous votes shows to others once it closes (§17.20).
        var open = await GetOpenCycleAsync(groupId);
        var visible = Visible(member, open, viewerId);
        if (visible.HidesTodaysVote && entries.Count > 0)
            voted.Remove(entries[^1].QuestionId);

        // An entry counts towards participation if its cycle was still open when the member
        // joined. The open entry counts only once voted, so not having voted yet today
        // doesn't lower the percentage.
        int active = 0, votedActive = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var hasVoted = voted.Contains(entries[i].QuestionId);
            var isOpen = i == entries.Count - 1;
            var counts = isOpen ? hasVoted : entries[i + 1].ActivatedAt > member.JoinedAt;
            if (!counts)
                continue;
            active++;
            if (hasVoted)
                votedActive++;
        }

        // Every kind of guess counts: author, chooser and flash launcher (§17.17).
        var guesses = await context
            .AuthorGuesses.Where(g =>
                g.UserId == userId && g.DailyEntry.GroupId == groupId && g.GuessedUserId != null
            )
            .Select(g => g.IsCorrect)
            .ToListAsync();
        guesses.AddRange(
            await context
                .FlashGuesses.Where(g =>
                    g.UserId == userId && g.FlashEntry.GroupId == groupId && g.GuessedUserId != null
                )
                .Select(g => g.IsCorrect)
                .ToListAsync()
        );

        var duels = await GetDuelRecordAsync(groupId, userId, open.OpenId);

        return new MemberStatsDto
        {
            GroupId = groupId,
            GroupName = member.Group.Name,
            UserId = userId,
            Username = member.User.Username,
            AvatarUrl = member.User.AvatarUrl,
            FrameColor = member.User.FrameColor,
            CurrentStreak = visible.Current,
            BestStreak = visible.VisibleBest(member.BestStreak),
            HasCrown = await GetCrownHolderAsync(groupId) == userId,
            Title = StreakTiers.DisplayedTitle(
                visible.VisibleHighestEver(member.User.HighestStreakEver),
                member.User.SelectedTitleKey
            ),
            Look = DTOs.Shop.LookDto.From(member.User),
            JoinedAt = member.JoinedAt,
            TotalVotes = voted.Count,
            ActiveQuestions = active,
            ParticipationPercent = active == 0 ? 0 : (int)Math.Round(100.0 * votedActive / active),
            QuestionsCreated = await context.Questions.CountAsync(q =>
                q.GroupId == groupId && q.CreatorId == userId
            ),
            GuessesMade = guesses.Count,
            GuessesCorrect = guesses.Count(correct => correct),
            DuelsWon = duels.Count(o => o == DuelOutcome.Won),
            DuelsDrawn = duels.Count(o => o == DuelOutcome.Drawn),
            DuelsLost = duels.Count(o => o == DuelOutcome.Lost),
        };
    }

    // How each closed duel (§17.15 item 6) the member fought in the group ended. A daily duel
    // is closed once the next question opened; a flash one once its 24 h are over. Open duels
    // stay out so the record doesn't move with every vote, and votes cast late still count. A
    // time capsule (rama 50) counts only once it has opened, or the record would give it away.
    private async Task<List<DuelOutcome>> GetDuelRecordAsync(int groupId, int userId, int? openEntryId)
    {
        var nowUtc = DailyClock.UtcNow(clock);
        var dailyQuestions = await context
            .DailyEntries.Where(d =>
                d.GroupId == groupId
                && d.ActivatedAt != null
                && d.Id != openEntryId
                && (d.ResultsHiddenUntil == null || d.ResultsHiddenUntil <= nowUtc)
                && d.SelectionKind != SelectionKind.Auto
                && d.Question.Type == QuestionType.Deathmatch
            )
            .Select(d => d.Question)
            .ToListAsync();
        var flashQuestions = await context
            .FlashEntries.Where(f =>
                f.GroupId == groupId
                && f.ClosesAt <= nowUtc
                && (f.ResultsHiddenUntil == null || f.ResultsHiddenUntil <= nowUtc)
                && f.Question.Type == QuestionType.Deathmatch
            )
            .Select(f => f.Question)
            .ToListAsync();

        var opponents = new Dictionary<int, int>(); // question id → opponent id
        foreach (var question in dailyQuestions.Concat(flashQuestions))
        {
            if (DuelRules.Duelists(question) is not (int first, int second))
                continue;
            if (first == userId)
                opponents[question.Id] = second;
            else if (second == userId)
                opponents[question.Id] = first;
        }
        if (opponents.Count == 0)
            return [];

        var questionIds = opponents.Keys.ToList();
        var tallies = await context
            .Votes.Where(v => questionIds.Contains(v.QuestionId) && v.SelectedTargetUserId != null)
            .GroupBy(v => new { v.QuestionId, v.SelectedTargetUserId })
            .Select(g => new { g.Key.QuestionId, g.Key.SelectedTargetUserId, Count = g.Count() })
            .ToListAsync();

        int VotesFor(int questionId, int side) =>
            tallies.Where(t => t.QuestionId == questionId && t.SelectedTargetUserId == side).Sum(t => t.Count);

        return opponents
            .Select(pair => DuelRules.Outcome(VotesFor(pair.Key, userId), VotesFor(pair.Key, pair.Value)))
            .OfType<DuelOutcome>()
            .ToList();
    }

    public async Task<List<MemberStatsDto>> GetUserGroupStatsAsync(int userId)
    {
        var groupIds = await context
            .GroupMembers.Where(m => m.UserId == userId)
            .OrderBy(m => m.JoinedAt)
            .Select(m => m.GroupId)
            .ToListAsync();

        var stats = new List<MemberStatsDto>();
        foreach (var groupId in groupIds)
        {
            var s = await GetMemberStatsAsync(groupId, userId, viewerId: userId);
            if (s != null)
                stats.Add(s);
        }
        return stats;
    }

    public async Task<int> GetHighestStreakAsync(int userId)
    {
        var memberships = await context.GroupMembers.Where(m => m.UserId == userId).ToListAsync();

        var highest = 0;
        foreach (var member in memberships.Where(m => m.CurrentStreak > highest))
        {
            var (openId, previousId) = await GetLastTwoActivatedEntryIdsAsync(member.GroupId);
            highest = Math.Max(highest, Effective(member, openId, previousId));
        }
        return highest;
    }

    // ==========================================
    // RECALCULATION / BACKFILL
    // ==========================================
    public async Task RecalculateMemberAsync(int groupId, int userId)
    {
        var member = await context.GroupMembers.FirstOrDefaultAsync(m =>
            m.GroupId == groupId && m.UserId == userId
        );
        if (member == null)
            return;

        var entries = await LoadActivatedEntriesAsync(groupId);
        var votedQuestionIds = (
            await context
                .Votes.Where(v => !v.IsLate && v.UserId == userId && v.Question.GroupId == groupId)
                .Select(v => v.QuestionId)
                .Distinct()
                .ToListAsync()
        ).ToHashSet();

        ApplyHistory(member, entries, votedQuestionIds);
        var user = await context.Users.FindAsync(userId);
        if (user != null)
            user.HighestStreakEver = Math.Max(user.HighestStreakEver, member.BestStreak);
        await context.SaveChangesAsync();
    }

    public async Task BackfillAsync()
    {
        // Members never computed: no streak ever recorded. Cheap to redo for members
        // without votes, so this needs no separate "already backfilled" marker.
        var pending = await context
            .GroupMembers.Where(m => m.BestStreak == 0 && m.LastStreakEntryId == null)
            .ToListAsync();

        foreach (var group in pending.GroupBy(m => m.GroupId))
        {
            var entries = await LoadActivatedEntriesAsync(group.Key);
            if (entries.Count == 0)
                continue;

            var userIds = group.Select(m => m.UserId).ToList();
            var votes = await context
                .Votes.Where(v => !v.IsLate && v.Question.GroupId == group.Key && userIds.Contains(v.UserId))
                .Select(v => new { v.UserId, v.QuestionId })
                .Distinct()
                .ToListAsync();
            var votesByUser = votes
                .GroupBy(v => v.UserId)
                .ToDictionary(g => g.Key, g => g.Select(v => v.QuestionId).ToHashSet());

            foreach (var member in group)
                ApplyHistory(member, entries, votesByUser.GetValueOrDefault(member.UserId) ?? []);
        }
        await context.SaveChangesAsync();

        // Unlocked titles follow the best streak ever reached in any group.
        var bestByUser = await context
            .GroupMembers.GroupBy(m => m.UserId)
            .Select(g => new { UserId = g.Key, Best = g.Max(m => m.BestStreak) })
            .Where(x => x.Best > 0)
            .ToListAsync();
        var bestUserIds = bestByUser.Select(x => x.UserId).ToList();
        var usersToRaise = await context.Users.Where(u => bestUserIds.Contains(u.Id)).ToListAsync();
        foreach (var u in usersToRaise)
            u.HighestStreakEver = Math.Max(u.HighestStreakEver, bestByUser.First(x => x.UserId == u.Id).Best);
        await context.SaveChangesAsync();

        // One-time switch to the streak frame for anyone already at ≥ 3 days.
        var candidates = await context
            .GroupMembers.Include(m => m.User)
            .Where(m => !m.User.StreakFrameAutoApplied && m.CurrentStreak >= StreakTiers.All[0].MinDays)
            .ToListAsync();

        foreach (var member in candidates)
        {
            if (member.User.StreakFrameAutoApplied)
                continue;
            var (openId, previousId) = await GetLastTwoActivatedEntryIdsAsync(member.GroupId);
            if (Effective(member, openId, previousId) >= StreakTiers.All[0].MinDays)
                ApplyStreakFrameOnce(member.User);
        }
        await context.SaveChangesAsync();

        logger.LogInformation(
            "Streak backfill: {Members} members computed, {Frames} frame candidates checked",
            pending.Count,
            candidates.Count
        );
    }

    // ==========================================
    // PUSHES BEFORE THE CYCLE CLOSES: "STREAK IN DANGER" AND THE VOTE REMINDER
    // ==========================================
    public async Task SendPreCloseRemindersAsync()
    {
        var nowUtc = DailyClock.UtcNow(clock);
        var month = CurrentMonthKey();
        var maxLead = TimeSpan.FromHours(NotificationPreferencesDto.AllowedStreakDangerHours.Max());

        // Open entry per group = latest activated one. Only groups whose cycle closes
        // within the largest allowed lead time are candidates.
        var openEntries = await context
            .DailyEntries.Where(d => d.ActivatedAt != null)
            .GroupBy(d => d.GroupId)
            .Select(g => g.OrderByDescending(d => d.Date).First())
            .ToListAsync();
        var groupIds = openEntries.Select(e => e.GroupId).ToList();
        var groups = await context.Groups.Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id);

        foreach (var open in openEntries)
        {
            var group = groups[open.GroupId];
            var closesAt = DailyClock.ToUtc(open.Date.AddDays(1), group.DailyQuestionTime);
            if (nowUtc >= closesAt || closesAt - nowUtc > maxLead)
                continue;

            var previousId = await GetPreviousActivatedEntryIdAsync(open.GroupId, open.Date);

            // An on-time vote stamps the open entry on the member (RegisterVoteAsync), so
            // everyone else hasn't voted it. Whoever was already reminded of it is left alone.
            var allMembers = await context.GroupMembers.Where(m => m.GroupId == open.GroupId).ToListAsync();
            var votedCount = allMembers.Count(m => m.LastStreakEntryId == open.Id);
            var members = allMembers
                .Where(m =>
                    !m.NotificationsMuted
                    && m.LastStreakEntryId != open.Id
                    && m.StreakDangerNotifiedEntryId != open.Id
                    && m.VoteReminderEntryId != open.Id
                )
                .ToList();
            if (members.Count == 0)
                continue;

            var userIds = members.Select(m => m.UserId).ToList();
            var prefs = await context
                .NotificationPreferences.Where(p => userIds.Contains(p.UserId))
                .ToDictionaryAsync(p => p.UserId);

            foreach (var member in members)
            {
                var pref = prefs.GetValueOrDefault(member.UserId);
                var lead = TimeSpan.FromHours(pref?.StreakDangerHoursBefore ?? 3);
                if (closesAt - nowUtc > lead)
                    continue;

                // Alive but not yet extended today: last counted entry is the previous one.
                var streakInDanger =
                    previousId != null
                    && member.LastStreakEntryId == previousId
                    && member.CurrentStreak >= MinStreakForDangerPush;

                if (streakInDanger && pref is not { StreakDanger: false })
                {
                    member.StreakDangerNotifiedEntryId = open.Id;
                    await context.SaveChangesAsync();

                    _ = notificationService.SendStreakDangerAsync(
                        open.GroupId,
                        member.UserId,
                        group.Name,
                        member.CurrentStreak,
                        group.DailyQuestionTime,
                        freezeCovers: StreakFreezeRules.FreezesIncludingMonthly(member, month) > 0
                    );
                    continue;
                }

                // Vote reminder (rama 61): everyone else who hasn't voted — no streak worth the
                // danger push, or that push turned off. Members who haven't opened the group
                // for a week are left to the daily new-question push.
                if (pref is { VoteReminder: false })
                    continue;
                if (nowUtc - (member.LastSeenAt ?? member.JoinedAt) > VoteReminderActiveWindow)
                    continue;

                member.VoteReminderEntryId = open.Id;
                await context.SaveChangesAsync();

                _ = notificationService.SendVoteReminderAsync(
                    open.GroupId,
                    member.UserId,
                    group.Name,
                    group.DailyQuestionTime,
                    votedCount,
                    allMembers.Count
                );
            }
        }
    }

    // ==========================================
    // HELPERS
    // ==========================================

    // A stored streak is alive only while its last counted entry is the open entry or
    // the one activated right before it; anything older means an active question closed
    // without the member's vote. Not-activated cycles never create entries, so frozen
    // days are skipped naturally.
    private static int Effective(GroupMember member, int? openId, int? previousId) =>
        member.LastStreakEntryId is int last && (last == openId || last == previousId)
            ? member.CurrentStreak
            : 0;

    // The open entry, the one before it and whether the open one has anonymous votes.
    private sealed record OpenCycle(int? OpenId, int? PreviousId, bool AnonymousVotes);

    private async Task<OpenCycle> GetOpenCycleAsync(int groupId)
    {
        var rows = await context
            .DailyEntries.Where(d => d.GroupId == groupId && d.ActivatedAt != null)
            .OrderByDescending(d => d.Date)
            .Select(d => new { d.Id, d.Question.Metadata.AnonymousVotes })
            .Take(2)
            .ToListAsync();
        return new OpenCycle(
            rows.Count > 0 ? rows[0].Id : null,
            rows.Count > 1 ? rows[1].Id : null,
            rows.Count > 0 && rows[0].AnonymousVotes
        );
    }

    // The streak a viewer is shown (§17.20). The member sees their own as it is. Others see
    // it without today's vote when today's question has anonymous votes (it shows once the
    // cycle closes, for everyone at once), and not at all below 3 days. viewerId null = how
    // everyone else sees it (the crown).
    private static VisibleStreak Visible(GroupMember member, OpenCycle open, int? viewerId)
    {
        var stored = Effective(member, open.OpenId, open.PreviousId);
        if (member.UserId == viewerId)
            return new VisibleStreak(stored, false, stored);

        var hidesToday = open.AnonymousVotes && stored > 0 && member.LastStreakEntryId == open.OpenId;
        var shown = hidesToday ? stored - 1 : stored;
        return new VisibleStreak(shown >= VisibleStreak.MinShownToOthers ? shown : 0, hidesToday, stored);
    }

    // Walks the group's activated entries in order. The open entry can still be voted
    // on, so an unvoted open entry doesn't reset the streak.
    private static void ApplyHistory(GroupMember member, List<EntryRow> entries, HashSet<int> votedQuestionIds)
    {
        int current = 0, best = 0;
        int? last = null;

        for (var i = 0; i < entries.Count; i++)
        {
            if (votedQuestionIds.Contains(entries[i].QuestionId))
            {
                current++;
                best = Math.Max(best, current);
                last = entries[i].Id;
            }
            else if (i < entries.Count - 1)
            {
                current = 0;
                last = null;
            }
        }

        member.CurrentStreak = current;
        member.BestStreak = Math.Max(member.BestStreak, best);
        member.LastStreakEntryId = last;
    }

    // The lost streak can be bought back while the missed entry is the last closed one
    // (i.e. until the next cycle closes), once per month per group.
    private static int? RepairableStreak(GroupMember member, int? previousId, int monthKey) =>
        member.LostStreakEntryId is int lostAt
        && lostAt == previousId
        && member.LostStreakValue >= StreakFreezeRules.MinLostStreak
        && member.LastRepairMonth < monthKey
            ? member.LostStreakValue
            : null;

    private int CurrentMonthKey() => StreakFreezeRules.MonthKey(DailyClock.Today(clock));

    private static MyStreakDto WithPrices(MyStreakDto dto)
    {
        dto.MaxFreezes = StreakFreezeRules.MaxHeld;
        dto.FreezePrice = StreakFreezeRules.FreezePrice;
        dto.RepairPrice = StreakFreezeRules.RepairPrice;
        return dto;
    }

    private async Task<bool> IsMemberAsync(int groupId, int userId) =>
        await context.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == userId);

    // Loads the member row locked for the rest of the transaction, so two purchases for the
    // same member can't both pass the freeze limit.
    private async Task<GroupMember?> LockMemberAsync(int groupId, int userId)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"GroupMembers\" WHERE \"GroupId\" = {groupId} AND \"UserId\" = {userId} FOR UPDATE"
        );
        return await context.GroupMembers.FirstOrDefaultAsync(m => m.GroupId == groupId && m.UserId == userId);
    }

    private static void ApplyStreakFrameOnce(User user)
    {
        if (user.StreakFrameAutoApplied)
            return;
        user.StreakFrameAutoApplied = true;
        user.FrameColor = FrameColors.Streak;
    }

    private static StreakUpdateDto BuildUpdate(int previous, int current, int best, bool isNewRecord = false)
    {
        var tier = StreakTiers.TierFor(current);
        var next = StreakTiers.NextTier(current);
        return new StreakUpdateDto
        {
            Previous = previous,
            Current = current,
            Best = best,
            TierKey = tier?.Key,
            TierTitle = tier?.Title,
            TierMaterial = tier?.Material,
            IsTierUp = current > previous && StreakTiers.IsTierStart(current),
            TitleUnlocked = isNewRecord && StreakTiers.IsTierStart(current),
            IsNewRecord = isNewRecord,
            MilestoneLabel = current > previous ? StreakTiers.Milestones.GetValueOrDefault(current)?.ToString() : null,
            NextTierKey = next?.Key,
            NextTierTitle = next?.Title,
            NextTierMaterial = next?.Material,
            NextTierAt = next?.MinDays,
            DaysToNextTier = next == null ? null : next.MinDays - current,
        };
    }

    private async Task<List<EntryRow>> LoadActivatedEntriesAsync(int groupId) =>
        await context
            .DailyEntries.Where(d => d.GroupId == groupId && d.ActivatedAt != null)
            .OrderBy(d => d.Date)
            .Select(d => new EntryRow(d.Id, d.QuestionId, d.Date, d.ActivatedAt!.Value, d.SelectorUserId))
            .ToListAsync();

    private async Task<(int? openId, int? previousId)> GetLastTwoActivatedEntryIdsAsync(int groupId)
    {
        var ids = await context
            .DailyEntries.Where(d => d.GroupId == groupId && d.ActivatedAt != null)
            .OrderByDescending(d => d.Date)
            .Select(d => d.Id)
            .Take(2)
            .ToListAsync();
        return (ids.Count > 0 ? ids[0] : null, ids.Count > 1 ? ids[1] : null);
    }

    private async Task<int?> GetPreviousActivatedEntryIdAsync(int groupId, DateOnly openDate) =>
        await context
            .DailyEntries.Where(d => d.GroupId == groupId && d.ActivatedAt != null && d.Date < openDate)
            .OrderByDescending(d => d.Date)
            .Select(d => (int?)d.Id)
            .FirstOrDefaultAsync();
}
