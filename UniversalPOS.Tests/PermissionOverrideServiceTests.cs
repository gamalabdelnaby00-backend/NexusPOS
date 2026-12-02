using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using Xunit;

namespace UniversalPOS.Tests;

public class PermissionOverrideServiceTests
{
    private const int AdminId = 1;
    private const int ManagerId = 2;
    private const int TargetId = 20;

    private sealed class FakeOverrideRepository : IPermissionOverrideRepository
    {
        public UserAccessDetails Access { get; set; } = null!;
        public List<(int UserId, IReadOnlyList<PermissionOverrideChange> Changes, int Actor)> Applied { get; } = new();

        public Task<UserAccessDetails?> GetAccessAsync(int userId) => Task.FromResult<UserAccessDetails?>(Access.UserId == userId ? Access : null);

        public Task ApplyAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes, int actorUserId)
        {
            Applied.Add((userId, changes, actorUserId));
            return Task.CompletedTask;
        }
    }

    private sealed class Setup
    {
        public required PermissionOverrideService Service { get; init; }
        public required FakeOverrideRepository Repository { get; init; }
        public required FakeAuditLogRepository Audit { get; init; }
    }

    // permission 1: not given by the role, 2: given by the role, 3: given by the role but already denied for this account
    private static UserAccessDetails Access(string role = "Cashier", int userId = TargetId) => new(userId, "cash", "Cashier One", new[] { role }, new List<PermissionOverrideRow>
    {
        new(1, "Sales.Discount", "Give discounts", "Sales", false, PermissionOverrideMode.Inherit, null),
        new(2, "Reports.View", "View reports", "Reports", true, PermissionOverrideMode.Inherit, null),
        new(3, "Products.Edit", "Edit products", "Products", true, PermissionOverrideMode.Deny, "Old reason")
    });

    private static Setup NewSetup(string role = "Admin", int actorId = AdminId, string[]? permissions = null, string targetRole = "Cashier")
    {
        var repo = new FakeOverrideRepository { Access = Access(targetRole) };
        var session = new CurrentUserSession();
        session.SignIn(actorId, "actor", "Actor", new[] { role },
            permissions ?? new[] { PermissionCodes.Users.View, PermissionCodes.Users.Edit });
        var audit = new FakeAuditLogRepository();
        return new Setup { Service = new PermissionOverrideService(repo, new FakeUnitOfWork(), audit, session, new PermissionChecker(session)), Repository = repo, Audit = audit };
    }

    [Fact]
    public async Task Granting_a_permission_is_saved_with_its_reason_and_audited()
    {
        var s = NewSetup();

        int saved = await s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(1, PermissionOverrideMode.Grant, "  Covers the pharmacy desk  ") });

        Assert.Equal(1, saved);
        var applied = Assert.Single(s.Repository.Applied);
        Assert.Equal(AdminId, applied.Actor);
        Assert.Equal("Covers the pharmacy desk", Assert.Single(applied.Changes).Reason);
        Assert.Contains(s.Audit.Entries, a => a.Action == "UserAccess.Override" && a.Details!.Contains("Sales.Discount"));
    }

    [Fact]
    public async Task A_grant_or_a_denial_needs_a_reason()
    {
        var s = NewSetup();

        var grant = await Assert.ThrowsAsync<AccountException>(() => s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(1, PermissionOverrideMode.Grant, " ") }));
        var deny = await Assert.ThrowsAsync<AccountException>(() => s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(2, PermissionOverrideMode.Deny, null) }));

        Assert.Equal(AccountException.OverrideReasonRequired, grant.Code);
        Assert.Equal(AccountException.OverrideReasonRequired, deny.Code);
        Assert.Empty(s.Repository.Applied);
    }

    [Fact]
    public async Task Following_the_role_again_removes_the_personal_setting_without_a_reason()
    {
        var s = NewSetup();

        int saved = await s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(3, PermissionOverrideMode.Inherit, null) });

        Assert.Equal(1, saved);
        Assert.Equal(PermissionOverrideMode.Inherit, Assert.Single(Assert.Single(s.Repository.Applied).Changes).Mode);
    }

    [Fact]
    public async Task Settings_that_did_not_change_are_not_saved_again()
    {
        var s = NewSetup();

        int saved = await s.Service.SaveAsync(TargetId, new[]
        {
            new PermissionOverrideChange(1, PermissionOverrideMode.Inherit, null),
            new PermissionOverrideChange(3, PermissionOverrideMode.Deny, "Old reason")   // the same setting and the same reason
        });

        Assert.Equal(0, saved);
        Assert.Empty(s.Repository.Applied);
    }

    [Fact]
    public async Task Nobody_can_grant_a_permission_he_does_not_hold_himself()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId,
            permissions: new[] { PermissionCodes.Users.View, PermissionCodes.Users.Edit, "Sales.Discount" });

        var notHeld = await Assert.ThrowsAsync<AccountException>(() => s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(2, PermissionOverrideMode.Grant, "x") }));
        int held = await s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(1, PermissionOverrideMode.Grant, "Needs it") });

        Assert.Equal(AccountException.CannotGrantPermission, notHeld.Code);
        Assert.Equal(1, held);
    }

    [Fact]
    public async Task Denying_a_permission_does_not_need_to_hold_it()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId);

        int saved = await s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(2, PermissionOverrideMode.Deny, "Not for this cashier") });

        Assert.Equal(1, saved);
    }

    [Fact]
    public async Task Nobody_changes_his_own_permissions_or_those_of_an_account_at_his_own_level()
    {
        var self = NewSetup(role: "Manager", actorId: TargetId);
        var peer = NewSetup(role: "Manager", actorId: ManagerId, targetRole: "Manager");

        var own = await Assert.ThrowsAsync<AccountException>(() => self.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(2, PermissionOverrideMode.Deny, "x") }));
        var same = await Assert.ThrowsAsync<AccountException>(() => peer.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(2, PermissionOverrideMode.Deny, "x") }));

        Assert.Equal(AccountException.CannotChangeOwnAccess, own.Code);
        Assert.Equal(AccountException.HigherAccount, same.Code);
    }

    [Fact]
    public async Task An_unknown_permission_is_refused()
    {
        var s = NewSetup();

        var error = await Assert.ThrowsAsync<AccountException>(() => s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(999, PermissionOverrideMode.Deny, "x") }));

        Assert.Equal(AccountException.PermissionNotFound, error.Code);
    }

    [Fact]
    public async Task Changing_permissions_needs_the_edit_permission()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId, permissions: new[] { PermissionCodes.Users.View });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.Service.SaveAsync(TargetId, new[] { new PermissionOverrideChange(2, PermissionOverrideMode.Deny, "x") }));
    }

    [Fact]
    public void A_personal_setting_wins_over_the_role()
    {
        var rows = Access().Rows;

        Assert.False(rows.Single(r => r.PermissionId == 1).Effective);   // not from the role, no setting
        Assert.True(rows.Single(r => r.PermissionId == 2).Effective);    // from the role
        Assert.False(rows.Single(r => r.PermissionId == 3).Effective);   // from the role but denied for this account
        Assert.True((rows.Single(r => r.PermissionId == 1) with { Mode = PermissionOverrideMode.Grant }).Effective);
    }
}
