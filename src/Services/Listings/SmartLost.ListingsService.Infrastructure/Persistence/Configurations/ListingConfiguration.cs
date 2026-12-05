using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Infrastructure.Persistence.Configurations;

public sealed class ListingConfiguration : IEntityTypeConfiguration<Listing>
{
    public void Configure(EntityTypeBuilder<Listing> builder)
    {
        builder.ToTable("Listings", table => table.HasCheckConstraint("CK_Listings_Coordinates",
            """("Latitude" IS NULL AND "Longitude" IS NULL) OR ("Latitude" IS NOT NULL AND "Longitude" IS NOT NULL AND "Latitude" BETWEEN -90 AND 90 AND "Longitude" BETWEEN -180 AND 180)"""));
        builder.HasKey(listing => listing.Id);
        builder.Property(listing => listing.Id).ValueGeneratedNever();
        builder.Ignore(listing => listing.DomainEvents);
        builder.Property(listing => listing.Title).IsRequired();
        builder.Property(listing => listing.Description).IsRequired();
        builder.Property(listing => listing.Location).IsRequired();
        builder.Property(listing => listing.OccurredOn).HasColumnType("date");
        builder.Property(listing => listing.Revision).IsConcurrencyToken();
        builder.Property(listing => listing.ChangeSequence).IsConcurrencyToken();
        builder.PrimitiveCollection(listing => listing.Traits).HasField("_traits")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasOne(listing => listing.Photo).WithOne(photo => photo.Listing)
            .HasForeignKey<Photo>(photo => photo.ListingId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(listing => listing.Categories).WithOne(assignment => assignment.Listing)
            .HasForeignKey(assignment => assignment.ListingId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(listing => listing.Categories).HasField("_categories")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        // Every loaded aggregate is complete, so each ListingChanged snapshot sees its photo and categories.
        builder.Navigation(listing => listing.Photo).AutoInclude();
        builder.Navigation(listing => listing.Categories).AutoInclude();
        builder.HasIndex(listing => listing.AuthorId);
        builder.HasIndex(listing => new { listing.State, listing.Type });
    }
}
