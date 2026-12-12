using StreamNest.App.Services;

namespace StreamNest.App;

public partial class SelectionPage : ContentPage
{
    private readonly IReadOnlyList<QueueRow> rows;
    private readonly Func<string> countLabel;
    private List<QueueRow> visible = [];
    private readonly int firstCount;
    internal SelectionPage(IReadOnlyList<QueueRow> rows, Func<string> countLabel, int? remaining)
    {
        InitializeComponent();
        this.rows = rows;
        this.countLabel = countLabel;
        for (var i = 0; i < rows.Count; i++) rows[i].Number = i + 1;
        firstCount = remaining ?? 0;
        First.IsVisible = firstCount > 0;
        First.Text = string.Format(Strings.Regional, Strings.Get("FirstCount"), firstCount);
        FilterChanged(this, EventArgs.Empty);
        foreach (var row in rows) row.PropertyChanged += Changed;
        Count.Text = countLabel();
    }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QueueRow.Selected)) Count.Text = countLabel();
    }
    protected override void OnDisappearing()
    {
        foreach (var row in rows) row.PropertyChanged -= Changed;
        base.OnDisappearing();
    }

    private void HideTapped(object? sender, TappedEventArgs e) => HideSaved.IsChecked = !HideSaved.IsChecked;

    private void FilterChanged(object? sender, EventArgs e)
    {
        if (rows is null) return;
        visible = rows.Where(row => (!HideSaved.IsChecked || !row.PreviouslySaved) &&
            row.Title.Contains(Query.Text?.Trim() ?? "", StringComparison.CurrentCultureIgnoreCase)).ToList();
        Rows.ItemsSource = visible;
    }

    private void FirstClicked(object? sender, EventArgs e)
    {
        var first = visible.Take(firstCount).ToHashSet();
        Select(first.Contains);
    }

    private async void RangeClicked(object? sender, EventArgs e)
    {
        if (!QueueRow.TryRange(Range.Text, rows.Count, out int start, out int end))
        {
            await DisplayAlertAsync(Strings.Get("RangeLabel"), $"1 ≤ … ≤ {rows.Count}", Strings.Get("Done"));
            return;
        }
        var selected = visible.Where(row => row.Number >= start && row.Number <= end).ToHashSet();
        Select(selected.Contains);
    }

    private void Select(Func<QueueRow, bool> selected)
    {
        foreach (var row in rows) row.PropertyChanged -= Changed;
        foreach (var row in rows) row.Selected = selected(row);
        foreach (var row in rows) row.PropertyChanged += Changed;
        Count.Text = countLabel();
    }
    private void SelectAllClicked(object? sender, EventArgs e) => Select(visible.ToHashSet().Contains);
    private void SelectNoneClicked(object? sender, EventArgs e) => Select(_ => false);
    private void ToggleClicked(object? sender, TappedEventArgs e)
    { if ((sender as Label)?.BindingContext is QueueRow row) row.Selected = !row.Selected; }
    private async void DoneClicked(object? sender, EventArgs e) => await Navigation.PopModalAsync();
}
