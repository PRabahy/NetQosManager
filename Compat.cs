using System.Runtime.InteropServices;

// Small stand-ins for things newer .NET versions have built in. The app targets .NET Framework 4.8, which is part of
// Windows, so the download is only the app itself.

namespace System.Runtime.CompilerServices
{
    /// <summary>Lets the compiler use records and init-only properties.</summary>
    internal static class IsExternalInit { }
}

namespace NetQosManager
{
    internal static class Clock
    {
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();

        /// <summary>Milliseconds since Windows started. Doesn't wrap around like Environment.TickCount.</summary>
        public static long Now => (long)GetTickCount64();
    }

    internal static class CompatExtensions
    {
        public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> kv, out TKey key, out TValue value)
        {
            key = kv.Key;
            value = kv.Value;
        }

        public static TValue? GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key) =>
            d.TryGetValue(key, out var v) ? v : default;

        public static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> d, TKey key, TValue fallback) =>
            d.TryGetValue(key, out var v) ? v : fallback;
    }
}
