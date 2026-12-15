using System.Buffers.Binary;
using System.Text.Json;
using UniversalClipboard;

static void Require(bool condition, string failure)
{
    if (!condition)
        throw new InvalidOperationException(failure);
}

var fixture = Path.Combine(AppContext.BaseDirectory, "proposal.json");
var message = JsonSerializer.Deserialize<Message>(await File.ReadAllBytesAsync(fixture),
    new JsonSerializerOptions(JsonSerializerDefaults.Web));
Require(message is { ValidText: true, Text: "Hello\nWindows 👋" }, "Invalid shared fixture");
byte[] frame = Wire.Encode(message!);
Require(BinaryPrimitives.ReadInt32BigEndian(frame) == frame.Length - 4, "Invalid frame length");
Require(await Wire.ReadAsync(new MemoryStream(frame), CancellationToken.None) == message, "Round trip failed");
foreach (byte[] invalid in new byte[][] { [0, 0, 0, 0], [0, 32, 0, 1] })
{
    try
    {
        await Wire.ReadAsync(new MemoryStream(invalid), CancellationToken.None);
        throw new InvalidOperationException("Accepted invalid header");
    }
    catch (InvalidDataException) { }
}
Require(Wire.Fingerprint(string.Concat(Enumerable.Repeat("A:", 64))) == new string('a', 64),
    "Fingerprint should normalize");
Require(Wire.Fingerprint(new string('ｆ', 64)) is null, "Fingerprint must be ASCII");
Require(!new Message("proposal", Guid.NewGuid(), "NUL\0").ValidText, "Accepted NUL in text");
Require(!new Message("proposal", Guid.NewGuid(), new string('x', 262_145)).ValidText, "Accepted oversized text");
Require(Wire.PairingCode(new string('a', 64), new string('b', 64)) == "2299 3423 0AE5 54FC 904F",
    "Pairing code should match the Mac implementation");
Console.WriteLine("Windows protocol checks passed");
