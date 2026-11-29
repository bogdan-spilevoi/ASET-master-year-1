using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Infrastructure.Ai;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class AiLocalizationTests
{
    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"boxes":[{"left":0,"top":0,"right":1010,"bottom":100}]}""")]
    [InlineData("""{"boxes":[{"left":0,"top":0,"right":"50","bottom":100}]}""")]
    [InlineData("""{"boxes":[{"left":1,"top":1,"right":1,"bottom":100}]}""")]
    public async Task BadRuntimeOutputCannotProduceAProposal(string body)
    {
        using var http = new HttpClient(new RuntimeResponse(body));
        http.BaseAddress = new Uri("https://local-model.test");
        var client = new AiRuntimeClient(http);
        await Assert.ThrowsAsync<AiInferenceException>(() =>
            client.LocateAsync(new PhotoContent(new byte[] { 1 }, "image/jpeg"), "blue bag", CancellationToken.None));
    }

    [Fact]
    public async Task LocalizationUsesItsOwnEndpointAndBoxContract()
    {
        using var http = new HttpClient(new RuntimeResponse("""{"boxes":[{"left":100,"top":30,"right":900,"bottom":950}]}"""));
        http.BaseAddress = new Uri("https://local-model.test");
        var client = new AiRuntimeClient(http);
        FocusProposals proposals = await client.LocateAsync(new PhotoContent(new byte[] { 1 }, "image/jpeg"), "blue bag", CancellationToken.None);
        Assert.Equal(new FocusBox(100, 30, 900, 950), Assert.Single(proposals.Boxes));
    }

    [Fact]
    public async Task CapacityResponsePreservesRetryAfterHeader()
    {
        var delay = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
        using var http = new HttpClient(new RuntimeResponse(string.Empty, delay));
        http.BaseAddress = new Uri("https://local-model.test");
        var client = new AiRuntimeClient(http);
        AiInferenceException error = await Assert.ThrowsAsync<AiInferenceException>(() =>
            client.LocateAsync(new PhotoContent(new byte[] { 1 }, "image/jpeg"), "blue bag", CancellationToken.None));
        Assert.Equal(HttpStatusCode.TooManyRequests, Assert.IsType<HttpRequestException>(error.InnerException).StatusCode);
        Assert.Equal(delay, error.RetryAfter);
    }

    private sealed class RuntimeResponse(string body, RetryConditionHeaderValue? retryAfter = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/photo-localization?hint=blue%20bag", request.RequestUri!.PathAndQuery);
            var response = new HttpResponseMessage(retryAfter is null ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            response.Headers.RetryAfter = retryAfter;
            return Task.FromResult(response);
        }
    }
}
