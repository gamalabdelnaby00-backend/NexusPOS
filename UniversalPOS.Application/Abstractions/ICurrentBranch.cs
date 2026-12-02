namespace UniversalPOS.Application.Abstractions;

/// <summary>
/// The branch the system is working in right now. Stock balances and stock movements are kept per branch, and the database
/// context scopes them to this branch, so one branch can never read or change another branch's stock.
/// </summary>
public interface ICurrentBranch
{
    /// <summary>Null when nobody is signed in, or when the store has no branch at all.</summary>
    int? BranchId { get; }
}
