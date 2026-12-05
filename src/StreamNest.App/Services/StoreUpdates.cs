namespace StreamNest.App.Services;

public enum UpdateStatus { Current, Available, Unavailable, OtherInstance }

public interface IStoreFeatures
{
    Task<UpdateStatus> CheckAsync(Window owner);
    Task<bool> OpenUpdatePageAsync();
    Task<bool> RateAsync(Window owner);
}
