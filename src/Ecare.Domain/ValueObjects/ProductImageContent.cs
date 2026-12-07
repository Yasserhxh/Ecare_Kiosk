namespace Ecare.Domain.ValueObjects;

/// <summary>A product image read from the private container, with the validators needed for HTTP caching.</summary>
public sealed record ProductImageContent(
    Stream Stream,
    string ContentType,
    DateTimeOffset? LastModified,
    string? ETag);
