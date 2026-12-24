using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Custodia.ApiTests;

/// <summary>A small mail server on this computer. It takes one connection and keeps what it is sent.</summary>
public sealed class MailServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public int Port { get; }
    public Task<string> Received { get; }

    /// <param name="certificate">Offers encryption. Without one, the server has none.</param>
    /// <param name="fromStart">Encrypts from the first byte instead of offering STARTTLS.</param>
    /// <param name="auth">Answers a sign-in, given what was sent.</param>
    /// <param name="sender">Answers MAIL FROM.</param>
    /// <param name="accepted">Answers the whole message. "drop" closes the connection, and "silence" never answers.</param>
    /// <param name="rude">Closes the connection instead of saying goodbye.</param>
    public MailServer(X509Certificate2? certificate = null, bool fromStart = false, Func<string, string>? auth = null, string sender = "250 ok", string accepted = "250 ok", bool rude = false)
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Received = Task.Run(async () =>
        {
            var all = new StringBuilder();
            using var client = await _listener.AcceptTcpClientAsync();
            Stream stream = client.GetStream();
            async Task Encrypt()
            {
                var secure = new SslStream(stream);
                await secure.AuthenticateAsServerAsync(certificate!);
                stream = secure;
                all.AppendLine("(encrypted)");
            }
            // Read byte by byte: a buffering reader would swallow the start of the encrypted part.
            async Task<string?> Line()
            {
                var bytes = new List<byte>();
                var one = new byte[1];
                while (await stream.ReadAsync(one) == 1) { if (one[0] == '\n') return Encoding.UTF8.GetString([.. bytes]).TrimEnd('\r'); bytes.Add(one[0]); }
                return null;
            }
            async Task Say(string text) => await stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"));
            try
            {
                if (fromStart) await Encrypt();
                await Say("220 test");
                for (var inBody = false; await Line() is { } line;)
                {
                    all.AppendLine(line);
                    if (inBody) { if (line == ".") { inBody = false; if (accepted == "drop") break; if (accepted != "silence") await Say(accepted); } }
                    else if (line.StartsWith("EHLO", StringComparison.Ordinal) && certificate is not null) await Say(stream is SslStream ? "250-test\r\n250 AUTH PLAIN XOAUTH2" : "250-test\r\n250 STARTTLS");
                    else if (line == "STARTTLS") { await Say("220 go"); await Encrypt(); }
                    else if (line.StartsWith("AUTH", StringComparison.Ordinal)) await Say(auth?.Invoke(line) ?? "235 ok");
                    else if (line.StartsWith("MAIL", StringComparison.Ordinal)) await Say(sender);
                    else if (line == "DATA") { inBody = true; await Say("354 go"); }
                    else if (line == "QUIT" && rude) break;
                    else if (line == "QUIT") { await Say("221 bye"); break; }
                    else await Say("250 ok");
                }
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException) { /* the client gave up, which some tests expect */ }
            return all.ToString();
        });
    }

    /// <summary>One that no computer trusts.</summary>
    public static X509Certificate2 NewCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null); // Windows needs the key loaded this way
    }

    public void Dispose() => _listener.Dispose();
}
