using System.Net.WebSockets;
using System.Text;

namespace TrackerServer;

/// <summary>Keeps every open dashboard socket and fans out new fixes and events.</summary>
public class LiveHub
{
    private readonly List<WebSocket> _sockets = new();
    private readonly object _gate = new();

    public int Count { get { lock (_gate) return _sockets.Count; } }

    public void Add(WebSocket socket) { lock (_gate) _sockets.Add(socket); }

    public void Remove(WebSocket socket) { lock (_gate) _sockets.Remove(socket); }

    public async Task BroadcastAsync(string json)
    {
        WebSocket[] targets;
        lock (_gate) targets = _sockets.ToArray();

        var payload = Encoding.UTF8.GetBytes(json);
        foreach (var socket in targets)
        {
            if (socket.State != WebSocketState.Open) { Remove(socket); continue; }
            try
            {
                await socket.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch
            {
                // A dashboard that closed mid-send is not an error worth failing the request for.
                Remove(socket);
            }
        }
    }
}
