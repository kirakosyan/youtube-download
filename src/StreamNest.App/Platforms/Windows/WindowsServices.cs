using Windows.Services.Store;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace StreamNest.App.Services;

internal sealed class WindowsStoreFeatures : IStoreFeatures
{
    private const string ProductId = "9N8P1H96CQXF";

    internal static StoreContext ForWindow(Window owner)
    {
        var context = StoreContext.GetDefault();
        InitializeWithWindow.Initialize(context, WindowsFiles.WindowHandle(owner));
        return context;
    }

    public async Task<UpdateStatus> CheckAsync(Window owner)
    {
        try
        {
            var package = Windows.ApplicationModel.Package.Current;
            var store = ForWindow(owner);
            var listing = await store.GetStoreProductForCurrentAppAsync();
            if (listing.Product?.StoreId != ProductId) return UpdateStatus.Unavailable;
            var updates = await store.GetAppAndOptionalStorePackageUpdatesAsync();
            if (!updates.Any(update => update.Package.Id.FamilyName == package.Id.FamilyName)) return UpdateStatus.Current;
            return HasOtherInstance() ? UpdateStatus.OtherInstance : UpdateStatus.Available;
        }
        catch (Exception) { return UpdateStatus.Unavailable; }
    }

    internal static bool HasOtherInstance() =>
        Microsoft.Windows.AppLifecycle.AppInstance.GetInstances().Any(i => i.ProcessId != Environment.ProcessId);

    public async Task<UpdatePageResult> OpenUpdatePageAsync()
    {
        if (HasOtherInstance()) return UpdatePageResult.OtherInstance;
        var opened = await Windows.System.Launcher.LaunchUriAsync(new Uri($"ms-windows-store://pdp/?ProductId={ProductId}"));
        return opened ? UpdatePageResult.Opened : UpdatePageResult.Unavailable;
    }

    public async Task<bool> RateAsync(Window owner)
    {
        try
        {
            var store = ForWindow(owner);
            var result = await store.RequestRateAndReviewAppAsync();
            if (result.Status is StoreRateAndReviewStatus.Succeeded or StoreRateAndReviewStatus.CanceledByUser)
                return true;
        }
        catch (Exception) { /* The Store also provides a standalone review page. */ }
        return await Windows.System.Launcher.LaunchUriAsync(new Uri($"ms-windows-store://review/?ProductId={ProductId}"));
    }
}

internal sealed class StoreSubscription : IAppSubscription
{
    // Match the Product ID of this app's subscription add-on in Partner Center.
    private const string ProductId = SubscriptionLicense.Offer;
    private StoreContext? context;
    private readonly SubscriptionLicense entitlement = new();
    public bool Active => entitlement.Active;
    public string? Price { get; private set; }

    public async Task RefreshLicenseAsync(Window owner)
    {
        context ??= WindowsStoreFeatures.ForWindow(owner);
        var license = await context.GetAppLicenseAsync();
        entitlement.Refresh(license.AddOnLicenses.Values.Select(x => (x.InAppOfferToken, x.IsActive, x.ExpirationDate)));
    }

    public Task RefreshAsync(Window owner) => FindOfferAsync(owner);

    private async Task<StoreProduct?> FindOfferAsync(Window owner)
    {
        await RefreshLicenseAsync(owner);
        if (Active)
        {
            Price = null;
            return null;
        }
        var products = await context!.GetAssociatedStoreProductsAsync(new[] { "Durable" });
        // Preserve the displayed price on a transient failure. Checkout needs a fresh offer.
        if (products.ExtendedError is not null) return null;
        var plan = products.Products.Values.FirstOrDefault(p => p.InAppOfferToken == ProductId);
        if (plan is null || !plan.Skus.Any(s => s.IsSubscription))
        {
            Price = null;
            return null;
        }
        Price = plan.Skus.Where(s => s.IsSubscription).Select(s => s.Price.FormattedRecurrencePrice)
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? plan.Price.FormattedRecurrencePrice;
        return plan;
    }

    public async Task<PurchaseOutcome> PurchaseAsync(Window owner)
    {
        var product = await FindOfferAsync(owner);
        if (Active) return PurchaseOutcome.Active;
        if (product is null || string.IsNullOrWhiteSpace(Price)) return PurchaseOutcome.Unavailable;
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

    public async Task<bool> OpenFolderAsync(string folder) =>
        await Windows.System.Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(folder));

    public async Task<bool> ShowFolderAsync(string path)
    {
        if (Path.GetDirectoryName(path) is not { } folder) return false;
        var options = new FolderLauncherOptions();
        options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(path));
        return await Windows.System.Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(folder), options);
    }

    public async Task<string?> LocateAsync(Window owner, string extension)
    {
        if (extension is not ("mp4" or "webm" or "mp3" or "m4a")) return null;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("." + extension);
        InitializeWithWindow.Initialize(picker, WindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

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
