namespace UniversalPOS.Application.Purchasing;

/// <summary>The record was changed by someone else after it was loaded (optimistic concurrency).</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(Exception inner)
        : base("The record was modified by another user. Reload it and try again.", inner) { }
}
