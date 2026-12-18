using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using VayaPreguntita.API.DTOs.Groups;
using VayaPreguntita.API.Entities;
using VayaPreguntita.API.Helpers;
using VayaPreguntita.API.Tests.Testing;

namespace VayaPreguntita.API.Tests.Streaks;

// What others can tell from a member's streak (§17.20): below 3 days only the member sees it,
// and a vote on a question with anonymous votes shows in the streak, the member card, the
// crown, the title and the frame only once the cycle closes, for everyone at once.
[Collection(PostgresCollection.Name)]
public class StreakPrivacyTests(DatabaseFixture fixture) : DomainTestBase(fixture)
{
    private static readonly DateOnly Day1 = new(2026, 10, 5);

    private async Task OpenDayAsync(SeededGroup group, DateOnly date, bool anonymousVotes = false)
    {
        var questionId = await AddQuestionAsync(
            group.Id,
            text: $"Pregunta del {date:dd/MM}",
            isUsed: true,
            configure: q => q.Metadata.AnonymousVotes = anonymousVotes
        );
        await AddEntryAsync(group.Id, date, questionId, group["carlos"], activated: true);
        Clock.SetLocal(date, DailyTime.AddMinutes(30));
        await using var db = NewContext();
        await NewStreakService(db).CloseCycleAsync(group.Id, date);
    }

    private async Task VoteAsync(SeededGroup group, DateOnly date, string voter)
    {
        Clock.SetLocal(date, DailyTime.AddHours(1));
        await using var db = NewContext();
        var (result, _) = await NewDailyService(db).VoteAsync(
            group.Id,
            group[voter],
            new() { SelectedTargetUserId = group["carlos"] }
        );
        result.Should().Be(Enums.VoteResult.Success);
    }

    private async Task<GroupMemberDto> MemberAsSeenByAsync(SeededGroup group, string member, string viewer)
    {
        await using var db = NewContext();
        var members = await NewGroupsService(db).GetGroupMembersAsync(group.Id, group[viewer]);
        return members.Single(m => m.Id == group[member]);
    }

    [Fact]
    public async Task AStreakBelowThreeDays_IsShownOnlyToItsOwner_AndWinsNoCrown()
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        await OpenDayAsync(group, Day1);
        await VoteAsync(group, Day1, "ana");
        await OpenDayAsync(group, Day1.AddDays(1));
        await VoteAsync(group, Day1.AddDays(1), "ana");

        (await MemberAsSeenByAsync(group, "ana", "ana")).CurrentStreak.Should().Be(2);
        var seenByBea = await MemberAsSeenByAsync(group, "ana", "bea");
        seenByBea.CurrentStreak.Should().Be(0);
        seenByBea.HasCrown.Should().BeFalse();

        await using var db = NewContext();
        var card = await NewStreakService(db).GetMemberStatsAsync(group.Id, group["ana"], group["bea"]);
        card!.CurrentStreak.Should().Be(0);

        await OpenDayAsync(group, Day1.AddDays(2));
        await VoteAsync(group, Day1.AddDays(2), "ana");
        var atThree = await MemberAsSeenByAsync(group, "ana", "bea");
        atThree.CurrentStreak.Should().Be(3);
        atThree.HasCrown.Should().BeTrue();
    }

    [Fact]
    public async Task AVoteOnAnAnonymousQuestion_ShowsToOthersOnlyOnceTheCycleCloses()
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        for (var i = 0; i < 3; i++)
        {
            await OpenDayAsync(group, Day1.AddDays(i));
            await VoteAsync(group, Day1.AddDays(i), "ana");
        }
        var anonymousDay = Day1.AddDays(3);
        await OpenDayAsync(group, anonymousDay, anonymousVotes: true);
        await VoteAsync(group, anonymousDay, "ana");

        (await MemberAsSeenByAsync(group, "ana", "ana")).CurrentStreak.Should().Be(4);
        (await MemberAsSeenByAsync(group, "ana", "bea")).CurrentStreak.Should().Be(3);
        await using (var db = NewContext())
        {
            var card = await NewStreakService(db).GetMemberStatsAsync(group.Id, group["ana"], group["bea"]);
            card!.CurrentStreak.Should().Be(3);
            card.BestStreak.Should().Be(3);
            card.TotalVotes.Should().Be(3);
            card.ParticipationPercent.Should().Be(100);

            var own = await NewStreakService(db).GetMemberStatsAsync(group.Id, group["ana"], group["ana"]);
            own!.CurrentStreak.Should().Be(4);
            own.TotalVotes.Should().Be(4);
        }

        await OpenDayAsync(group, Day1.AddDays(4));
        (await MemberAsSeenByAsync(group, "ana", "bea")).CurrentStreak.Should().Be(4);
        await using (var db = NewContext())
        {
            var card = await NewStreakService(db).GetMemberStatsAsync(group.Id, group["ana"], group["bea"]);
            card!.TotalVotes.Should().Be(4);
            card.BestStreak.Should().Be(4);
        }
    }

    [Fact]
    public async Task OnAnAnonymousDay_TheCrownStaysPut_UntilTheCycleCloses()
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        for (var i = 0; i < 3; i++)
        {
            await OpenDayAsync(group, Day1.AddDays(i));
            await VoteAsync(group, Day1.AddDays(i), "bea");
            await VoteAsync(group, Day1.AddDays(i), "ana");
        }
        // Tied on 3; bea got there first.
        (await MemberAsSeenByAsync(group, "bea", "carlos")).HasCrown.Should().BeTrue();

        var anonymousDay = Day1.AddDays(3);
        await OpenDayAsync(group, anonymousDay, anonymousVotes: true);
        await VoteAsync(group, anonymousDay, "ana");
        (await MemberAsSeenByAsync(group, "bea", "carlos")).HasCrown.Should().BeTrue();
        (await MemberAsSeenByAsync(group, "bea", "ana")).HasCrown.Should().BeTrue();

        await OpenDayAsync(group, Day1.AddDays(4));
        (await MemberAsSeenByAsync(group, "ana", "carlos")).HasCrown.Should().BeTrue();
    }

    [Fact]
    public async Task ReachingTheFirstFrameOnAnAnonymousDay_PostsNoChatMessage_AndSwitchesTheFrameAtTheClose()
    {
        var group = await SeedGroupAsync("ana", "bea", "carlos");
        for (var i = 0; i < 2; i++)
        {
            await OpenDayAsync(group, Day1.AddDays(i));
            await VoteAsync(group, Day1.AddDays(i), "ana");
        }
        var anonymousDay = Day1.AddDays(2);
        await OpenDayAsync(group, anonymousDay, anonymousVotes: true);
        await VoteAsync(group, anonymousDay, "ana");

        await using (var db = NewContext())
        {
            (await db.ChatMessages.AnyAsync(m => m.StreakUsername != null)).Should().BeFalse();
            (await db.Users.SingleAsync(u => u.Id == group["ana"])).StreakFrameAutoApplied.Should().BeFalse();
        }
        var seenByBea = await MemberAsSeenByAsync(group, "ana", "bea");
        seenByBea.CurrentStreak.Should().Be(0);
        seenByBea.Title.Should().BeNull("the title unlocked today shows at the close");

        await OpenDayAsync(group, Day1.AddDays(3));
        await using (var db = NewContext())
        {
            var ana = await db.Users.SingleAsync(u => u.Id == group["ana"]);
            ana.StreakFrameAutoApplied.Should().BeTrue();
            ana.FrameColor.Should().Be(FrameColors.Streak);
        }
        (await MemberAsSeenByAsync(group, "ana", "bea")).CurrentStreak.Should().Be(3);
    }
}
