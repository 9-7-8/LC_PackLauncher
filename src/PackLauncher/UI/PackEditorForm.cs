using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using PackLauncher.Core;

namespace PackLauncher.UI
{
    /// <summary>
    /// The pack view and editor: every mod the pack names, by source, with its dependencies indented under it
    /// (resolved like a dry run: nothing is installed). Add, remove or re-version Thunderstore mods and GitHub
    /// releases, edit the name and description, and save the pack as a .json file on this computer.
    /// </summary>
    public sealed class PackEditorForm : Form
    {
        readonly PackDocument doc;
        readonly PackLocation location;
        readonly Log log = new Log();
        readonly TextBox nameBox = new TextBox { Dock = DockStyle.Fill };
        readonly TextBox descBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, Height = 40, ScrollBars = ScrollBars.Vertical };
        readonly TextBox addBox = new TextBox { Dock = DockStyle.Fill };
        readonly Button addButton = new Button { Text = "Add", AutoSize = true };
        readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };
        readonly Button versionButton = new Button { Text = "Change version...", AutoSize = true, Enabled = false };
        readonly Button removeButton = new Button { Text = "Remove", AutoSize = true, Enabled = false };
        readonly Button refreshButton = new Button { Text = "Refresh", AutoSize = true };
        readonly Button expandButton = new Button { Text = "Expand all", AutoSize = true };
        readonly Button collapseButton = new Button { Text = "Collapse all", AutoSize = true };
        readonly Button copyButton = new Button { Text = "Copy as text", AutoSize = true };
        readonly Button saveButton = new Button { Text = "Save as...", AutoSize = true };
        readonly Button closeButton = new Button { Text = "Close", AutoSize = true };
        readonly TextBox logBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
        List<PackTreeNode> nodes = new List<PackTreeNode>();
        bool busy, dirty, filling;
        int refreshes;

        public PackEditorForm(PackLocation location, string json)
        {
            this.location = location;
            doc = PackDocument.Parse(json);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Size = new Size(1000, 760);
            MinimumSize = new Size(700, 500);
            StartPosition = FormStartPosition.CenterParent;

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(6, 6, 6, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(Caption("Pack file:"), 0, 0);
            top.Controls.Add(new Label { Text = location.LocalPath ?? location.Url, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) }, 1, 0);
            top.Controls.Add(Caption("Name:"), 0, 1);
            top.Controls.Add(nameBox, 1, 1);
            top.Controls.Add(Caption("Description:"), 0, 2);
            top.Controls.Add(descBox, 1, 2);
            top.Controls.Add(Caption("Add a mod:"), 0, 3);
            top.Controls.Add(addBox, 1, 3);
            top.Controls.Add(addButton, 2, 3);
            top.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6),
                Text = "Thunderstore: Author-Mod (latest) or Author-Mod-1.2.3.   GitHub release: owner/repo (latest) or owner/repo@tag.\n" +
                       "Direct links (url), Nexus Mods and profile codes: edit the .json file itself. Each mod's dependencies are shown under it, " +
                       "so a dependency several mods need appears several times.",
            }, 1, 4);

            var side = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(4, 0, 6, 0) };
            foreach (var b in new[] { versionButton, removeButton, refreshButton, expandButton, collapseButton, copyButton }) { b.Margin = new Padding(3, 3, 3, 3); side.Controls.Add(b); }

            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(6) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(new Label
            {
                AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.GrayText,
                Text = "Saving writes a .json file on this computer only. To change the pack your friends use, push that file to GitHub yourself.",
            }, 0, 0);
            bottom.Controls.Add(saveButton, 1, 0);
            bottom.Controls.Add(closeButton, 2, 0);
            var logPanel = new Panel { Dock = DockStyle.Bottom, Height = 90, Padding = new Padding(6, 0, 6, 0) };
            logPanel.Controls.Add(logBox);

            var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 0, 0, 4) };
            middle.Controls.Add(tree);
            Controls.Add(middle);
            Controls.Add(side);
            Controls.Add(top);
            Controls.Add(logPanel);
            Controls.Add(bottom);
            addBox.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Edit(() => doc.AddMod(addBox.Text), () => addBox.Clear()); } };

            filling = true;
            nameBox.Text = doc.Name ?? "";
            descBox.Text = doc.Description ?? "";
            filling = false;
            UpdateTitle();

            log.Line += line => UiInvoke(() => logBox.AppendText(line + Environment.NewLine));
            nameBox.TextChanged += (s, e) => { if (!filling) { doc.Name = nameBox.Text; Changed(); } };
            descBox.TextChanged += (s, e) => { if (!filling) { doc.Description = descBox.Text; Changed(); } };
            addButton.Click += async (s, e) => await Edit(() => doc.AddMod(addBox.Text), () => addBox.Clear());
            removeButton.Click += async (s, e) => await RemoveSelected();
            versionButton.Click += async (s, e) => await ChangeVersion();
            refreshButton.Click += async (s, e) => await Reload(true);
            expandButton.Click += (s, e) => { tree.BeginUpdate(); tree.ExpandAll(); tree.EndUpdate(); if (tree.Nodes.Count > 0) tree.Nodes[0].EnsureVisible(); };
            collapseButton.Click += (s, e) => { tree.BeginUpdate(); tree.CollapseAll(); foreach (TreeNode n in tree.Nodes) n.Expand(); tree.EndUpdate(); };
            copyButton.Click += (s, e) => { var t = PackTree.ToText(nodes); if (t.Length > 0) Clipboard.SetText(t.Replace("\n", Environment.NewLine)); log.Info("Copied the tree."); };
            saveButton.Click += (s, e) => Save();
            closeButton.Click += (s, e) => Close();
            tree.AfterSelect += (s, e) => UpdateButtons();
            tree.NodeMouseDoubleClick += async (s, e) => { if (Selected != null && doc.CanEditEntry(Selected.Source, Selected.Item)) await ChangeVersion(); };
            FormClosing += (s, e) => { if (!ConfirmDiscard()) e.Cancel = true; };
            Shown += async (s, e) => await Reload(false);
        }

        static Label Caption(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 4, 0) };

        void UiInvoke(Action a)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(a); else a();
        }

        PackTreeNode Selected => tree.SelectedNode?.Tag as PackTreeNode;

        void Changed() { dirty = true; UpdateTitle(); }

        void UpdateTitle() => Text = $"{(dirty ? "* " : "")}Pack: {(string.IsNullOrWhiteSpace(doc.Name) ? location.Slug : doc.Name)} - {AppInfo.Name}";

        void UpdateButtons()
        {
            var n = Selected;
            removeButton.Enabled = !busy && n != null && n.Source >= 0 && (n.Kind == TreeKind.Source || n.Item >= 0);
            versionButton.Enabled = !busy && n != null && doc.CanEditEntry(n.Source, n.Item);
            addButton.Enabled = refreshButton.Enabled = saveButton.Enabled = !busy;
            addBox.Enabled = nameBox.Enabled = descBox.Enabled = !busy;
            UseWaitCursor = busy;
        }

        /// <summary>Applies one edit to the document, then resolves it again and redraws the tree.</summary>
        async Task Edit(Func<string> change, Action after = null)
        {
            if (busy) return;
            try
            {
                log.Info(change());
                after?.Invoke();
                Changed();
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidOperationException || ex is ArgumentException)
            {
                log.Error(ex.Message);
                MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            await Reload(true);
        }

        async Task RemoveSelected()
        {
            var n = Selected;
            if (n == null || n.Source < 0) return;
            if (n.Item < 0)
            {
                if (MessageBox.Show(this, $"Remove the whole source \"{n.Text}\" from the pack?", AppInfo.Name, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            }
            await Edit(() => doc.Remove(n.Source, n.Item));
        }

        async Task ChangeVersion()
        {
            var n = Selected;
            if (n == null || !doc.CanEditEntry(n.Source, n.Item)) return;
            var entry = doc.Entry(n.Source, n.Item);
            bool gh = doc.SourceType(n.Source) == "github";
            string current = gh ? GitHubSource.ParseRepo(entry).Tag : PackageId.Parse(entry).Version;
            var label = gh
                ? $"Release tag for {GitHubSource.ParseRepo(entry).Slug} (like v1.2.3). Leave it empty for the latest release."
                : $"Version of {PackageId.Parse(entry).Key} (like 1.2.3). Leave it empty for the latest.";
            var v = PromptForm.Ask(this, "Change version", label, current ?? "");
            if (v == null || v.Trim() == (current ?? "")) return;
            await Edit(() => doc.SetVersion(n.Source, n.Item, v));
        }

        /// <summary>Resolves the pack (like the dry run: nothing is installed) and rebuilds the tree.</summary>
        async Task Reload(bool keepView)
        {
            if (busy) return;
            busy = true;
            UpdateButtons();
            var expanded = keepView ? ExpandedPaths() : null;
            int run = ++refreshes;
            log.Info("Resolving the pack (nothing is installed)...");
            try
            {
                nodes = await Task.Run(() => PackTree.Load(doc, log, NexusForView));
                if (run != refreshes || IsDisposed) return;
                Fill(expanded);
                log.Info("Done.");
            }
            catch (Exception ex) { log.Error(ex.Message); }
            finally { busy = false; if (!IsDisposed) UpdateButtons(); }
        }

        /// <summary>The view never asks for the key: without a saved one, a Nexus source shows this instead of its mods.</summary>
        static NexusClient NexusForView()
        {
            var key = NexusKeyStore.Load();
            if (key == null) throw new InvalidOperationException("needs your Nexus Mods key (Nexus key... in the main window) to look its files up.");
            return new NexusClient(key);
        }

        void Fill(HashSet<string> expanded)
        {
            tree.BeginUpdate();
            tree.Nodes.Clear();
            foreach (var n in nodes) tree.Nodes.Add(ToTreeNode(n));
            if (expanded == null || expanded.Count == 0) { foreach (TreeNode t in tree.Nodes) t.Expand(); }
            else Restore(tree.Nodes, expanded, "");
            tree.EndUpdate();
            if (tree.Nodes.Count > 0) tree.Nodes[0].EnsureVisible();
        }

        static TreeNode ToTreeNode(PackTreeNode n)
        {
            var t = new TreeNode(n.Text) { Tag = n };
            switch (n.Kind)
            {
                case TreeKind.Replaced: t.ForeColor = Color.DarkBlue; break;
                case TreeKind.Overridden:
                case TreeKind.Cycle:
                case TreeKind.Info: t.ForeColor = SystemColors.GrayText; break;
                case TreeKind.Missing:
                case TreeKind.Error: t.ForeColor = Color.DarkRed; break;
            }
            if (n.Package?.Info.Description != null) t.ToolTipText = n.Package.Info.Description;
            foreach (var c in n.Children) t.Nodes.Add(ToTreeNode(c));
            return t;
        }

        HashSet<string> ExpandedPaths()
        {
            var set = new HashSet<string>();
            void Walk(TreeNodeCollection ns, string prefix)
            {
                foreach (TreeNode t in ns)
                    if (t.IsExpanded) { var p = prefix + "/" + Key(t); set.Add(p); Walk(t.Nodes, p); }
            }
            Walk(tree.Nodes, "");
            return set;
        }

        void Restore(TreeNodeCollection ns, HashSet<string> expanded, string prefix)
        {
            foreach (TreeNode t in ns)
            {
                var p = prefix + "/" + Key(t);
                if (expanded.Contains(p)) { t.Expand(); Restore(t.Nodes, expanded, p); }
            }
        }

        /// <summary>A node's identity across refreshes: the package key (versions change), or its text.</summary>
        static string Key(TreeNode t)
        {
            var n = (PackTreeNode)t.Tag;
            return n.Kind == TreeKind.Source ? "source:" + n.Text.Substring(n.Text.IndexOf(' ') + 1).Split('(')[0].Trim() : n.Package?.Key ?? n.Text;
        }

        void Save()
        {
            try { doc.ToPack(); }
            catch (FormatException ex)
            {
                MessageBox.Show(this, "The pack isn't valid, so it wasn't saved:\n\n" + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var suggested = location.LocalPath != null ? Path.GetFileName(location.LocalPath) : Path.GetFileName(new Uri(location.Url).AbsolutePath);
            using (var d = new SaveFileDialog
            {
                Title = "Save the pack file", Filter = "Pack files (*.json)|*.json", DefaultExt = "json", AddExtension = true,
                FileName = string.IsNullOrEmpty(suggested) ? "pack.json" : suggested, OverwritePrompt = true,
            })
            {
                if (location.LocalPath != null) d.InitialDirectory = Path.GetDirectoryName(location.LocalPath);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(d.FileName, doc.ToJson(), new UTF8Encoding(false));
                    dirty = false;
                    UpdateTitle();
                    log.Info($"Saved {d.FileName}. Push it to GitHub to share it.");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    log.Error(ex.Message);
                    MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        bool ConfirmDiscard()
        {
            if (!dirty) return true;
            var r = MessageBox.Show(this, "The pack has changes that aren't saved. Save them first?", AppInfo.Name, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) { Save(); return !dirty; }
            return true;
        }
    }

    /// <summary>A one-line question with OK / Cancel.</summary>
    public sealed class PromptForm : Form
    {
        readonly TextBox box = new TextBox { Dock = DockStyle.Top };

        PromptForm(string title, string label, string value)
        {
            Text = title;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(520, 170);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            var text = new Label { Dock = DockStyle.Top, Height = 40, Padding = new Padding(4), Text = label };
            box.Text = value;
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            body.Controls.Add(box);
            body.Controls.Add(text);
            Controls.Add(body);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public static string Ask(IWin32Window owner, string title, string label, string value)
        {
            using (var f = new PromptForm(title, label, value))
                return f.ShowDialog(owner) == DialogResult.OK ? f.box.Text : null;
        }
    }
}
