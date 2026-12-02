using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using Xunit;

namespace UniversalPOS.Tests;

public class AccountAdministrationTests
{
    private const int AdminId = 1;
    private const int ManagerId = 2;

    private sealed class FakeUserRepository : IUserRepository
    {
        private int _nextId = 10;

        public List<User> Users { get; } = new();
        public Dictionary<int, int> RoleOfUser { get; } = new();
        public List<AccountRoleOption> Roles { get; } = new() { new(1, "Admin"), new(2, "Manager"), new(3, "Cashier") };
        public List<AccountEmployeeDetails> Employees { get; } = new();

        private static void SetId(User user, int id) => typeof(User).GetProperty("Id")!.SetValue(user, id);

        public User Seed(string userName, string role, int? employeeId = null, int? id = null)
        {
            var user = new User(userName, userName, "hash");
            if (employeeId is int e) user.LinkEmployee(e);
            SetId(user, id ?? _nextId++);
            Users.Add(user);
            RoleOfUser[user.Id] = Roles.Single(r => r.Name == role).Id;
            return user;
        }

        public Task<User?> GetByIdAsync(int userId) => Task.FromResult(Users.FirstOrDefault(u => u.Id == userId));
        public Task<User?> GetByUserNameAsync(string userName) => Task.FromResult(Users.FirstOrDefault(u => u.UserName == userName));
        public Task UpdateAsync(User user) => Task.CompletedTask;
        public Task<IReadOnlyList<UserAccountRow>> SearchAccountsAsync(string? query) => Task.FromResult<IReadOnlyList<UserAccountRow>>(Array.Empty<UserAccountRow>());
        public Task<IReadOnlyList<AccountEmployeeOption>> GetEmployeesWithoutAccountsAsync() => Task.FromResult<IReadOnlyList<AccountEmployeeOption>>(Array.Empty<AccountEmployeeOption>());
        public Task<IReadOnlyList<AccountRoleOption>> GetActiveRolesAsync() => Task.FromResult<IReadOnlyList<AccountRoleOption>>(Roles);
        public Task<bool> UserNameExistsAsync(string userName) => Task.FromResult(Users.Any(u => u.UserName == userName));
        public Task<bool> UserNameExistsAsync(string userName, int exceptUserId) => Task.FromResult(Users.Any(u => u.UserName == userName && u.Id != exceptUserId));
        public Task<bool> EmployeeHasAccountAsync(int employeeId) => Task.FromResult(Users.Any(u => u.EmployeeId == employeeId && !u.IsDeleted));
        public Task<string?> GetEmployeeDisplayNameAsync(int employeeId) => Task.FromResult(Employees.FirstOrDefault(e => e.Id == employeeId && e.IsActive)?.FullName);
        public Task<int?> GetActiveRoleIdAsync(string roleName) => Task.FromResult(Roles.FirstOrDefault(r => r.Name == roleName) is { } r ? (int?)r.Id : null);
        public Task AddAccountAsync(User user) { SetId(user, _nextId++); Users.Add(user); return Task.CompletedTask; }
        public Task AddUserRoleAsync(UserRole userRole) { RoleOfUser[userRole.UserId] = userRole.RoleId; return Task.CompletedTask; }
        public Task<IReadOnlyList<AccountRoleOption>> GetAssignedRolesAsync(int userId) =>
            Task.FromResult<IReadOnlyList<AccountRoleOption>>(RoleOfUser.TryGetValue(userId, out var roleId) ? Roles.Where(r => r.Id == roleId).ToList() : new List<AccountRoleOption>());
        public Task RemoveUserRolesAsync(int userId) { RoleOfUser.Remove(userId); return Task.CompletedTask; }
        public Task SaveChangesAsync() => Task.CompletedTask;
        public Task<AccountEmployeeDetails?> GetEmployeeByCodeAsync(string employeeCode)
        {
            var found = Employees.FirstOrDefault(e => string.Equals(e.Code, employeeCode, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(found is null ? null : found with { HasAccount = Users.Any(u => u.EmployeeId == found.Id && !u.IsDeleted) });
        }
        public Task<IReadOnlyList<AccountListRow>> ListAccountsAsync(string? query) => Task.FromResult<IReadOnlyList<AccountListRow>>(Array.Empty<AccountListRow>());
        public Task<AccountEditDetails?> GetAccountDetailsAsync(int userId) => Task.FromResult<AccountEditDetails?>(null);
    }

    private sealed class Setup
    {
        public required UserAccountManagementService Service { get; init; }
        public required FakeUserRepository Users { get; init; }
        public required FakeAuditLogRepository Audit { get; init; }
    }

    private static Setup NewSetup(string role = "Admin", int actorId = AdminId, params string[] permissions)
    {
        var users = new FakeUserRepository();
        users.Employees.Add(new AccountEmployeeDetails(100, "E100", "Sara Cashier", "sara@x.com", "0100", "Cashier", "Main", true, false));
        users.Employees.Add(new AccountEmployeeDetails(101, "E101", "Omar Manager", "omar@x.com", "0101", "مدير الفرع", "Main", true, false));
        users.Employees.Add(new AccountEmployeeDetails(102, "E102", "Gone Employee", "", "", "Cashier", "Main", false, false));

        var session = new CurrentUserSession();
        session.SignIn(actorId, "actor", "Actor", new[] { role },
            permissions.Length == 0
                ? new[] { PermissionCodes.Users.View, PermissionCodes.Users.Create, PermissionCodes.Users.Edit, PermissionCodes.Users.Deactivate, PermissionCodes.Users.ResetPassword }
                : permissions);

        var audit = new FakeAuditLogRepository();
        return new Setup
        {
            Service = new UserAccountManagementService(users, new FakeUnitOfWork(), audit, session, new PermissionChecker(session)),
            Users = users, Audit = audit
        };
    }

    private static CreateAccountCommand Create(string userName = "sara.k", string password = "Secret#123", string? confirm = null, int employee = 100, string role = "Cashier", bool active = true) =>
        new(userName, password, confirm ?? password, employee, role, active);

    // ------------------------------------------------------------------ create

    [Fact]
    public async Task An_account_is_created_for_the_employee_with_the_role_the_creator_chose()
    {
        var s = NewSetup();

        int id = await s.Service.CreateAccountAsync(Create());
        var user = s.Users.Users.Single(u => u.Id == id);

        Assert.Equal("sara.k", user.UserName);
        Assert.Equal(100, user.EmployeeId);
        Assert.Equal(AdminId, user.CreatedByUserId);
        Assert.True(user.IsActive);
        Assert.Equal("Cashier", s.Users.Roles.Single(r => r.Id == s.Users.RoleOfUser[id]).Name);
        Assert.Contains(s.Audit.Entries, a => a.Action == "UserAccount.Create");
    }

    [Fact]
    public async Task The_password_is_stored_only_as_a_hash()
    {
        var s = NewSetup();

        int id = await s.Service.CreateAccountAsync(Create(password: "Secret#123"));
        var user = s.Users.Users.Single(u => u.Id == id);

        Assert.NotEqual("Secret#123", user.PasswordHash);
        Assert.True(PasswordHashing.Verify("Secret#123", user.PasswordHash));
    }

    [Fact]
    public async Task A_new_account_can_start_inactive()
    {
        var s = NewSetup();

        int id = await s.Service.CreateAccountAsync(Create(active: false));

        Assert.False(s.Users.Users.Single(u => u.Id == id).IsActive);
    }

    [Theory]
    [InlineData("ab", "Secret#123", "Secret#123", AccountException.UserNameInvalid)]
    [InlineData("sara.k", "short", "short", AccountException.WeakPassword)]
    [InlineData("sara.k", "Secret#123", "Secret#124", AccountException.PasswordMismatch)]
    public async Task A_bad_username_or_password_is_rejected(string userName, string password, string confirm, string code)
    {
        var s = NewSetup();

        var error = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(userName, password, confirm)));

