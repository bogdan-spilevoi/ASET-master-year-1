using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Application.RateLimiting;

namespace SmartLost.BuildingBlocks.AspNetCore.RateLimiting;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class RateLimitPolicyAttribute(string policy) : Attribute, IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        HttpContext http = context.HttpContext;
        Guid subject = http.RequestServices.GetRequiredService<ICurrentUser>().GetRequiredUserId();
        RateLimitDecision decision = await http.RequestServices.GetRequiredService<IRateLimiter>()
            .AcquireAsync(policy, subject, http.RequestAborted);
        if (decision.Outcome == RateLimitOutcome.Allowed)
        {
            await next();
            return;
        }

        bool limited = decision.Outcome == RateLimitOutcome.Limited;
        int status = limited ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(decision.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = status,
            Title = limited ? "Too many requests" : "Rate limit service unavailable"
        })
        {
            StatusCode = status
        };
    }
}
