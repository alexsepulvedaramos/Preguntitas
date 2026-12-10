namespace VayaPreguntita.API.Entities;

public class QuestionMetadata
{
    // The Superlative
    public bool AllowNobody { get; set; }
    public List<int> BlacklistedUserIds { get; set; } = [];

    // The Scale — always rated 1–10 (§5.3); the bounds stay stored so clients read them as data.
    public const int ScaleMin = 1;
    public const int ScaleMax = 10;

    public int? RangeMin { get; set; }
    public int? RangeMax { get; set; }
    public int? TargetUserId { get; set; }

    // The Secret Pairing
    public int MinSelections { get; set; } = 1;
    public int MaxSelections { get; set; } = 1;

    // The Custom Poll — allow voters to add their own free-text answer ("Otro")
    public bool AllowOther { get; set; }

    // The Deathmatch
    public List<List<int>> Teams { get; set; } = [];

    // Superlative, Secret Pairing, Deathmatch — the creator's "nobody votes for themselves"
    // switch: a voter can't pick themselves, a pair that includes them, or their own team (§4.6).
    public bool NoSelfVote { get; set; }

    // Extras (any type, release 1.36.0): paid by the author when creating it, given back if it's
    // deleted before it comes out (§17.19). A flash keeps its own on FlashEntry instead.
    public bool AnonymousAuthor { get; set; }
    public bool AnonymousVotes { get; set; }

    // Time capsule: the results open this many days after the question comes out.
    public int? CapsuleDays { get; set; }

    public bool HasExtras => AnonymousAuthor || AnonymousVotes || CapsuleDays != null;
}
