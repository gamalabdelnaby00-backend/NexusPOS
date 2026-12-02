namespace UniversalPOS.Application.Inventory;

/// <summary>
/// A business-rule failure of a stock count. <see cref="Code"/> lets the screen show the message in the user's language;
/// <see cref="Exception.Message"/> is an English fallback for logs.
/// </summary>
public sealed class StockCountException : InvalidOperationException
{
    public const string NotOpen = "CountNotOpen";
    public const string NothingCounted = "NothingCounted";
    public const string InvalidQuantity = "InvalidQuantity";
    public const string UnitNotAllowed = "UnitNotAllowed";
    public const string ItemNotFound = "ItemNotFound";
    public const string NoBranch = "NoBranch";
    public const string NoProducts = "NoProducts";
    public const string BalanceTooLow = "BalanceTooLow";

    public string Code { get; }
    public string? Detail { get; }

    public StockCountException(string code, string message, string? detail = null) : base(message)
    {
        Code = code;
        Detail = detail;
    }
}
