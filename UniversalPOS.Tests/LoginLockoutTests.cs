using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using Xunit;

namespace UniversalPOS.Tests;

public sealed class LoginLockoutTests
{
    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Only what LoginService uses is real; the account-management members are not needed here.
    private sealed class OneUserRepository : IUserRepository
    {
        private readonly User _user;
        public int Updates { get; private set; }
        public OneUserRepository(User user) => _user = user;
        public Task<User?> GetByUserNameAsync(string userName) => Task.FromResult<User?>(userName == _user.UserName ? _user : null);
        public Task UpdateAsync(User user) { Updates++; return Task.CompletedTask; }
        public Task<User?> GetByIdAsync(int userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserAccountRow>> SearchAccountsAsync(string? query) => throw new NotSupportedException();
        public Task<IReadOnlyList<AccountEmployeeOption>> GetEmployeesWithoutAccountsAsync() => throw new NotSupportedException();
        public Task<IReadOnlyList<AccountRoleOption>> GetActiveRolesAsync() => throw new NotSupportedException();
        public Task<bool> UserNameExistsAsync(string userName) => throw new NotSupportedException();
        public Task<bool> EmployeeHasAccountAsync(int employeeId) => throw new NotSupportedException();
        public Task<string?> GetEmployeeDisplayNameAsync(int employeeId) => throw new NotSupportedException();
        public Task<int?> GetActiveRoleIdAsync(string roleName) => throw new NotSupportedException();
        public Task AddAccountAsync(User user) => throw new NotSupportedException();
        public Task AddUserRoleAsync(UserRole userRole) => throw new NotSupportedException();
        public Task<IReadOnlyList<AccountRoleOption>> GetAssignedRolesAsync(int userId) => throw new NotSupportedException();
        public Task RemoveUserRolesAsync(int userId) => throw new NotSupportedException();
        public Task SaveChangesAsync() => throw new NotSupportedException();
        public Task<AccountEmployeeDetails?> GetEmployeeByCodeAsync(string employeeCode) => throw new NotSupportedException();
        public Task<IReadOnlyList<AccountListRow>> ListAccountsAsync(string? query) => throw new NotSupportedException();
        public Task<AccountEditDetails?> GetAccountDetailsAsync(int userId) => throw new NotSupportedException();
        public Task<bool> UserNameExistsAsync(string userName, int exceptUserId) => throw new NotSupportedException();
    }

    private static (LoginService Service, OneUserRepository Repository, FixedClock Clock, User User) Create()
    {
        var user = new User("amal", "Amal", PasswordHashing.Hash("Right-Password-1"));
        typeof(User).GetProperty("Id")!.SetValue(user, 5);
        var repository = new OneUserRepository(user);
        var clock = new FixedClock();
        return (new LoginService(repository, new CurrentUserSession(), clock), repository, clock, user);
    }

    [Fact]
    public async Task WrongPasswords_LockTheAccountAtTheLimit()
    {
        var (service, _, _, user) = Create();
        for (int i = 0; i < LoginService.MaxFailedAttempts - 1; i++)
        {
            Assert.False(await service.ExecuteAsync("amal", "wrong"));
            Assert.Equal(LoginFailure.InvalidCredentials, service.LastFailure);
        }

        Assert.False(await service.ExecuteAsync("amal", "wrong"));
        Assert.Equal(LoginFailure.LockedOut, service.LastFailure);
        Assert.NotNull(service.LockedUntilUtc);
        Assert.True(user.IsLockedOut(new DateTime(2026, 11, 22, 12, 1, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public async Task LockedAccount_RefusesEvenTheRightPassword_UntilTheLockoutEnds()
    {
        var (service, _, clock, _) = Create();
        for (int i = 0; i < LoginService.MaxFailedAttempts; i++) await service.ExecuteAsync("amal", "wrong");

        Assert.False(await service.ExecuteAsync("amal", "Right-Password-1"));
        Assert.Equal(LoginFailure.LockedOut, service.LastFailure);

        clock.Now = clock.Now + LoginService.LockoutDuration + TimeSpan.FromSeconds(1);
        Assert.True(await service.ExecuteAsync("amal", "Right-Password-1"));
    }

    [Fact]
    public async Task SuccessfulLogin_ResetsTheFailedCounter()
    {
        var (service, _, _, user) = Create();
        for (int i = 0; i < LoginService.MaxFailedAttempts - 1; i++) await service.ExecuteAsync("amal", "wrong");
        Assert.True(await service.ExecuteAsync("amal", "Right-Password-1"));
        Assert.Equal(0, user.FailedLoginAttempts);

        // Four more wrong passwords after the success must not lock the account.
        for (int i = 0; i < LoginService.MaxFailedAttempts - 1; i++) await service.ExecuteAsync("amal", "wrong");
        Assert.False(user.IsLockedOut(DateTime.UtcNow));
    }

    [Fact]
    public async Task UnknownUser_IsRefusedWithTheSameFailureAsAWrongPassword()
    {
        var (service, repository, _, _) = Create();
        Assert.False(await service.ExecuteAsync("nobody", "whatever"));
        Assert.Equal(LoginFailure.InvalidCredentials, service.LastFailure);
        Assert.Equal(0, repository.Updates);
    }

    [Fact]
    public void ChangingThePassword_ClearsTheLockout()
    {
        var user = new User("amal", "Amal", PasswordHashing.Hash("Right-Password-1"));
        user.RegisterFailedLogin(DateTime.UtcNow, 1, TimeSpan.FromMinutes(15));
        Assert.True(user.IsLockedOut(DateTime.UtcNow));
        user.ChangePasswordHash(PasswordHashing.Hash("New-Password-2"));
        Assert.False(user.IsLockedOut(DateTime.UtcNow));
    }
}
