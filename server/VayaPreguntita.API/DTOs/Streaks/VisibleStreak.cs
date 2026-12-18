namespace VayaPreguntita.API.DTOs.Streaks;

// A member's current streak as another member is shown it (§17.20).
// HidesTodaysVote: the member voted on today's question, which has anonymous votes, and the
// viewer isn't them, so the vote isn't counted yet. Stored is the streak the member really has.
public record VisibleStreak(int Current, bool HidesTodaysVote, int Stored)
{
    // Streaks below this are shown only to their owner, so dropping in and out of voting
    // goes unnoticed.
    public const int MinShownToOthers = 3;

    // The highest streak ever behind the member's title: if today's hidden vote set it, the
    // title it unlocked waits for the close too.
    public int VisibleHighestEver(int highestEver) =>
        HidesTodaysVote && highestEver == Stored ? Stored - 1 : highestEver;

    // Same for the best streak in the group.
    public int VisibleBest(int best) => Math.Max(Current, VisibleHighestEver(best));
}
