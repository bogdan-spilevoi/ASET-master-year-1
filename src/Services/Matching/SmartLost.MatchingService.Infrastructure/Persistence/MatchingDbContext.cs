using Microsoft.EntityFrameworkCore;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Infrastructure.Persistence.Configurations;

namespace SmartLost.MatchingService.Infrastructure.Persistence;

/// <summary>Matching-owned database: search projections, cached embeddings and preparation tasks.</summary>
public sealed class MatchingDbContext(DbContextOptions<MatchingDbContext> options) : DbContext(options)
{
    public DbSet<SearchListing> SearchListings => Set<SearchListing>();

    public DbSet<ImageEmbedding> ImageEmbeddings => Set<ImageEmbedding>();

    public DbSet<EmbeddingPreparationTask> EmbeddingPreparationTasks => Set<EmbeddingPreparationTask>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        bool usePostgreSql = string.Equals(Database.ProviderName, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal);
        if (usePostgreSql)
        {
            // pgvector ranks the existing real[] vectors through an array-to-vector cast; the column type is unchanged.
            modelBuilder.HasPostgresExtension("vector");
        }

        modelBuilder.Entity<Focus.PhotoFocusSelection>(selection =>
        {
            selection.ToTable("PhotoFocusSelections");
            selection.HasKey(row => new { row.ListingId, row.PhotoId, row.PhotoRevision });
        });
        modelBuilder.Entity<Focus.PhotoFocusJob>(job =>
        {
            job.ToTable("PhotoFocusJobs");
            job.HasIndex(row => new { row.State, row.DueAt });
            if (usePostgreSql)
            {
                job.Property<uint>("RowVersion").IsRowVersion();
            }
        });
        modelBuilder.ApplyConfiguration(new Analysis.PhotoAnalysisWorkConfiguration());
        modelBuilder.ApplyConfiguration(new SearchListingConfiguration(usePostgreSql));
        modelBuilder.ApplyConfiguration(new ImageEmbeddingConfiguration());
        modelBuilder.ApplyConfiguration(new EmbeddingPreparationTaskConfiguration());
    }
}
