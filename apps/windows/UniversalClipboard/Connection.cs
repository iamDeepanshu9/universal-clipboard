using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace UniversalClipboard;

internal sealed class Connection : IDisposable
{
    private readonly TcpClient socket = new();
    private readonly CancellationTokenSource lifetime = new();
    private SslStream? stream;
    private bool disposed;

    internal async Task OpenAsync(string host, string peerFingerprint, X509Certificate2 identity)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await socket.ConnectAsync(host, 47865, timeout.Token);
        socket.NoDelay = true;
        stream = new SslStream(socket.GetStream(), false);
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls13,
            AllowTlsResume = false,
            ClientCertificates = new X509CertificateCollection { identity },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => identity,
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate is not null && DeviceIdentity.Fingerprint(certificate) == peerFingerprint
        };
        await stream.AuthenticateAsClientAsync(options, timeout.Token);
        await SendAsync(new Message("hello", Version: 1));
        Message hello = await ReadAsync();
        if (hello is not { Type: "hello", Version: 1 })
            throw new InvalidDataException("The Mac uses an incompatible clipboard protocol.");
    }

    internal async Task<Message> ReadAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return await Wire.ReadAsync(stream!, timeout.Token);
    }

    internal async Task SendAsync(Message message)
    {
        await stream!.WriteAsync(Wire.Encode(message), lifetime.Token);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        lifetime.Cancel();
        stream?.Dispose();
        socket.Dispose();
        lifetime.Dispose();
    }
}
