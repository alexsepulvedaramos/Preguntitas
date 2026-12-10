using Microsoft.EntityFrameworkCore;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Enums;

namespace VayaPreguntita.API.Data;

// One-off data fixes run once at startup, after the migrations. Each one is idempotent and
// does nothing once its moment has passed; delete it once it has run in production.
public static class OneOffFixes
{
    // Developer, 2026-12-10: the open daily question about «la muchacha turca» gets the new
    // «nobody can vote for themselves» switch (§4.6), and whoever voted for themselves votes
    // again. Their streak keeps today's vote (LastStreakEntryId stays on the entry), so not
    // voting again costs them nothing, and voting again doesn't count it twice.
    //
    // Acts only on the group's latest activated entry while it's still open, and only when
    // exactly one open question matches. Idempotent: once the switch is on it no longer matches.
    public static async Task<int> ForbidSelfVotesOnTurkishGirlQuestionAsync(
        AppDbContext db,
        DateTime nowUtc,
        ILogger logger
    )
    {
        var since = nowUtc.AddHours(-24);
        var candidates = await db
            .DailyEntries.Include(d => d.Question)
            .Where(d =>
                d.ActivatedAt != null
                && d.ActivatedAt > since
                && EF.Functions.ILike(d.Question.Text, "%turc%")
                && (
                    d.Question.Type == QuestionType.Superlative
                    || d.Question.Type == QuestionType.SecretPairing
                    || d.Question.Type == QuestionType.Deathmatch
                )
            )
            .ToListAsync();

        // Still open = nothing activated after it in its group.
        var open = new List<DailyEntry>();
        foreach (var entry in candidates.Where(d => !d.Question.Metadata.NoSelfVote))
        {
            var newer = await db.DailyEntries.AnyAsync(d =>
                d.GroupId == entry.GroupId && d.ActivatedAt != null && d.ActivatedAt > entry.ActivatedAt
            );
            if (!newer)
                open.Add(entry);
        }

        if (open.Count != 1)
        {
            if (open.Count > 1)
                logger.LogWarning("Self-vote fix skipped: {Count} open questions match.", open.Count);
            return 0;
        }

        var target = open[0];
        var question = target.Question;
        var memberCount = await db.GroupMembers.CountAsync(m => m.GroupId == target.GroupId);
        var votes = await db.Votes.Where(v => v.QuestionId == question.Id && !v.IsLate).ToListAsync();

        var selfVoters = votes
            .GroupBy(v => v.UserId)
            .Where(g => IsSelfVote(question, g.Key, g.ToList(), memberCount))
            .Select(g => g.Key)
            .ToHashSet();

        // The switch goes on whether or not anyone voted for themselves.
        question.Metadata = CopyWithNoSelfVote(question.Metadata);

        // Their votes go (reactions to them cascade); a vote change already used is given back.
        db.Votes.RemoveRange(votes.Where(v => selfVoters.Contains(v.UserId)));
        db.VoteChanges.RemoveRange(
            db.VoteChanges.Where(c => c.QuestionId == question.Id && selfVoters.Contains(c.UserId))
        );

        await db.SaveChangesAsync();
        logger.LogInformation(
            "Self-vote fix: question {QuestionId} in group {GroupId}, {Count} votes reset.",
            question.Id,
            target.GroupId,
            selfVoters.Count
        );
        return selfVoters.Count;
    }

    private static bool IsSelfVote(Question question, int voterId, List<Vote> votes, int memberCount) =>
        question.Type switch
        {
            QuestionType.Superlative => votes.Any(v => v.SelectedTargetUserId == voterId),
            // In a 2-member group every pair includes you (§4.6).
            QuestionType.SecretPairing => memberCount >= 3 && votes.Any(v => v.SelectedTargetUserId == voterId),
            QuestionType.Deathmatch => question.Metadata.Teams.Any(team =>
                team.Contains(voterId) && votes.Any(v => v.SelectedTargetUserId is int t && team.Contains(t))
            ),
            _ => false,
        };

    // A new instance so EF sees the owned JSON value change.
    private static QuestionMetadata CopyWithNoSelfVote(QuestionMetadata m) =>
        new()
        {
            AllowNobody = m.AllowNobody,
            BlacklistedUserIds = [.. m.BlacklistedUserIds],
            AllowOther = m.AllowOther,
            RangeMin = m.RangeMin,
            RangeMax = m.RangeMax,
            TargetUserId = m.TargetUserId,
            MinSelections = m.MinSelections,
            MaxSelections = m.MaxSelections,
            Teams = [.. m.Teams.Select(t => t.ToList())],
            NoSelfVote = true,
            AnonymousAuthor = m.AnonymousAuthor,
            AnonymousVotes = m.AnonymousVotes,
            CapsuleDays = m.CapsuleDays,
        };
}
