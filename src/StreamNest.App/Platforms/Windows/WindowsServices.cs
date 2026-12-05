using System.Runtime.InteropServices;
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

    public async Task<string?> LibroNestHandlerAsync(string extension)
    {
        var handlers = await Windows.System.Launcher.FindFileHandlersAsync(extension);
        return handlers.FirstOrDefault(app => app.PackageFamilyName == "9971ArmenKirakosyan.LibroNest_5yzvegktgaz4g")?.AppUserModelId;
    }

    // Activate the specific file handler, including when another player is the Windows default.
    public void OpenInLibroNest(string path, string appId)
    {
        var itemId = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        var arrayId = new Guid("B63EA76D-1F85-456F-A19C-48159EFA858B");
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, ref itemId, out var item));
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromShellItem(item, ref arrayId, out var items));
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), true)!;
                var manager = (IActivationManager)Activator.CreateInstance(type)!;
                try { Marshal.ThrowExceptionForHR(manager.ActivateForFile(appId, items, "open", out _)); }
                finally { Marshal.ReleaseComObject(manager); }
            }
            finally { Marshal.Release(items); }
        }
        finally { Marshal.Release(item); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint binding, ref Guid id, out nint item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateShellItemArrayFromShellItem(nint item, ref Guid id, out nint items);

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string app, [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out uint pid);
        [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string app, nint items, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint pid);
    }
}
