using System;
using System.Collections.Generic;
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
        readonly Button viewButton = new Button { Text = "View / edit pack...", AutoSize = true };
        readonly RadioButton fullMode = new RadioButton { Text = "Full (own profile + Play)", AutoSize = true, Checked = true };
        readonly RadioButton liteMode = new RadioButton { Text = "Lite (add to my mod manager's profile):", AutoSize = true };
        readonly ComboBox liteProfiles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330, Enabled = false };
        readonly Button browseButton = new Button { Text = "Browse...", AutoSize = true, Enabled = false };
        readonly Button removeButton = new Button { Text = "Remove our mods from this profile", AutoSize = true, Enabled = false };
        readonly Button nexusKeyButton = new Button { Text = "Nexus key...", AutoSize = true };
        readonly Button nxmButton = new Button { AutoSize = true };
        readonly ListView modList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        readonly TextBox logBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
        readonly Log log = new Log();
        Session session;
        bool busy;

        sealed class ProfileItem
        {
            public string Label, Path;
            public override string ToString() => Label;
        }

        public MainForm()
        {
            Text = $"{AppInfo.Name} {AppInfo.Version} - Lethal Company";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Size = new Size(1000, 680);
            MinimumSize = new Size(700, 450);
            StartPosition = FormStartPosition.CenterScreen;

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 6, Padding = new Padding(6, 6, 6, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Pack:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 4, 0) }, 0, 0);
            top.Controls.Add(packBox, 1, 0);
            top.Controls.Add(installButton, 2, 0);
            top.Controls.Add(playButton, 3, 0);
            top.Controls.Add(folderButton, 4, 0);
            top.Controls.Add(viewButton, 5, 0);

            var modeRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 0, 6, 0), WrapContents = true };
            foreach (Control c in new Control[] { fullMode, liteMode, liteProfiles, browseButton, removeButton }) { c.Margin = new Padding(3, 5, 3, 3); modeRow.Controls.Add(c); }
            var nexusRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 0, 6, 4) };
            nexusRow.Controls.Add(new Label { Text = "Nexus Mods:", AutoSize = true, Margin = new Padding(3, 9, 3, 3) });
            nexusRow.Controls.Add(nexusKeyButton);
            nexusRow.Controls.Add(nxmButton);

            modList.Columns.Add("Mod", 360);
            modList.Columns.Add("Version", 110);
            modList.Columns.Add("Source", 360);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 280 };
            split.Panel1.Controls.Add(modList);
            split.Panel2.Controls.Add(logBox);
            Controls.Add(split);
            Controls.Add(nexusRow);
            Controls.Add(modeRow);
            Controls.Add(top);
            AcceptButton = installButton;

            log.Line += line => UiInvoke(() => logBox.AppendText(line + Environment.NewLine));
            installButton.Click += async (s, e) => await CheckAndInstall(false);
            playButton.Click += (s, e) => Play();
            folderButton.Click += (s, e) => OpenFolder();
            viewButton.Click += async (s, e) => await ViewPack();
            fullMode.CheckedChanged += (s, e) => ModeChanged();
            liteProfiles.SelectedIndexChanged += (s, e) => SetBusy(busy);
            browseButton.Click += (s, e) => Browse();
            removeButton.Click += async (s, e) => await RemoveOurs();
            nexusKeyButton.Click += (s, e) => { using (var f = new NexusKeyForm(log)) f.ShowDialog(this); UpdateNexusButtons(); };
            nxmButton.Click += (s, e) => ToggleNxm();
            UpdateNexusButtons();

            Shown += async (s, e) =>
            {
                var st = Settings.Load();
                FillProfiles(st.LiteProfile);
                if (st.Lite) liteMode.Checked = true;
                SetBusy(false);
                if (!string.IsNullOrWhiteSpace(st.LastPack)) { packBox.Text = st.LastPack; await CheckAndInstall(true); }
                else log.Info("Type the pack name your friend gave you (like 9-7-8/LC_FriendsPack) and press Install / Update.");
            };
        }

        void UiInvoke(Action a)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(a); else a();
        }

        bool Lite => liteMode.Checked;
        string LiteProfile => (liteProfiles.SelectedItem as ProfileItem)?.Path;

        void FillProfiles(string select)
        {
            liteProfiles.Items.Clear();
            foreach (var (manager, name, path) in LiteProfiles.Find()) liteProfiles.Items.Add(new ProfileItem { Label = $"{manager}: {name}", Path = path });
            if (select != null && !liteProfiles.Items.Cast<ProfileItem>().Any(p => string.Equals(p.Path, select, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(select))
                liteProfiles.Items.Add(new ProfileItem { Label = select, Path = select });
            liteProfiles.SelectedItem = liteProfiles.Items.Cast<ProfileItem>().FirstOrDefault(p => string.Equals(p.Path, select, StringComparison.OrdinalIgnoreCase))
                ?? liteProfiles.Items.Cast<ProfileItem>().FirstOrDefault();
        }

        void ModeChanged() => SetBusy(busy);

        void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick a Lethal Company mod manager profile (the folder that holds BepInEx)." })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!LiteProfiles.LooksLikeProfile(d.SelectedPath)) { MessageBox.Show(this, "That folder has no BepInEx\\plugins or BepInEx\\core.", AppInfo.Name); return; }
                var item = new ProfileItem { Label = d.SelectedPath, Path = d.SelectedPath };
                liteProfiles.Items.Add(item);
                liteProfiles.SelectedItem = item;
            }
        }

        void SetBusy(bool b)
        {
            busy = b;
            installButton.Enabled = viewButton.Enabled = !b;
            packBox.Enabled = fullMode.Enabled = liteMode.Enabled = !b;
            liteProfiles.Enabled = browseButton.Enabled = !b && Lite;
            playButton.Visible = !Lite;
            playButton.Enabled = !b && !Lite && session?.Target != null && !session.Target.Lite && File.Exists(Path.Combine(session.ProfileDir, "BepInEx", "core", "BepInEx.Preloader.dll"));
            removeButton.Visible = Lite;
            removeButton.Enabled = !b && Lite && LiteProfile != null && File.Exists(ProfileState.PathFor(LiteProfile, true));
            folderButton.Enabled = !b && session?.ProfileDir != null && Directory.Exists(session.ProfileDir);
            UseWaitCursor = b;
        }

        async Task CheckAndInstall(bool onStart)
        {
            if (busy) return;
            var input = packBox.Text.Trim();
            var lite = Lite ? LiteProfile : null;
            if (Lite && lite == null) { log.Error("Lite mode: pick a profile first (or Browse... to one)."); return; }
            SetBusy(true);
            try
            {
                var s = new Session(log);
                s.NexusFactory = () => NexusClientOrAsk();
                session = s;
                await Task.Run(() => s.Check(input, lite));
                new Settings { LastPack = input, Lite = Lite, LiteProfile = LiteProfile }.Save();
                ShowMods(s);
                if (s.PendingNexusDownloads().Count > 0)
                {
                    using (var dlg = new NexusDownloadForm(s))
                        if (dlg.ShowDialog(this) != DialogResult.OK) { log.Info("Nexus downloads not finished: nothing was changed."); return; }
                    await Task.Run(() => s.Check(input, lite)); // now the files are here, read their dependencies
                    ShowMods(s);
                }
                if (s.Plan.UpToDate)
                {
                    log.Info(s.Target.Lite ? "Everything is up to date. Start the game from your mod manager." : "Everything is up to date. Press Play.");
                    return;
                }
                using (var dlg = new ConfirmForm(s.Plan.SourcesNeedApproval ? "Install this pack?" : "Update the pack?", s.ConfirmText()))
                    if (dlg.ShowDialog(this) != DialogResult.OK) { log.Info("Cancelled: nothing was changed."); return; }
                await Task.Run(() => s.Apply());
                ShowMods(s);
                if (s.Target.Lite) log.Info("Done. Start the game from your mod manager. (These mods don't show in its mod list.)");
            }
            catch (Exception ex)
            {
                log.Error(ex.Message);
                if (!onStart) MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
        }

        /// <summary>Called on the worker thread when a Nexus source needs the client: asks for the key on the UI thread if there is none.</summary>
        NexusClient NexusClientOrAsk()
        {
            var key = NexusKeyStore.Load();
            if (key == null)
            {
                Invoke((Action)(() => { using (var f = new NexusKeyForm(log)) f.ShowDialog(this); UpdateNexusButtons(); }));
                key = NexusKeyStore.Load();
            }
            return new NexusClient(key);
        }

        void ShowMods(Session s)
        {
            var state = ProfileState.Load(s.Target.StateFile);
            var installed = state.Packages.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
            modList.BeginUpdate();
            modList.Items.Clear();
            foreach (var p in s.Resolution.Packages.Values.OrderBy(p => p.Explicit ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var have = installed.TryGetValue(p.Key, out var h) ? h.Version : null;
                var ver = have == p.Version ? p.Version : (have == null ? $"{p.Version} (new)" : $"{have} -> {p.Version}");
                modList.Items.Add(new ListViewItem(new[] { p.DisplayName != null ? $"{p.Key} ({p.DisplayName})" : p.Key, ver, p.Source }));
            }
            foreach (var m in s.Resolution.Missing) modList.Items.Add(new ListViewItem(new[] { m, "missing", "install it in your mod manager" }) { ForeColor = Color.DarkRed });
            modList.EndUpdate();
        }

        async Task RemoveOurs()
        {
            var profile = LiteProfile;
            if (profile == null || busy) return;
            if (MessageBox.Show(this, $"Remove every mod {AppInfo.Name} added to\n{profile}?\n\nYour mod manager's own mods stay.", AppInfo.Name, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            SetBusy(true);
            try
            {
                log.SetFile(Path.Combine(AppInfo.DataDir, "lite-logs", PackLocation.Sanitize(Path.GetFileName(profile)) + ".log"));
                int n = await Task.Run(() => Installer.RemoveAll(new Target { ProfileDir = profile, Lite = true }, log));
                log.Info($"Removed {n} mods from {profile}.");
                modList.Items.Clear();
            }
            catch (Exception ex) { log.Error(ex.Message); MessageBox.Show(this, ex.Message, AppInfo.Name); }
            finally { SetBusy(false); }
        }

        void UpdateNexusButtons()
        {
            nexusKeyButton.Text = NexusKeyStore.Has ? "Nexus key (saved)..." : "Nexus key...";
            nxmButton.Text = NxmHandler.IsOurs(Application.ExecutablePath) ? "Undo: stop handling Nexus download links" : "Handle Nexus download links";
        }

        void ToggleNxm()
        {
            try
            {
                if (NxmHandler.IsOurs(Application.ExecutablePath)) log.Info(NxmHandler.Unregister(Application.ExecutablePath));
                else
                {
                    var msg = "Make Windows open Nexus Mods' \"Mod Manager Download\" links (nxm://) with this app?\n\n" +
                              "This writes one per-user registry entry (HKEY_CURRENT_USER\\Software\\Classes\\nxm). If another mod manager " +
                              "(Vortex, Mod Organizer) handled them, it is remembered and put back when you press Undo.";
                    if (MessageBox.Show(this, msg, AppInfo.Name, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                    NxmHandler.Register(Application.ExecutablePath);
                    log.Info("Nexus download links now open in this app. Press Undo to stop.");
                }
            }
            catch (Exception ex) { log.Error(ex.Message); }
            UpdateNexusButtons();
        }

        void Play()
        {
            if (session?.ProfileDir == null) return;
            try { session.Play(); log.Info("Steam is starting the game. You can close this window."); }
            catch (Exception ex) { log.Error(ex.Message); MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        /// <summary>
        /// Opens the pack view/editor on the pack named in the box (same name, URL and local-file rules as Install),
        /// or on a .json file picked here when the box is empty. Nothing is installed.
        /// </summary>
        async Task ViewPack()
        {
            if (busy) return;
            var input = packBox.Text.Trim();
            if (input.Length == 0)
            {
                using (var d = new OpenFileDialog { Title = "Open a pack file", Filter = "Pack files (*.json)|*.json" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    input = d.FileName;
                }
            }
            SetBusy(true);
            PackLocation loc;
            string json;
            try
            {
                loc = PackLocation.Parse(input);
                json = await Task.Run(() => Session.ReadPackJson(loc, log));
                PackDocument.Parse(json); // a broken file is reported here, not in an empty window
            }
            catch (Exception ex)
            {
                log.Error(ex.Message);
                MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            finally { SetBusy(false); }
            using (var f = new PackEditorForm(loc, json)) f.ShowDialog(this);
        }

        void OpenFolder()
        {
            if (session?.ProfileDir != null && Directory.Exists(session.ProfileDir))
                Process.Start(new ProcessStartInfo(session.ProfileDir) { UseShellExecute = true }); // Windows opens the folder in its own file window
        }

        /// <summary>Opens a page on nexusmods.com in the browser (only addresses this app builds itself).</summary>
        public static void OpenNexusPage(string url)
        {
            var u = new Uri(url);
            if (u.Scheme == Uri.UriSchemeHttps && u.Host == "www.nexusmods.com") Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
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
            Size = new Size(860, 540);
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

    /// <summary>Paste, check and save the Nexus API key (stored encrypted for this Windows user; never logged).</summary>
    public sealed class NexusKeyForm : Form
    {
        public NexusKeyForm(Log log)
        {
            Text = "Nexus Mods API key";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(620, 260);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            var info = new Label
            {
                Dock = DockStyle.Top, Height = 80, Padding = new Padding(8),
                Text = "Packs with Nexus Mods mods need your own Nexus API key. Get it on nexusmods.com: your profile picture → " +
                       "Site preferences → API Keys (Personal API Key). It is saved encrypted for your Windows account only, and only sent to api.nexusmods.com.",
            };
            var box = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Margin = new Padding(8) };
            var status = new Label { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8), Text = NexusKeyStore.Has ? "A key is saved." : "No key saved." };
            var save = new Button { Text = "Check and save", AutoSize = true };
            var forget = new Button { Text = "Forget key", AutoSize = true };
            var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
            buttons.Controls.Add(close); buttons.Controls.Add(forget); buttons.Controls.Add(save);
            Controls.Add(status); Controls.Add(box); Controls.Add(info); Controls.Add(buttons);
            CancelButton = close;
            save.Click += async (s, e) =>
            {
                var key = box.Text.Trim();
                if (key.Length == 0) return;
                save.Enabled = false; status.Text = "Checking with Nexus Mods...";
                try
                {
                    var user = await Task.Run(() => new NexusClient(key).Validate());
                    NexusKeyStore.Save(key);
                    box.Clear();
                    status.Text = $"Saved. Signed in as {user.Name}" + (user.IsPremium ? " (Premium: direct downloads)." : " (free account: use the website's Mod Manager Download button).");
                    log.Info("Nexus Mods key saved" + (user.IsPremium ? " (Premium)." : " (free account)."));
                }
                catch (Exception ex) { status.Text = ex.Message; }
                finally { save.Enabled = true; }
            };
            forget.Click += (s, e) => { NexusKeyStore.Clear(); status.Text = "Key forgotten."; log.Info("Nexus Mods key removed."); };
        }
    }

    /// <summary>
    /// Free Nexus accounts: one row per mod to fetch. "Open page" shows the file on nexusmods.com; its
    /// "Mod Manager Download" button sends an nxm:// link back to this app (once "Handle Nexus download links" is on).
    /// </summary>
    public sealed class NexusDownloadForm : Form
    {
        readonly Session session;
        readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
        readonly Button ok = new Button { Text = "Continue", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };
        readonly Timer timer = new Timer { Interval = 1000 };
        readonly Dictionary<string, ListViewItem> rows = new Dictionary<string, ListViewItem>();
        bool downloading;

        public NexusDownloadForm(Session s)
        {
            session = s;
            Text = "Download from Nexus Mods";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(860, 420);
            StartPosition = FormStartPosition.CenterParent;
            var info = new Label
            {
                Dock = DockStyle.Top, Height = 70, Padding = new Padding(8),
                Text = "Nexus Mods only lets Premium members download through apps directly. For each mod: press Open page, then on the website " +
                       "click \"Mod Manager Download\" for the file shown here. " +
                       (NxmHandler.IsOurs(Application.ExecutablePath) ? "The download then appears here by itself." : "First turn on \"Handle Nexus download links\" in the main window, or the website's button won't reach this app."),
            };
            list.Columns.Add("Mod", 300); list.Columns.Add("File", 300); list.Columns.Add("Status", 200);
            foreach (var p in s.PendingNexusDownloads())
            {
                var item = new ListViewItem(new[] { $"{p.DisplayName} ({p.NexusModId})", $"{p.NexusFile.Name} {p.NexusFile.Version}", "waiting" }) { Tag = p };
                rows[$"{p.NexusModId}:{p.NexusFile.FileId}"] = item;
                list.Items.Add(item);
            }
            var open = new Button { Text = "Open page", AutoSize = true };
            open.Click += (o, e) =>
            {
                var p = (list.SelectedItems.Count > 0 ? list.SelectedItems[0] : list.Items.Cast<ListViewItem>().FirstOrDefault(i => i.SubItems[2].Text != "done"))?.Tag as WantedPackage;
                if (p != null) MainForm.OpenNexusPage(NexusClient.FilePage(p.NexusModId, p.NexusFile.FileId));
            };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
            buttons.Controls.Add(cancel); buttons.Controls.Add(ok); buttons.Controls.Add(open);
            Controls.Add(list); Controls.Add(info); Controls.Add(buttons);
            CancelButton = cancel;
            timer.Tick += async (o, e) => await TakeLinks();
            Shown += (o, e) => timer.Start();
            FormClosed += (o, e) => timer.Stop();
        }

        async Task TakeLinks()
        {
            if (downloading) return;
            var links = NxmInbox.TakeAll();
            if (links.Count == 0) return;
            downloading = true;
            try
            {
                foreach (var link in links)
                {
                    if (!rows.TryGetValue($"{link.ModId}:{link.FileId}", out var row)) { session.Log.Warn($"Ignored {link}: not a file this pack is waiting for."); continue; }
                    row.SubItems[2].Text = "downloading...";
                    try { await Task.Run(() => session.DownloadFromLink(link)); row.SubItems[2].Text = "done"; }
                    catch (Exception ex) { row.SubItems[2].Text = "failed: " + ex.Message; session.Log.Error(ex.Message); }
                }
                ok.Enabled = rows.Values.All(r => r.SubItems[2].Text == "done");
            }
            finally { downloading = false; }
        }
    }
}
