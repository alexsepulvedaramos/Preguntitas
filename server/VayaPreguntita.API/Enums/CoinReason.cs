namespace VayaPreguntita.API.Enums;

// Why a coin transaction happened (§17.2). Stored as int — never renumber.
public enum CoinReason
{
    Vote = 0,
    FirstVoter = 1,
    StreakTier = 2,
    StreakMilestone = 3,
    SelectorChoice = 4,
    SelectorCreated = 5,

    // Spending (rama 35)
    StreakFreeze = 6,
    StreakFreezeGift = 7,
    StreakRepair = 8,

    // Guess the author (rama 36)
    GuessCorrect = 9,
    AuthorHint = 10,

    // Race to select (rama 40)
    RaceWon = 11,

    // Flash question (rama 44)
    FlashQuestion = 12,

    // Shop cosmetics (rama 42); RefId = the ShopCatalog item id
    Cosmetic = 13,

    // Shop and economy revision (rama 46, §17.15)
    StreakBonus = 14,

    // A retired cosmetic given back at its price; RefId = the ShopCatalog item id
    CosmeticRefund = 15,

    // Change my vote (rama 43); RefId = the question
    VoteChange = 16,

    // Toque / nudge (rama 43); RefId = the Nudge row
    Nudge = 17,

    // Flash variants (rama 50); RefId = the flash
    FlashAnonymousVotes = 18,
    FlashCapsule = 19,
    FlashExtension = 20,
    FlashAnonymousAuthor = 21,

    // A member-written question was played (rama 57); RefId = the DailyEntry
    QuestionPlayed = 22,

    // Guess the flash launcher (rama 58); RefId = the flash
    FlashGuessCorrect = 23,
    FlashHint = 24,

    // Extras on a daily/pool question (§17.19), paid when creating it; RefId = the question
    QuestionAnonymousAuthor = 25,
    QuestionAnonymousVotes = 26,
    QuestionCapsule = 27,

    // The extras given back when the question is deleted before it comes out; RefId = the question
    QuestionExtrasRefund = 28,
}
