namespace SmartLost.MatchingService.Infrastructure.Focus;

public sealed class PhotoFocusSelection
{
    public Guid ListingId
    {
        get; init;
    }

    public Guid PhotoId
    {
        get; init;
    }

    public int PhotoRevision
    {
        get; init;
    }

    public Guid? SelectedCropId
    {
        get; set;
    }

    public Guid? ActiveCropId
    {
        get; set;
    }
}
