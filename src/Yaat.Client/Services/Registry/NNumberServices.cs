namespace Yaat.Client.Services.Registry;

/// <summary>The app's one N-number registry store cache, made on first use and kept for the process's life.</summary>
public static class NNumberServices
{
    /// <summary>Gets the process-wide cache over the store at <see cref="NNumberStore.DefaultPath"/>.</summary>
    public static Lazy<NNumberStoreCache> Shared { get; } = new(() => new NNumberStoreCache());
}
