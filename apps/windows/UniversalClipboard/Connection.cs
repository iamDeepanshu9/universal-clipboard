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
        await OpenTlsAsync(host, peerFingerprint, identity);
        await SendAsync(new Message("hello", Version: 1));
        Message hello = await ReadAsync();
        if (hello is not { Type: "hello", Version: 1 })
            throw new InvalidDataException("The Mac uses an incompatible clipboard protocol.");
    }

    internal async Task<string> StartPairingAsync(string host, X509Certificate2 identity)
    {
        string fingerprint = await OpenTlsAsync(host, null, identity);
        await SendAsync(new Message("pair", Version: 1));
        return fingerprint;
    }

    internal async Task FinishPairingAsync()
    {
        if ((await ReadAsync(75)).Type != "pair-ok")
            throw new InvalidDataException("The Mac did not confirm pairing.");
        await SendAsync(new Message("pair-ok"));
        if ((await ReadAsync()).Type != "pair-saved")
            throw new InvalidDataException("The Mac did not complete pairing.");
    }

    private async Task<string> OpenTlsAsync(string host, string? peerFingerprint, X509Certificate2 identity)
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
                certificate is not null &&
                (peerFingerprint is null || DeviceIdentity.Fingerprint(certificate) == peerFingerprint)
        };
        await stream.AuthenticateAsClientAsync(options, timeout.Token);
        return DeviceIdentity.Fingerprint(stream.RemoteCertificate!);
    }

    internal async Task<Message> ReadAsync(int seconds = 15)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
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
