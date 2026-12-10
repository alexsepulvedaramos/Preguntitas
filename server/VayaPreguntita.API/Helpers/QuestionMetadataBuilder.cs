// Helpers/QuestionMetadataBuilder.cs
namespace VayaPreguntita.API.Helpers;

using VayaPreguntita.API.DTOs.Questions;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Enums;

public static class QuestionMetadataBuilder
{
    // The types whose answers are people, so voting for yourself is possible (§4.6).
    public static bool SupportsNoSelfVote(QuestionType type) =>
        type is QuestionType.Superlative or QuestionType.SecretPairing or QuestionType.Deathmatch;

    public static QuestionMetadata Build(CreateQuestionDto dto)
    {
        var metadata = new QuestionMetadata();

        if (dto.Type == QuestionType.Superlative)
        {
            metadata.AllowNobody = dto.AllowNobody;
            metadata.BlacklistedUserIds = dto.BlacklistedUserIds ?? [];
        }
        if (dto.Type == QuestionType.Scale)
        {
            metadata.RangeMin = QuestionMetadata.ScaleMin;
            metadata.RangeMax = QuestionMetadata.ScaleMax;
            metadata.TargetUserId = dto.TargetUserId;
        }
        if (dto.Type == QuestionType.SecretPairing)
        {
            metadata.MinSelections = 2;
            metadata.MaxSelections = 2;
        }
        if (dto.Type == QuestionType.CustomPoll)
        {
            metadata.MinSelections = dto.MinSelections ?? 1;
            metadata.MaxSelections = dto.MaxSelections ?? 1;
            metadata.AllowOther = dto.AllowOther;
        }
        if (dto.Type == QuestionType.Deathmatch)
        {
            metadata.Teams = dto.Teams ?? [];
        }

        metadata.NoSelfVote = dto.NoSelfVote && SupportsNoSelfVote(dto.Type);
        metadata.AnonymousAuthor = dto.AnonymousAuthor;
        metadata.AnonymousVotes = dto.AnonymousVotes;
        metadata.CapsuleDays = dto.CapsuleDays;

        return metadata;
    }
}
