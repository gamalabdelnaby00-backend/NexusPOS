namespace UniversalPOS.Domain.Entities;

/// <summary>
/// Named counter behind generated document numbers (purchase orders, stock counts). It is only ever advanced by one
/// atomic UPDATE, so two users can never receive the same number.
/// </summary>
public class DocumentSequence
{
    public int Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public int LastNumber { get; private set; }

    private DocumentSequence() { }
}
