using FluentValidation;

namespace SmartLost.MatchingService.Application.Commands.ApplyListingSnapshot;

/// <summary>Identity and ordering fields; Matching can only record a sequence checkpoint when these are valid.</summary>
public sealed class ApplyListingSnapshotCommandValidator : AbstractValidator<ApplyListingSnapshotCommand>
{
    public ApplyListingSnapshotCommandValidator()
    {
        RuleFor(command => command.Snapshot).NotNull().WithErrorCode("matching.snapshot_required");
        When(command => command.Snapshot is not null, () =>
        {
            RuleFor(command => command.Snapshot.ListingId).NotEmpty().WithErrorCode("matching.listing_id_required");
            RuleFor(command => command.Snapshot.OwnerId).NotEmpty().WithErrorCode("matching.author_id_required");
            RuleFor(command => command.Snapshot.Type).IsInEnum().WithErrorCode("matching.invalid_listing_type");
            RuleFor(command => command.Snapshot.SourceRevision).GreaterThan(0).WithErrorCode("matching.invalid_source_revision");
            RuleFor(command => command.Snapshot.ChangeSequence).GreaterThan(0).WithErrorCode("matching.invalid_change_sequence");
        });
    }
}
