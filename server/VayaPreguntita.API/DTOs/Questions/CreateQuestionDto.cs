using VayaPreguntita.API.Enums;

namespace VayaPreguntita.API.DTOs.Questions;

public class CreateQuestionDto
{
    public string Text { get; set; } = string.Empty;
    public QuestionType Type { get; set; }

    // Superlative
    public bool AllowNobody { get; set; }
    public List<int> BlacklistedUserIds { get; set; } = [];

    // Scale (range is fixed to 1–10; a RangeMin/RangeMax sent by an old client is ignored)
    public int? TargetUserId { get; set; }

    // SecretPairing + CustomPoll
    public int? MinSelections { get; set; }
    public int? MaxSelections { get; set; }

    // CustomPoll — let voters add their own free-text answer
    public bool AllowOther { get; set; }

    // Deathmatch
    public List<List<int>> Teams { get; set; } = [];

    // Superlative, SecretPairing, Deathmatch — nobody may vote for themselves (§4.6)
    public bool NoSelfVote { get; set; }

    // Extras (§17.19), any type; ignored on a flash (its extras travel as query parameters)
    public bool AnonymousAuthor { get; set; }
    public bool AnonymousVotes { get; set; }
    public int? CapsuleDays { get; set; }

    // CustomPoll
    public List<CreateOptionDto> Options { get; set; } = [];
}
