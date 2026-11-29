using Microsoft.EntityFrameworkCore;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Infrastructure.Persistence;

public sealed class ListingLifecycleStore(ListingsDbContext db) : IListingLifecycleStore
{
    public async Task<Listing> GetOwnedDraftAsync(Guid id, Guid authorId, CancellationToken token)
    {
        return await db.Listings.Include(l => l.Photo).Include(l => l.Categories).ThenInclude(c => c.Category)
            .SingleOrDefaultAsync(l => l.Id == id && l.AuthorId == authorId && l.State == ListingState.Draft, token)
            ?? throw new DomainException(ListingErrors.NotFound);
    }

    public async Task<Listing> GetOwnedDraftForPublicationAsync(Guid id, Guid authorId, CancellationToken token)
    {
        await LockAssignedCatalogAsync(id, authorId, ListingState.Draft, token);
        return await GetOwnedDraftAsync(id, authorId, token);
    }

    public async Task<Listing> GetOwnedOpenAsync(Guid id, Guid authorId, CancellationToken token)
    {
        await LockAssignedCatalogAsync(id, authorId, ListingState.Open, token);
        return await db.Listings.Include(listing => listing.Photo).Include(listing => listing.Categories).ThenInclude(row => row.Category)
            .SingleOrDefaultAsync(listing => listing.Id == id && listing.AuthorId == authorId && listing.State == ListingState.Open, token)
            ?? throw new DomainException(ListingErrors.NotFound);
    }

    private async Task LockAssignedCatalogAsync(Guid id, Guid authorId, ListingState state, CancellationToken token)
    {
        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction is not null)
        {
            // Hold assigned catalog entries until publication commits. A pending named category is locked by ResolveCategoryAsync.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT category."Id" FROM "Listings" listing
                JOIN "ListingCategories" assignment ON assignment."ListingId" = listing."Id"
                JOIN "Categories" category ON category."Id" = assignment."CategoryId"
                WHERE listing."Id" = {id} AND listing."AuthorId" = {authorId} AND listing."State" = {(int)state}
                    AND listing."DraftCategoryName" IS NULL
                ORDER BY category."Id" FOR SHARE OF category
                """, token);
        }
    }

    public async Task<Listing> GetOpenAsync(Guid id, CancellationToken token)
    {
        return await db.Listings.SingleOrDefaultAsync(l => l.Id == id && l.State == ListingState.Open, token)
            ?? throw new DomainException(ListingErrors.NotFound);
    }

    public async Task<Category> ResolveCategoryAsync(string normalizedName, string? broadClass, CancellationToken token)
    {
        Category? existing;
        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction is not null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedName}, 271309))", token);
            List<Guid> ids = await db.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM "Categories" WHERE "NormalizedName" = {normalizedName}
                ORDER BY "Id" LIMIT 1 FOR NO KEY UPDATE
                """).ToListAsync(token);
            existing = ids.Count > 0 ? await db.Categories.SingleAsync(category => category.Id == ids[0], token) : null;
            if (existing is not null)
            {
                await db.Entry(existing).ReloadAsync(token);
            }
        }
        else
        {
            existing = await db.Categories.Where(category => category.NormalizedName == normalizedName)
                .OrderBy(category => category.Id).FirstOrDefaultAsync(token);
        }

        if (existing is not null)
        {
            existing.SetBroadClassIfMissing(broadClass);
            return existing;
        }
        var created = Category.Create(normalizedName, broadClass);
        db.Categories.Add(created);
        return created;
    }

    public async Task<List<Category>> GetCategoriesAsync(Guid[] ids, CancellationToken token)
    {
        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction is not null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT "Id" FROM "Categories" WHERE "Id" = ANY ({ids}) ORDER BY "Id" FOR SHARE
                """, token);
        }

        List<Category> categories = await db.Categories.Where(c => ids.Contains(c.Id)).ToListAsync(token);
        if (categories.Count != ids.Length)
        {
            throw new DomainException(ListingErrors.InvalidCategory);
        }
        return categories;
    }

    public Task<List<MatchDecision>> GetUnconfirmedAsync(Guid listingId, CancellationToken token)
    {
        return db.MatchDecisions.Include(d => d.LostListing).Include(d => d.FoundListing)
            .Where(d => (d.LostListingId == listingId || d.FoundListingId == listingId) &&
                d.State != MatchDecisionState.Confirmed && d.State != MatchDecisionState.Invalidated).ToListAsync(token);
    }

    public Task<MatchDecision?> FindReviewedPairAsync(Listing lost, Listing found, CancellationToken token)
    {
        return db.MatchDecisions.SingleOrDefaultAsync(d => d.LostListingId == lost.Id && d.FoundListingId == found.Id &&
            d.LostRevision == lost.Revision && d.FoundRevision == found.Revision && d.State != MatchDecisionState.Invalidated, token);
    }

    public Task<bool> IsReservedOrRecoveredAsync(Guid lostId, Guid foundId, CancellationToken token)
    {
        return db.MatchDecisions.AnyAsync(d => (d.LostListingId == lostId || d.FoundListingId == foundId) &&
            (d.State == MatchDecisionState.Accepted || d.State == MatchDecisionState.Confirmed), token);
    }

    public async Task<MatchDecision> GetOwnedDecisionAsync(Guid id, Guid authorId, CancellationToken token)
    {
        return await db.MatchDecisions.Include(d => d.LostListing).Include(d => d.FoundListing).Include(d => d.Recovery)
            .SingleOrDefaultAsync(d => d.Id == id && d.LostListing.AuthorId == authorId, token)
            ?? throw new DomainException(ListingErrors.DecisionNotFound);
    }

    public void Add(MatchDecision decision)
    {
        db.MatchDecisions.Add(decision);
    }
}
