using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VayaPreguntita.API.Data;
using VayaPreguntita.API.DTOs.Groups;
using VayaPreguntita.API.Extensions;
using VayaPreguntita.API.Services;
using VayaPreguntita.API.Localization;

// Usings for your DTOs (e.g., VayaPreguntita.API.DTOs.Groups)

namespace VayaPreguntita.API.Controllers;

[Authorize]
[ApiController]
[Route("api/groups")]
public class GroupsController(
    IGroupsService groupsService,
    IStreakService streakService,
    AppDbContext context
) : ControllerBase
{
    /// <summary>
    /// GET /api/groups
    /// Lists the groups to which the authenticated user belongs.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetUserGroups()
    {
        var userId = User.GetUserId();
        var groups = await groupsService.GetUserGroupsAsync(userId);

        return Ok(groups);
    }

    /// <summary>
    /// POST /api/groups
    /// Creates a new group and assigns the creator user as a member/administrator.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CreateGroup([FromBody] CreateGroupRequest request)
    {
        var userId = User.GetUserId();
        var newGroup = await groupsService.CreateGroupAsync(request, userId);

        return CreatedAtAction(nameof(GetGroup), new { groupId = newGroup.Id }, newGroup);
    }

    /// <summary>
    /// GET /api/groups/{groupId}
    /// Retrieves the details of a specific group.
    /// </summary>
    [HttpGet("{groupId}")]
    public async Task<IActionResult> GetGroup(int groupId)
    {
        var userId = User.GetUserId();

        var group = await groupsService.GetGroupAsync(groupId);
        if (group == null)
            return NotFound();

        var hasAccess = await groupsService.IsUserInGroupAsync(userId, groupId);
        if (!hasAccess)
            return Forbid();

        return Ok(group);
    }

    /// <summary>
    /// PUT /api/groups/{groupId}
    /// Updates the basic information of a group (name, description, etc.).
    /// </summary>
    [HttpPut("{groupId}")]
    public async Task<IActionResult> UpdateGroup(int groupId, [FromBody] UpdateGroupRequest request)
    {
        var userId = User.GetUserId();

        var isAdmin = await groupsService.IsUserAdminAsync(userId, groupId);
        if (!isAdmin)
            return Forbid();

        var updatedGroup = await groupsService.UpdateGroupAsync(request, groupId);

        if (updatedGroup == null)
        {
            return NotFound();
        }

        // Return 200 OK with the updated group to sync the frontend state immediately
        return Ok(updatedGroup);
    }

    /// <summary>
    /// GET /api/groups/{groupId}/members
    /// Lists the members of a group, including who the admin is.
    /// </summary>
    [HttpGet("{groupId}/members")]
    public async Task<IActionResult> GetGroupMembers(int groupId)
    {
        var userId = User.GetUserId();

        var group = await groupsService.GetGroupAsync(groupId);
        if (group == null)
            return NotFound();

        var hasAccess = await groupsService.IsUserInGroupAsync(userId, groupId);
        if (!hasAccess)
            return Forbid();

        var members = await groupsService.GetGroupMembersAsync(groupId, userId);
        return Ok(members);
    }

    /// <summary>
    /// GET /api/groups/{groupId}/members/{memberId}/stats
    /// Member detail card: streak, best streak, votes, participation, selector turns and
    /// questions created in this group (rama 19).
    /// </summary>
    [HttpGet("{groupId}/members/{memberId}/stats")]
    public async Task<IActionResult> GetMemberStats(int groupId, int memberId)
    {
        var userId = User.GetUserId();

        var hasAccess = await groupsService.IsUserInGroupAsync(userId, groupId);
        if (!hasAccess)
            return Forbid();

        var stats = await streakService.GetMemberStatsAsync(groupId, memberId, viewerId: userId);
        return stats == null ? NotFound() : Ok(stats);
    }

    /// <summary>
    /// GET /api/groups/invite-preview/{code}
    /// Returns public group info for a given invitation code. No authentication required.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("invite-preview/{code}")]
    public async Task<IActionResult> GetInvitePreview(string code)
    {
        var preview = await groupsService.GetInvitePreviewAsync(code);
        if (preview == null)
            return NotFound();

        return Ok(preview);
    }

    /// <summary>
    /// POST /api/groups/join
    /// Allows the authenticated user to join a group using an invitation code.
    /// </summary>
    [HttpPost("join")]
    public async Task<IActionResult> JoinGroup([FromBody] JoinGroupRequest request)
    {
        var userId = User.GetUserId();

        var (found, alreadyMember) = await groupsService.JoinGroupAsync(userId, request.InvitationCode);
        if (!found)
            return BadRequest(new { Message = ServerText.InvalidInvitationCode });

        return Ok(new { alreadyMember });
    }

    /// <summary>
    /// DELETE /api/groups/{groupId}/members/me
    /// Removes the authenticated user from the group.
    /// Auto-assigns admin to the next oldest member if the leaving user is the admin.
    /// Deletes the group when the last member leaves.
    /// </summary>
    [HttpDelete("{groupId}/members/me")]
    public async Task<IActionResult> LeaveGroup(int groupId)
    {
        var userId = User.GetUserId();

        var isMember = await groupsService.IsUserInGroupAsync(userId, groupId);
        if (!isMember)
            return NotFound();

        await groupsService.LeaveGroupAsync(userId, groupId);
        return NoContent();
    }

    /// <summary>
    /// POST /api/groups/{groupId}/seen
    /// The caller has the group open: clears its unread-activity dot on the group list.
    /// </summary>
    [HttpPost("{groupId}/seen")]
    public async Task<IActionResult> MarkSeen(int groupId)
    {
        return await groupsService.MarkSeenAsync(User.GetUserId(), groupId) ? NoContent() : NotFound();
    }

    /// <summary>
    /// PATCH /api/groups/{groupId}/members/me/mute
    /// Mutes or unmutes all notifications for this group for the current user.
    /// </summary>
    [HttpPatch("{groupId}/members/me/mute")]
    public async Task<IActionResult> SetGroupMute(int groupId, [FromBody] SetGroupMuteRequest request)
    {
        var userId = User.GetUserId();
        var member = await context.GroupMembers
            .FirstOrDefaultAsync(gm => gm.GroupId == groupId && gm.UserId == userId);
        if (member == null) return NotFound();

        member.NotificationsMuted = request.Muted;
        await context.SaveChangesAsync();
        return Ok(new { muted = member.NotificationsMuted });
    }

    /// <summary>
    /// DELETE /api/groups/{groupId}/members/{userId}
    /// Removes a member from the group (admin-only). Cannot kick the admin.
    /// </summary>
    [HttpDelete("{groupId}/members/{userId}")]
    public async Task<IActionResult> KickMember(int groupId, int userId)
    {
        var currentUserId = User.GetUserId();

        var isAdmin = await groupsService.IsUserAdminAsync(currentUserId, groupId);
        if (!isAdmin)
            return Forbid();

        if (userId == currentUserId)
            return BadRequest(new { Message = ServerText.UseLeaveGroup });

        var success = await groupsService.KickMemberAsync(groupId, userId);
        if (!success)
            return BadRequest(new { Message = ServerText.CannotKickMember });

        return NoContent();
    }

    /// <summary>
    /// POST /api/groups/{groupId}/invite-code/regenerate
    /// Generates a new 6-char alphanumeric invitation code (admin-only).
    /// </summary>
    [HttpPost("{groupId}/invite-code/regenerate")]
    public async Task<IActionResult> RegenerateInviteCode(int groupId)
    {
        var userId = User.GetUserId();

        var isAdmin = await groupsService.IsUserAdminAsync(userId, groupId);
        if (!isAdmin)
            return Forbid();

        var updatedGroup = await groupsService.RegenerateInviteCodeAsync(groupId);
        if (updatedGroup == null)
            return NotFound();

        return Ok(updatedGroup);
    }

    /// <summary>
    /// PUT /api/groups/{id}/admin
    /// Transfers the administrator role to another user in the group.
    /// </summary>
    [HttpPut("{id}/admin")]
    public async Task<IActionResult> TransferAdmin(int id, [FromBody] TransferAdminRequest request)
    {
        var userId = User.GetUserId();

        var isAdmin = await groupsService.IsUserAdminAsync(userId, id);
        if (!isAdmin)
            return Forbid();

        var success = await groupsService.TransferAdminAsync(id, request.NewAdminId);

        // Return 400 Bad Request indicating the specific business rule violation
        if (!success)
            return BadRequest(ServerText.AdminTargetNotMember);

        // Return 204 No Content as the action succeeded and there's no data to return
        return NoContent();
    }
}
