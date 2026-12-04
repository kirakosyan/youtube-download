using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace StreamNest.Core;

internal sealed record PublicVideoMetadata(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("author_name")] string Author)
{
    private static readonly HttpClient Http = new();

    public static async Task<PublicVideoMetadata> GetAsync(string videoId, CancellationToken cancellationToken)
    {
        var endpoint = $"https://www.youtube.com/oembed?format=json&url=https%3A%2F%2Fwww.youtube.com%2Fwatch%3Fv%3D{videoId}";
        return await Http.GetFromJsonAsync(endpoint, MetadataJson.Default.PublicVideoMetadata, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidDataException("Missing video metadata.");
    }
}

[JsonSerializable(typeof(PublicVideoMetadata))]
internal partial class MetadataJson : JsonSerializerContext;
