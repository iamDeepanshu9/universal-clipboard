using System.Net;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace UniversalClipboard;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, "Local\\UniversalClipboard", out bool firstInstance);
        if (!firstInstance)
            return;
        ApplicationConfiguration.Initialize();
        try
        {
            using var app = new ClipboardApp();
            Application.Run(app);
        }
        catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Universal Clipboard couldn't open its pairing identity or settings.",
                "Universal Clipboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed class ClipboardApp : ApplicationContext
{
    private readonly X509Certificate2 identity = DeviceIdentity.Load();
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem statusItem = new("Starting…") { Enabled = false };
    private readonly ToolStripMenuItem pauseItem;
    private readonly ToolStripMenuItem forgetItem;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private readonly Settings settings = Settings.Load();
    private readonly Queue<Message> outgoing = new();
    private Task? writer;
    private Connection? connection;
    private bool online;
    private bool pairing;
    private bool rediscover;
    private uint lastChange;
    private Guid? pendingCopy;
    private Message? incoming;
    private int writeAttempts;
    private DateTime retryAt;

    internal ClipboardApp()
    {
        lastChange = GetClipboardSequenceNumber();
        var menu = new ContextMenuStrip();
        menu.Items.Add(statusItem);
        menu.Items.Add("Find a Mac…", null, async (_, _) => await PairNearbyAsync());
        menu.Items.Add("Manual Pairing Details…", null, (_, _) => Pair());
        pauseItem = (ToolStripMenuItem)menu.Items.Add("Pause Sync", null, (_, _) => TogglePause());
        forgetItem = (ToolStripMenuItem)menu.Items.Add("Forget Mac…", null, (_, _) => Forget());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit Universal Clipboard", null, (_, _) => ExitThread());
        tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Universal Clipboard",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += async (_, _) => await PairNearbyAsync();
        timer.Tick += (_, _) => Tick();
        RefreshMenu();
        timer.Start();
    }

    private void Tick()
    {
        if (!pairing && connection is null && settings.Host is not null && settings.Fingerprint is not null &&
            !settings.Paused && DateTime.UtcNow >= retryAt)
            _ = ConnectAsync();

        if (!online)
            return;
        ReadLocalCopy();
        WriteRemoteCopy();
    }

    private async Task ConnectAsync(Connection? pairedConnection = null)
    {
        var current = pairedConnection ?? new Connection();
        connection = current;
        try
        {
            if (pairedConnection is null)
            {
                statusItem.Text = "Connecting to Mac…";
                string host = settings.Host!;
                string fingerprint = settings.Fingerprint!;
                if (rediscover)
                {
                    rediscover = false;
                    var candidates = await Discovery.FindAsync();
                    if (connection != current)
                        return;
                    host = candidates.FirstOrDefault(device => device.Fingerprint == fingerprint)?.Address ?? host;
                }
                await current.OpenAsync(host, fingerprint, identity);
                if (connection != current)
                    return;
                if (host != settings.Host)
                {
                    settings.Host = host;
                    SaveSettings();
                }
            }
            lastChange = GetClipboardSequenceNumber();
            online = true;
            statusItem.Text = "Connected to Mac";
            while (connection == current)
            {
                Message message = await current.ReadAsync();
                if (connection != current)
                    return;
                switch (message.Type)
                {
                    case "ping":
                        Enqueue(new Message("pong"));
                        break;
                    case "commit" when message.ValidText:
                        ReadLocalCopy();
                        if (pendingCopy == message.Id)
                            pendingCopy = null;
                        else if (pendingCopy is null)
                        {
                            incoming = message;
                            writeAttempts = 0;
                            WriteRemoteCopy();
                        }
                        break;
                    default:
                        throw new InvalidDataException("Unexpected clipboard message.");
                }
            }
        }
        catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or
                                      AuthenticationException or OperationCanceledException or
                                      ObjectDisposedException or System.Text.Json.JsonException or InvalidDataException)
        {
            if (connection == current)
            {
                Disconnect();
                statusItem.Text = error is AuthenticationException
                    ? "Pairing failed. Check both fingerprints."
                    : "Mac unavailable. Retrying…";
                retryAt = DateTime.UtcNow.AddSeconds(3);
                rediscover = true;
            }
        }
    }

    private void Enqueue(Message message)
    {
        if (connection is not { } current)
            return;
        if (outgoing.Count >= 16)
        {
            ReconnectAfterSendFailure();
            return;
        }
        outgoing.Enqueue(message);
        if (writer is null || writer.IsCompleted)
            writer = SendAsync(current);
    }

    private async Task SendAsync(Connection current)
    {
        // Let Enqueue store the task before any synchronous send failure can reset the connection.
        await Task.Yield();
        try
        {
            while (connection == current && outgoing.TryDequeue(out Message? message))
                await current.SendAsync(message);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (connection == current)
                ReconnectAfterSendFailure();
        }
    }

    private void ReconnectAfterSendFailure()
    {
        Disconnect();
        statusItem.Text = "Connection interrupted. Retrying…";
        retryAt = DateTime.UtcNow.AddSeconds(3);
    }

    private void ReadLocalCopy()
    {
        uint change = GetClipboardSequenceNumber();
        if (change == lastChange)
            return;
        // A newer local change takes priority over a temporarily blocked remote write.
        incoming = null;
        try
        {
            string text = Clipboard.GetText(TextDataFormat.UnicodeText);
            uint afterRead = GetClipboardSequenceNumber();
            if (change != afterRead && !string.Equals(text, Clipboard.GetText(TextDataFormat.UnicodeText), StringComparison.Ordinal))
                return;
            if (afterRead != GetClipboardSequenceNumber())
                return;
            lastChange = afterRead;
            var message = new Message("proposal", Guid.NewGuid(), text);
            if (message.ValidText)
            {
                pendingCopy = message.Id;
                Enqueue(message);
            }
        }
        catch (ExternalException)
        {
            // Another app has the clipboard open. Retry the latest change on the next tick.
        }
    }

    private void WriteRemoteCopy()
    {
        if (incoming?.Text is not { } text || lastChange != GetClipboardSequenceNumber())
            return;
        try
        {
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true, 0, 0);
            lastChange = GetClipboardSequenceNumber();
            incoming = null;
            statusItem.Text = "Connected to Mac";
        }
        catch (ExternalException)
        {
            if (++writeAttempts >= 5)
            {
                incoming = null;
                statusItem.Text = "Connected. Clipboard busy.";
            }
        }
    }

    private void Disconnect()
    {
        Connection? previous = connection;
        connection = null;
        online = false;
        pendingCopy = null;
        incoming = null;
        outgoing.Clear();
        writer = null;
        previous?.Dispose();
    }

    private void RefreshMenu()
    {
        pauseItem.Enabled = settings.Host is not null;
        pauseItem.Text = settings.Paused ? "Resume Sync" : "Pause Sync";
        forgetItem.Enabled = settings.Host is not null;
        if (!online)
            statusItem.Text = settings.Host is null ? "Pair a Mac" : settings.Paused ? "Sync paused" : "Waiting for Mac";
    }

    private async Task PairNearbyAsync()
    {
        if (pairing)
            return;
        pairing = true;
        Disconnect();
        statusItem.Text = "Looking for Macs…";
        Connection? registration = null;
        try
        {
            var devices = await Discovery.FindAsync();
            if (devices.Count == 0)
            {
                MessageBox.Show("Open Pair a Windows PC on the Mac and check that both computers are on the same network. You can also use Manual Pairing Details.",
                    "No Macs found");
                return;
            }
            Discovery.Device? device = ChooseMac(devices);
            if (device is null)
                return;
            registration = new Connection();
            string fingerprint = await registration.StartPairingAsync(device.Address, identity);
            string code = Wire.PairingCode(fingerprint, DeviceIdentity.Fingerprint(identity));
            if (MessageBox.Show($"Compare every group with the code on your Mac. Choose Yes only if they are the same.\n\n{code}",
                    "Confirm Mac pairing", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            statusItem.Text = "Confirm the code on your Mac";
            await registration.FinishPairingAsync();
            settings.Host = device.Address;
            settings.Fingerprint = fingerprint;
            settings.Paused = false;
            rediscover = false;
            SaveSettings();
            _ = ConnectAsync(registration);
            registration = null;
        }
        catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or
                                      System.Net.NetworkInformation.NetworkInformationException or AuthenticationException or
                                      OperationCanceledException or ObjectDisposedException or
                                      System.Text.Json.JsonException or InvalidDataException)
        {
            MessageBox.Show("Pairing did not finish. Open Pair a Windows PC on the Mac and try again.",
                "Could not pair");
        }
        finally
        {
            registration?.Dispose();
            pairing = false;
            retryAt = DateTime.MinValue;
            RefreshMenu();
        }
    }

    private static Discovery.Device? ChooseMac(IReadOnlyList<Discovery.Device> devices)
    {
        using var dialog = new Form
        {
            Text = "Choose a Mac",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(400, 200),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false
        };
        var list = new ListBox { Dock = DockStyle.Fill };
        list.Items.AddRange(devices.Cast<object>().ToArray());
        list.SelectedIndex = 0;
        var connect = new Button { Text = "Pair", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK };
        dialog.Controls.Add(list);
        dialog.Controls.Add(connect);
        dialog.AcceptButton = connect;
        return dialog.ShowDialog() == DialogResult.OK ? list.SelectedItem as Discovery.Device : null;
    }

    private void Pair()
    {
        using var dialog = new Form
        {
            Text = "Pair with Mac",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(550, 255),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = true
        };
        var own = new TextBox { Text = DeviceIdentity.Fingerprint(identity), ReadOnly = true, Dock = DockStyle.Fill };
        var address = new TextBox { Text = settings.Host ?? "", Dock = DockStyle.Fill };
        var peer = new TextBox { Text = settings.Fingerprint ?? "", Dock = DockStyle.Fill };
        var save = new Button { Text = "Save pairing", AutoSize = true };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([save, close]);
        var rows = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(15), ColumnCount = 1 };
        rows.Controls.Add(new Label { Text = "Windows fingerprint. Match this on the Mac.", AutoSize = true });
        rows.Controls.Add(own);
        rows.Controls.Add(new Label { Text = "Mac IPv4 address", AutoSize = true });
        rows.Controls.Add(address);
        rows.Controls.Add(new Label { Text = "Mac fingerprint", AutoSize = true });
        rows.Controls.Add(peer);
        rows.Controls.Add(buttons);
        dialog.Controls.Add(rows);
        dialog.CancelButton = close;
        dialog.AcceptButton = save;
        save.Click += (_, _) =>
        {
            string? pin = Wire.Fingerprint(peer.Text);
            if (!IPAddress.TryParse(address.Text.Trim(), out IPAddress? ip) ||
                ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || pin is null)
            {
                MessageBox.Show(dialog, "Enter the Mac IPv4 address and its 64-character fingerprint.");
                return;
            }
            Disconnect();
            settings.Host = ip.ToString();
            settings.Fingerprint = pin;
            SaveSettings();
            retryAt = DateTime.MinValue;
            RefreshMenu();
            dialog.Close();
        };
        dialog.ShowDialog();
    }

    private void TogglePause()
    {
        Disconnect();
        settings.Paused = !settings.Paused;
        SaveSettings();
        retryAt = DateTime.MinValue;
        RefreshMenu();
    }

    private void Forget()
    {
        if (MessageBox.Show("Forget the paired Mac?", "Universal Clipboard",
                MessageBoxButtons.OKCancel) != DialogResult.OK)
            return;
        Disconnect();
        settings.Host = null;
        settings.Fingerprint = null;
        settings.Paused = false;
        SaveSettings();
        RefreshMenu();
    }

    private void SaveSettings()
    {
        try { settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Settings couldn't be saved. This change applies until you quit.",
                "Universal Clipboard");
        }
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        Disconnect();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        timer.Dispose();
        identity.Dispose();
        base.ExitThreadCore();
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
