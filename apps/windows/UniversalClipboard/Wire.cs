using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace UniversalClipboard;

internal sealed record Message(string Type, Guid? Id = null, string? Text = null, int? Version = null)
{
    internal bool ValidText => Id is not null && Text is { Length: > 0 } &&
        !Text.Contains('\0') && Encoding.UTF8.GetByteCount(Text) <= 256 * 1024;
}

internal static class Wire
{
    private const int MaxFrameSize = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<Message> ReadAsync(Stream stream, CancellationToken cancellation)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellation);
        int size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size is < 1 or > MaxFrameSize)
            throw new InvalidDataException("Invalid clipboard message length.");

        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, cancellation);
        return JsonSerializer.Deserialize<Message>(body, Json)
            ?? throw new InvalidDataException("Invalid clipboard message.");
    }

    internal static byte[] Encode(Message message)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxFrameSize)
            throw new InvalidDataException("Clipboard message is too large.");
        byte[] frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    internal static string PairingCode(string mac, string windows)
    {
        byte[] data = Encoding.UTF8.GetBytes($"UniversalClipboard Pair v1:{mac}:{windows}");
        string hex = Convert.ToHexString(SHA256.HashData(data).AsSpan(0, 10));
        return string.Join(" ", Enumerable.Range(0, 5).Select(index => hex.Substring(index * 4, 4)));
    }

    internal static string? Fingerprint(string input)
    {
        string hex = string.Concat(input.Where(character => !char.IsWhiteSpace(character) && character != ':'));
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex.ToLowerInvariant() : null;
    }
}
