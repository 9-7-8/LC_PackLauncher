using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using PackLauncher.Core;

namespace PackLauncher.UI
{
    public sealed class MainForm : Form
    {
        readonly TextBox packBox = new TextBox { Dock = DockStyle.Fill };
        readonly Button installButton = new Button { Text = "Install / Update", AutoSize = true };
        readonly Button playButton = new Button { Text = "Play", AutoSize = true, Enabled = false };
        readonly Button folderButton = new Button { Text = "Open profile folder", AutoSize = true, Enabled = false };
        readonly ListView modList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        readonly TextBox logBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
        readonly Log log = new Log();
        Session session;
        bool busy;

        public MainForm()
        {
            Text = $"{AppInfo.Name} {AppInfo.Version} - Lethal Company";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Size = new Size(900, 650);
            MinimumSize = new Size(600, 400);
            StartPosition = FormStartPosition.CenterScreen;

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 5, Padding = new Padding(6) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Pack:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 4, 0) }, 0, 0);
            top.Controls.Add(packBox, 1, 0);
            top.Controls.Add(installButton, 2, 0);
            top.Controls.Add(playButton, 3, 0);
            top.Controls.Add(folderButton, 4, 0);

            modList.Columns.Add("Mod", 330);
            modList.Columns.Add("Version", 90);
            modList.Columns.Add("Source", 330);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 300 };
            split.Panel1.Controls.Add(modList);
            split.Panel2.Controls.Add(logBox);
            Controls.Add(split);
            Controls.Add(top);
            AcceptButton = installButton;

            log.Line += line => UiInvoke(() => logBox.AppendText(line + Environment.NewLine));
            installButton.Click += async (s, e) => await CheckAndInstall(false);
            playButton.Click += (s, e) => Play();
            folderButton.Click += (s, e) => OpenFolder();
            Shown += async (s, e) =>
            {
                var last = Settings.Load().LastPack;
                if (!string.IsNullOrWhiteSpace(last)) { packBox.Text = last; await CheckAndInstall(true); }
                else log.Info("Type the pack name your friend gave you (like 9-7-8/LC_FriendsPack) and press Install / Update.");
            };
        }

        void UiInvoke(Action a)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(a); else a();
        }

        void SetBusy(bool b)
        {
            busy = b;
            installButton.Enabled = !b;
            packBox.Enabled = !b;
            playButton.Enabled = !b && session?.ProfileDir != null && File.Exists(Path.Combine(session.ProfileDir, "BepInEx", "core", "BepInEx.Preloader.dll"));
            folderButton.Enabled = !b && session?.ProfileDir != null && Directory.Exists(session.ProfileDir);
            UseWaitCursor = b;
        }

        async Task CheckAndInstall(bool onStart)
        {
            if (busy) return;
            var input = packBox.Text.Trim();
            SetBusy(true);
            try
            {
                var s = new Session(log);
                session = s;
                await Task.Run(() => s.Check(input));
                new Settings { LastPack = input }.Save();
                ShowMods(s);
                if (s.Plan.UpToDate) { log.Info("Everything is up to date. Press Play."); return; }
                using (var dlg = new ConfirmForm(s.Plan.SourcesNeedApproval ? "Install this pack?" : "Update the pack?", s.ConfirmText()))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) { log.Info("Cancelled: nothing was changed."); return; }
                }
                await Task.Run(() => s.Apply());
                ShowMods(s);
            }
            catch (Exception ex)
            {
                log.Error(ex.Message);
                if (!onStart) MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
        }

        void ShowMods(Session s)
        {
            var state = ProfileState.Load(s.ProfileDir);
            var installed = state.Packages.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
            modList.BeginUpdate();
            modList.Items.Clear();
            foreach (var p in s.Resolution.Packages.Values.OrderBy(p => p.Explicit ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var have = installed.TryGetValue(p.Key, out var h) ? h.Version : null;
                var ver = have == p.Version ? p.Version : (have == null ? $"{p.Version} (new)" : $"{have} -> {p.Version}");
                modList.Items.Add(new ListViewItem(new[] { p.Key, ver, p.Source }));
            }
            modList.EndUpdate();
        }

        void Play()
        {
            if (session?.ProfileDir == null) return;
            try { session.Play(); log.Info("Steam is starting the game. You can close this window."); }
            catch (Exception ex) { log.Error(ex.Message); MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void OpenFolder()
        {
            if (session?.ProfileDir != null && Directory.Exists(session.ProfileDir))
                Process.Start(new ProcessStartInfo(session.ProfileDir) { UseShellExecute = true }); // Windows opens the folder in its own file window
        }
    }

    /// <summary>A scrollable OK/Cancel box for the list of sources and changes.</summary>
    public sealed class ConfirmForm : Form
    {
        public ConfirmForm(string title, string text)
        {
            Text = title;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(820, 520);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Text = text, Font = new Font(FontFamily.GenericMonospace, 9f) };
            var ok = new Button { Text = "Install", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(box);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
            Shown += (s, e) => { box.SelectionStart = 0; box.SelectionLength = 0; ok.Focus(); };
        }
    }
}
