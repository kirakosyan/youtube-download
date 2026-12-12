namespace StreamNest.App.Services;

public enum PurchaseOutcome { Active, Cancelled, Unavailable }

public interface IAppSubscription
{
    bool Active { get; }
    string? Price { get; }
    Task RefreshLicenseAsync(Window owner);
    Task RefreshAsync(Window owner);
    Task<PurchaseOutcome> PurchaseAsync(Window owner);
}

public interface IFileActions
{
    string Downloads { get; }
    Task<string?> PickFolderAsync(Window owner);
    Task<string?> LocateAsync(Window owner, string extension);
    Task<bool> OpenAsync(string path);
    Task<bool> OpenFolderAsync(string folder);
    Task<bool> ShowFolderAsync(string path);
    Task<bool> GetLibroNestAsync();
    Task<bool> SupportsLibroNestImportAsync(Uri import);
    Task<bool> OpenInLibroNestAsync(Uri import, Window owner);
}
