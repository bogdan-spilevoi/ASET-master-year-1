using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.ListingsService.UnitTests;

public sealed class ListingsPersistenceTests
{
    [Fact]
    public void MigrationsPreserveTheOriginalSchemaAndAddAReversibleOutbox()
    {
        using ListingsDbContext context = new ListingsDbContextFactory().CreateDbContext([]);
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", context.Database.ProviderName);
        Assert.False(context.Database.HasPendingModelChanges());
        IMigrationsAssembly assembly = context.GetService<IMigrationsAssembly>();
        Assert.Equal(11, assembly.Migrations.Count);
        KeyValuePair<string, System.Reflection.TypeInfo> entry = Assert.Single(assembly.Migrations, item => item.Key.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.EndsWith("_InitialCreate", entry.Key, StringComparison.Ordinal);
        Migration migration = assembly.CreateMigration(entry.Value, context.Database.ProviderName!);
        Assert.Equal(7, migration.UpOperations.OfType<CreateTableOperation>().Count());
        Assert.Equal(7, migration.DownOperations.OfType<DropTableOperation>().Count());
        CreateTableOperation assignments = Assert.Single(migration.UpOperations.OfType<CreateTableOperation>(), table => table.Name == "ListingCategories");
        Assert.Equal(["ListingId", "CategoryId"], assignments.PrimaryKey!.Columns);
        Assert.DoesNotContain(migration.UpOperations.OfType<CreateTableOperation>(), table => table.Name is "Users" or "OutboxMessages");
        Assert.Equal(7, migration.TargetModel.GetEntityTypes().Count());
        KeyValuePair<string, System.Reflection.TypeInfo> outboxEntry = Assert.Single(assembly.Migrations, item => item.Key.EndsWith("_AddListingsOutbox", StringComparison.Ordinal));
        Migration outbox = assembly.CreateMigration(outboxEntry.Value, context.Database.ProviderName!);
        Assert.Equal("OutboxMessages", Assert.Single(outbox.UpOperations.OfType<CreateTableOperation>()).Name);
        Assert.Equal("OutboxMessages", Assert.Single(outbox.DownOperations.OfType<DropTableOperation>()).Name);
        Assert.Equal(8, outbox.TargetModel.GetEntityTypes().Count());
        string script = context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("__EFMigrationsHistory", script, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_Photos_ListingId\"", script, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_Recoveries_MatchDecisionId\"", script, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_CredibilityEntries_RecoveryId\"", script, StringComparison.Ordinal);
        KeyValuePair<string, System.Reflection.TypeInfo> chatEntry = Assert.Single(assembly.Migrations,
            item => item.Key.EndsWith("_AddMatchChatMessages", StringComparison.Ordinal));
        Migration chat = assembly.CreateMigration(chatEntry.Value, context.Database.ProviderName!);
        CreateTableOperation chatTable = Assert.Single(chat.UpOperations.OfType<CreateTableOperation>());
        Assert.Equal("MatchChatMessages", chatTable.Name);
        Assert.Equal("MatchDecisions", Assert.Single(chatTable.ForeignKeys).PrincipalTable);
        Assert.Equal("MatchChatMessages", Assert.Single(chat.DownOperations.OfType<DropTableOperation>()).Name);
        CreateIndexOperation retryIndex = Assert.Single(chat.UpOperations.OfType<CreateIndexOperation>(), index => index.IsUnique);
        Assert.Equal(["DecisionId", "SenderId", "ClientMessageId"], retryIndex.Columns);
        string rollback = context.GetService<IMigrator>().GenerateScript(assembly.Migrations.Keys.Last(), Migration.InitialDatabase);
        Assert.Contains("DROP PROCEDURE merge_listing_category", rollback, StringComparison.Ordinal);
        Assert.Contains("DROP TABLE \"Listings\"", rollback, StringComparison.Ordinal);

        KeyValuePair<string, System.Reflection.TypeInfo> availabilityEntry = Assert.Single(assembly.Migrations,
            item => item.Key.EndsWith("_AddListingMatchingAvailability", StringComparison.Ordinal));
        Migration availability = assembly.CreateMigration(availabilityEntry.Value, context.Database.ProviderName!);
        AddColumnOperation column = Assert.Single(availability.UpOperations.OfType<AddColumnOperation>());
        Assert.Equal(("Listings", "MatchingAvailability", 0), (column.Table, column.Name, (int)column.DefaultValue!));
        Assert.Contains("\"MatchingAvailability\" = 2", Assert.Single(availability.UpOperations.OfType<SqlOperation>()).Sql, StringComparison.Ordinal);
        Assert.Equal("MatchingAvailability", Assert.Single(availability.DownOperations.OfType<DropColumnOperation>()).Name);
        Assert.NotNull(availability.TargetModel!.FindEntityType(typeof(Listing))!.FindProperty(nameof(Listing.MatchingAvailability)));

        KeyValuePair<string, System.Reflection.TypeInfo> dismissalEntry = Assert.Single(assembly.Migrations,
            item => item.Key.EndsWith("_AddSuggestionDismissals", StringComparison.Ordinal));
        Migration dismissals = assembly.CreateMigration(dismissalEntry.Value, context.Database.ProviderName!);
        CreateTableOperation table = Assert.Single(dismissals.UpOperations.OfType<CreateTableOperation>());
        Assert.Equal("SuggestionDismissals", table.Name);
        Assert.Equal(["OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId", "CandidatePhotoId"], table.PrimaryKey!.Columns);
        Assert.Contains(table.Columns, column => column.Name == "SourcePhotoRevision");
        Assert.Contains(table.Columns, column => column.Name == "CandidatePhotoRevision");
        Assert.Equal("SuggestionDismissals", Assert.Single(dismissals.DownOperations.OfType<DropTableOperation>()).Name);

        KeyValuePair<string, System.Reflection.TypeInfo> publishEntry = Assert.Single(assembly.Migrations,
            item => item.Key.EndsWith("_PublishedCategoryMetadata", StringComparison.Ordinal));
        Migration publish = assembly.CreateMigration(publishEntry.Value, context.Database.ProviderName!);
        Assert.Contains("ADD COLUMN IF NOT EXISTS", Assert.Single(publish.UpOperations.OfType<SqlOperation>()).Sql, StringComparison.Ordinal);
        Assert.Empty(publish.DownOperations);
        Migration refresh = assembly.CreateMigration(assembly.Migrations.Single(row =>
            row.Key.EndsWith("_RefreshMergedCategories", StringComparison.Ordinal)).Value, context.Database.ProviderName!);
        Assert.Contains("category_merged", Assert.Single(refresh.UpOperations.OfType<SqlOperation>()).Sql, StringComparison.Ordinal);
        Assert.Contains("DROP TRIGGER", Assert.Single(refresh.DownOperations.OfType<SqlOperation>()).Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void DesignTimeSettingsAllowOfflineSchemaWorkAndExplicitConnectionOverrides()
    {
        string directory = Path.Combine(Path.GetTempPath(), "listings-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "appsettings.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                ConnectionStrings = new
                {
                    ListingsDatabase = "Host=json-settings;Database=unused"
                }
            }));
            using ListingsDbContext fromFile = new ListingsDbContextFactory().CreateDbContext(["--SettingsFile", path]);
            Assert.Equal("Host=json-settings;Database=unused", fromFile.Database.GetConnectionString());
            string environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
            File.WriteAllText(Path.Combine(directory, $"appsettings.{environment}.json"),
                "{\"ConnectionStrings\":{\"ListingsDatabase\":\"Host=environment-settings;Database=unused\"}}");
            using ListingsDbContext fromEnvironmentFile = new ListingsDbContextFactory().CreateDbContext(["--SettingsFile", path]);
            Assert.Equal("Host=environment-settings;Database=unused", fromEnvironmentFile.Database.GetConnectionString());
            using ListingsDbContext overridden = new ListingsDbContextFactory().CreateDbContext(
                ["--SettingsFile", path, "--ConnectionStrings:ListingsDatabase", "Host=explicit;Database=unused"]);
            Assert.Equal("Host=explicit;Database=unused", overridden.Database.GetConnectionString());
            File.Delete(Path.Combine(directory, $"appsettings.{environment}.json"));
            File.WriteAllText(path, "{}");
            using ListingsDbContext offline = new ListingsDbContextFactory().CreateDbContext(["--SettingsFile", path]);
            Assert.Equal("Host=localhost;Port=5433;Database=listingsservice;Username=listingsservice", offline.Database.GetConnectionString());
            Assert.Throws<FileNotFoundException>(() => new ListingsDbContextFactory().CreateDbContext(["--SettingsFile", Path.Combine(directory, "missing.json")]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RegistrationIsScopedRequiresConfigurationAndDoesNotConnectOrMigrate()
    {
        IConfiguration missing = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddListingsPersistence(missing));
        IConfiguration blank = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ListingsDatabase"] = " "
        }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddListingsPersistence(blank));
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ListingsDatabase"] = "Host=unused;Database=listingsservice;Username=unused"
        }).Build();
        var services = new ServiceCollection();
        Assert.Same(services, services.AddListingsPersistence(configuration));
        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using IServiceScope first = provider.CreateScope();
        using IServiceScope second = provider.CreateScope();
        ListingsDbContext context = first.ServiceProvider.GetRequiredService<ListingsDbContext>();
        Assert.Same(context, first.ServiceProvider.GetRequiredService<ListingsDbContext>());
        Assert.NotSame(context, second.ServiceProvider.GetRequiredService<ListingsDbContext>());
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", context.Database.ProviderName);
        Assert.Equal("Listings", context.Listings.EntityType.GetTableName());
        Assert.Equal("Photos", context.Photos.EntityType.GetTableName());
        Assert.Equal("Categories", context.Categories.EntityType.GetTableName());
        Assert.Equal("ListingCategories", context.ListingCategories.EntityType.GetTableName());
        Assert.Equal("MatchDecisions", context.MatchDecisions.EntityType.GetTableName());
        Assert.Equal("Recoveries", context.Recoveries.EntityType.GetTableName());
        Assert.Equal("CredibilityEntries", context.CredibilityEntries.EntityType.GetTableName());
        Assert.Equal(System.Data.ConnectionState.Closed, context.Database.GetDbConnection().State);
    }
}
