using StreamNest.App.Services;
using StreamNest.Core;

namespace StreamNest.App;

public sealed class HistoryRow
{
    internal DownloadJob Job { get; }
    internal bool Completed { get; }
    internal HistoryRow(DownloadJob job, bool libroInstalled)
    {
        Job = job;
        Completed = job.Completed;
        Available = Completed && File.Exists(job.Path);
        var status = Completed ? (Available ? "Complete" : "FileMissing") :
            job.State == JobState.Failed ? job.ErrorKey is "NetworkError" or "RateLimited" or "UnavailableSource" or
                "InspectError" or "OptionsUnavailable" ? job.ErrorKey : "SaveError" :
            job.State == JobState.Cancelled ? "Cancelled" : "Pending";
        Summary = string.Join(" · ", job.Created.ToLocalTime().ToString("g", Strings.Regional),
            job.Settings.Format.ToUpperInvariant(), job.Settings.Format.Equals(job.Settings.Quality, StringComparison.OrdinalIgnoreCase)
                ? Strings.Get("Original") : job.Settings.Quality, Strings.Get(status));
        if (Completed && job.CaptionsMissing) Summary += " · " + Strings.Get("CaptionsMissing");
        LibroLabel = Strings.Get(libroInstalled ? "OpenLibro" : "GetLibro");
    }
    public string Title => Job.Title;
    public string Summary { get; }
    public string? Location => Completed ? Job.Path : null;
    public bool HasLocation => Location is not null;
    public bool Available { get; }
    public bool Retryable => !Available;
    public bool Missing => Completed && !Available;
    public string RetryLabel => Strings.Get(Missing ? "Again" : "Retry");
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
    private List<HistoryRow> display = [];
    private bool opening;
    internal HistoryPage(DownloadHistory history, IFileActions files, Func<DownloadJob, Task> retry)
    {
        this.history = history;
        this.files = files;
        this.retry = retry;
        InitializeComponent();
        Filter.ItemsSource = new[] { "All", "Video", "Audio", "Pending", "FileMissing" }.Select(Strings.Get).ToList();
        Filter.SelectedIndex = 0;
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
            // Completed can hash the file of an interrupted job, so keep it off the UI thread.
            var sample = await Task.Run(() => entries.Where(x => x.Completed && x.Settings.Kind == MediaKind.Audio && x.Path != null)
                .Select(x => LibroNestImport.ForAudio(x.Path!)).FirstOrDefault(uri => uri != null));
            bool installed = false;
            if (sample is not null)
            {
                try { installed = await files.SupportsLibroNestImportAsync(sample); }
                catch (Exception) { /* The history still works when the protocol lookup is unavailable. */ }
            }
            display = await Task.Run(() => entries.Select(x => new HistoryRow(x, installed)).ToList());
            Clear.IsEnabled = history.HasEntries;
            FilterChanged(this, EventArgs.Empty);
        }
        catch (Exception) { await ErrorAsync("HistoryError"); }
    }

    private void FilterChanged(object? sender, EventArgs e)
    {
        var query = Query.Text?.Trim() ?? "";
        Entries.ItemsSource = display.Where(row => (row.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            row.Location?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true) && Filter.SelectedIndex switch
            {
                1 => row.Job.Settings.Kind == MediaKind.Video,
                2 => row.Job.Settings.Kind == MediaKind.Audio,
                3 => !row.Completed,
                4 => row.Missing,
                _ => true
            }).ToList();
        EmptyText.Text = Strings.Get(entries.Count > 0 ? "NoMatch" : "HistoryEmpty");
    }

    private async void LocateClicked(object? sender, EventArgs e)
    {
        if (opening || (sender as Button)?.BindingContext is not HistoryRow { Missing: true } row) return;
        opening = true;
        try
        {
            var path = await files.LocateAsync(Window!, row.Job.Settings.Format.ToLowerInvariant());
            if (path is null || !File.Exists(path)) return;
            using var lease = history.Lease(row.Job.Id);
            if (history.Read().Contains(row.Job))
                history.Write(row.Job with { State = JobState.Saved, Path = path, Folder = Path.GetDirectoryName(path)!, Receipt = null });
        }
        catch (Exception) { await ErrorAsync("HistoryError"); }
        finally { opening = false; await RefreshAsync(); }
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
        await retry(row.Missing ? row.Job with { Id = Guid.NewGuid(), State = JobState.Queued, Path = null, Receipt = null } : row.Job);
    }
    private async void DoneClicked(object? sender, EventArgs e) => await Navigation.PopModalAsync();
}
