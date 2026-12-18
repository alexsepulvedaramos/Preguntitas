using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using VayaPreguntita.API.DTOs.Daily;
using VayaPreguntita.API.DTOs.Questions;
using VayaPreguntita.API.Enums;
using VayaPreguntita.API.Helpers;
using VayaPreguntita.API.Tests.Testing;

namespace VayaPreguntita.API.Tests.Questions;

// Extras on daily/pool questions (§17.19): anonymous author, anonymous votes and a time
// capsule, paid by the author when the question is created and given back if it's deleted
// before it comes out.
[Collection(PostgresCollection.Name)]
public class QuestionExtrasTests(DatabaseFixture fixture) : DomainTestBase(fixture)
{
    private static readonly DateOnly Today = new(2026, 10, 5);

    private async Task<SeededGroup> SeedAsync(int coins = 200)
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        await using var db = NewContext();
        await db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.Coins, coins));
        return group;
    }

    private static CreateQuestionDto Dto(bool anonymousAuthor = false, bool anonymousVotes = false, int? capsuleDays = null) =>
        new()
        {
            Text = "¿Qué opinas de verdad del jefe?",
            Type = QuestionType.OpenText,
            AnonymousAuthor = anonymousAuthor,
            AnonymousVotes = anonymousVotes,
            CapsuleDays = capsuleDays,
        };

    private async Task<int> CoinsAsync(SeededGroup group, string member)
    {
        await using var db = NewContext();
        return await db.Users.Where(u => u.Id == group[member]).Select(u => u.Coins).SingleAsync();
    }

    [Fact]
    public async Task EachExtraIsChargedAtCreation_AndGivenBackWhenTheQuestionIsDeleted()
    {
        var group = await SeedAsync();
        Clock.SetLocal(Today, new TimeOnly(10, 0));

        QuestionDto? created;
        await using (var db = NewContext())
        {
            string? error;
            (created, error) = await new Services.QuestionsService(db, TestMapper.Instance, Clock, NewCoinService(db))
                .CreateAsync(group.Id, group["ana"], Dto(anonymousVotes: true, capsuleDays: 30));
            error.Should().BeNull();
        }
        (await CoinsAsync(group, "ana")).Should().Be(100);

        await using (var db = NewContext())
        {
            var reasons = await db.CoinTransactions.Where(t => t.RefId == created!.Id).Select(t => t.Reason).ToListAsync();
            reasons.Should().BeEquivalentTo([CoinReason.QuestionAnonymousVotes, CoinReason.QuestionCapsule]);

            // An admin deleting it still refunds whoever paid.
            (await new Services.QuestionsService(db, TestMapper.Instance, Clock, NewCoinService(db))
                .DeleteAsync(group.Id, group["ana"], created!.Id)).Should().BeNull();
        }
        (await CoinsAsync(group, "ana")).Should().Be(200);
    }

    [Fact]
    public async Task WithoutEnoughCoins_NothingIsCreatedOrCharged()
    {
        var group = await SeedAsync(coins: 60);

        await using var db = NewContext();
        var (created, error) = await new Services.QuestionsService(db, TestMapper.Instance, Clock, NewCoinService(db))
            .CreateAsync(group.Id, group["ana"], Dto(anonymousAuthor: true, anonymousVotes: true));

        created.Should().BeNull();
        error.Should().NotBeNull();
        (await db.Questions.CountAsync()).Should().Be(0);
        (await CoinsAsync(group, "ana")).Should().Be(60);
    }

    [Fact]
    public async Task ACapsuleWithAnonymousVotes_IsSealedAfterVoting_HidesWhoVoted_AndPushesWhenItOpens()
    {
        var group = await SeedAsync();
        var questionId = await AddQuestionAsync(
            group.Id,
            QuestionType.OpenText,
            creatorId: group["ana"],
            configure: q =>
            {
                q.Metadata.AnonymousVotes = true;
                q.Metadata.CapsuleDays = 30;
            }
        );
        await AddEntryAsync(group.Id, Today, questionId, group["bea"], activated: false, SelectionKind.Picked);
        Clock.SetLocal(Today, DailyTime.AddMinutes(1));
        await TickAsync();

        await using (var db = NewContext())
        {
            var (result, response) = await NewDailyService(db)
                .VoteAsync(group.Id, group["bea"], new CreateVoteDto { FreeText = "Que es majo" });
            result.Should().Be(VoteResult.Success);
            response!.Results.Sealed.Should().BeTrue();
            response.Results.FreeTextResponses.Should().BeEmpty();
            response.Results.CapsuleOpensAt.Should().NotBeNull();
        }
        await using (var db = NewContext())
        {
            var status = await NewDailyService(db).GetCurrentStatusAsync(group.Id, group["carlos"]);
            status.Today.VoterIds.Should().BeEmpty();
            status.Today.VoteCount.Should().Be(1);
        }
        // The «has voted» push still goes out, without the name (§17.20).
        Notifications.Verify(n => n.SendUserVotedAsync(group.Id, group["bea"], It.IsAny<string>(), null), Times.Once);
        Notifications.Verify(n => n.SendUserVotedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsNotNull<string>()), Times.Never);

        Clock.SetLocal(Today.AddDays(30), DailyTime.AddMinutes(2));
        await TickAsync();
        await TickAsync();
        Notifications.Verify(
            n => n.SendDailyCapsuleOpenedAsync(group.Id, It.IsAny<string>(), Today, It.IsAny<string>()),
            Times.Once
        );
    }

    [Fact]
    public async Task AnAnonymousAuthor_HasNoGuess_AndIsNeverNamedInTheHistory()
    {
        var group = await SeedAsync();
        var questionId = await AddQuestionAsync(
            group.Id,
            creatorId: group["ana"],
            configure: q => q.Metadata.AnonymousAuthor = true
        );
        var entryId = await AddEntryAsync(group.Id, Today.AddDays(-1), questionId, group["bea"], activated: true, SelectionKind.Picked);
        await AddActivatedDayAsync(group.Id, Today, group["bea"]);
        Clock.SetLocal(Today, DailyTime.AddHours(1));

        await using var db = NewContext();
        var entry = await db.DailyEntries.Include(d => d.Question).SingleAsync(d => d.Id == entryId);
        AuthorGuessRules.TargetOf(entry).Should().BeNull();

        var questions = new Services.QuestionsService(db, TestMapper.Instance, Clock, NewCoinService(db));
        var history = await questions.GetHistoryAsync(group.Id, group["carlos"], null);
        history.Items.Single(i => i.Date == Today.AddDays(-1)).AuthorUsername.Should().BeNull();
        history.Items.Single(i => i.Date == Today.AddDays(-1)).AnonymousAuthor.Should().BeTrue();
        (await questions.GetByDateAsync(group.Id, group["carlos"], Today.AddDays(-1)))!.Author.Should().BeNull();
    }

    [Fact]
    public async Task EditingThePendingQuestion_KeepsItsPaidExtras()
    {
        var group = await SeedAsync();
        var questionId = await AddQuestionAsync(
            group.Id,
            QuestionType.Scale,
            creatorId: group["ana"],
            configure: q => q.Metadata.AnonymousVotes = true
        );
        await AddEntryAsync(group.Id, Today, questionId, group["ana"], activated: false, SelectionKind.Created);
        Clock.SetLocal(Today, new TimeOnly(12, 0));

        await using (var db = NewContext())
        {
            var (result, _) = await NewDailyService(db).SelectQuestionAsync(
                group.Id,
                group["ana"],
                new SelectQuestionDto
                {
                    OverwriteQuestionId = questionId,
                    NewQuestion = new CreateQuestionDto { Text = "¿Qué nota le pones a Titanic?", Type = QuestionType.Scale },
                }
            );
            result.Should().Be(SelectResult.Success);
        }
        await using (var db = NewContext())
            (await db.Questions.SingleAsync(q => q.Id == questionId)).Metadata.AnonymousVotes.Should().BeTrue();
        (await CoinsAsync(group, "ana")).Should().Be(200);
    }
}
