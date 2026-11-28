namespace SmartLost.Contracts.Listings;

public sealed record FocusRequest(Guid OperationId, FocusBox? Box = null, string? Hint = null, Guid? ExpectedSelectionId = null)
{
    public bool IsValid()
    {
        return OperationId != Guid.Empty && Hint is null or { Length: <= 160 } &&
            (Box is null ? ExpectedSelectionId is null : Hint is null && Box.IsValid());
    }
}
