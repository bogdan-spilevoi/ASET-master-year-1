namespace SmartLost.Contracts.Listings;

public sealed record FocusOverview(DraftPhotoTarget Photo, Guid? SelectedCropId, Guid? ActiveCropId, FocusOperation? Operation);
