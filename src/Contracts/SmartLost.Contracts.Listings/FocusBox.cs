namespace SmartLost.Contracts.Listings;

/// <summary>Normalized edges on the upright original. The origin is top left and both axes run from 0 to 1000.</summary>
public sealed record FocusBox(int Left, int Top, int Right, int Bottom)
{
    public bool IsValid()
    {
        return Left >= 0 && Top >= 0 && Right <= 1000 && Bottom <= 1000 && Left < Right && Top < Bottom;
    }
}