        Assert.Equal(code, error.Code);
        Assert.Empty(s.Users.Users);
    }

    [Fact]
    public async Task An_employee_cannot_have_two_accounts_and_a_username_cannot_be_used_twice()
    {
        var s = NewSetup();
        await s.Service.CreateAccountAsync(Create());

        var again = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(userName: "other.name")));
        var taken = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(employee: 101, role: "Manager")));

        Assert.Equal(AccountException.EmployeeHasAccount, again.Code);
        Assert.Equal(AccountException.UserNameTaken, taken.Code);
    }

    [Fact]
    public async Task An_unknown_or_inactive_employee_gets_no_account()
    {
        var s = NewSetup();

        var unknown = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(employee: 999)));
        var inactive = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(employee: 102)));

        Assert.Equal(AccountException.EmployeeNotFound, unknown.Code);
        Assert.Equal(AccountException.EmployeeNotFound, inactive.Code);
    }

    [Fact]
    public async Task A_manager_cannot_create_a_manager_or_an_admin_account()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId);

        var admin = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(role: "Admin")));
        var manager = await Assert.ThrowsAsync<AccountException>(() => s.Service.CreateAccountAsync(Create(role: "Manager")));
        int cashier = await s.Service.CreateAccountAsync(Create(role: "Cashier"));

        Assert.Equal(AccountException.RoleNotAllowed, admin.Code);
        Assert.Equal(AccountException.RoleNotAllowed, manager.Code);
        Assert.True(cashier > 0);
    }

    [Fact]
    public async Task Creating_an_account_needs_the_permission()
    {
        var s = NewSetup(role: "Cashier", actorId: 5, PermissionCodes.Users.View);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.Service.CreateAccountAsync(Create()));
    }

    [Fact]
    public async Task The_employee_lookup_shows_the_details_and_whether_an_account_exists()
    {
        var s = NewSetup();

        var before = await s.Service.LookupEmployeeAsync("e100");
        await s.Service.CreateAccountAsync(Create());
        var after = await s.Service.LookupEmployeeAsync("E100");
        var unknown = await Assert.ThrowsAsync<AccountException>(() => s.Service.LookupEmployeeAsync("NOPE"));

        Assert.Equal("Sara Cashier", before.FullName);
        Assert.False(before.HasAccount);
        Assert.True(after.HasAccount);
        Assert.Equal(AccountException.EmployeeNotFound, unknown.Code);
    }

    // ------------------------------------------------------------------ edit

    [Fact]
    public async Task Editing_changes_the_username_and_role_and_records_who_changed_it_without_touching_the_password()
    {
        var s = NewSetup();
        int id = await s.Service.CreateAccountAsync(Create());
        string hashBefore = s.Users.Users.Single(u => u.Id == id).PasswordHash;

        await s.Service.UpdateAccountAsync(new UpdateAccountCommand(id, "sara.new", "Manager", true));
        var user = s.Users.Users.Single(u => u.Id == id);

        Assert.Equal("sara.new", user.UserName);
        Assert.Equal("Manager", s.Users.Roles.Single(r => r.Id == s.Users.RoleOfUser[id]).Name);
        Assert.Equal(AdminId, user.UpdatedByUserId);
        Assert.NotNull(user.UpdatedAtUtc);
        Assert.Equal(hashBefore, user.PasswordHash);
        Assert.Contains(s.Audit.Entries, a => a.Action == "UserAccount.Update" && a.Details!.Contains("sara.new"));
    }

    [Fact]
    public async Task Nobody_can_change_the_role_or_status_of_his_own_account()
    {
        var s = NewSetup();
        var me = s.Users.Seed("admin", "Admin", id: AdminId);

        var role = await Assert.ThrowsAsync<AccountException>(() => s.Service.UpdateAccountAsync(new UpdateAccountCommand(me.Id, "admin", "Cashier", true)));
        var status = await Assert.ThrowsAsync<AccountException>(() => s.Service.UpdateAccountAsync(new UpdateAccountCommand(me.Id, "admin", "Admin", false)));

        Assert.Equal(AccountException.CannotChangeOwnAccess, role.Code);
        Assert.Equal(AccountException.CannotChangeOwnAccess, status.Code);
    }

    [Fact]
    public async Task A_manager_cannot_edit_an_admin_or_another_manager()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId);
        var admin = s.Users.Seed("boss", "Admin");
        var peer = s.Users.Seed("peer", "Manager");

        var a = await Assert.ThrowsAsync<AccountException>(() => s.Service.UpdateAccountAsync(new UpdateAccountCommand(admin.Id, "boss", "Admin", true)));
        var b = await Assert.ThrowsAsync<AccountException>(() => s.Service.UpdateAccountAsync(new UpdateAccountCommand(peer.Id, "peer", "Manager", true)));

        Assert.Equal(AccountException.HigherAccount, a.Code);
        Assert.Equal(AccountException.HigherAccount, b.Code);
    }

    [Fact]
    public async Task A_username_that_belongs_to_another_account_is_refused()
    {
        var s = NewSetup();
        s.Users.Seed("taken", "Cashier");
        int id = await s.Service.CreateAccountAsync(Create());

        var error = await Assert.ThrowsAsync<AccountException>(() => s.Service.UpdateAccountAsync(new UpdateAccountCommand(id, "taken", "Cashier", true)));

        Assert.Equal(AccountException.UserNameTaken, error.Code);
    }

    [Fact]
    public async Task Switching_an_account_off_needs_the_deactivate_permission()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId, PermissionCodes.Users.View, PermissionCodes.Users.Edit);
        var cashier = s.Users.Seed("cash", "Cashier");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.Service.UpdateAccountAsync(new UpdateAccountCommand(cashier.Id, "cash", "Cashier", false)));
        Assert.True(cashier.IsActive);
    }

    // ------------------------------------------------------------------ delete (soft)

    [Fact]
    public async Task Deleting_an_account_keeps_the_row_and_blocks_it_from_signing_in()
    {
        var s = NewSetup();
        int id = await s.Service.CreateAccountAsync(Create());

        await s.Service.DeleteAccountAsync(id);
        var user = s.Users.Users.Single(u => u.Id == id);   // still there: the history that refers to it stays valid

        Assert.True(user.IsDeleted);
        Assert.False(user.IsActive);
        Assert.Equal(AdminId, user.DeletedByUserId);
        Assert.NotNull(user.DeletedAtUtc);
        Assert.Contains(s.Audit.Entries, a => a.Action == "UserAccount.Delete");
    }

    [Fact]
    public async Task The_employee_of_a_deleted_account_can_get_a_new_account()
    {
        var s = NewSetup();
        int id = await s.Service.CreateAccountAsync(Create());
        await s.Service.DeleteAccountAsync(id);

        int again = await s.Service.CreateAccountAsync(Create(userName: "sara.second"));

        Assert.NotEqual(id, again);
        Assert.Equal(2, s.Users.Users.Count);
    }

    [Fact]
    public async Task Nobody_can_delete_his_own_account_or_a_higher_one()
    {
        var s = NewSetup(role: "Manager", actorId: ManagerId);
        var me = s.Users.Seed("me", "Manager", id: ManagerId);
        var admin = s.Users.Seed("boss", "Admin");

        var self = await Assert.ThrowsAsync<AccountException>(() => s.Service.DeleteAccountAsync(me.Id));
        var higher = await Assert.ThrowsAsync<AccountException>(() => s.Service.DeleteAccountAsync(admin.Id));

        Assert.Equal(AccountException.CannotDeleteSelf, self.Code);
        Assert.Equal(AccountException.HigherAccount, higher.Code);
        Assert.False(admin.IsDeleted);
    }

    // ------------------------------------------------------------------ the role suggestion

    [Theory]
    [InlineData("Cashier", "Cashier")]
    [InlineData("كاشير", "Cashier")]
    [InlineData("محاسب أول", "Accountant")]
    [InlineData("مدير الفرع", "Manager")]
    [InlineData("Pharmacist", null)]
    [InlineData("", null)]
    public void A_job_title_only_suggests_a_role(string jobTitle, string? expected)
    {
        Assert.Equal(expected, AccountRoleSuggestion.Suggest(jobTitle, new[] { "Cashier", "Accountant", "Manager", "Admin" }));
    }

    [Fact]
    public void Admin_is_never_suggested_and_a_role_the_creator_cannot_give_is_not_suggested()
    {
        Assert.Null(AccountRoleSuggestion.Suggest("Admin", new[] { "Cashier", "Admin" }));
        Assert.Null(AccountRoleSuggestion.Suggest("Manager", new[] { "Cashier" }));
    }
}
