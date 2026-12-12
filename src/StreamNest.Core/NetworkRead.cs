namespace StreamNest.Core;

internal static class NetworkRead
{
    // HttpClient.Timeout ends at the headers with ResponseHeadersRead. Reset the idle
    // deadline for each read so a long, healthy transfer has no total time limit.
    internal static async ValueTask<int> ReadAsync(Stream stream, Memory<byte> buffer, CancellationToken token,
        int idleMilliseconds = 30000)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(idleMilliseconds);
        try { return await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new TimeoutException("The media server stopped sending data.", ex); }
    }

    internal static async Task HeaderAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            var read = await ReadAsync(stream, buffer, token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            buffer = buffer[read..];
        }
    }
}
