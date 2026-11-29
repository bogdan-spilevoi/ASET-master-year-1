namespace SmartLost.ListingsService.Application.Queries.GetListingSuggestions;

public sealed class ListingSuggestionOptions
{
    public int MaxBatchesPerRequest { get; set; } = 3;
}
