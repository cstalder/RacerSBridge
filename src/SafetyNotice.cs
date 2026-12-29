using System.Security.Cryptography;
using System.Text;

/// <summary>Requires explicit acceptance before the application starts device discovery.</summary>
internal static class SafetyNotice
{
    internal static bool Confirm(BridgeSettings settings)
    {
        using var stream = typeof(SafetyNotice).Assembly.GetManifestResourceStream("DISCLAIMER.md")
            ?? throw new InvalidOperationException("The safety notice is missing.");
        using var reader = new StreamReader(stream);
        string notice = reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
        string version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(notice)));
        if (settings.AcceptedDisclaimerVersion == version && settings.DisclaimerAcceptedAtUtc.HasValue)
            return true;

        if (!ShowNotice(notice))
            return false;

        settings.AcceptedDisclaimerVersion = version;
        settings.DisclaimerAcceptedAtUtc = DateTimeOffset.UtcNow;
        settings.Save();
        return true;
    }

    private static bool ShowNotice(string notice)
    {
        using var dialog = new Form
        {
            Text = "Racer S Bridge — Safety and liability",
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(640, 500),
            MinimumSize = new Size(380, 300),
            Padding = new Padding(16)
        };
        var text = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BackColor = SystemColors.Window,
            Font = SystemFonts.MessageBoxFont!,
            AccessibleName = "Safety and liability notice",
            Text = notice.TrimStart('#', ' ')
        };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Padding = new Padding(0, 10, 0, 0),
            FlowDirection = FlowDirection.RightToLeft
        };
        var decline = new Button { Text = "Decline and exit", AutoSize = true, DialogResult = DialogResult.Cancel };
        var accept = new Button { Text = "I accept and continue", AutoSize = true, DialogResult = DialogResult.OK };
        actions.Controls.AddRange([decline, accept]);
        dialog.Controls.Add(text);
        dialog.Controls.Add(actions);
        dialog.CancelButton = decline;
        dialog.ActiveControl = text;
        return dialog.ShowDialog() == DialogResult.OK;
    }
}
