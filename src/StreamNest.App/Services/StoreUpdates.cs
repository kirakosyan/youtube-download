namespace StreamNest.App.Services;

public enum UpdateStatus { Current, Available, Unavailable, OtherInstance }
public enum UpdatePageResult { Unavailable, OtherInstance, Opened }

public interface IStoreFeatures
{
    Task<UpdateStatus> CheckAsync(Window owner);
    Task<UpdatePageResult> OpenUpdatePageAsync();
    Task<bool> RateAsync(Window owner);
}
