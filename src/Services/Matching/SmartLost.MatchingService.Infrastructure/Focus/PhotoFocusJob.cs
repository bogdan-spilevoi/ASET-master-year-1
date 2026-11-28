namespace SmartLost.MatchingService.Infrastructure.Focus;

public sealed class PhotoFocusJob
{
    public Guid Id
    {
        get; init;
    }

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

    public required string RequestJson
    {
        get; init;
    }

    public string State
    {
        get; set;
    } = "Pending";

    public DateTime DueAt
    {
        get; set;
    }

    public int Attempt
    {
        get; set;
    }

    public int BusyResponses
    {
        get; set;
    }

    public Guid Lease
    {
        get; set;
    }

    public Guid? RepresentationId
    {
        get; init;
    }

    public string? ErrorCode
    {
        get; set;
    }

    public string? ProposalsJson
    {
        get; set;
    }

    public float[]? Vector
    {
        get; set;
    }

    public string? ModelVersion
    {
        get; set;
    }

    public string? PreprocessingVersion
    {
        get; set;
    }
}
