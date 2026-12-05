using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Infrastructure.AutomaticSuggestions;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class SuggestionUpdatesTests
{
    [Fact]
    public async Task InternalUpdatesRequireTheServiceKeyAndReturnTheVersionForTheCurrentProjection()
    {
        using var rows = new DataTable();
        rows.Columns.Add("Available", typeof(bool));
        rows.Columns.Add("Revision", typeof(int));
        rows.Columns.Add("Version", typeof(long));
        rows.Rows.Add(true, 7, 9_007_199_254_740_993L);
        var listingId = Guid.NewGuid();
        var results = new ProjectedUpdates(rows, listingId);
        DbContextOptions<MatchingDbContext> settings = new DbContextOptionsBuilder<MatchingDbContext>()
            .UseNpgsql("Host=localhost;Database=suggestion-updates-test")
            .AddInterceptors(new NoConnection(), results).Options;
        await using var context = new MatchingDbContext(settings);
        using var factory = new MatchingApiFactory(overrides: new Dictionary<string, string?> { ["ListingsPhotos:ApiKey"] = "test-only-key" });
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ISuggestionUpdatesReader>(new SuggestionUpdatesReader(context))));
        using HttpClient client = host.CreateClient();
        string route = $"/internal/matching/listings/{listingId:D}/suggestion-updates";

        using HttpResponseMessage anonymous = await client.GetAsync(route + "?revision=7");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Listings-Photo-Key", "test-only-key");
        using HttpResponseMessage invalid = await client.GetAsync(route + "?revision=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(0, results.ReadCount);

        using HttpResponseMessage stale = await client.GetAsync(route + "?revision=6");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("0", (await client.GetFromJsonAsync<SuggestionUpdatesResponse>(route + "?revision=8"))?.Version);
        Assert.Equal("9007199254740993", (await client.GetFromJsonAsync<SuggestionUpdatesResponse>(route + "?revision=7"))?.Version);
        rows.Rows[0]["Available"] = false;
        Assert.Equal("0", (await client.GetFromJsonAsync<SuggestionUpdatesResponse>(route + "?revision=7"))?.Version);
        rows.Clear();
        Assert.Equal("0", (await client.GetFromJsonAsync<SuggestionUpdatesResponse>(route + "?revision=7"))?.Version);
        Assert.Equal(5, results.ReadCount);
    }

    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(InterceptionResult.Suppress());
        }
    }

    private sealed class ProjectedUpdates(DataTable rows, Guid listingId) : DbCommandInterceptor
    {
        internal int ReadCount
        {
            get;
            private set;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            Assert.Equal(listingId, Assert.Single(command.Parameters.Cast<DbParameter>()).Value);
            Assert.Contains("LEFT JOIN \"AutomaticSuggestionVersions\"", command.CommandText, StringComparison.Ordinal);
            Assert.Contains("COALESCE(v.\"Version\", 0)", command.CommandText, StringComparison.Ordinal);
            Assert.Contains("s.\"Type\" = 'Lost'", command.CommandText, StringComparison.Ordinal);
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(rows.CreateDataReader()));
        }
    }
}
