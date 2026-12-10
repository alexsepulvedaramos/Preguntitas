using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VayaPreguntita.API.Data;
using VayaPreguntita.API.DTOs.Daily;
using VayaPreguntita.API.DTOs.Questions;
using VayaPreguntita.API.Enums;
using VayaPreguntita.API.Tests.Testing;

namespace VayaPreguntita.API.Tests.Data;

// The one-off self-vote fix (developer, 2026-12-10): the open «muchacha turca» question gets
// the switch, self-votes go, and the streak keeps the day.
[Collection(PostgresCollection.Name)]
public class OneOffFixesTests(DatabaseFixture fixture) : DomainTestBase(fixture)
{
    private static readonly DateOnly Today = new(2026, 10, 5);
    private const string Text = "¿Quién se casaría con la muchacha turca?";

    private async Task<int> RunFixAsync()
    {
        await using var db = NewContext();
        return await OneOffFixes.ForbidSelfVotesOnTurkishGirlQuestionAsync(
            db,
            Clock.GetUtcNow().UtcDateTime,
            NullLogger.Instance
        );
    }

    private async Task VoteAsync(SeededGroup group, string voter, string target)
    {
        await using var db = NewContext();
        var (result, _) = await NewDailyService(db)
            .VoteAsync(group.Id, group[voter], new CreateVoteDto { SelectedTargetUserId = group[target] });
        result.Should().Be(VoteResult.Success);
    }

    [Fact]
    public async Task SelfVotersVoteAgain_KeepingTheirStreakAndWithoutBeingPaidTwice()
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        var questionId = await AddQuestionAsync(group.Id, text: Text);
        var entryId = await AddEntryAsync(group.Id, Today, questionId, group["bea"], activated: true);
        Clock.SetLocal(Today, DailyTime.AddHours(1));
        await VoteAsync(group, "ana", "ana");
        await VoteAsync(group, "bea", "carlos");

        (await RunFixAsync()).Should().Be(1);

        await using (var db = NewContext())
        {
            (await db.Questions.SingleAsync(q => q.Id == questionId)).Metadata.NoSelfVote.Should().BeTrue();
            (await db.Votes.Select(v => v.UserId).ToListAsync()).Should().BeEquivalentTo([group["bea"]]);
            var ana = await db.GroupMembers.SingleAsync(m => m.UserId == group["ana"]);
            ana.LastStreakEntryId.Should().Be(entryId);
            ana.CurrentStreak.Should().Be(1);
        }

        await VoteAsync(group, "ana", "bea");

        await using (var db = NewContext())
        {
            (await db.GroupMembers.SingleAsync(m => m.UserId == group["ana"])).CurrentStreak.Should().Be(1);
            (await db.CoinTransactions.CountAsync(t => t.UserId == group["ana"] && t.Reason == CoinReason.Vote))
                .Should().Be(1);
        }
        (await RunFixAsync()).Should().Be(0); // idempotent: the switch is on now
    }

    [Fact]
    public async Task OnceTheQuestionHasClosed_NothingChanges()
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        var questionId = await AddQuestionAsync(group.Id, text: Text);
        await AddEntryAsync(group.Id, Today, questionId, group["bea"], activated: true);
        Clock.SetLocal(Today, DailyTime.AddHours(1));
        await VoteAsync(group, "ana", "ana");
        await AddActivatedDayAsync(group.Id, Today.AddDays(1), group["carlos"]);
        Clock.SetLocal(Today.AddDays(1), DailyTime.AddHours(1));

        (await RunFixAsync()).Should().Be(0);

        await using var db = NewContext();
        (await db.Questions.SingleAsync(q => q.Id == questionId)).Metadata.NoSelfVote.Should().BeFalse();
        (await db.Votes.CountAsync()).Should().Be(1);
    }
}
