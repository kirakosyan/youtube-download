using StreamNest.App.Services;
using StreamNest.Core;

namespace StreamNest.App;

public sealed class HistoryRow
{
    internal DownloadJob Job { get; }
    internal HistoryRow(DownloadJob job, bool libroInstalled)
    {
        Job = job;
        Available = job.Completed && File.Exists(job.Path);
        var status = job.Completed ? (Available ? "Complete" : "FileMissing") :
            job.State == JobState.Failed ? job.ErrorKey ?? "SaveError" :
            job.State == JobState.Cancelled ? "Cancelled" : "Pending";
        Summary = string.Join(" · ", job.Created.ToLocalTime().ToString("g", Strings.Culture),
            job.Settings.Format.ToUpperInvariant(), job.Settings.Quality, Strings.Get(status));
        if (job.Completed && job.CaptionsMissing) Summary += " · " + Strings.Get("CaptionsMissing");
        LibroLabel = Strings.Get(libroInstalled ? "OpenLibro" : "GetLibro");
    }
    public string Title => Job.Title;
    public string Summary { get; }
    public string? Location => Job.Completed ? Job.Path : null;
    public bool HasLocation => Location is not null;
    public bool Available { get; }
    public bool Retryable => !Job.Completed;
    public string OpenLabel => Strings.Get(Job.Settings.Kind == MediaKind.Audio ? "OpenAudio" : "OpenVideo");
    public bool CanImport => Available && Job.Settings.Kind == MediaKind.Audio && LibroNestImport.ForAudio(Job.Path!) is not null;
    public string LibroLabel { get; }
}

public partial class HistoryPage : ContentPage
{
    private readonly DownloadHistory history;
    private readonly IFileActions files;
    private readonly Func<DownloadJob, Task> retry;
    private IReadOnlyList<DownloadJob> entries = [];
    private bool opening;
    internal HistoryPage(DownloadHistory history, IFileActions files, Func<DownloadJob, Task> retry)
    {
        this.history = history;
        this.files = files;
        this.retry = retry;
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            entries = await Task.Run(history.Read);
            var sample = entries.Where(x => x.Completed && x.Settings.Kind == MediaKind.Audio && x.Path != null)
                .Select(x => LibroNestImport.ForAudio(x.Path!)).FirstOrDefault(uri => uri != null);
            bool installed = false;
            if (sample is not null)
            {
                try { installed = await files.SupportsLibroNestImportAsync(sample); }
                catch (Exception) { /* The history still works when the protocol lookup is unavailable. */ }
            }
            Entries.ItemsSource = await Task.Run(() => entries.Select(x => new HistoryRow(x, installed)).ToList());
            Clear.IsEnabled = entries.Count > 0;
        }
        catch (Exception) { await ErrorAsync("HistoryError"); }
    }

    private Task ErrorAsync(string key) => DisplayAlertAsync(Strings.Get("Recent"), Strings.Get(key), Strings.Get("Done"));
    private async void ClearClicked(object? sender, EventArgs e)
    {
        if (!await DisplayAlertAsync(Strings.Get("ClearHistory"), Strings.Get("ClearPrompt"), Strings.Get("ClearHistory"), Strings.Get("Cancel"))) return;
        try { history.Clear(entries); }
        catch (IOException) { await ErrorAsync("HistoryError"); }
        catch (UnauthorizedAccessException) { await ErrorAsync("HistoryError"); }
        await RefreshAsync();
    }

    private async Task LaunchAsync(object? sender, Func<string, Task<bool>> action)
    {
        if (opening || (sender as Button)?.BindingContext is not HistoryRow { Job.Path: { } path }) return;
        opening = true;
        try { if (!File.Exists(path) || !await action(path)) await ErrorAsync("OpenError"); }
        catch (Exception) { await ErrorAsync("OpenError"); }
        finally { opening = false; await RefreshAsync(); }
    }

    private async void OpenClicked(object? sender, EventArgs e) => await LaunchAsync(sender, files.OpenAsync);
    private async void FolderClicked(object? sender, EventArgs e) => await LaunchAsync(sender, files.ShowFolderAsync);
    private async void LibroClicked(object? sender, EventArgs e) => await LaunchAsync(sender, async path =>
    {
        var uri = LibroNestImport.ForAudio(path);
        return uri is not null && (await files.SupportsLibroNestImportAsync(uri)
            ? await files.OpenInLibroNestAsync(uri, Window!) : await files.GetLibroNestAsync());
    });

    private async void RetryClicked(object? sender, EventArgs e)
    {
        if (opening || (sender as Button)?.BindingContext is not HistoryRow row) return;
        opening = true;
        await Navigation.PopModalAsync();
        await retry(row.Job);
    }
    private async void DoneClicked(object? sender, EventArgs e) => await Navigation.PopModalAsync();
}
