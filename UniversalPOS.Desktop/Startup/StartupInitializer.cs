using System;
using System.Threading.Tasks;

namespace UniversalPOS.Desktop.Startup;

public enum StartupState { NotStarted, Running, Ready, Failed }

/// <summary>
/// Runs the database initialisation exactly once per process (connect, apply pending migrations, seed) and lets the
/// sign-in screen wait for it. <see cref="Completion"/> never faults: the outcome is in <see cref="State"/> and
/// <see cref="Failure"/>, so a failed start-up can be reported accurately instead of being swallowed.
/// </summary>
public sealed class StartupInitializer
{
    public static StartupInitializer Current { get; } = new();

    private readonly object _gate = new();
    private Func<Task>? _work;
    private Task _completion = Task.CompletedTask;

    public StartupState State { get; private set; } = StartupState.NotStarted;
    public Exception? Failure { get; private set; }
    public Task Completion => _completion;

    public void Begin(Func<Task> work)
    {
        lock (_gate)
        {
            if (State != StartupState.NotStarted) return;   // never initialise twice
            _work = work;
            _completion = RunAsync();
        }
    }

    /// <summary>Runs the work again after a failure; returns the running task when one is already in progress.</summary>
    public Task RetryAsync()
    {
        lock (_gate)
        {
            if (State == StartupState.Running) return _completion;
            if (State != StartupState.Failed || _work is null) return Task.CompletedTask;
            _completion = RunAsync();
            return _completion;
        }
    }

    private async Task RunAsync()
    {
        State = StartupState.Running;
        Failure = null;
        const int maxAttempts = 4;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await _work!();
                State = StartupState.Ready;
                AppLog.Info("Database initialisation finished.");
                return;
            }
            catch (Exception ex)
            {
                Failure = ex;
                AppLog.Error($"Database initialisation attempt {attempt}/{maxAttempts} failed", ex);

                // SQL Server that is still waking up recovers on its own; other failures will not, so stop early.
                if (!DatabaseErrorClassifier.IsTransient(ex) || attempt == maxAttempts) break;
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            }
        }

        State = StartupState.Failed;
    }
}
