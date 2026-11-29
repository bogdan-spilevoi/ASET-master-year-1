using SmartLost.BuildingBlocks.Core.Entities;
using SmartLost.BuildingBlocks.Core.Validation;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;
using SmartLost.ListingsService.Domain.ValueObjects;

namespace SmartLost.ListingsService.Domain.Entities;

public partial class Listing : AggregateRoot<Guid>
{
    private readonly List<string> _traits = [];
    private readonly List<ListingCategory> _categories = [];

    private Listing()
    {
    }

    public Guid AuthorId
    {
        get; private set;
    }

    public ListingType Type { get; private set; } = ListingType.Lost;

    public string Title { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public double? Latitude
    {
        get; private set;
    }

    public double? Longitude
    {
        get; private set;
    }

    public string Location { get; private set; } = string.Empty;

    public DateOnly OccurredOn
    {
        get; private set;
    }

    public string? DraftCategoryName
    {
        get; private set;
    }

    public string? DraftBroadClass
    {
        get; private set;
    }

    public string? Colour
    {
        get; private set;
    }

    public IReadOnlyCollection<string> Traits => _traits.AsReadOnly();

    public ListingState State { get; private set; } = ListingState.Draft;

    public ClosureReason? ClosureReason
    {
        get; private set;
    }

    /// <summary>Set by match decisions and recoveries; only an Open, Available listing is searchable.</summary>
    public MatchingAvailability MatchingAvailability { get; private set; } = MatchingAvailability.Available;

    public int Revision { get; private set; } = 1;

    public long ChangeSequence
    {
        get; private set;
    }

    public DateTime? PublishedAt
    {
        get; private set;
    }

    public Photo? Photo
    {
        get; private set;
    }

    public IReadOnlyCollection<ListingCategory> Categories => _categories.AsReadOnly();

    public static Listing CreateDraft(Guid authorId, ListingType type)
    {
        ListingRules.Identity(authorId);
        Guard.Against(!Enum.IsDefined(type), ListingErrors.InvalidType);
        return new Listing { Id = Guid.NewGuid(), AuthorId = authorId, Type = type };
    }

    public void UpdateDetails(Guid actorId, int expectedRevision, string title, string description,
        string location, DateOnly occurredOn, DateTime changedAtUtc, string? colour = null, IEnumerable<string>? traits = null,
        IReadOnlyList<Category>? categories = null, double? latitude = null, double? longitude = null)
    {
        EnsureEditable(actorId, expectedRevision);
        string newTitle = ListingRules.Text(title);
        string newDescription = ListingRules.Text(description);
        Guard.Against((latitude.HasValue || longitude.HasValue) && !GeoCoordinates.IsValid(latitude, longitude), ListingErrors.InvalidPin);
        double? newLatitude = latitude ?? Latitude;
        double? newLongitude = longitude ?? Longitude;
        string newLocation = newLatitude.HasValue ? location.Trim() : ListingRules.Text(location);
        Guard.Against(categories is { Count: 0 }, ListingErrors.CategoriesRequired);
        ListingRules.Utc(changedAtUtc);
        Guard.Against(occurredOn == default || occurredOn > DateOnly.FromDateTime(changedAtUtc), ListingErrors.InvalidDate);
        string[] newTraits = traits?.Select(ListingRules.Text).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        string? newColour = string.IsNullOrWhiteSpace(colour) ? null : colour.Trim();
        if (categories is not null && Title == newTitle && Description == newDescription && Location == newLocation &&
            Latitude == newLatitude && Longitude == newLongitude && OccurredOn == occurredOn && Colour == newColour &&
            _traits.SequenceEqual(newTraits) && _categories.Select(c => c.CategoryId).ToHashSet().SetEquals(categories.Select(c => c.Id)))
        {
            return;
        }
        if (categories is not null)
        {
            ReplaceCategories(categories);
        }
        Latitude = newLatitude;
        Longitude = newLongitude;
        Title = newTitle;
        Description = newDescription;
        Location = newLocation;
        OccurredOn = occurredOn;
        Colour = newColour;
        _traits.Clear();
        foreach (string trait in newTraits)
        {
            _traits.Add(trait);
        }

        ContentChanged();
    }

    public void PatchDraft(Guid actorId, int expectedRevision, DateTime changedAtUtc, string? title, string? description,
        string? location, DateOnly? occurredOn, string? colour, IReadOnlyList<string>? traits, IReadOnlyList<Category>? categories,
        string? categoryName = null, string? broadClass = null, double? latitude = null, double? longitude = null)
    {
        EnsureEditable(actorId, expectedRevision);
        Guard.Against(State != ListingState.Draft, ListingErrors.InvalidState);
        Guard.Against(title is null && description is null && location is null && occurredOn is null &&
            colour is null && traits is null && categories is null && categoryName is null && latitude is null && longitude is null, ListingErrors.InvalidPatch);
        Guard.Against((latitude.HasValue || longitude.HasValue) && !GeoCoordinates.IsValid(latitude, longitude), ListingErrors.InvalidPin);
        ListingRules.Utc(changedAtUtc);
        Guard.Against(occurredOn.HasValue && (occurredOn == default(DateOnly) || occurredOn > DateOnly.FromDateTime(changedAtUtc)),
            ListingErrors.InvalidDate);

        Guard.Against((categories is not null && categoryName is not null) || (categoryName is null && broadClass is not null), ListingErrors.InvalidCategory);
        string[]? newTraits = traits?.Select(ListingRules.Text).Distinct(StringComparer.Ordinal).ToArray();
        if (categoryName is not null || categories is not null)
        {
            string? normalizedName = string.IsNullOrWhiteSpace(categoryName) ? null : Category.NormalizeName(categoryName);
            DraftBroadClass = normalizedName is null || string.IsNullOrWhiteSpace(broadClass) ? null : Category.NormalizeName(broadClass);
            DraftCategoryName = normalizedName;
            if (categoryName is not null)
            {
                categories = [];
            }
        }
        Title = title?.Trim() ?? Title;
        Description = description?.Trim() ?? Description;
        Latitude = latitude ?? Latitude;
        Longitude = longitude ?? Longitude;
        Location = location?.Trim() ?? Location;
        OccurredOn = occurredOn ?? OccurredOn;
        if (colour is not null)
        {
            Colour = string.IsNullOrWhiteSpace(colour) ? null : colour.Trim();
        }
        if (newTraits is not null)
        {
            _traits.Clear();
            _traits.AddRange(newTraits);
        }
        if (categories is not null)
        {
            ReplaceCategories(categories);
        }
        ContentChanged();
    }

    private void ReplaceCategories(IReadOnlyList<Category> categories)
    {
        var wanted = categories.Select(c => c.Id).ToHashSet();
        foreach (ListingCategory assignment in _categories.Where(c => !wanted.Contains(c.CategoryId)).ToArray())
        {
            _categories.Remove(assignment);
            assignment.Detach();
        }
        foreach (Category category in categories.Where(c => _categories.All(a => a.CategoryId != c.Id)))
        {
            _categories.Add(ListingCategory.Create(this, category));
        }
    }

    public void AddCategory(Guid actorId, int expectedRevision, Category category)
    {
        EnsureEditable(actorId, expectedRevision);
        var assignment = ListingCategory.Create(this, category);
        if (Categories.Any(existing => existing.Category?.Id == category.Id))
        {
            return;
        }

        _categories.Add(assignment);
        ContentChanged();
    }

    public void RemoveCategory(Guid actorId, int expectedRevision, Guid categoryId)
    {
        EnsureEditable(actorId, expectedRevision);
        ListingRules.Identity(categoryId);
        ListingCategory? assignment = Categories.FirstOrDefault(existing => existing.Category?.Id == categoryId);
        if (assignment is not null)
        {
            _categories.Remove(assignment);
            assignment.Detach();
            ContentChanged();
        }
    }

    public void ReplacePhoto(Guid actorId, int expectedRevision, Photo photo)
    {
        EnsureEditable(actorId, expectedRevision);
        Guard.NotNull(photo, ListingErrors.InvalidPhoto);
        Entities.Photo.ValidateMetadata(photo);
        Guard.Against(photo.Listing is not null || photo.ListingId != Guid.Empty, ListingErrors.PhotoAlreadyAttached);
        Photo?.Detach();
        Photo = photo;
        photo.AttachTo(this);
        ContentChanged();
    }

    public void RemovePhoto(Guid actorId, int expectedRevision)
    {
        EnsureEditable(actorId, expectedRevision);
        if (Photo is not null)
        {
            Photo.Detach();
            Photo = null;
            ContentChanged();
        }
    }

    public void Publish(Guid actorId, int expectedRevision, DateTime publishedAtUtc, Category? resolvedCategory = null)
    {
        ListingRules.Owner(AuthorId, actorId);
        EnsureRevision(expectedRevision);
        ListingRules.Utc(publishedAtUtc);
        Guard.Against(State != ListingState.Draft || PublishedAt.HasValue || ClosureReason.HasValue || ChangeSequence != 0,
            ListingErrors.InvalidState);
        ValidatePublication(publishedAtUtc, resolvedCategory);
        if (resolvedCategory is not null)
        {
            _categories.Add(ListingCategory.Create(this, resolvedCategory));
        }
        DraftCategoryName = null;
        DraftBroadClass = null;
        State = ListingState.Open;
        PublishedAt = publishedAtUtc;
        AdvanceSequence();
    }

    public void Withdraw(Guid actorId, int expectedRevision)
    {
        ListingRules.Owner(AuthorId, actorId);
        EnsureRevision(expectedRevision);
        Guard.Against(State != ListingState.Open, ListingErrors.InvalidState);
        ListingRules.SequenceAvailable(this);
        State = ListingState.Closed;
        ClosureReason = Enums.ClosureReason.Withdrawn;
        AdvanceSequence();
    }

    private void EnsureEditable(Guid actorId, int expectedRevision)
    {
        ListingRules.Owner(AuthorId, actorId);
        EnsureRevision(expectedRevision);
        Guard.Against(State is not (ListingState.Draft or ListingState.Open) || ClosureReason.HasValue, ListingErrors.InvalidState);
        Guard.Against(Revision == int.MaxValue, ListingErrors.CounterExhausted);
        ListingRules.SequenceAvailable(this);
    }

    private void EnsureRevision(int expectedRevision)
    {
        ListingRules.Identity(Id);
        Guard.Against(Revision < 1 || expectedRevision != Revision, ListingErrors.RevisionConflict);
    }

    private void ContentChanged()
    {
        Revision++;
        if (State == ListingState.Open)
        {
            AdvanceSequence();
        }
    }

    internal void AdvanceSequence()
    {
        ChangeSequence++;
        AddDomainEvent(new Events.ListingChanged(CaptureSearchState()));
    }

    /// <summary>
    /// Captures the current searchable state. Requires the loaded aggregate, including its photo and
    /// category assignments with their categories.
    /// </summary>
    public ListingSearchState CaptureSearchState()
    {
        string[] categoryKeys = [.. _categories.Select(assignment => assignment.Category?.NormalizedName
            ?? throw new InvalidOperationException("Load each category assignment with its category before capturing the listing."))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return new ListingSearchState(Id, AuthorId, Type, State, Revision, ChangeSequence, OccurredOn, Location, Colour,
            [.. _traits], categoryKeys, Photo?.Id, Photo?.Revision,
            State == ListingState.Open && MatchingAvailability == MatchingAvailability.Available,
            [.. _categories.Select(row => row.Category.BroadClass).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], Latitude, Longitude);
    }

    internal void Reserve()
    {
        MatchingAvailability = MatchingAvailability.Reserved;
    }

    internal void Release()
    {
        if (MatchingAvailability == MatchingAvailability.Reserved)
        {
            MatchingAvailability = MatchingAvailability.Available;
        }
    }

    internal void MarkRecovered()
    {
        State = ListingState.Closed;
        ClosureReason = Enums.ClosureReason.Recovered;
        MatchingAvailability = MatchingAvailability.Consumed;
    }

    internal void ConsumeMatching()
    {
        MatchingAvailability = MatchingAvailability.Consumed;
    }

    private void ValidatePublication(DateTime publishedAtUtc, Category? resolvedCategory)
    {
        Guard.Against(!Enum.IsDefined(Type), ListingErrors.InvalidType);
        _ = ListingRules.Text(Title);
        _ = ListingRules.Text(Description);
        if (Latitude is null)
        {
            _ = ListingRules.Text(Location);
        }
        Guard.Against(OccurredOn == default || OccurredOn > DateOnly.FromDateTime(publishedAtUtc), ListingErrors.InvalidDate);
        Guard.Against((Categories.Count == 0 || DraftCategoryName is not null) && resolvedCategory is null, ListingErrors.CategoriesRequired);
        HashSet<Guid> categoryIds = resolvedCategory is null ? [] : [resolvedCategory.Id];
        foreach (ListingCategory assignment in Categories)
        {
            Guard.Against(assignment.Category is null || assignment.Category.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(assignment.Category.NormalizedName) || !categoryIds.Add(assignment.Category.Id),
                ListingErrors.InvalidCategory);
        }

        if (Photo is not null)
        {
            Entities.Photo.ValidateMetadata(Photo);
        }
    }
}
