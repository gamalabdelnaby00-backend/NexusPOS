using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Authentication;

namespace UniversalPOS.Infrastructure.Data;

/// <summary>
/// Works out the branch of the signed-in user: the branch of the cash shift they are working in; without a shift (the
/// built-in administrator) the branch of their employee record; otherwise the first active branch. The answer is kept until
/// the user or the shift changes, so the lookup runs once, not on every query.
/// </summary>
public sealed class CurrentBranchProvider : ICurrentBranch
{
    private readonly CurrentUserSession _session;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly object _gate = new();

    private bool _hasValue;
    private int? _userId;
    private int? _shiftId;
    private int? _branchId;

    public CurrentBranchProvider(CurrentUserSession session, DbContextOptions<AppDbContext> options)
    {
        _session = session;
        _options = options;
    }

    public int? BranchId
    {
        get
        {
            if (!_session.IsAuthenticated || _session.UserId is not int userId)
                return null;

            int? shiftId = _session.CashShiftId;

            lock (_gate)
            {
                if (_hasValue && _userId == userId && _shiftId == shiftId)
                    return _branchId;

                _branchId = Resolve(userId, shiftId);
                _userId = userId;
                _shiftId = shiftId;
                _hasValue = true;
                return _branchId;
            }
        }
    }

    private int? Resolve(int userId, int? shiftId)
    {
        // A context of its own, without the branch filter: it is only used to find the branch.
        using var db = new AppDbContext(_options);

        int? branchId = null;

        if (shiftId is int sid)
            branchId = db.CashShifts.AsNoTracking().Where(c => c.Id == sid).Select(c => c.BranchId).FirstOrDefault();

        if (branchId is null)
        {
            int? employeeId = db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.EmployeeId).FirstOrDefault();
            if (employeeId is int eid)
                branchId = db.Employees.AsNoTracking().Where(e => e.Id == eid).Select(e => (int?)e.BranchId).FirstOrDefault();
        }

        if (branchId is int id && !db.Branches.AsNoTracking().Any(b => b.Id == id && b.IsActive))
            branchId = null;

        return branchId ?? db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Id).Select(b => (int?)b.Id).FirstOrDefault();
    }
}
