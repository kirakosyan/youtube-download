using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamNest.App.Services;

internal readonly record struct MonthlyAllowance(int? Remaining, DateOnly ResetsOn)
{
    public bool CanOfferUpgrade(int selectedCount, bool subscribed, string? price) =>
        !subscribed && Remaining is int left && selectedCount > left && !string.IsNullOrWhiteSpace(price);
}

internal sealed class SubscriptionLicense(TimeProvider? timeProvider = null)
{
    public const string Offer = "streamnest_monthly";
    private DateTimeOffset paidUntil;
    public bool Active => paidUntil > (timeProvider ?? TimeProvider.System).GetUtcNow();

    // Replace only after a complete Store response. A failed refresh can retain a
    // previously verified license, but never extend it beyond its expiry.
    public void Refresh(IEnumerable<(string Token, bool IsActive, DateTimeOffset Expires)> licenses) =>
        paidUntil = licenses.Where(x => x.Token == Offer && x.IsActive)
            .Select(x => x.Expires).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
}

// Hold the exclusive lease through the transfer so two windows cannot spend the last credit.
internal sealed class FreeAllowance(string directory, TimeProvider? timeProvider = null)
{
    public const int Limit = 5;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private string StateFile => Path.Combine(directory, "usage.json");
    private sealed record State([property: JsonRequired] int Used, string? Pending = null, DateOnly? Month = null, FileReceipt? Receipt = null);
    private sealed record VerifiedFile(string? Path, FileReceipt Receipt);
    private VerifiedFile? verified;

    // An interrupted save keeps its receipt until the next free download, while the UI asks for the
    // status on every keystroke. Hash the file once, then watch only its size and last write time.
    // A file that stops matching has to be hashed again before it can count.
    private int CountUsed(State state, bool recheck = false)
    {
        if (state.Receipt is not { } receipt) return state.Used;
        var pending = new VerifiedFile(state.Pending, receipt);
        var matches = receipt.Matches(state.Pending, verifyContents: recheck || pending != verified);
        verified = matches ? pending : null;
        return matches ? state.Used + 1 : state.Used;
    }

    private static DateOnly StartOfMonth(DateTime date) => new(date.Year, date.Month, 1);

    public MonthlyAllowance GetStatus()
    {
        var month = StartOfMonth(clock.GetLocalNow().DateTime);
        try
        {
            var state = Read(month);
            if (state.Month > month)
            {
                using var lease = OpenLease();
                state = ReadUnderLease(month);
            }
            return new(Math.Max(0, Limit - CountUsed(state)), state.Month!.Value.AddMonths(1));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new(null, month.AddMonths(1));
        }
    }

    public async Task<bool> TrySaveAsync(string newFile, Func<Action<FileReceipt>, Task> save)
    {
        Directory.CreateDirectory(directory);
        using var lease = OpenLease();
        var state = ReadUnderLease(StartOfMonth(clock.GetLocalNow().DateTime));
        // This makes a pending credit permanent, so check the contents again, away from the UI thread.
        var used = await Task.Run(() => CountUsed(state, recheck: true));
        if (used >= Limit) return false;
        if (File.Exists(newFile)) throw new IOException("The destination already exists.");
        // A successful transfer uses the month in which its credit was reserved.
        Write(new(used, newFile, state.Month));
        try { await save(receipt => Write(new(used, newFile, state.Month, receipt))); }
        catch { Write(new(used, Month: state.Month)); throw; }
        // The media is committed. If finalization fails, the pending record already
        // accounts for the file and the next reservation rolls it into Used.
        try { Write(new(used + 1, Month: state.Month)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    private FileStream OpenLease() => new(Path.Combine(directory, "usage.lock"), FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None);

    private State ReadUnderLease(DateOnly month)
    {
        var state = Read(month);
        if (state.Month <= month) return state;
        // Persist the corrected period even when all five credits have already been used.
        state = state with { Month = month };
        Write(state);
        return state;
    }

    private State Read(DateOnly month)
    {
        try
        {
            using var stream = new FileStream(StateFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var state = JsonSerializer.Deserialize<State>(stream);
            if (state is not { Used: >= 0 and <= Limit })
                throw new InvalidDataException("Invalid usage state.");
            // Older journals have no period. Date their last recorded usage from the same file handle.
            var recorded = state.Month ?? StartOfMonth(TimeZoneInfo.ConvertTimeFromUtc(
                File.GetLastWriteTimeUtc(stream.SafeFileHandle), clock.LocalTimeZone));
            if (recorded.Day != 1)
                throw new InvalidDataException("Invalid allowance month.");
            return recorded < month ? new(0, Month: month) : state with { Month = recorded };
        }
        catch (FileNotFoundException) { return new(0, Month: month); }
        catch (DirectoryNotFoundException) { return new(0, Month: month); }
    }

    private void Write(State s)
    {
        var temp = StateFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(s));
        File.Move(temp, StateFile, overwrite: true);
    }
}
