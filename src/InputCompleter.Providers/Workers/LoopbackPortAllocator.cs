using System.Net;
using System.Net.Sockets;

namespace InputCompleter.Providers.Workers;

public interface ILoopbackPortAllocator
{
    int Allocate();
}

public sealed class LoopbackPortAllocator : ILoopbackPortAllocator
{
    public int Allocate()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
