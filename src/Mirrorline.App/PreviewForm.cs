using System.Text;
using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>Shows a dry-run of the first sync. DialogResult: OK = approve, Retry = re-scan, Cancel = decide later.</summary>
internal sealed class PreviewForm : Form
{
    private readonly SyncPlan _plan;
    private readonly ListView _list;
    private readonly ComboBox _filter;
    private List<PlanAction> _visible = [];

    public PreviewForm(SyncPair pair, SyncPlan plan)
    {
        _plan = plan;

        Text = $"Review first sync - {pair}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1000, 680);
        MinimumSize = new Size(700, 450);
        Font = new Font("Segoe UI", 9f);
        ShowInTaskbar = false;
        MinimizeBox = false;
        Padding = new Padding(10);

        // ---- summary ----
        var summaryText = BuildSummary(pair);
        var summaryLines = summaryText.Split('\n').Length;
        var summary = new Label { Dock = DockStyle.Top, AutoSize = false, Height = (summaryLines + 1) * Font.Height, Text = summaryText };
        if (plan.SourceEmpty || (plan.RemovePercent > pair.MassDeleteSafetyPercent && pair.MassDeleteSafetyPercent > 0 && plan.RemoveFiles >= 100))
            summary.ForeColor = Theme.Warning;

        // ---- source and backup, in the brand colours ----
        var paths = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 4) };
        var bold = new Font(Font, FontStyle.Bold);
        paths.Controls.AddRange(
        [
            new Label { Text = "Source:", AutoSize = true, ForeColor = Theme.Source, Font = bold, Margin = new Padding(0, 0, 2, 0) },
            new Label { Text = pair.SourcePath, AutoSize = true, UseMnemonic = false, ForeColor = Theme.Source, Margin = new Padding(0, 0, 24, 0) },
            new Label { Text = "Backup:", AutoSize = true, ForeColor = Theme.Backup, Font = bold, Margin = new Padding(0, 0, 2, 0) },
            new Label { Text = pair.DestinationPath, AutoSize = true, UseMnemonic = false, ForeColor = Theme.Backup, Margin = Padding.Empty },
        ]);

        // ---- filter row ----
        _filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        _filter.Items.AddRange(
        [
            $"Everything ({plan.Actions.Count:N0})",
            $"Move to trash ({Count(PlanActionKind.Remove):N0})",
            $"Update ({Count(PlanActionKind.Update):N0})",
            $"Copy ({Count(PlanActionKind.Copy):N0})",
        ]);
        _filter.SelectedIndex = Count(PlanActionKind.Remove) > 0 ? 1 : 0;
        _filter.SelectedIndexChanged += (_, _) => ApplyFilter();

        var export = new Button { Text = "Export to CSV...", AutoSize = true };
        export.Click += (_, _) => ExportCsv();
        var filterRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
        filterRow.Controls.Add(new Label { Text = "Show:", AutoSize = true, Margin = new Padding(0, 7, 6, 0) });
        filterRow.Controls.Add(_filter);
        filterRow.Controls.Add(export);

        // ---- list (virtual: can hold 100k+ rows) ----
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
        };
        _list.Columns.Add("Action", 120);
        _list.Columns.Add("Path", 640);
        _list.Columns.Add("Size", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Files", 70, HorizontalAlignment.Right);
        _list.RetrieveVirtualItem += (_, e) => e.Item = MakeItem(_visible[e.ItemIndex]);

        // ---- buttons ----
        var approve = new Button { Text = "Approve and start syncing", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
        approve.Click += (_, _) => Approve();
        var rescan = new Button { Text = "Re-scan", AutoSize = true, DialogResult = DialogResult.Retry };
        var later = new Button { Text = "Decide later", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([later, rescan, approve]);
        CancelButton = later;

        Controls.Add(_list);
        Controls.Add(filterRow);
        Controls.Add(summary);
        Controls.Add(paths);
        Controls.Add(buttons);

        ApplyFilter();
    }

    private string BuildSummary(SyncPair pair)
    {
        var p = _plan;
        var sb = new StringBuilder();
        sb.AppendLine($"Scanned: {p.CreatedAt:yyyy-MM-dd HH:mm:ss} ({p.FilesScanned:N0} source files)");
        sb.AppendLine("Nothing has been changed yet. Approving will:");
        sb.AppendLine($"   • Copy {p.CopyCount:N0} new file(s) to the backup ({FormatBytes(p.CopyBytes)})");
        sb.AppendLine($"   • Update {p.UpdateCount:N0} file(s) that differ ({FormatBytes(p.UpdateBytes)}); the backup's old versions go to trash");
        sb.AppendLine($"   • Move {p.RemoveFiles:N0} file(s) that are only on the backup to trash ({FormatBytes(p.RemoveBytes)}, {p.RemovePercent:0.#}% of the backup)" +
                      (p.TrashRetentionDays > 0 ? $"; kept {p.TrashRetentionDays} days in .filesync-trash" : " - PERMANENTLY DELETED (trash is off)"));
        if (p.SourceEmpty) sb.AppendLine("WARNING: the source is empty. Approving will empty the backup.");
        else if (p.RemovePercent > pair.MassDeleteSafetyPercent && pair.MassDeleteSafetyPercent > 0 && p.RemoveFiles >= 100) sb.AppendLine("WARNING: most of the backup would be removed. Check that you picked the right source and backup.");
        if (p.DirectoriesToCreate > 0) sb.AppendLine($"   • Create {p.DirectoriesToCreate:N0} folder(s)");
        if (p.SkippedTooLarge > 0) sb.AppendLine($"   • Skip {p.SkippedTooLarge:N0} file(s) over the {Format.Bytes(pair.MaxFileSizeMB << 20)} size limit (never copied or removed)");
        if (p.UnlistedCopies > 0) sb.AppendLine($"Only the first {SyncPlan.MaxListedCopies:N0} copies are listed below; all {p.CopyCount:N0} will be copied.");
        if (p.Errors.Count > 0) sb.AppendLine($"{p.Errors.Count:N0} item(s) could not be read and are skipped (see the log).");
        if (!p.HasChanges) sb.AppendLine("The backup already matches the source.");
        return sb.ToString();
    }

    private void Approve()
    {
        if (_plan.RemoveFiles > 0)
        {
            var where = _plan.TrashRetentionDays > 0
                ? $"moved to the backup's trash folder (kept {_plan.TrashRetentionDays} days)"
                : "PERMANENTLY DELETED";
            var answer = MessageBox.Show(this,
                $"{_plan.RemoveFiles:N0} file(s) on the backup will be {where}.\n\nStart syncing?",
                "Approve first sync", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    private int Count(PlanActionKind kind) => _plan.Actions.Count(a => a.Kind == kind);

    private void ApplyFilter()
    {
        _visible = _filter.SelectedIndex switch
        {
            1 => [.. _plan.Actions.Where(a => a.Kind == PlanActionKind.Remove)],
            2 => [.. _plan.Actions.Where(a => a.Kind == PlanActionKind.Update)],
            3 => [.. _plan.Actions.Where(a => a.Kind == PlanActionKind.Copy)],
            _ => [.. _plan.Actions],
        };
        _list.VirtualListSize = _visible.Count;
        _list.Invalidate();
    }

    private static ListViewItem MakeItem(PlanAction a)
    {
        var item = new ListViewItem(
        [
            Label(a.Kind),
            a.IsDirectory ? a.Path + Path.DirectorySeparatorChar : a.Path,
            FormatBytes(a.Bytes),
            a.Files.ToString("N0"),
        ]);
        item.ForeColor = a.Kind switch
        {
            PlanActionKind.Remove => Theme.Warning,
            PlanActionKind.Update => Theme.Busy,
            _ => SystemColors.WindowText,
        };
        return item;
    }

    private void ExportCsv()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"mirrorline-preview-{_plan.CreatedAt:yyyyMMdd-HHmmss}.csv",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        static string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Action,Path,Bytes,Files,IsFolder\r\n");
        foreach (var a in _visible)
            sb.Append($"{Label(a.Kind)},{Q(a.Path)},{a.Bytes},{a.Files},{a.IsDirectory}\r\n");
        try
        {
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save: {ex.Message}", "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string Label(PlanActionKind kind) => kind switch
    {
        PlanActionKind.Remove => "Move to trash",
        PlanActionKind.Update => "Update",
        _ => "Copy",
    };

    private static string FormatBytes(long bytes) => Format.Bytes(bytes);
}
