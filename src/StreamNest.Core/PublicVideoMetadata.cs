using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamNest.Core;

internal sealed record PublicVideoMetadata(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("author_name")] string Author)
{
    [JsonPropertyName("thumbnail_url")]
    public Uri? Thumbnail { get; init; }

    public static async Task<PublicVideoMetadata> GetAsync(HttpClient http, string videoId,
        Func<string, CancellationToken, Task<PublicVideoMetadata>> getWatchMetadata, CancellationToken cancellationToken)
    {
        var endpoint = $"https://www.youtube.com/oembed?format=json&url=https%3A%2F%2Fwww.youtube.com%2Fwatch%3Fv%3D{videoId}";
        try
        {
            var metadata = await http.GetFromJsonAsync(endpoint, MetadataJson.Default.PublicVideoMetadata, cancellationToken)
                .ConfigureAwait(false);
            if (metadata is { Title.Length: > 0, Author.Length: > 0 }) return metadata;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            // An unavailable embed (including a 401) can still have public watch-page metadata.
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await getWatchMetadata(videoId, cancellationToken).ConfigureAwait(false);
    }
}

[JsonSerializable(typeof(PublicVideoMetadata))]
internal partial class MetadataJson : JsonSerializerContext;
