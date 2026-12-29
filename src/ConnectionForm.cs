using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BleApi.Discover.net.DataContracts;
using KettlerDevices = BleBridge.Net.InfoStaDev.BledDevicesHelper;

internal sealed class ConnectionForm : Form
{
    private sealed record BikeChoice(BthLeDeviceInfo Device)
    {
        public override string ToString() => Device.PropertyFriendlyName;
    }

    private readonly ComboBox bikes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly Button refresh = new() { Text = "Refresh", AutoSize = true };
    private readonly Button connect = new() { Text = "Connect", AutoSize = true, Enabled = false };
    private readonly CheckBox allowWrites = new() { Text = "Allow writes", AutoSize = true, Checked = true };
    private readonly CheckBox allowLan = new() { Text = "Allow connections from the local network", AutoSize = true };
    private readonly CheckBox traceRouvy = new() { Text = "Show raw DIRCON frames", AutoSize = true };
    private readonly BridgeSettings settings;
    private readonly NumericUpDown wattsPerGear = new() { Minimum = 0, Maximum = 500, DecimalPlaces = 1, Increment = 1, Width = 90 };
    private readonly NumericUpDown wattsPerGrade = new() { Minimum = 0, Maximum = 500, DecimalPlaces = 1, Increment = 1, Width = 90 };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(400, 0) };
    private readonly LinkLabel updateNotice = new() { AutoSize = true, Visible = false };
    private readonly Label powerStatus = new() { AutoSize = true };
    private readonly ListView peerList = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        GridLines = true,
        MultiSelect = false,
        Height = 150
    };
    private const int MaxLogCharacters = 100_000;
    private readonly Channel<string> pendingLogs = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly System.Windows.Forms.Timer logTimer = new() { Interval = 150 };
    private readonly TextBox journal = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Font = new Font(FontFamily.GenericMonospace, 9)
    };
    private CancellationTokenSource? activeConnection;
    private Task? operation;
    private bool closing;

    internal ConnectionForm(BridgeSettings settings)
    {
        this.settings = settings;
        Text = "Racer S Bridge";
        Font = SystemFonts.MessageBoxFont!;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(720, 600);
        MinimumSize = new Size(600, 520);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1 };
        var picker = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        picker.Controls.AddRange([bikes, refresh]);
        layout.Controls.Add(new Label { Text = "Bluetooth bike", AutoSize = true });
        layout.Controls.Add(picker);
        layout.Controls.Add(allowWrites);
        layout.Controls.Add(allowLan);
        layout.Controls.Add(traceRouvy);
        var powerFormula = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        wattsPerGear.Value = (decimal)Math.Clamp(settings.WattsPerGearRatio, 0, 500);
        wattsPerGrade.Value = (decimal)Math.Clamp(settings.WattsPerGradePercent, 0, 500);
        powerFormula.Controls.AddRange([new Label { Text = "Watts per gear ratio unit", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, wattsPerGear,
            new Label { Text = "Watts per % grade", AutoSize = true, Padding = new Padding(8, 6, 0, 0) }, wattsPerGrade]);
        layout.Controls.Add(powerFormula);
        wattsPerGear.ValueChanged += (_, _) => SavePowerSettings();
        wattsPerGrade.ValueChanged += (_, _) => SavePowerSettings();
        layout.Controls.Add(connect);
        layout.Controls.Add(status);
        layout.Controls.Add(updateNotice);
        layout.Controls.Add(powerStatus);
        layout.Controls.Add(new Label { Text = "Devices and connections", AutoSize = true });
        peerList.Columns.Add("Device / application", 300);
        peerList.Columns.Add("On", 70, HorizontalAlignment.Center);
        peerList.Columns.Add("App", 60, HorizontalAlignment.Center);
        peerList.Columns.Add("Details", 260);
        layout.Controls.Add(peerList);
        layout.Controls.Add(new Label { Text = "Log", AutoSize = true });
        layout.Controls.Add(journal);
        layout.RowCount = 14;
        for (int row = 0; row < layout.RowCount - 1; row++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);
        logTimer.Tick += (_, _) => AppendLogs();
        logTimer.Start();
        AcceptButton = connect;

        bikes.SelectedIndexChanged += (_, _) =>
        {
            connect.Enabled = bikes.SelectedIndex >= 0;
            if (bikes.SelectedItem is BikeChoice selectedBike && settings.SelectedBikeName != selectedBike.Device.PropertyFriendlyName)
            {
                settings.SelectedBikeName = selectedBike.Device.PropertyFriendlyName;
                settings.Save();
            }
        };
        Shown += (_, _) =>
        {
            operation = RefreshAsync();
            _ = CheckForUpdatesAsync();
        };
        updateNotice.LinkClicked += (_, _) =>
        {
            if (updateNotice.Tag is Uri pageUri)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pageUri.AbsoluteUri) { UseShellExecute = true });
        };
        refresh.Click += (_, _) => operation = RefreshAsync();
        connect.Click += (_, _) =>
        {
            if (activeConnection is { } connection)
            {
                connect.Enabled = false;
                status.Text = "Disconnecting…";
                connection.Cancel();
            }
            else
            {
                operation = ConnectAsync();
            }
        };
    }

    internal TextWriter CreateLogWriter(TextWriter console, TextWriter? file = null) => new LogWriter(console, pendingLogs.Writer, file);

    private sealed class LogWriter(TextWriter console, ChannelWriter<string> queue, TextWriter? file) : TextWriter
    {
        private bool fileWriteFailed;

        public override Encoding Encoding => console.Encoding;

        public override void WriteLine(string? value)
        {
            string[] lines = (value ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');
            string[] stampedLines = lines
                .Select(line => $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}")
                .ToArray();

            foreach (string line in stampedLines)
            {
                console.WriteLine(line);
                queue.TryWrite(line);
            }

            if (file is not null)
            {
                string? warning = null;
                lock (file)
                {
                    if (!fileWriteFailed)
                    {
                        try
                        {
                            foreach (string line in stampedLines)
                                file.WriteLine(line);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
                        {
                            fileWriteFailed = true;
                            warning = $"File logging stopped: {error.Message}";
                        }
                    }
                }
                if (warning is not null)
                {
                    string stampedWarning = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {warning}";
                    console.WriteLine(stampedWarning);
                    queue.TryWrite(stampedWarning);
                }
            }
        }
    }

    private void AppendLogs()
    {
        if (!pendingLogs.Reader.TryRead(out var line))
            return;

        var batch = new StringBuilder().AppendLine(line);
        while (batch.Length < MaxLogCharacters && pendingLogs.Reader.TryRead(out line))
            batch.AppendLine(line);

        journal.AppendText(batch.ToString());
        if (journal.TextLength > MaxLogCharacters)
        {
            int cutoff = journal.Text.IndexOf('\n', journal.TextLength - MaxLogCharacters);
            if (cutoff >= 0)
            {
                journal.Select(0, cutoff + 1);
                journal.SelectedText = string.Empty;
            }
        }

        journal.Select(journal.TextLength, 0);
        journal.ScrollToCaret();
    }

    private void SavePowerSettings()
    {
        settings.WattsPerGearRatio = (double)wattsPerGear.Value;
        settings.WattsPerGradePercent = (double)wattsPerGrade.Value;
        settings.Save();
    }

    private void UpdatePeerStatus(BridgePeerUpdate update)
    {
        if (closing || IsDisposed)
            return;

        if (update.RemoveKeyPrefix is not null)
        {
            foreach (ListViewItem item in peerList.Items.Cast<ListViewItem>().ToArray())
            {
                if (item.Tag is string key && key.StartsWith(update.RemoveKeyPrefix, StringComparison.Ordinal))
                    peerList.Items.Remove(item);
            }
        }

        var existing = peerList.Items.Cast<ListViewItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, update.Key, StringComparison.Ordinal));
        if (update.Remove)
        {
            if (existing is not null)
                peerList.Items.Remove(existing);
            return;
        }

        if (existing is null)
        {
            existing = new ListViewItem(update.Device) { Tag = update.Key, UseItemStyleForSubItems = false };
            existing.SubItems.Add("—");
            existing.SubItems.Add("—");
            existing.SubItems.Add(update.State);
            peerList.Items.Add(existing);
        }
        else
        {
            if (!string.IsNullOrEmpty(update.Device))
                existing.Text = update.Device;
            if (!string.IsNullOrEmpty(update.State))
                existing.SubItems[3].Text = update.State;
        }

        if (update.HardwareOn.HasValue)
            SetIndicator(existing.SubItems[1], update.HardwareOn.Value);
        if (update.ApplicationConnected.HasValue)
            SetIndicator(existing.SubItems[2], update.ApplicationConnected.Value);
    }

    private static void SetIndicator(ListViewItem.ListViewSubItem indicator, bool active)
    {
        indicator.Text = "●";
        indicator.ForeColor = active ? Color.LimeGreen : Color.Red;
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var release = await LatestReleaseChecker.CheckAsync();
            if (release is null || closing || IsDisposed)
                return;

            updateNotice.Text = $"Version {release.Version} is available. View release";
            updateNotice.Tag = release.PageUri;
            updateNotice.Visible = true;
            Console.WriteLine($"Update | Version {release.Version} available: {release.PageUri}");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            Console.WriteLine($"Update | Check failed: {error.Message}");
        }
    }

    private async Task RefreshAsync()
    {
        refresh.Enabled = false;
        connect.Enabled = false;
        status.Text = "Looking for bikes known to Windows…";
        try
        {
            var selectedPath = (bikes.SelectedItem as BikeChoice)?.Device.DevicePath;
            var devices = await Task.Run(() => KettlerDevices.GetBLEDevices()
                .Where(device => !string.IsNullOrWhiteSpace(device.PropertyFriendlyName))
                .DistinctBy(device => device.DevicePath)
                .OrderBy(device => device.PropertyFriendlyName)
                .Select(device => new BikeChoice(device)).ToArray());

            Console.WriteLine($"Bluetooth | {devices.Length} device(s) known to Windows.");
            bikes.Items.Clear();
            bikes.Items.AddRange(devices);
            int selected = Array.FindIndex(devices, choice => choice.Device.DevicePath == selectedPath);
            if (selected < 0)
                selected = Array.FindIndex(devices, choice =>
                    string.Equals(choice.Device.PropertyFriendlyName, settings.SelectedBikeName, StringComparison.OrdinalIgnoreCase));
            if (selected < 0)
                selected = Array.FindIndex(devices, choice =>
                    string.Equals(choice.Device.PropertyFriendlyName, "RACER S", StringComparison.OrdinalIgnoreCase));
            bikes.SelectedIndex = selected;
            status.Text = devices.Length == 0
                ? "No Bluetooth LE devices known to Windows."
                : "Select the bike, then click Connect.";
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Bluetooth | {error.Message}");
            status.Text = error.Message;
        }
        finally
        {
            refresh.Enabled = true;
            connect.Enabled = bikes.SelectedIndex >= 0;
        }
    }

    private async Task ConnectAsync()
    {
        if (bikes.SelectedItem is not BikeChoice choice)
            return;

        using var stop = new CancellationTokenSource();
        activeConnection = stop;
        bool write = allowWrites.Checked;
        bool trace = traceRouvy.Checked;
        bool lan = allowLan.Checked;
        string mode = write ? "writes enabled" : "read-only";
        Console.WriteLine($"Connection mode: {mode}.");
        bikes.Enabled = refresh.Enabled = connect.Enabled = allowWrites.Enabled = traceRouvy.Enabled = allowLan.Enabled = false;
        status.Text = $"Connecting to {choice}…";
        var measurements = new Progress<string>(message =>
        {
            if (activeConnection == stop && !stop.IsCancellationRequested && !closing && !IsDisposed)
                powerStatus.Text = message;
        });
        var progress = new Progress<string>(message =>
        {
            if (activeConnection == stop && !stop.IsCancellationRequested && !closing && !IsDisposed)
            {
                status.Text = $"{message} Mode: {mode}.";
                connect.Text = "Disconnect";
                connect.Enabled = true;
                AcceptButton = null;
            }
        });
        IProgress<BridgePeerUpdate> peerProgress = new Progress<BridgePeerUpdate>(UpdatePeerStatus);
        peerList.Items.Clear();
        UpdatePeerStatus(new BridgePeerUpdate("physical-bike", "Physical Bluetooth bike", "Connecting…"));
        try
        {
            await Task.Run(async () =>
            {
                using var bike = await RacerSBike.ConnectAsync(choice.Device, write, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                peerProgress.Report(new BridgePeerUpdate("physical-bike", "Physical Bluetooth bike",
                    $"Connected — {choice.Device.PropertyFriendlyName}" +
                    (string.IsNullOrWhiteSpace(choice.Device.PropertyBTAddress) ? string.Empty : $" — BLE {choice.Device.PropertyBTAddress}"),
                    HardwareOn: true, ApplicationConnected: false));
                peerProgress.Report(new BridgePeerUpdate("bike-commands", "Racer S controls",
                    bike.UseNetworkButtons ? "Waiting for the app" : "Unavailable in read-only mode",
                    HardwareOn: true, ApplicationConnected: false));
                foreach (var field in bike.Identity.DisplayFields())
                    peerProgress.Report(new BridgePeerUpdate($"physical-identity:{field.Key}", field.Key, field.Value));
                await DirconSimulator.RunAsync(bike, trace, lan, stop.Token, progress, measurements, peerProgress);
                stop.Token.ThrowIfCancellationRequested();
            });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            status.Text = "Bike disconnected.";
            Console.WriteLine("Kettler | Bike disconnected.");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            status.Text = error.Message;
            UpdatePeerStatus(new BridgePeerUpdate("physical-bike", "Physical Bluetooth bike", "Connection failed",
                HardwareOn: false, ApplicationConnected: false));
        }
        finally
        {
            if (activeConnection == stop)
            {
                UpdatePeerStatus(new BridgePeerUpdate("physical-bike", "Physical Bluetooth bike", "Disconnected",
                    HardwareOn: false, ApplicationConnected: false));
                UpdatePeerStatus(new BridgePeerUpdate("bike-commands", "Racer S controls", "Disconnected",
                    HardwareOn: false, ApplicationConnected: false));
            }
            activeConnection = null;
            powerStatus.Text = string.Empty;
            connect.Text = "Connect";
            AcceptButton = connect;
            bikes.Enabled = refresh.Enabled = allowWrites.Enabled = traceRouvy.Enabled = allowLan.Enabled = true;
            connect.Enabled = bikes.SelectedIndex >= 0;
        }
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (operation is not { IsCompleted: false })
            return;

        e.Cancel = true;
        if (closing)
            return;

        closing = true;
        Enabled = false;
        activeConnection?.Cancel();
        await operation;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            logTimer.Dispose();
            journal.Font.Dispose();
        }
        base.Dispose(disposing);
    }
}
