namespace UniversalPOS.Domain.Entities.Settings;

/// <summary>Central application settings (a single row). Tax is off until an Admin or Manager enables it.</summary>
public sealed class SystemSetting
{
    private SystemSetting() { } // EF Core

    public static SystemSetting CreateDefault() => new();

    public int Id { get; private set; }

    public bool TaxEnabled { get; private set; }
    public string TaxName { get; private set; } = "Tax";
    public decimal TaxRate { get; private set; }
    /// <summary>True: prices already include tax (the tax is extracted). False: tax is added on top of the invoice.</summary>
    public bool TaxIncluded { get; private set; } = true;

    /// <summary>Largest invoice discount (percent of subtotal) a cashier may give alone.</summary>
    public decimal MaxCashierDiscountPercent { get; private set; } = 10m;

    public string DefaultLanguage { get; private set; } = "ar-EG";
    public string DefaultTheme { get; private set; } = "Light";
    public const string DefaultExpiryAlertDays = "30,60,90";

    /// <summary>The alert periods for medicines nearing expiry, in days, comma separated (for example "30,60,90").</summary>
    public string ExpiryAlertDays { get; private set; } = DefaultExpiryAlertDays;

    public DateTime UpdatedAtUtc { get; private set; } = DateTime.UtcNow;
    public int? UpdatedByUserId { get; private set; }

    public void ConfigureTax(bool enabled, string name, decimal rate, bool included, int? updatedByUserId)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Tax name is required.", nameof(name));
        if (rate is < 0m or > 100m) throw new ArgumentOutOfRangeException(nameof(rate));
        if (updatedByUserId is <= 0) throw new ArgumentOutOfRangeException(nameof(updatedByUserId));
        TaxEnabled = enabled;
        TaxName = name.Trim();
        TaxRate = rate;
        TaxIncluded = included;
        Touch(updatedByUserId);
    }

    public void ConfigureDiscountLimit(decimal maxCashierPercent, int? updatedByUserId)
    {
        if (maxCashierPercent is < 0m or > 100m) throw new ArgumentOutOfRangeException(nameof(maxCashierPercent));
        if (updatedByUserId is <= 0) throw new ArgumentOutOfRangeException(nameof(updatedByUserId));
        MaxCashierDiscountPercent = maxCashierPercent;
        Touch(updatedByUserId);
    }

    /// <summary>The alert periods in days, smallest first; the defaults when none were saved.</summary>
    public IReadOnlyList<int> GetExpiryAlertDays()
    {
        var days = (ExpiryAlertDays ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => int.TryParse(d, out int v) ? v : 0)
            .Where(v => v is >= 1 and <= 730)
            .Distinct().OrderBy(v => v).ToList();

        return days.Count > 0 ? days : new List<int> { 30, 60, 90 };
    }

    public void ConfigureExpiryAlerts(IEnumerable<int> days, int? updatedByUserId)
    {
        ArgumentNullException.ThrowIfNull(days);
        if (updatedByUserId is <= 0) throw new ArgumentOutOfRangeException(nameof(updatedByUserId));

        var list = days.Distinct().OrderBy(d => d).ToList();
        if (list.Count is 0 or > 5) throw new ArgumentException("Between 1 and 5 alert periods are required.", nameof(days));
        if (list.Any(d => d is < 1 or > 730)) throw new ArgumentOutOfRangeException(nameof(days), "Each period must be between 1 and 730 days.");

        ExpiryAlertDays = string.Join(",", list);
        Touch(updatedByUserId);
    }

    public void ConfigureAppearance(string language, string theme, int? updatedByUserId)
    {
        if (string.IsNullOrWhiteSpace(language)) throw new ArgumentException("Language is required.", nameof(language));
        if (string.IsNullOrWhiteSpace(theme)) throw new ArgumentException("Theme is required.", nameof(theme));
        if (updatedByUserId is <= 0) throw new ArgumentOutOfRangeException(nameof(updatedByUserId));
        DefaultLanguage = language.Trim();
        DefaultTheme = theme.Trim();
        Touch(updatedByUserId);
    }

    private void Touch(int? userId)
    {
        UpdatedByUserId = userId;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
