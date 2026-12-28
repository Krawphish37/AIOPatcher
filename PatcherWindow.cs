using Mutagen.Bethesda;
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StarfieldMutagenMultiTool
{
    // The windowed front end (GUI experiment, 2026-11-01). It fills a PatchChoices and hands it to
    // PatchRun.Execute, the same step the console menu and the CLI flags use. Opened by a plain
    // double-click (no arguments); --console still gives the old menu.
    public sealed class PatcherWindow : Form
    {
        public static void Run()
        {
            HideOwnConsole();
            var thread = new Thread(() =>
            {
                Application.SetHighDpiMode(HighDpiMode.SystemAware);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new PatcherWindow());
            });
            thread.SetApartmentState(ApartmentState.STA); // file dialogs need it; the console path stays as it was
            thread.Start();
            thread.Join();
        }

        [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
        [DllImport("kernel32.dll")] static extern bool FreeConsole();

        // Double-click: Windows made a console just for this exe, so let it go and only the window stays.
        // Started from a terminal: the console belongs to the terminal and is left alone.
        static void HideOwnConsole()
        {
            var list = new uint[2];
            if (GetConsoleProcessList(list, 2) == 1) FreeConsole();
        }

        // Selections, in the console menu's own terms (Program.Main)
        int baseLogicSelection; // 0=None, 1=MR, 2=SnS, 3=SnSP
        int mwhSelection;       // 0=None, 1=P&M, 2=PO, 3=MO
        bool isDstgoSelected, isDsmSelected, isUIDeclutterSelected, isOmodMergerSelected;

        string dataDirectory = "";
        readonly LogBoxWriter logWriter = new();
        readonly System.Windows.Forms.Timer logTimer = new() { Interval = 100 };
        bool running;
        bool refreshing;

        readonly Panel page = new() { Dock = DockStyle.Fill, AutoScroll = true };
        readonly TableLayoutPanel root = new() { ColumnCount = 1, Padding = new Padding(12) }; // the rows; FitRows sets its size
        readonly CheckBox cbSns, cbSnsp, cbMr, cbMwh, cbMwhPistols, cbMwhMelee, cbDstgo, cbDsm, cbDeclutter, cbOmodMerger;
        readonly TextBox dataBox = new() { ReadOnly = true, Width = 520, TabStop = false }; // no TabStop: it would start out highlighted
        readonly Button dataButton = new() { Text = "Change...", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        readonly Label dataNote = new() { AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left };
        readonly ComboBox targetBox = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 520, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        // GrowAndShrink: an AutoSize button only grows by default, so the DPI scaling would leave it double size
        readonly Button browseButton = new() { Text = "Browse...", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        readonly CheckBox cbBaseHolsters = new()
        {
            Text = "Also add Magnetic Weapon Holsters to the mod's own base pistols and melee weapons.\nDarkStar Mk.II and Mk.III weapons always get it. This one edits the mod's weapon records,\nwhich can clash with other mods that change them.",
            AutoSize = true
        };
        // Polearms, staffs and spears: no hip holster unless ticked (2026-11-08). Shown when melee holsters are in play.
        readonly CheckBox cbLongMeleeHolsters = new()
        {
            Text = "Also give polearms, staffs and spears the melee holster.\nOff: long melee weapons get no holster keyword, and lose one they carry, because a hip holster looks wrong on them.",
            AutoSize = true
        };
        readonly Label multiplierLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
        readonly NumericUpDown multiplierBox = new() { Minimum = 0.05m, Maximum = 10m, DecimalPlaces = 2, Increment = 0.05m, Value = 1.0m, Width = 80 };
        readonly FlowLayoutPanel targetRow, multiplierRow;
        readonly Label outputName = new() { AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Anchor = AnchorStyles.Left };
        readonly Button createButton = new()
        {
            Text = "Create patch", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Padding = new Padding(16, 4, 16, 4),
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0, 103, 192), ForeColor = Color.White, UseVisualStyleBackColor = false
        };
        readonly Label statusLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI", 10f) };
        readonly TextBox logBox = new()
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
            Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(24, 24, 24), ForeColor = Color.Gainsboro, MaxLength = int.MaxValue,
            MinimumSize = new Size(0, 80)
        };

        PatcherWindow()
        {
            // Every pixel size in this file is for a 100% (96 DPI) screen. WinForms scales them all once at
            // ResumeLayout below, like a designer form. Without this, .NET 10 leaves them unscaled on a 200% screen
            // while the text still grows, and the window opens too small.
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = $"All-in-One Patcher {Program.AppVersion}";
            // Title bar and taskbar: the exe's own icon (ApplicationIcon in the .csproj). If it can't be read, the default stays.
            try { if (Environment.ProcessPath is string exePath && Icon.ExtractAssociatedIcon(exePath) is Icon exeIcon) Icon = exeIcon; }
            catch (Exception) { }
            Font = new Font("Segoe UI", 9.5f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1000, 900);
            MinimumSize = new Size(820, 640);

            cbSns = Option("SwapNSave (Creates loose mods only)");
            cbSnsp = Option("SwapNSavePlus (Dual Recipe, Free defaults)");
            cbMr = Option("ModRequired (Loose mod only to craft, No requirements, Free defaults)");
            cbMwh = Option("Magnetic Weapon Holsters");
            cbMwhPistols = Option("Magnetic Weapon Holsters: Pistols Only");
            cbMwhMelee = Option("Magnetic Weapon Holsters: Melee Only");
            cbDstgo = Option("DarkStar - Total Gameplay Overhaul 2.1 (DSTGO) (includes Magnetic Weapon Holsters by default)");
            cbDsm = Option("DarkStar Manufacturing 3.0 (DSM) (crafting only)");
            cbDeclutter = Option("DSTGO UI Declutter (Creates patch to hide quality name, Empty 1,2,3, and Reticle/Beam in item card and workbench UI)");
            cbOmodMerger = Option("OMOD Merger (Merges conflicting OMOD overrides into single omod_merger_patch.esm)");

            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            root.Controls.Add(new Label { AutoSize = true, Text = "- Select options below to create a compatibility patch for your Mod.\n- Choose only the options you want.", Margin = new Padding(3, 0, 3, 6) });
            root.Controls.Add(Group("Choose only one (if any):", null, cbSns, cbSnsp, cbMr));
            root.Controls.Add(Group("Choose only one (if any):", null, cbMwh, cbMwhPistols, cbMwhMelee));
            root.Controls.Add(Group("DarkStar:", null, cbDstgo, cbDsm));
            root.Controls.Add(Group("Utilities:", "Utilities must be used alone. Selecting one will disable other options.", cbDeclutter, cbOmodMerger));

            // Both labels at least as wide as the longer one, so the two boxes line up
            root.Controls.Add(Row(new Label { Text = "Data folder:", AutoSize = true, MinimumSize = new Size(80, 0), Anchor = AnchorStyles.Left }, dataBox, dataButton, dataNote));
            targetRow = Row(new Label { Text = "Target mod:", AutoSize = true, MinimumSize = new Size(80, 0), Anchor = AnchorStyles.Left }, targetBox, browseButton);
            root.Controls.Add(targetRow);
            root.Controls.Add(cbBaseHolsters);
            root.Controls.Add(cbLongMeleeHolsters);
            multiplierRow = Row(multiplierLabel, multiplierBox);
            root.Controls.Add(multiplierRow);
            root.Controls.Add(Row(new Label { Text = "Output file:", AutoSize = true, Anchor = AnchorStyles.Left }, outputName));
            root.Controls.Add(Row(createButton, statusLabel));
            root.Controls.Add(logBox);
            for (int i = 0; i < root.Controls.Count - 1; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(root);
            Controls.Add(page);

            LoadDataFolder();

            targetBox.TextChanged += (_, _) => { statusLabel.Text = ""; RefreshView(); };
            targetBox.SelectedIndexChanged += (_, _) => { statusLabel.Text = ""; RefreshView(); };
            cbBaseHolsters.CheckedChanged += (_, _) => statusLabel.Text = "";
            cbLongMeleeHolsters.CheckedChanged += (_, _) => statusLabel.Text = "";
            multiplierBox.ValueChanged += (_, _) => statusLabel.Text = "";
            browseButton.Click += (_, _) => BrowseForTarget();
            dataButton.Click += (_, _) => ChangeDataFolder();
            createButton.Click += async (_, _) => await CreatePatch();
            ClientSizeChanged += (_, _) => FitRows();
            WheelScrollsWindow(targetBox);
            WheelScrollsWindow(multiplierBox);

            Console.SetOut(logWriter);
            logTimer.Tick += (_, _) => FlushLog();
            logTimer.Start();

            RefreshView();
            ResumeLayout(false);
            PerformLayout();
            FitRows(); // once more: ResumeLayout scaled the size FitRows had set along with everything else
        }

        // Never open bigger than the screen's free area (taskbar excluded), e.g. on a laptop at 150%
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var area = Screen.FromControl(this).WorkingArea;
            if (Width > area.Width || Height > area.Height)
            {
                MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                CenterToScreen();
            }
        }

        // The rows fill the window. On a small laptop screen they need more height than there is: then the window scrolls, and Create
        // patch stays in reach.
        void FitRows()
        {
            if (ClientSize.Height == 0) return; // minimized
            int needed = root.GetPreferredSize(new Size(ClientSize.Width, 0)).Height;
            root.Size = needed <= ClientSize.Height ? ClientSize : new Size(ClientSize.Width - SystemInformation.VerticalScrollBarWidth, needed);
        }

        // While the window scrolls, the mouse wheel must not change the mod or the multiplier it passes over
        void WheelScrollsWindow(Control box) => box.MouseWheel += (_, e) =>
        {
            if (!page.VerticalScroll.Visible || targetBox.DroppedDown) return;
            ((HandledMouseEventArgs)e).Handled = true;
            page.AutoScrollPosition = new Point(0, -page.AutoScrollPosition.Y - e.Delta);
        };

        CheckBox Option(string text)
        {
            var cb = new CheckBox { Text = text, AutoSize = true, AutoCheck = false, Margin = new Padding(3, 2, 3, 2) };
            cb.Click += (_, _) => Toggle(cb);
            return cb;
        }

        static GroupBox Group(string title, string? note, params CheckBox[] boxes)
        {
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill };
            if (note != null) flow.Controls.Add(new Label { Text = note, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 0, 3, 4) });
            flow.Controls.AddRange(boxes);
            var group = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 4), Margin = new Padding(3, 3, 3, 6) };
            group.Controls.Add(flow);
            return group;
        }

        static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
            row.Controls.AddRange(controls);
            return row;
        }

        // The console menu's Spacebar rules (Program.Main): one per group, clicking a ticked box clears it,
        // TGO clears MWH and DSM, MWH clears TGO, DSM clears TGO but keeps MWH, a utility clears everything else,
        // and any other option clears a ticked utility.
        void Toggle(CheckBox cb)
        {
            if (running) return;
            statusLabel.Text = ""; // the last run's result no longer matches what is ticked

            if (cb == cbSns || cb == cbSnsp || cb == cbMr)
            {
                ClearUtilities();
                int mappedBase = cb == cbSns ? 2 : cb == cbSnsp ? 3 : 1;
                baseLogicSelection = baseLogicSelection == mappedBase ? 0 : mappedBase;
            }
            else if (cb == cbMwh || cb == cbMwhPistols || cb == cbMwhMelee)
            {
                ClearUtilities();
                int mappedMwh = cb == cbMwh ? 1 : cb == cbMwhPistols ? 2 : 3;
                if (mwhSelection == mappedMwh)
                {
                    mwhSelection = 0;
                }
                else
                {
                    mwhSelection = mappedMwh;
                    isDstgoSelected = false;
                }
            }
            else if (cb == cbDstgo)
            {
                ClearUtilities();
                isDstgoSelected = !isDstgoSelected;
                if (isDstgoSelected)
                {
                    mwhSelection = 0;
                    isDsmSelected = false;
                }
            }
            else if (cb == cbDsm)
            {
                ClearUtilities();
                isDsmSelected = !isDsmSelected;
                if (isDsmSelected) isDstgoSelected = false;
            }
            else if (cb == cbDeclutter || cb == cbOmodMerger)
            {
                bool on = !cb.Checked;
                ClearUtilities();
                if (on)
                {
                    baseLogicSelection = 0;
                    mwhSelection = 0;
                    isDstgoSelected = false;
                    isDsmSelected = false;
                    isUIDeclutterSelected = cb == cbDeclutter;
                    isOmodMergerSelected = cb == cbOmodMerger;
                }
            }
            RefreshView();
        }

        void ClearUtilities()
        {
            isUIDeclutterSelected = false;
            isOmodMergerSelected = false;
        }

        PatchChoices CurrentChoices()
        {
            var c = new PatchChoices
            {
                BaseLogic = baseLogicSelection,
                Dstgo = isDstgoSelected,
                Dsm = isDsmSelected,
                Mwh = mwhSelection,
                OmodMerger = isOmodMergerSelected,
                DataDirectory = dataDirectory,
                MythicMultiplier = (float)multiplierBox.Value,
                TgoBaseHolsters = isDstgoSelected && cbBaseHolsters.Checked
            };
            c.LongMeleeHolsters = c.MeleeHolstersInPlay && cbLongMeleeHolsters.Checked;

            if (c.IsPureOmodMerger)
            {
                c.TargetInput = "patch.esm";
                c.TargetPath = Path.Combine(dataDirectory, c.TargetInput);
                return c;
            }

            string text = targetBox.Text.Trim().Trim('"');
            if (text.Contains('\\') || text.Contains('/'))
            {
                c.TargetPath = text; // picked with Browse: the patch goes next to it, as with the console's full-path answer
                c.TargetInput = Path.GetFileName(text);
            }
            else
            {
                c.TargetInput = text;
                c.TargetPath = text.Length > 0 ? Path.Combine(dataDirectory, text) : "";
            }
            return c;
        }

        void RefreshView()
        {
            if (refreshing) return;
            refreshing = true;
            try
            {
                cbSns.Checked = baseLogicSelection == 2;
                cbSnsp.Checked = baseLogicSelection == 3;
                cbMr.Checked = baseLogicSelection == 1;
                cbMwh.Checked = mwhSelection == 1;
                cbMwhPistols.Checked = mwhSelection == 2;
                cbMwhMelee.Checked = mwhSelection == 3;
                cbDstgo.Checked = isDstgoSelected;
                cbDsm.Checked = isDsmSelected;
                cbDeclutter.Checked = isUIDeclutterSelected;
                cbOmodMerger.Checked = isOmodMergerSelected;

                var c = CurrentChoices();
                bool needsTarget = !isUIDeclutterSelected && !c.IsPureOmodMerger;
                targetRow.Visible = needsTarget;
                targetRow.Enabled = !running;
                cbBaseHolsters.Visible = isDstgoSelected && !isUIDeclutterSelected;
                cbLongMeleeHolsters.Visible = c.MeleeHolstersInPlay && !isUIDeclutterSelected;
                multiplierRow.Visible = (isDstgoSelected || c.EnableDSM) && !isUIDeclutterSelected;
                multiplierLabel.Text = c.EnableDSM
                    ? "Global multiplier for weapon quality damage, Standard to Relic (Default: 1.0):"
                    : "Global multiplier for weapon quality damage, Standard to Mythic (Default: 1.0):";

                bool ready;
                if (isUIDeclutterSelected)
                {
                    outputName.Text = "dstgo_ui_declutter.esm";
                    ready = true;
                }
                else if (c.NothingSelected)
                {
                    outputName.Text = "(choose an option)";
                    ready = false;
                }
                else if (needsTarget && c.TargetInput.Length == 0)
                {
                    outputName.Text = "(choose a target mod)";
                    ready = false;
                }
                else
                {
                    string path = PatchRun.GetOutputPath(c);
                    string folder = Path.GetDirectoryName(path) ?? "";
                    outputName.Text = string.Equals(folder.TrimEnd('\\'), dataDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                        ? PatchRun.GetOutputName(c)
                        : path;
                    ready = true;
                }
                createButton.Enabled = ready && !running && dataDirectory.Length > 0;
                createButton.BackColor = createButton.Enabled ? Color.FromArgb(0, 103, 192) : Color.FromArgb(160, 175, 190);
                foreach (var cb in new[] { cbSns, cbSnsp, cbMr, cbMwh, cbMwhPistols, cbMwhMelee, cbDstgo, cbDsm, cbDeclutter, cbOmodMerger, cbBaseHolsters, cbLongMeleeHolsters })
                    cb.Enabled = !running;
                multiplierBox.Enabled = !running;
                dataButton.Enabled = !running;
                FitRows();
            }
            finally { refreshing = false; }
        }

        // Shows the Data folder in use and lists its plugins: at the start, and again after Change...
        void LoadDataFolder()
        {
            string target = targetBox.Text;
            targetBox.Items.Clear();
            dataDirectory = DataFolder.Find();
            dataBox.Text = dataDirectory.Length > 0 ? dataDirectory : DataFolder.Named;
            dataNote.Text = DataFolder.Note;
            string problem = DataFolder.Named.Length > 0 ? "There is no Starfield.esm in that folder. Use Change... to pick another." : "Couldn't find Starfield's Data folder. Use Change... to pick it.";
            if (dataDirectory.Length > 0)
            {
                try
                {
                    targetBox.Items.AddRange(Directory.GetFiles(dataDirectory, "*.esm").Select(Path.GetFileName).OfType<string>()
                        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray());
                }
                catch (Exception ex) // no right to list it, or a drive that went away
                {
                    dataDirectory = "";
                    problem = "Couldn't read the Data folder: " + ex.Message;
                }
            }
            if (dataDirectory.Length == 0)
            {
                statusLabel.Text = problem;
                statusLabel.ForeColor = Color.Firebrick;
            }
            targetBox.Text = target;
        }

        // For a copy of the game that isn't the installed one. The choice lasts until the window closes; --data does the same from the start.
        void ChangeDataFolder()
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose Starfield's folder or its Data folder", UseDescriptionForTitle = true, ShowNewFolderButton = false, InitialDirectory = dataDirectory };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (DataFolder.Check(dialog.SelectedPath).Length == 0)
            {
                MessageBox.Show(this, $"There is no Starfield.esm in\n{dialog.SelectedPath}\n\nChoose Starfield's folder or its Data folder.", "Not Starfield's Data folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DataFolder.Named = dialog.SelectedPath;
            statusLabel.Text = "";
            LoadDataFolder();
            RefreshView();
        }

        void BrowseForTarget()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Choose the mod to patch",
                Filter = "Starfield plugins (*.esm)|*.esm|All files (*.*)|*.*",
                InitialDirectory = dataDirectory
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            string folder = Path.GetDirectoryName(dialog.FileName) ?? "";
            bool inData = string.Equals(folder.TrimEnd('\\'), dataDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            targetBox.Text = inData ? Path.GetFileName(dialog.FileName) : dialog.FileName;
        }

        async Task CreatePatch()
        {
            if (running) return;
            var c = CurrentChoices();
            bool declutter = isUIDeclutterSelected;

            if (!declutter && !c.IsPureOmodMerger && !File.Exists(c.TargetPath))
            {
                string what = DataFolder.Same(Path.GetDirectoryName(c.TargetPath), dataDirectory) ? $"'{c.TargetInput}' in the Data folder" : $"'{c.TargetPath}'";
                string mo2 = DataFolder.StartedByMo2 ? "\n\nIn Mod Organizer 2, make sure the mod is enabled in the left list, then start the patcher again."
                    : "\n\nIf you use Mod Organizer 2, start the patcher from MO2: it shows your mods only to programs it starts.";
                MessageBox.Show(this, $"Could not find {what}.\nUse Browse to pick the file.{mo2}", "Target mod not found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!declutter && File.Exists(PatchRun.GetOutputPath(c)))
            {
                var answer = MessageBox.Show(this, $"The patch file '{PatchRun.GetOutputName(c)}' already exists.\nDo you want to overwrite it?", "Patch already exists", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes)
                {
                    statusLabel.Text = "Patch cancelled.";
                    statusLabel.ForeColor = SystemColors.ControlText;
                    return;
                }
            }

            running = true;
            logBox.Clear();
            statusLabel.Text = "Working... (loading the load order can take a moment)";
            statusLabel.ForeColor = SystemColors.ControlText;
            RefreshView();
            UseWaitCursor = true;

            PatchRunResult result;
            try
            {
                result = await Task.Run(() =>
                {
                    try
                    {
                        if (declutter) return UIDeclutterPatcher.RunPatcher();
                        return PatchRun.Execute(c, _ => true); // already asked above
                    }
                    catch (Exception ex)
                    {
                        Program.DumpError(ex);
                        return PatchRunResult.Error;
                    }
                });
            }
            finally
            {
                running = false;
                UseWaitCursor = false;
                FlushLog();
            }

            (statusLabel.Text, statusLabel.ForeColor) = result switch
            {
                PatchRunResult.Success when declutter => ($"Created {UIDeclutterPatcher.PatchName}", Color.ForestGreen),
                PatchRunResult.Success => ($"Created {PatchRun.GetOutputName(c)}", Color.ForestGreen),
                PatchRunResult.NoRecords => ("Nothing to patch: no records were changed, so no file was written.", Color.DarkOrange),
                PatchRunResult.DsmMissing => ($"{Patchers.DsmPatchGenerator.DsmFileName} is not in the Data folder. Install DarkStar Manufacturing 3.0 first.", Color.Firebrick),
                PatchRunResult.DarkStarMissing => ("darkstar.esm is not in the Data folder. Install DarkStar - Total Gameplay Overhaul 2.1 first.", Color.Firebrick),
                PatchRunResult.UnsupportedVersion => ("This DarkStar version isn't supported yet. No patch was written. The details are in the log.", Color.Firebrick),
                PatchRunResult.FileLocked => ("The old patch file is locked. Close SF1Edit/xEdit or Vortex, then try again.", Color.Firebrick),
                PatchRunResult.Cancelled => ("Patch cancelled.", SystemColors.ControlText),
                _ => ("Something went wrong. The details are in the log.", Color.Firebrick)
            };
            RefreshView();
        }

        void FlushLog()
        {
            string text = logWriter.TakePending();
            if (text.Length == 0) return;
            logBox.AppendText(text.Replace("\r", "").Replace("\n", "\r\n"));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running && MessageBox.Show(this, "A patch is still being made. Close anyway?", "All-in-One Patcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            logTimer.Stop();
            base.OnFormClosed(e);
            if (running) Environment.Exit(0); // don't wait for a half-made patch
        }

        // Console.SetOut target: collects the patchers' text from the worker thread; the timer moves it into the log box.
        sealed class LogBoxWriter : TextWriter
        {
            readonly StringBuilder pending = new();
            public override Encoding Encoding => Encoding.UTF8;
            public override void Write(char value) { lock (pending) pending.Append(value); }
            public override void Write(string? value) { if (value != null) lock (pending) pending.Append(value); }
            public override void Write(char[] buffer, int index, int count) { lock (pending) pending.Append(buffer, index, count); }
            public string TakePending()
            {
                lock (pending)
                {
                    string s = pending.ToString();
                    pending.Clear();
                    return s;
                }
            }
        }
    }
}
