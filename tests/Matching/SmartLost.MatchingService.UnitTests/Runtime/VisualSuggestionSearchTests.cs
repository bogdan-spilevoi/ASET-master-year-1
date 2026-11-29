using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Repositories;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class VisualSuggestionSearchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsOnlyPageMetadataAndBindsTheFullPrecisionDistance(bool hasHit)
    {
        using var rows = new DataTable();
        rows.Columns.Add("SourceRevision", typeof(int));
        rows.Columns.Add("Eligible", typeof(bool));
        rows.Columns.Add("CurrentPhotoId", typeof(Guid));
        rows.Columns.Add("CurrentPhotoRevision", typeof(int));
        rows.Columns.Add("EmbeddingId", typeof(Guid));
        rows.Columns.Add("ListingId", typeof(Guid));
        rows.Columns.Add("ListingRevision", typeof(int));
        rows.Columns.Add("PhotoId", typeof(Guid));
        rows.Columns.Add("PhotoRevision", typeof(int));
        rows.Columns.Add("Distance", typeof(double));
        rows.Columns.Add("RankDistance", typeof(double));
        rows.Columns.Add("PreparationFailed", typeof(bool));
        rows.Columns.Add("CategoryStamp", typeof(Guid));
        var cursor = new VisualSearchCursor(Guid.NewGuid(), 3, 0.12345678901234567, Guid.NewGuid());
        var listing = Guid.NewGuid();
        var sourcePhoto = Guid.NewGuid();
        var candidate = new VisualSearchHit(Guid.NewGuid(), 6, Guid.NewGuid(), 4, 0.25);
        if (hasHit)
        {
            rows.Rows.Add(3, true, sourcePhoto, 2, cursor.SourceEmbeddingId,
                candidate.ListingId, candidate.ListingRevision, candidate.PhotoId, candidate.PhotoRevision, candidate.Distance, candidate.RankDistance);
        }
        else
        {
            rows.Rows.Add(3, true, sourcePhoto, 2, cursor.SourceEmbeddingId);
        }

        DbContextOptions<MatchingDbContext> settings = new DbContextOptionsBuilder<MatchingDbContext>()
            .UseNpgsql("Host=localhost;Database=visual-search-test")
            .AddInterceptors(new NoConnection(), new ProjectedResults(rows, listing, cursor)).Options;
        await using var context = new MatchingDbContext(settings);

        VisualSearchPage result = await new VisualSuggestionSearch(context, new MatchingOptions())
            .SearchAsync(listing, 3, 10, cursor, CancellationToken.None);

        Assert.Equal((3, true, sourcePhoto, 2, cursor.SourceEmbeddingId),
            (result.SourceRevision, result.Eligible, result.SourcePhotoId, result.SourcePhotoRevision, result.SourceEmbeddingId));
        if (hasHit)
        {
            Assert.Equal(candidate, Assert.Single(result.Hits));
        }
        else
        {
            Assert.Empty(result.Hits);
        }
    }

    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(InterceptionResult.Suppress());
        }
    }

    private sealed class ProjectedResults(DataTable rows, Guid sourceId, VisualSearchCursor cursor) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Assert.DoesNotContain("PhotoAnalyses", command.CommandText, StringComparison.Ordinal);
            Assert.Equal(sourceId, command.Parameters["listing_id"].Value);
            Assert.Equal(cursor.SourceEmbeddingId, command.Parameters["cursor_embedding"].Value);
            Assert.Equal(cursor.SourceRevision, command.Parameters["cursor_revision"].Value);
            Assert.Equal(cursor.Distance, command.Parameters["cursor_distance"].Value);
            Assert.Equal(cursor.CandidateId, command.Parameters["cursor_candidate"].Value);
            Assert.Equal(11, command.Parameters["page_limit"].Value);
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(rows.CreateDataReader()));
        }
    }
}
