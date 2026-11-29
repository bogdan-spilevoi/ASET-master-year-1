namespace SmartLost.ListingsService.Domain.Enums;

/// <summary>Whether an Open listing can still be offered as a match; decisions and recoveries change it.</summary>
public enum MatchingAvailability
{
    Available = 0,
    Reserved = 1,
    Consumed = 2,
}
