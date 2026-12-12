namespace StreamNest.Core;

// Keep signed URLs long enough to reuse a batch preview, then fetch the post again.
internal sealed class RecentPostCache<T>(TimeProvider? clock = null) where T : class
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly Dictionary<string, (T Post, long FetchedAt)> posts = new(StringComparer.Ordinal);

    public T? Get(string id)
    {
        lock (posts)
            return posts.TryGetValue(id, out var cached) && time.GetElapsedTime(cached.FetchedAt) < TimeSpan.FromMinutes(2)
                ? cached.Post : null;
    }

    public void Invalidate(string id)
    {
        lock (posts) posts.Remove(id);
    }

    public void Store(string id, T post)
    {
        lock (posts)
        {
            if (posts.Count >= 32 && !posts.ContainsKey(id))
                posts.Remove(posts.MinBy(pair => pair.Value.FetchedAt).Key);
            posts[id] = (post, time.GetTimestamp());
        }
    }
}
