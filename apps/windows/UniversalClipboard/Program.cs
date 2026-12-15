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
        menu.Items.Add("Pairing Details…", null, (_, _) => Pair());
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
        tray.DoubleClick += (_, _) => Pair();
        timer.Tick += (_, _) => Tick();
        RefreshMenu();
        timer.Start();
    }

    private void Tick()
    {
        if (connection is null && settings.Host is not null && settings.Fingerprint is not null &&
            !settings.Paused && DateTime.UtcNow >= retryAt)
            _ = ConnectAsync();

        if (!online)
            return;
        ReadLocalCopy();
        WriteRemoteCopy();
    }

    private async Task ConnectAsync()
    {
        var current = new Connection();
        connection = current;
        statusItem.Text = "Connecting to Mac…";
        try
        {
            await current.OpenAsync(settings.Host!, settings.Fingerprint!, identity);
            if (connection != current)
                return;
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
        statusItem.Text = settings.Host is null ? "Pair a Mac" : settings.Paused ? "Sync paused" : "Waiting for Mac";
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
