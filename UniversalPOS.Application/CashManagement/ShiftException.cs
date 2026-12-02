namespace UniversalPOS.Application.CashManagement;

/// <summary>A business rule of the shifts was not met. <see cref="Code"/> lets the screen answer in the user's language.</summary>
public sealed class ShiftException : InvalidOperationException
{
    public const string EmployeeNotFound = "EmployeeNotFound";
    public const string EmployeeInactive = "EmployeeInactive";
    public const string EmployeeNotYours = "EmployeeNotYours";
    public const string AccountNotLinked = "AccountNotLinked";
    public const string AlreadyOpen = "AlreadyOpen";
    public const string NoTerminal = "NoTerminal";
    public const string InvalidAmount = "InvalidAmount";
    public const string NotOpen = "ShiftNotOpen";
    public const string NegativeExpected = "NegativeExpected";
    public const string ShiftNotFound = "ShiftNotFound";

    public string Code { get; }

    public ShiftException(string code, string message) : base(message) => Code = code;
}
