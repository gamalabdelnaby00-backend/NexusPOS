namespace UniversalPOS.Domain.Enums;

/// <summary>The state of a returned product. Only a resellable product goes back to the stock.</summary>
public enum ReturnItemCondition
{
    Resellable = 0,
    Damaged = 1,
    Expired = 2
}
