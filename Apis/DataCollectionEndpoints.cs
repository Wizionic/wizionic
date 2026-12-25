using System.Net.Http.Headers;
using System.Text;
using App.Core.Configuration;
using Microsoft.Extensions.Options;

namespace App.Apis;

/// <summary>
/// Authenticated proxy for Wizionic clients (WASM and MAUI) to the separate data-collection
/// service. The ingest token stays in host configuration (DataCollection__IngestToken)
/// and is never sent to clients; same-origin calls also avoid browser CORS.
/// </summary>
public static class DataCollectionEndpoints
{
    private const int MaxBodyBytes = 1_000_000;
    private const int MaxAttachmentBodyBytes = 6_000_000;
    private const int MaxUpstreamResponseBytes = 256 * 1024;

    public static IEndpointRouteBuilder MapDataCollectionApis(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/data-collection").RequireAuthorization();

        group.MapGet("/status", (IOptions<DataCollectionOptions> options) =>
            Results.Ok(new { available = options.Value.IsConfigured }));

        group.MapPost(
            "/reports",
            (HttpContext ctx, IHttpClientFactory httpFactory, IOptions<DataCollectionOptions> options, CancellationToken ct) =>
                ForwardPostAsync(ctx, httpFactory, options.Value, "v1/reports", ct));

        group.MapPost(
            "/training/examples",
            (HttpContext ctx, IHttpClientFactory httpFactory, IOptions<DataCollectionOptions> options, CancellationToken ct) =>
                ForwardPostAsync(ctx, httpFactory, options.Value, "v1/training/examples", ct));

        group.MapPost(
            "/submissions/{id:guid}/attachments",
            async (Guid id, HttpContext ctx, IHttpClientFactory httpFactory, IOptions<DataCollectionOptions> options, CancellationToken ct) =>
            {
                var receipt = ctx.Request.Headers["X-Receipt-Token"].ToString();
                if (string.IsNullOrWhiteSpace(receipt))
                    return Results.BadRequest(new { detail = "Missing receipt token." });

                var contentType = (ctx.Request.ContentType ?? "").Split(';', 2)[0].Trim();
                if (string.IsNullOrWhiteSpace(contentType))
                    return Results.BadRequest(new { detail = "Missing attachment content type." });

                var bodyResult = await ReadBodyAsync(ctx, MaxAttachmentBodyBytes, ct);
                if (bodyResult.Error is not null)
                    return bodyResult.Error;

                var filename = ctx.Request.Query["filename"].ToString().Trim();
                var relativePath = $"v1/submissions/{id:D}/attachments";
                if (filename.Length > 0)
                    relativePath += "?filename=" + Uri.EscapeDataString(filename);

                return await ForwardAsync(
                    ctx, httpFactory, options.Value, HttpMethod.Post,
                    relativePath, bodyResult.Body, receipt.Trim(), ct, contentType);
            });

        group.MapDelete(
            "/submissions/{id:guid}",
            async (Guid id, HttpContext ctx, IHttpClientFactory httpFactory, IOptions<DataCollectionOptions> options, CancellationToken ct) =>
            {
                var receipt = ctx.Request.Headers["X-Receipt-Token"].ToString();
                if (string.IsNullOrWhiteSpace(receipt))
                    return Results.BadRequest(new { detail = "Missing receipt token." });
                return await ForwardAsync(
                    ctx, httpFactory, options.Value, HttpMethod.Delete,
                    $"v1/submissions/{id:D}", null, receipt.Trim(), ct);
            });

        return endpoints;
    }

    private static async Task<IResult> ForwardPostAsync(
        HttpContext ctx,
        IHttpClientFactory httpFactory,
        DataCollectionOptions options,
        string path,
        CancellationToken ct)
    {
        if (!options.IsConfigured)
            return NotConfigured();

        var bodyResult = await ReadBodyAsync(ctx, MaxBodyBytes, ct);
        if (bodyResult.Error is not null)
            return bodyResult.Error;
        if (bodyResult.Body is not { Length: > 0 })
            return Results.BadRequest(new { detail = "Request body is required." });

        return await ForwardAsync(ctx, httpFactory, options, HttpMethod.Post, path, bodyResult.Body, null, ct);
    }

    private static async Task<(byte[]? Body, IResult? Error)> ReadBodyAsync(
        HttpContext ctx,
        int maxBytes,
        CancellationToken ct)
    {
        if (ctx.Request.ContentLength is long declared && declared > maxBytes)
            return (null, PayloadTooLarge());

        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int read;
            try
            {
                read = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            }
            catch (BadHttpRequestException)
            {
                return (null, PayloadTooLarge());
            }

            if (read <= 0)
                break;
            if (ms.Length + read > maxBytes)
                return (null, PayloadTooLarge());
            ms.Write(buffer, 0, read);
        }
        return (ms.ToArray(), null);
    }

    private static async Task<IResult> ForwardAsync(
        HttpContext ctx,
        IHttpClientFactory httpFactory,
        DataCollectionOptions options,
        HttpMethod method,
        string relativePath,
        byte[]? body,
        string? receiptToken,
        CancellationToken ct,
        string? contentType = null)
    {
        if (!options.IsConfigured)
            return NotConfigured();

        try
        {
            var client = httpFactory.CreateClient("data-collection");
            using var request = new HttpRequestMessage(method, new Uri(options.BaseUri, relativePath));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.IngestToken.Trim());
            if (!string.IsNullOrWhiteSpace(receiptToken))
                request.Headers.TryAddWithoutValidation("X-Receipt-Token", receiptToken);

            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType ?? "application/json");
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var text = await ReadLimitedStringAsync(response, ct);
            var status = (int)response.StatusCode;

            if (status is >= 200 and < 300)
            {
                return string.IsNullOrWhiteSpace(text)
                    ? Results.StatusCode(status)
                    : Results.Content(text, "application/json", statusCode: status);
            }

            return status switch
            {
                401 or 403 => Results.Json(
                    new { detail = "Data collection is not configured correctly on this server." },
                    statusCode: 503),
                404 => Results.Json(new { detail = "Submission not found." }, statusCode: 404),
                413 => PayloadTooLarge(),
                422 => Results.Json(
                    new { detail = "The submission could not be validated." },
                    statusCode: 422),
                429 => Results.Json(
                    new { detail = "Too many submissions right now. Try again in a minute." },
                    statusCode: 429),
                _ => Results.Json(
                    new { detail = "The data collection server is unavailable right now." },
                    statusCode: 502)
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Results.Json(
                new { detail = "The data collection server could not be reached." },
                statusCode: 502);
        }
    }

    private static async Task<string> ReadLimitedStringAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[4096];
        var sb = new StringBuilder();
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read <= 0)
                break;
            if (sb.Length + read > MaxUpstreamResponseBytes)
                break;
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }

    private static IResult NotConfigured() =>
        Results.Json(
            new { detail = "Data collection is not configured on this Wizionic server." },
            statusCode: 503);

    private static IResult PayloadTooLarge() =>
        Results.Json(new { detail = "That submission is too large to send." }, statusCode: 413);
}
