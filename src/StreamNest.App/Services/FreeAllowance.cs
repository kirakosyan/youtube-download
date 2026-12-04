using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamNest.App.Services;

// Hold the exclusive lease through the transfer so two windows cannot spend the last credit.
internal sealed class FreeAllowance(string directory)
{
    public const int Limit = 5;
    private string StateFile => Path.Combine(directory, "usage.json");
    private sealed record State([property: JsonRequired] int Used, string? Pending = null);

    public int? Remaining()
    {
        try
        {
            var s = Read();
            return Math.Max(0, Limit - s.Used - (s.Pending is not null && File.Exists(s.Pending) ? 1 : 0));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    public async Task<bool> TrySaveAsync(string newFile, Func<Task> save)
    {
        Directory.CreateDirectory(directory);
        using var lease = new FileStream(Path.Combine(directory, "usage.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var s = Read();
        var used = s.Used + (s.Pending is not null && File.Exists(s.Pending) ? 1 : 0);
        if (used >= Limit) return false;
        if (File.Exists(newFile)) throw new IOException("The destination already exists.");
        Write(new(used, newFile));
        try { await save(); }
        catch { Write(new(used)); throw; }
        Write(new(used + 1));
        return true;
    }

    private State Read()
    {
        if (!File.Exists(StateFile)) return new(0);
        var s = JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile));
        return s is { Used: >= 0 and <= Limit } ? s : throw new InvalidDataException("Invalid usage state.");
    }

    private void Write(State s)
    {
        var temp = StateFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(s));
        File.Move(temp, StateFile, overwrite: true);
    }
}
