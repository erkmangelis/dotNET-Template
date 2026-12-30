using System.Net;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Transport;

/// <summary>Counts open connections per IP address, so one machine cannot hold every slot.</summary>
internal sealed class ConnectionLimiter(IOptions<ServerOptions> options)
{
    private readonly Dictionary<IPAddress, int> _open = [];
    private readonly Lock _lock = new();

    public bool TryAcquire(IPAddress? address)
    {
        var key = Key(address);
        lock (_lock)
        {
            var count = _open.GetValueOrDefault(key);
            if (count >= options.Value.MaxConnectionsPerAddress)
            {
                return false;
            }

            _open[key] = count + 1;
            return true;
        }
    }

    public void Release(IPAddress? address)
    {
        var key = Key(address);
        lock (_lock)
        {
            if (_open.TryGetValue(key, out var count))
            {
                if (count <= 1)
                {
                    _open.Remove(key);
                }
                else
                {
                    _open[key] = count - 1;
                }
            }
        }
    }

    // An IPv4 client can arrive as an IPv4-mapped IPv6 address; count both forms as one.
    internal static IPAddress Key(IPAddress? address) =>
        address is null ? IPAddress.None : address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
