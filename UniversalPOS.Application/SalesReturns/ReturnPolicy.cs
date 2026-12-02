using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.SalesReturns;

/// <summary>The rules of a return that need no database: the 48-hour window and how a refund is split between payment methods.</summary>
public static class ReturnPolicy
{
    /// <summary>A return is accepted up to this many hours after the invoice was issued.</summary>
    public const double ReturnWindowHours = 48d;

    /// <summary>Exact hours between the invoice and now (not a comparison of calendar days).</summary>
    public static double HoursSince(DateTime soldAtUtc, DateTime nowUtc) => (nowUtc - soldAtUtc).TotalHours;

    /// <summary>Exactly 48 hours is still allowed; anything later is not.</summary>
    public static bool IsWithinWindow(DateTime soldAtUtc, DateTime nowUtc) => HoursSince(soldAtUtc, nowUtc) <= ReturnWindowHours;

    /// <summary>
    /// How much of a refund goes to which method. Without a requested method the refund goes back to the methods the customer
    /// paid with, in proportion to what each of them can still give back, never more than that (cents are shared out so the
    /// lines add up to the total). With a requested method the whole refund goes to it; when that method cannot cover it
    /// (for example cash for a card payment) the refund "differs from the original" and needs a supervisor.
    /// </summary>
    public static (IReadOnlyList<RefundLine> Lines, bool Differs) Allocate(
        decimal total, IReadOnlyDictionary<PaymentMethod, decimal> refundable, PaymentMethod? requested)
    {
        if (total <= 0m) throw new ArgumentOutOfRangeException(nameof(total));

        if (requested is PaymentMethod method)
        {
            decimal available = refundable.TryGetValue(method, out var a) ? a : 0m;
            return (new[] { new RefundLine(method, total) }, available < total);
        }

        var methods = Enum.GetValues<PaymentMethod>().Where(m => refundable.TryGetValue(m, out var v) && v > 0m).ToList();
        decimal capacity = methods.Sum(m => refundable[m]);
        if (methods.Count == 0 || capacity < total)
            return (new[] { new RefundLine(PaymentMethod.Cash, total) }, true);   // nothing left to give back to: only a supervisor may refund

        var amounts = methods.ToDictionary(m => m, m => Math.Min(refundable[m], decimal.Round(total * refundable[m] / capacity, 2, MidpointRounding.AwayFromZero)));
        decimal missing = total - amounts.Values.Sum();
        foreach (var m in methods)
        {
            if (missing == 0m) break;
            decimal room = refundable[m] - amounts[m];
            decimal add = missing > 0m ? Math.Min(room, missing) : Math.Max(-amounts[m], missing);
            amounts[m] += add;
            missing -= add;
        }

        if (missing != 0m) amounts[methods[0]] += missing;   // only if rounding left a few cents over

        return (methods.Where(m => amounts[m] > 0m).Select(m => new RefundLine(m, amounts[m])).ToList(), false);
    }
}
