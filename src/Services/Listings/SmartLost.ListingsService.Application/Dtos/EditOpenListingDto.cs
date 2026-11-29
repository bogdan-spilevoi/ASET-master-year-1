namespace SmartLost.ListingsService.Application.Dtos;

public sealed record EditOpenListingDto(int ExpectedRevision, string Title, string Description, DateOnly OccurredOn,
    Guid[] CategoryIds, string[] Traits, string? Colour = null, string? Location = null,
    double? Latitude = null, double? Longitude = null);
