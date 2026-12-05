using AutoMapper;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SmartLost.AuthService.Api.Authentication;
using SmartLost.AuthService.Api.Contracts;
using SmartLost.AuthService.Api.Pages;
using SmartLost.AuthService.Application.Commands.ConfirmEmail;
using SmartLost.AuthService.Application.Commands.Login;
using SmartLost.AuthService.Application.Commands.Logout;
using SmartLost.AuthService.Application.Commands.Refresh;
using SmartLost.AuthService.Application.Commands.Register;
using SmartLost.AuthService.Application.Commands.RequestVerificationEmail;
using SmartLost.AuthService.Application.Contracts;
using SmartLost.AuthService.Application.Queries.GetCurrentUser;
using SmartLost.AuthService.Application.Queries.GetPublicAuthor;
using SmartLost.AuthService.Domain.Errors;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using SmartLost.BuildingBlocks.AspNetCore.Results;
using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.AuthService.Api.Controllers;

[ApiController]
[Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(ISender sender, IMapper mapper) : ControllerBase
{
    [HttpPost("register")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        bool browser = BrowserSessionTransport.IsRequested(Request);
        if (browser && !BrowserSessionTransport.IsSameOrigin(Request))
        {
            return RejectBrowserOrigin();
        }

        RegisterUserCommand command = mapper.Map<RegisterUserCommand>(request);
        Result<AuthResponse> result = await sender.Send(command, cancellationToken);
        return ReturnSession(result, browser, StatusCodes.Status201Created);
    }

    [HttpPost("refresh")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Refresh([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshRequest? request,
        CancellationToken cancellationToken)
    {
        bool browser = BrowserSessionTransport.IsRequested(Request);
        if (browser && !BrowserSessionTransport.IsSameOrigin(Request))
        {
            return RejectBrowserOrigin();
        }

        string? token = browser ? Request.Cookies[BrowserSessionTransport.RefreshCookieName] : request?.RefreshToken;
        if (string.IsNullOrEmpty(token) && browser)
        {
            return RejectBrowserRefresh();
        }
        if (token is null)
        {
            return MissingRefreshBody();
        }

        Result<AuthResponse> result = await sender.Send(new RefreshTokenCommand(token), cancellationToken);
        if (browser && result.IsFailure && result.Errors[0].Kind is ErrorKind.Validation or ErrorKind.Unauthorized)
        {
            return RejectBrowserRefresh();
        }
        return ReturnSession(result, browser);
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Logout([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshRequest? request,
        CancellationToken cancellationToken)
    {
        bool browser = BrowserSessionTransport.IsRequested(Request);
        if (browser && !BrowserSessionTransport.IsSameOrigin(Request))
        {
            return RejectBrowserOrigin();
        }

        string? token = browser ? Request.Cookies[BrowserSessionTransport.RefreshCookieName] : request?.RefreshToken;
        if (token is null)
        {
            if (!browser)
            {
                return MissingRefreshBody();
            }
            BrowserSessionCookies.Clear(HttpContext);
            return NoContent();
        }

        Result result = await sender.Send(new LogoutCommand(token), cancellationToken);
        if (browser && (result.IsSuccess || result.Errors[0].Kind == ErrorKind.Validation))
        {
            BrowserSessionCookies.Clear(HttpContext);
            return NoContent();
        }
        return this.ToActionResult(result);
    }

    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        bool browser = BrowserSessionTransport.IsRequested(Request);
        if (browser && !BrowserSessionTransport.IsSameOrigin(Request))
        {
            return RejectBrowserOrigin();
        }

        LoginUserCommand command = mapper.Map<LoginUserCommand>(request);
        Result<AuthResponse> result = await sender.Send(command, cancellationToken);
        return ReturnSession(result, browser);
    }

    [Authorize]
    [HttpPost("me/verification-email")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RequestVerificationEmail(CancellationToken cancellationToken)
    {
        return this.ToActionResult(await sender.Send(new RequestVerificationEmailCommand(), cancellationToken));
    }

    [HttpGet("confirm-email")]
    [Produces("text/html")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/html")]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest, "text/html")]
    public IActionResult ConfirmEmailPage([FromQuery] string? token = null)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy =
            "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'";

        if (string.IsNullOrWhiteSpace(token))
        {
            return new ContentResult
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentType = "text/html; charset=utf-8",
                Content = EmailConfirmationPageRenderer.RenderMissingTokenPage()
            };
        }

        return Content(EmailConfirmationPageRenderer.RenderConfirmationPage(token), "text/html; charset=utf-8");
    }

    [HttpPost("confirm-email")]
    [ProducesResponseType<EmailConfirmationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ConfirmEmail([FromBody] ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        ConfirmEmailCommand command = mapper.Map<ConfirmEmailCommand>(request);
        Result<EmailConfirmationResponse> result = await sender.Send(command, cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpGet("authors/{id:guid}")]
    [ProducesResponseType<PublicAuthorDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPublicAuthor(Guid id, CancellationToken cancellationToken)
    {
        return this.ToActionResult(await sender.Send(new GetPublicAuthorQuery(id), cancellationToken));
    }

    [Authorize]
    [HttpGet("me")]
    [ProducesResponseType<CurrentUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        Result<CurrentUserDetails> result = await sender.Send(new GetCurrentUserQuery(), cancellationToken);
        if (result.IsFailure)
        {
            return this.ToActionResult(result);
        }

        return Ok(new CurrentUserResponse(
            result.Value.UserId,
            result.Value.UserName,
            result.Value.Email,
            true,
            result.Value.EmailConfirmed));
    }

    private IActionResult ReturnSession(Result<AuthResponse> result, bool browser, int statusCode = StatusCodes.Status200OK)
    {
        if (!browser || result.IsFailure)
        {
            return this.ToActionResult(result, statusCode);
        }

        AuthResponse session = result.Value;
        BrowserSessionCookies.Set(HttpContext, session);
        return StatusCode(statusCode, new BrowserAuthResponse(session.UserId, session.UserName, session.Email,
            session.ExpiresAtUtc, session.RefreshTokenExpiresAtUtc));
    }

    private IActionResult RejectBrowserRefresh()
    {
        BrowserSessionCookies.Clear(HttpContext);
        return this.ToActionResult(Result<AuthResponse>.Failure(AuthErrors.InvalidRefreshToken));
    }

    private ObjectResult RejectBrowserOrigin()
    {
        return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Browser session requests must be same-origin.");
    }

    private ActionResult MissingRefreshBody()
    {
        ModelState.AddModelError(string.Empty, "A non-empty request body is required.");
        return ValidationProblem(ModelState);
    }
}
