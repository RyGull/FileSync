using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>Help > About: the logo, version and where the app keeps its files.</summary>
internal sealed class AboutForm : Form
{
    public AboutForm(string location)
    {
        Text = "About Mirrorline";
        Icon = Brand.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var logoSize = LogicalToDeviceUnits(96);
        var logo = new PictureBox
        {
            Image = Brand.Logo(logoSize),
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(logoSize, logoSize),
            Margin = new Padding(0, 0, 16, 0),
        };

        var title = new Label { Text = "Mirrorline", AutoSize = true, Font = new Font("Segoe UI", 16f, FontStyle.Bold), Margin = Padding.Empty };
        var version = new Label { Text = $"Version {AppInfo.Version}", AutoSize = true, Margin = new Padding(2, 0, 0, 2) };
        var tagline = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        tagline.Controls.AddRange(
        [
            new Label { Text = "Real-time one-way mirror:", AutoSize = true, Margin = new Padding(0, 0, 4, 0) },
            new Label { Text = "source", AutoSize = true, ForeColor = Theme.Source, Font = new Font(Font, FontStyle.Bold), Margin = Padding.Empty },
            new Label { Text = "→", AutoSize = true, Margin = new Padding(4, 0, 4, 0) },
            new Label { Text = "backup", AutoSize = true, ForeColor = Theme.Backup, Font = new Font(Font, FontStyle.Bold), Margin = Padding.Empty },
        ]);
        var details = new Label
        {
            Text = $"{location}\n\nSettings: {SettingsStore.DefaultPath}\nLogs: {Installer.LogDirectory}",
            AutoSize = true,
            UseMnemonic = false,
            MaximumSize = new Size(LogicalToDeviceUnits(460), 0),
            ForeColor = SystemColors.GrayText,
            Margin = Padding.Empty,
        };

        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        text.Controls.AddRange([title, version, tagline, details]);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 16, 0, 0) };
        AcceptButton = CancelButton = ok;

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Dock = DockStyle.Fill };
        layout.Controls.Add(logo, 0, 0);
        layout.Controls.Add(text, 1, 0);
        layout.Controls.Add(ok, 1, 1);
        Controls.Add(layout);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (var box in Controls.OfType<TableLayoutPanel>().SelectMany(t => t.Controls.OfType<PictureBox>())) box.Image?.Dispose();
        base.Dispose(disposing);
    }
}
