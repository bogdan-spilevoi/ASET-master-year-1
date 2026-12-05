using System.Diagnostics;
using System.Threading.RateLimiting;
using SkiaSharp;

namespace SmartLost.Ai.Api;

internal sealed class ModelRunner(IConfiguration configuration, IHostEnvironment environment,
    IHostApplicationLifetime lifetime, ILogger<ModelRunner> logger) : IDisposable
{
    private readonly ConcurrencyLimiter _dinoSlots = CreateLimiter(permitLimit: 2, queueLimit: 16);
    private readonly ConcurrencyLimiter _qwenSlots = CreateLimiter(permitLimit: 1, queueLimit: 0);

    public Task<IResult> RunDinoAsync(HttpContext context) =>
        RunAsync(context, Resolve("Dino", "DINOv3-ViTL16-ONNX", "DinoVision"), _dinoSlots);

    public Task<IResult> RunQwenAsync(HttpContext context, string? localizationHint = null) =>
        RunAsync(context, Resolve("Qwen", "Qwen3-VL-4B-Instruct-ONNX", "QwenVision"), _qwenSlots, localizationHint);

    public void Dispose()
    {
        _dinoSlots.Dispose();
        _qwenSlots.Dispose();
    }

    private static ConcurrencyLimiter CreateLimiter(int permitLimit, int queueLimit) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = permitLimit,
        QueueLimit = queueLimit,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    private static string DefaultPath(string project, string assembly) =>
        $"../{project}/bin/Release/net10.0/{assembly}.dll";

    private async Task<IResult> RunAsync(HttpContext context, string assembly, ConcurrencyLimiter slots, string? localizationHint = null)
    {
        string? extension = context.Request.ContentType?.ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            _ => null
        };
        if (extension is null)
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        using RateLimitLease? lease = await WaitForSlotAsync(slots, deadline.Token);
        if (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        context.RequestAborted.ThrowIfCancellationRequested();
        if (lease?.IsAcquired != true)
        {
            context.Response.Headers.RetryAfter = "10";
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        string temporary = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await context.Request.Body.CopyToAsync(file, deadline.Token);
                if (file.Length == 0)
                {
                    return Results.BadRequest();
                }
            }
            using (var codec = SKCodec.Create(temporary))
            {
                var expected = extension == ".jpg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
                if (codec is null || codec.EncodedFormat != expected || (long)codec.Info.Width * codec.Info.Height > 16_000_000)
                {
                    return Results.BadRequest("Supply a JPEG or PNG image of at most 16 megapixels.");
                }
            }
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
            start.ArgumentList.Add(assembly);
            start.ArgumentList.Add(temporary);
            if (localizationHint is not null)
            {
                start.ArgumentList.Add("--localize");
                start.ArgumentList.Add(localizationHint);
            }
            deadline.Token.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start inference.");
            try
            {
                string json = await process.StandardOutput.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                if (process.ExitCode == 0)
                {
                    return Results.Text(json, "application/json");
                }
                logger.LogWarning("{Model} inference exited with code {ExitCode}", Path.GetFileName(assembly), process.ExitCode);
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway);
            }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    await process.WaitForExitAsync();
                }
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async ValueTask<RateLimitLease?> WaitForSlotAsync(ConcurrencyLimiter slots, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await slots.AcquireAsync(1, wait.Token);
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            return null;
        }
    }

    private string Resolve(string name, string project, string assembly) =>
        Path.GetFullPath(configuration[$"AiRuntime:{name}Assembly"] ?? DefaultPath(project, assembly), environment.ContentRootPath);
}
