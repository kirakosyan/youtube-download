using StreamNest.App.Services;

namespace StreamNest.App;

public partial class SelectionPage : ContentPage
{
    private readonly IReadOnlyList<QueueRow> rows;
    private readonly Func<string> countLabel;
    internal SelectionPage(IReadOnlyList<QueueRow> rows, Func<string> countLabel)
    {
        InitializeComponent();
        this.rows = rows;
        this.countLabel = countLabel;
        Rows.ItemsSource = rows;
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

    private void SetAll(bool selected)
    {
        foreach (var row in rows) row.PropertyChanged -= Changed;
        foreach (var row in rows) row.Selected = selected;
        foreach (var row in rows) row.PropertyChanged += Changed;
        Count.Text = countLabel();
    }
    private void SelectAllClicked(object? sender, EventArgs e) => SetAll(true);
    private void SelectNoneClicked(object? sender, EventArgs e) => SetAll(false);
    private void ToggleClicked(object? sender, TappedEventArgs e)
    { if ((sender as Label)?.BindingContext is QueueRow row) row.Selected = !row.Selected; }
    private async void DoneClicked(object? sender, EventArgs e) => await Navigation.PopModalAsync();
}
