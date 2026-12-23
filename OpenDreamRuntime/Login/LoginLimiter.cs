using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace OpenDreamRuntime.Login;

/// <summary>Counts login attempts of each address (IPv6: each /64) in a time window</summary>
public sealed class LoginLimiter {
    private readonly Dictionary<string, List<TimeSpan>> _attempts = new();

    public static string Source(IPAddress address) {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>
    /// Counts the attempt, or returns false when the address has used its attempts. Counted before the check, so
    /// attempts at the same time cannot pass the limit.
    /// </summary>
    public bool TryAdd(string source, TimeSpan now, int limit, TimeSpan window) {
        foreach (var (other, old) in _attempts.ToList()) {
            old.RemoveAll(time => now - time >= window);
            if (old.Count == 0)
                _attempts.Remove(other);
        }

        if (!_attempts.TryGetValue(source, out var times))
            _attempts[source] = times = new();
        if (limit > 0 && times.Count >= limit)
            return false;

        times.Add(now);
        return true;
    }

    /// <summary>A good login: only its own attempt is forgotten, so an own account does not clear failures on others</summary>
    public void Forgive(string source, TimeSpan attempt) {
        if (_attempts.TryGetValue(source, out var times) && times.Remove(attempt) && times.Count == 0)
            _attempts.Remove(source);
    }
}
