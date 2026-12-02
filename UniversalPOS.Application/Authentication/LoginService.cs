using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.Authentication;

public enum LoginFailure { None, InvalidCredentials, LockedOut }

public sealed class LoginService
{
    /// <summary>Wrong passwords in a row before the account is locked.</summary>
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    // Used to spend the same time on an unknown or inactive account as on a real one, so the answer time does not reveal
    // which user names exist. Built once, on first use.
    private static readonly Lazy<string> TimingHash = new(() => PasswordHashing.Hash("timing-equaliser-not-a-real-password"));

    private readonly IUserRepository _userRepository;
    private readonly CurrentUserSession _session;
    private readonly TimeProvider _time;

    /// <summary>Why the last <see cref="ExecuteAsync"/> returned false.</summary>
    public LoginFailure LastFailure { get; private set; }

    /// <summary>When the lockout ends, set when <see cref="LastFailure"/> is <see cref="LoginFailure.LockedOut"/>.</summary>
    public DateTime? LockedUntilUtc { get; private set; }

    public LoginService(IUserRepository userRepository, CurrentUserSession session, TimeProvider? time = null)
    {
        _userRepository = userRepository;
        _session = session;
        _time = time ?? TimeProvider.System;
    }

    public async Task<bool> ExecuteAsync(string userName,string password)
    {
        LastFailure = LoginFailure.None;
        LockedUntilUtc = null;

        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
        {
            LastFailure = LoginFailure.InvalidCredentials;
            return false;
        }

        var user = await _userRepository.GetByUserNameAsync(userName.Trim());
        DateTime nowUtc = _time.GetUtcNow().UtcDateTime;

        if (user is null || !user.IsActive)
        {
            await Task.Run(() => PasswordHashing.Verify(password, TimingHash.Value));
            LastFailure = LoginFailure.InvalidCredentials;
            return false;
        }

        // A locked account is refused without checking the password, so guessing cannot continue during the lockout.
        if (user.IsLockedOut(nowUtc))
        {
            LastFailure = LoginFailure.LockedOut;
            LockedUntilUtc = user.LockoutEndUtc;
            return false;
        }

        // PBKDF2 is intentionally expensive for security. Run it off the UI thread
        // so password verification cannot freeze the login window.
        bool passwordValid = await Task.Run(() => PasswordHashing.Verify(password, user.PasswordHash));
        if (!passwordValid)
        {
            user.RegisterFailedLogin(nowUtc, MaxFailedAttempts, LockoutDuration);
            await _userRepository.UpdateAsync(user);
            if (user.IsLockedOut(nowUtc))
            {
                LastFailure = LoginFailure.LockedOut;
                LockedUntilUtc = user.LockoutEndUtc;
            }
            else
            {
                LastFailure = LoginFailure.InvalidCredentials;
            }
            return false;
        }

        var (roleNames, permissionCodes) = UserPermissionResolver.Resolve(user);

        user.RecordSuccessfulLogin();
        await _userRepository.UpdateAsync(user);

        _session.SignIn(user.Id,user.UserName,user.DisplayName,roleNames,permissionCodes);

        return true;
    }
}
