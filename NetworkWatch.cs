using System.Net.NetworkInformation;

namespace NetQosManager;

/// <summary>
/// Tells callers when cached adapter/address lists are out of date. Enumerating adapters is slow, so it's
/// done when Windows reports an address change (plus a rare safety refresh) instead of on a short timer.
/// </summary>
internal static class NetworkWatch
{
    private static int _version;
    private static readonly long MaxAgeMs;

    static NetworkWatch()
    {
        try
        {
            NetworkChange.NetworkAddressChanged += (_, _) => Interlocked.Increment(ref _version);
            MaxAgeMs = 300_000;
        }
        catch (NetworkInformationException)
        {
            MaxAgeMs = 30_000; // no notifications: poll
        }
    }

    /// <summary>Read before enumerating, so a change during the enumeration triggers another one.</summary>
    public static int Version => Volatile.Read(ref _version);

    public static bool IsStale(int version, long refreshedAt) =>
        version != Version || Environment.TickCount64 - refreshedAt > MaxAgeMs;
}
