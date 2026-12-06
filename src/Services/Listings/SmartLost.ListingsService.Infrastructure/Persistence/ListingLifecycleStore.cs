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
            // Hold assigned catalog entries until publication commits. A pending named category is locked by the category catalog.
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
        if (!categories.Any(c => c.MergedIntoId.HasValue))
        {
            return categories;
        }
        Guid[] canonicalIds = [.. categories.Select(c => c.MergedIntoId ?? c.Id).Distinct()];
        return await db.Categories.Where(c => canonicalIds.Contains(c.Id)).ToListAsync(token);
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

    public async Task<MatchDecision> GetFinderDecisionAsync(Guid id, Guid finderId, CancellationToken token)
    {
        return await db.MatchDecisions.Include(d => d.LostListing).Include(d => d.FoundListing).Include(d => d.Recovery)
            .SingleOrDefaultAsync(d => d.Id == id && d.FoundListing.AuthorId == finderId, token)
            ?? throw new DomainException(ListingErrors.DecisionNotFound);
    }

    public Task<List<MatchDecision>> GetPendingCompetitorsAsync(Guid lostId, Guid foundId, CancellationToken token)
    {
        return db.MatchDecisions.Include(d => d.LostListing).Include(d => d.FoundListing)
            .Where(d => d.State == MatchDecisionState.Requested &&
                (d.LostListingId == lostId || d.FoundListingId == foundId)).ToListAsync(token);
    }

    public async Task<List<MatchDecision>> GetDecisionsForListingAsync(Guid listingId, Guid authorId, CancellationToken token)
    {
        if (!await db.Listings.AnyAsync(l => l.Id == listingId && l.AuthorId == authorId && l.State != ListingState.Draft, token))
        {
            throw new DomainException(ListingErrors.NotFound);
        }

        return await db.MatchDecisions.AsNoTracking().Include(d => d.LostListing).Include(d => d.FoundListing)
            .Where(d => (d.LostListingId == listingId || d.FoundListingId == listingId) && d.State != MatchDecisionState.Suggested)
            .OrderByDescending(d => d.DecidedAt).ThenBy(d => d.Id).ToListAsync(token);
    }

    public void Remove(Listing draft)
    {
        db.Listings.Remove(draft);
    }

    public void Add(MatchDecision decision)
    {
        db.MatchDecisions.Add(decision);
    }
}
