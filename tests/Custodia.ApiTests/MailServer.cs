using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Custodia.ApiTests;

/// <summary>Accepts one message over a real connection and keeps everything the client said.</summary>
public sealed class MailServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public int Port { get; }
    public Task<string> Received { get; }

    public MailServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Received = Task.Run(async () =>
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
            var all = new StringBuilder();
            await writer.WriteLineAsync("220 test");
            for (var inBody = false; await reader.ReadLineAsync() is { } line;)
            {
                all.AppendLine(line);
                if (inBody) { if (line == ".") { inBody = false; await writer.WriteLineAsync("250 ok"); } }
                else if (line == "DATA") { inBody = true; await writer.WriteLineAsync("354 go"); }
                else if (line == "QUIT") { await writer.WriteLineAsync("221 bye"); break; }
                else await writer.WriteLineAsync("250 ok");
            }
            return all.ToString();
        });
    }

    public void Dispose() => _listener.Dispose();
}
