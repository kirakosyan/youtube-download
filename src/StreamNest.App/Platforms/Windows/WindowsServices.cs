using Windows.Services.Store;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace StreamNest.App.Services;

internal sealed class StoreSubscription : IAppSubscription
{
    // Match the Product ID of this app's subscription add-on in Partner Center.
    private const string ProductId = "streamnest_monthly";
    private StoreContext? context;
    private StoreProduct? product;
    private DateTimeOffset paidUntil;
    public bool Active => paidUntil > DateTimeOffset.UtcNow;
    public string? Price => product?.Price.FormattedRecurrencePrice is { Length: > 0 } price ? price : product?.Price.FormattedPrice;

    public async Task RefreshLicenseAsync(Window owner)
    {
        if (context is null)
        {
            var store = StoreContext.GetDefault();
            InitializeWithWindow.Initialize(store, WindowsFiles.WindowHandle(owner));
            context = store;
        }
        var license = await context.GetAppLicenseAsync();
        paidUntil = license.AddOnLicenses.Values.Where(x => x.InAppOfferToken == ProductId && x.IsActive)
            .Select(x => x.ExpirationDate).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
    }

    public async Task RefreshAsync(Window owner)
    {
        await RefreshLicenseAsync(owner);
        if (Active) return;
        var products = await context!.GetAssociatedStoreProductsAsync(new[] { "Durable" });
        product = products.Products.Values.FirstOrDefault(p => p.InAppOfferToken == ProductId &&
            p.Skus.Any(s => s.IsSubscription));
    }

    public async Task<PurchaseOutcome> PurchaseAsync(Window owner)
    {
        await RefreshAsync(owner);
        if (Active) return PurchaseOutcome.Active;
        if (product is null) return PurchaseOutcome.Unavailable;
        var result = await product.RequestPurchaseAsync();
        await RefreshAsync(owner);
        if (Active) return PurchaseOutcome.Active;
        return result.Status == StorePurchaseStatus.NotPurchased ? PurchaseOutcome.Cancelled : PurchaseOutcome.Unavailable;
    }
}

internal sealed class WindowsFiles : IFileActions
{
    private const string LibroNestFamily = "9971ArmenKirakosyan.LibroNest_5yzvegktgaz4g";
    public string Downloads => UserDataPaths.GetDefault().Downloads;
    public static nint WindowHandle(Window window) =>
        WindowNative.GetWindowHandle((Microsoft.UI.Xaml.Window)window.Handler!.PlatformView!);

    public async Task<string?> PickFolderAsync(Window owner)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowHandle(owner));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public async Task<bool> OpenAsync(string path) =>
        await Windows.System.Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));

    public async Task<bool> ShowFolderAsync(string path) =>
        await Windows.System.Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(path));

    public async Task<bool> GetLibroNestAsync() => await Windows.System.Launcher.LaunchUriAsync(
        new Uri("ms-windows-store://pdp/?ProductId=9MX3S655HWN7"));

    public async Task<bool> SupportsLibroNestImportAsync(Uri import) =>
        await Windows.System.Launcher.QueryUriSupportAsync(import, LaunchQuerySupportType.Uri, LibroNestFamily)
            == LaunchQuerySupportStatus.Available;

    public async Task<bool> OpenInLibroNestAsync(Uri import, Window owner)
    {
        var options = new LauncherOptions { TargetApplicationPackageFamilyName = LibroNestFamily };
        InitializeWithWindow.Initialize(options, WindowHandle(owner));
        return await Windows.System.Launcher.LaunchUriAsync(import, options);
    }
}
