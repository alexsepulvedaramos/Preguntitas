using VayaPreguntita.API.Enums;

namespace VayaPreguntita.API.DTOs.Questions;

public class QuestionDto
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public QuestionType Type { get; set; }
    public bool IsUsed { get; set; }
    public DateTime DateCreated { get; set; }
    public DateTime? DateActivated { get; set; }
    // Whether the caller wrote it (to mark "mine" in the picker). The creator itself is never
    // sent: it would spoil "guess the author" (§17.6).
    public bool IsMine { get; set; }
    public List<OptionDto> Options { get; set; } = [];

    // Only populated for Deathmatch questions so the picker can pre-fill team assignment.
    public List<List<int>> Teams { get; set; } = [];

    // Its paid extras (§17.19), shown as glyphs in the picker.
    public bool AnonymousAuthor { get; set; }
    public bool AnonymousVotes { get; set; }
    public int? CapsuleDays { get; set; }
}
