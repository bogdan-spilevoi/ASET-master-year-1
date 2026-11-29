namespace SmartLost.Contracts.Listings;

public sealed record FocusProposals(IReadOnlyList<FocusBox> Boxes)
{
    public bool IsValid()
    {
        return Boxes is { Count: <= 3 } && Boxes.All(box => box is not null && box.IsValid());
    }
}
