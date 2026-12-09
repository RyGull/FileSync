using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>
/// Tick-box tree of the source. Ticked = synced, unticked = excluded. Folders load when expanded, so it stays fast on a
/// full drive. Result is the updated exclusion list.
/// </summary>
internal sealed class ExclusionPickerForm : Form
{
    private const int MaxFilesPerFolder = 2000;

    private static readonly EnumerationOptions ListOptions = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    private readonly string _sourceRoot;
    private readonly long _maxFileSize;
    private readonly ExclusionEditor _editor;
    private readonly TreeView _tree;
    private readonly Label _status;
    private bool _updating;

    public IReadOnlyList<string> Result => _editor.Patterns;

    private sealed record Item(string Rel, bool IsDirectory, long Size)
    {
        public bool Loaded { get; set; }
    }

    public ExclusionPickerForm(string sourceRoot, IEnumerable<string> patterns, long maxFileSizeMB)
    {
        _sourceRoot = sourceRoot;
        _maxFileSize = maxFileSizeMB << 20;
        _editor = new ExclusionEditor(patterns);

        Text = $"Choose what to sync - {sourceRoot}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(760, 640);
        MinimumSize = new Size(500, 400);
        Font = new Font("Segoe UI", 9f);
        ShowInTaskbar = false;
        MinimizeBox = false;
        Padding = new Padding(10);

        var help = new Label
        {
            Dock = DockStyle.Top,
            Height = 44,
            Text = "Ticked items are synced. Untick a file or folder to exclude it (a folder takes everything inside it).\n" +
                   "Greyed items are excluded by a pattern in the list, the size limit, or are always skipped. Hover for the reason.",
        };

        _tree = new TreeView
        {
            Dock = DockStyle.Fill,
            CheckBoxes = true,
            ShowNodeToolTips = true,
            HideSelection = false,
        };
        _tree.BeforeExpand += (_, e) => LoadChildren(e.Node!);
        _tree.AfterCheck += (_, e) => OnAfterCheck(e);

        _status = new Label { Dock = DockStyle.Bottom, Height = 24, ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleLeft };

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40, Padding = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(_tree);
        Controls.Add(help);
        Controls.Add(_status);
        Controls.Add(buttons);

        var root = new TreeNode(sourceRoot) { Tag = new Item("", true, 0), Checked = true };
        _updating = true;
        _tree.Nodes.Add(root);
        _updating = false;
        LoadChildren(root);
        root.Expand();
        UpdateStatus();
    }

    private void LoadChildren(TreeNode node)
    {
        if (node.Tag is not Item { IsDirectory: true, Loaded: false } item) return;
        item.Loaded = true;

        _tree.BeginUpdate();
        _updating = true;
        try
        {
            node.Nodes.Clear();
            var dir = new DirectoryInfo(item.Rel.Length == 0 ? _sourceRoot : Path.Combine(_sourceRoot, item.Rel));
            List<FileSystemInfo> entries;
            try
            {
                entries = [.. dir.EnumerateFileSystemInfos("*", ListOptions)];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                node.Nodes.Add(new TreeNode($"(can't read this folder: {ex.Message})") { ForeColor = SystemColors.GrayText });
                return;
            }

            var folders = entries.OfType<DirectoryInfo>()
                .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase);
            foreach (var d in folders)
            {
                var child = new TreeNode(d.Name) { Tag = new Item(Join(item.Rel, d.Name), true, 0) };
                child.Nodes.Add(new TreeNode("loading...")); // placeholder so the expand arrow shows
                node.Nodes.Add(child);
            }

            var files = entries.OfType<FileInfo>().OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var f in files.Take(MaxFilesPerFolder))
                node.Nodes.Add(new TreeNode($"{f.Name}    ({Format.Bytes(f.Length)})") { Tag = new Item(Join(item.Rel, f.Name), false, f.Length) });
            if (files.Count > MaxFilesPerFolder)
                node.Nodes.Add(new TreeNode($"... {files.Count - MaxFilesPerFolder:N0} more files (exclude them with a pattern, e.g. *.ext)")
                    { ForeColor = SystemColors.GrayText });

            foreach (TreeNode child in node.Nodes) ApplyState(child);
        }
        finally
        {
            _updating = false;
            _tree.EndUpdate();
        }
    }

    private void OnAfterCheck(TreeViewEventArgs e)
    {
        if (_updating || e.Node?.Tag is not Item item) return;

        if (item.Rel.Length == 0)
        {
            // The source itself can't be excluded.
            Revert(e.Node, true);
            return;
        }

        if (e.Node.Checked)
        {
            var reason = _editor.Include(item.Rel);
            if (reason != null)
            {
                Revert(e.Node, false);
                MessageBox.Show(this, $"{Path.GetFileName(item.Rel)} can't be ticked because {reason}.", "Choose what to sync",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }
        else
        {
            _editor.Exclude(item.Rel);
        }

        _updating = true;
        _tree.BeginUpdate();
        try
        {
            ApplyStateRecursive(e.Node);
        }
        finally
        {
            _tree.EndUpdate();
            _updating = false;
        }
        UpdateStatus();
    }

    private void ApplyStateRecursive(TreeNode node)
    {
        ApplyState(node);
        foreach (TreeNode child in node.Nodes) ApplyStateRecursive(child);
    }

    /// <summary>Tick/grey a node from the current exclusion list and size limit.</summary>
    private void ApplyState(TreeNode node)
    {
        if (node.Tag is not Item item || item.Rel.Length == 0) return;

        var reason = _editor.WhyExcluded(item.Rel);
        var tooLarge = !item.IsDirectory && _maxFileSize > 0 && item.Size > _maxFileSize;

        node.Checked = reason == null && !tooLarge;
        // Grey = excluded by something other than unticking this exact item.
        var grey = (reason != null && !_editor.IsDirectlyExcluded(item.Rel)) || (tooLarge && reason == null);
        node.ForeColor = grey ? SystemColors.GrayText : SystemColors.WindowText;
        node.ToolTipText = tooLarge && reason == null ? "Skipped: over this pair's size limit"
            : reason != null ? $"Excluded: {reason}"
            : "";
    }

    private void Revert(TreeNode node, bool isChecked)
    {
        _updating = true;
        node.Checked = isChecked;
        _updating = false;
    }

    private void UpdateStatus()
    {
        var anchored = _editor.Patterns.Count(p => p.StartsWith('\\'));
        var typed = _editor.Patterns.Count - anchored;
        _status.Text = $"{anchored} item(s) excluded here, {typed} typed pattern(s). Typed patterns are kept as they are.";
    }

    private static string Join(string rel, string name) => rel.Length == 0 ? name : Path.Combine(rel, name);
}
