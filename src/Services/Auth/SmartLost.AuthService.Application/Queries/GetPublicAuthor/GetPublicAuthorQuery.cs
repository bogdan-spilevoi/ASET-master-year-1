using MediatR;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.AuthService.Application.Queries.GetPublicAuthor;

public sealed record GetPublicAuthorQuery(Guid AuthorId) : IRequest<Result<PublicAuthorDto>>;
