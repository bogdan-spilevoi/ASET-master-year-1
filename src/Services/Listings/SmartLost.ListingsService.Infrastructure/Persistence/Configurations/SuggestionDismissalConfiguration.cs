using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Infrastructure.Persistence.Configurations;

public sealed class SuggestionDismissalConfiguration : IEntityTypeConfiguration<SuggestionDismissal>
{
    public void Configure(EntityTypeBuilder<SuggestionDismissal> builder)
    {
        builder.ToTable("SuggestionDismissals");
        // Each ordered pair has stable original photo IDs. A replaced original gets a
        // new ID; a crop of the same original keeps the reviewed identity.
        builder.HasKey(dismissal => new
        {
            dismissal.OwnerId,
            dismissal.SourceListingId,
            dismissal.CandidateListingId,
            dismissal.SourcePhotoId,
            dismissal.CandidatePhotoId
        });
    }
}
