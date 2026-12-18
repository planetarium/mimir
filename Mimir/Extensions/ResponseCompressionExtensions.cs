using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace Mimir.Extensions;

public static class ResponseCompressionExtensions
{
    /// <summary>
    /// HotChocolate answers with <c>application/graphql-response+json</c> when the client
    /// accepts it, which is not in <see cref="ResponseCompressionDefaults.MimeTypes"/>.
    /// </summary>
    public static readonly string[] GraphQLMimeTypes =
    [
        "application/graphql-response+json",
    ];

    /// <summary>
    /// Compresses responses with Brotli or Gzip when the client sends a matching
    /// <c>Accept-Encoding</c>. Clients that do not ask get the same uncompressed bytes as before.
    /// GraphQL JSON shrinks about 3.4x with gzip (9cscan transaction and block lists).
    /// </summary>
    public static IServiceCollection AddMimirResponseCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            // TLS ends at the ingress, so Kestrel sees plain HTTP; keep this on in case it does not.
            // The API is public, read-only and reflects no secrets, so BREACH does not apply.
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(GraphQLMimeTypes);
        });
        // Fastest keeps the CPU cost low; on GraphQL JSON it gives most of the size win.
        services.Configure<BrotliCompressionProviderOptions>(options =>
            options.Level = CompressionLevel.Fastest
        );
        services.Configure<GzipCompressionProviderOptions>(options =>
            options.Level = CompressionLevel.Fastest
        );
        return services;
    }
}
