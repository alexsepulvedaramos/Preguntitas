using VayaPreguntita.API.DTOs.Questions;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Enums;

namespace VayaPreguntita.API.Helpers;

// The extras of a daily/pool question (§17.19): anonymous author, anonymous votes and a time
// capsule. They cost what they cost on a flash, are paid by the author when the question is
// created, and are given back if it's deleted before it comes out.
public static class QuestionExtras
{
    public static readonly CoinReason[] ChargeReasons =
    [
        CoinReason.QuestionAnonymousAuthor,
        CoinReason.QuestionAnonymousVotes,
        CoinReason.QuestionCapsule,
    ];

    // One ledger row per extra, so «Movimientos» names each charge.
    public static List<(CoinReason Reason, int Price)> Bill(QuestionMetadata metadata)
    {
        var bill = new List<(CoinReason, int)>();
        if (metadata.AnonymousAuthor)
            bill.Add((CoinReason.QuestionAnonymousAuthor, CoinRewards.FlashAnonymousAuthorPrice));
        if (metadata.AnonymousVotes)
            bill.Add((CoinReason.QuestionAnonymousVotes, CoinRewards.FlashAnonymousVotesPrice));
        if (metadata.CapsuleDays != null)
            bill.Add((CoinReason.QuestionCapsule, CoinRewards.FlashCapsulePrice));
        return bill;
    }

    public static void Clear(QuestionMetadata metadata)
    {
        metadata.AnonymousAuthor = false;
        metadata.AnonymousVotes = false;
        metadata.CapsuleDays = null;
    }

    // Called when the entry activates: the capsule opens CapsuleDays later, at the same time.
    public static void OnActivated(DailyEntry entry, DateTime nowUtc) =>
        entry.ResultsHiddenUntil = entry.Question.Metadata.CapsuleDays is int days
            ? nowUtc.AddDays(days)
            : null;

    // What every viewer of a daily question's results gets: no voters with anonymous votes
    // (the viewer's own answer keeps its UserId), and only the vote count while sealed.
    public static void Apply(QuestionResultDto result, DailyEntry entry, int viewerUserId, DateTime nowUtc)
    {
        if (entry.Question.Metadata.AnonymousVotes)
            ResultsBuilder.Anonymize(result, viewerUserId);
        result.CapsuleOpensAt = entry.ResultsHiddenUntil;
        if (entry.IsSealed(nowUtc))
        {
            result.Sealed = true;
            result.Results = [];
            result.FreeTextResponses = [];
        }
    }
}
