using System.Diagnostics;
using StancesPatcher.Core;

namespace StancesPatcher.App;

/// <summary>Pick a moveset, tick submods, choose stances, priorities and names, write the patch mod.</summary>
sealed class MainForm : Form
{
    readonly Settings settings = Settings.Load();
    Mo2Instance? instance;
    List<(ModScan Scan, bool Enabled)> scans = [];
    List<PriorityUse> allPriorities = [];
    List<string> enabledMods = [];
    /// <summary>Every mod of the scanned profile; the disabled ones are scanned only while "Show disabled mods" is ticked.</summary>
    List<(string Name, bool Enabled)> profileMods = [];
    bool disabledScanned;
    bool scanning;
    Providers? providers;
    ModScan? current;
    bool currentEnabled;
    readonly List<Row> rows = [];
    readonly Dictionary<string, int> manual = [];
    readonly Dictionary<string, string> manualNames = [];
    bool updating;
    bool fillingProfiles;
    /// <summary>Set after the first scan; from then on choosing another instance or profile rescans.</summary>
    bool started;

    // --- controls ---------------------------------------------------------------------------
    readonly ComboBox instances = new() { Width = 460, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox profile = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly CheckBox showDisabled = new() { Text = "Show disabled mods", AutoSize = true, Anchor = AnchorStyles.Left };
    readonly TextBox filter = new() { Dock = DockStyle.Top, PlaceholderText = "Filter mods…" };
    readonly ListView modList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
    };
    readonly CheckBox high = new() { Text = "High", AutoSize = true }, mid = new() { Text = "Mid", AutoSize = true }, low = new() { Text = "Low", AutoSize = true };
    readonly RadioButton keep = new() { Text = "Keep", AutoSize = true }, offset = new() { Text = "Offset", AutoSize = true },
                         band = new() { Text = "Band from", AutoSize = true, Checked = true };
    readonly NumericUpDown priorityValue = new() { Minimum = int.MinValue, Maximum = int.MaxValue, Width = 110, ThousandsSeparator = true, Value = PatchOptions.DefaultBandBase };
    readonly RadioButton darUpgrade = new() { Text = "Upgrade to OAR", AutoSize = true, Checked = true }, darKeep = new() { Text = "Keep as DAR", AutoSize = true };
    readonly CheckBox replaceExisting = new() { Text = "Replace existing Stances conditions", AutoSize = true, Checked = true };
    readonly CheckBox readableNames = new() { Text = "Readable names for numbered sections", AutoSize = true, Checked = true };
    readonly TextBox outName = new() { Width = 380 };
    readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };

    sealed class Row
    {
        public required string Key { get; init; }
        public required string RelativeDir { get; init; }
        public OarSubmod? Oar { get; init; }
        public DarFolder? Dar { get; init; }
        public bool Selected { get; set; } = true;
    }

    public MainForm()
    {
        Text = $"Stances OAR Patcher {Writer.ToolVersion}";
        Icon = Environment.ProcessPath is { } exe ? Icon.ExtractAssociatedIcon(exe) : null;   // the exe's own icon (ApplicationIcon)
        Width = 1400; Height = 880;
        StartPosition = FormStartPosition.CenterScreen;

        var chooseFolder = new Button { Text = "Choose folder…", AutoSize = true };
        var scan = new Button { Text = "Scan", AutoSize = true };
        var top = Flow(Caption("MO2 instance:"), instances, chooseFolder, Caption("Profile:"), profile, showDisabled, scan);

        modList.Columns.Add("Mod", 280);
        modList.Columns.Add("OAR", 45, HorizontalAlignment.Right);
        modList.Columns.Add("DAR", 45, HorizontalAlignment.Right);
        modList.Columns.Add("Stance", 50, HorizontalAlignment.Right);
        modList.Columns.Add("On", 35);
        modList.ContextMenuStrip = RightClickMenu(("Open mod folder in Explorer", () =>
        {
            if (modList.SelectedItems.Count > 0) OpenFolder(((ModScan)modList.SelectedItems[0].Tag!).Root);
        }));
        var left = new Panel { Dock = DockStyle.Fill };
        left.Controls.Add(modList);
        left.Controls.Add(filter);

        BuildGrid();
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        split.Panel1.Controls.Add(left);
        // Submod buttons sit right above the submod list, so it's clear what they act on.
        var selectAll = new Button { Text = "Select all", AutoSize = true };
        var selectNone = new Button { Text = "Select none", AutoSize = true };
        var resetEdits = new Button { Text = "Reset priority/name edits", AutoSize = true };
        var submodBar = Flow(Caption("Submods:"), selectAll, selectNone, resetEdits);
        submodBar.Dock = DockStyle.Top;
        split.Panel2.Controls.Add(grid);
        split.Panel2.Controls.Add(submodBar);
        var write = new Button
        {
            Text = "Write patch", Width = 220, Height = 52, Font = new Font(Font.FontFamily, 13f, FontStyle.Bold),
            Margin = new Padding(12, 6, 6, 6),
        };
        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        options.Controls.AddRange([
            Group("Stance(s) - any of", high, mid, low),
            Group("Priority", keep, offset, band, priorityValue),
            Group("DAR folders", darUpgrade, darKeep),
            Group("Options", replaceExisting, readableNames),
            Group("Output mod (new folder in the mods folder)", outName),
            write,
        ]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(split, 0, 1);
        layout.Controls.Add(options, 0, 2);
        layout.Controls.Add(log, 0, 3);
        Controls.Add(layout);

        ApplySettings();
        chooseFolder.Click += (_, _) => ChooseFolder();
        instances.SelectedIndexChanged += (_, _) => InstanceChanged();
        profile.SelectedIndexChanged += async (_, _) =>
        {
            if (fillingProfiles || profile.SelectedItem is not string p) return;
            settings.Profile = p;
            settings.Save();
            await ScanAsync();
        };
        scan.Click += async (_, _) => await ScanAsync();
        showDisabled.CheckedChanged += async (_, _) =>
        {
            settings.ShowDisabled = showDisabled.Checked;
            settings.Save();
            FillModList();
            if (showDisabled.Checked) await ScanDisabledAsync();
        };
        filter.TextChanged += (_, _) => FillModList();
        modList.SelectedIndexChanged += (_, _) => SelectMod();
        foreach (var c in new Control[] { high, mid, low, keep, offset, band, priorityValue, darUpgrade, darKeep, replaceExisting, readableNames })
            switch (c)
            {
                case CheckBox cb: cb.CheckedChanged += (_, _) => OptionsChanged(c); break;
                case RadioButton rb: rb.CheckedChanged += (_, _) => { if (rb.Checked) OptionsChanged(c); }; break;
                case NumericUpDown n: n.ValueChanged += (_, _) => PriorityValueChanged(); break;
            }
        selectAll.Click += (_, _) => SetAll(true);
        selectNone.Click += (_, _) => SetAll(false);
        resetEdits.Click += (_, _) => { manual.Clear(); manualNames.Clear(); Recompute(); };
        write.Click += (_, _) => WritePatch();
        // The splitter position only sticks once the window has its size.
        Shown += async (_, _) =>
        {
            split.SplitterDistance = Math.Clamp(settings.SplitterDistance, 200, Math.Max(200, split.Width - 300));
            if (FindInstance()) await ScanAsync();
            started = true;
        };
        FormClosing += (_, _) =>
        {
            settings.Maximized = WindowState == FormWindowState.Maximized;
            if (WindowState == FormWindowState.Normal) (settings.WindowWidth, settings.WindowHeight) = (Width, Height);
            settings.SplitterDistance = split.SplitterDistance;
            settings.Save();
        };
    }

    /// <summary>Puts last run's choices into the controls (before their change events are wired).</summary>
    void ApplySettings()
    {
        Width = Math.Max(900, settings.WindowWidth);
        Height = Math.Max(600, settings.WindowHeight);
        if (settings.Maximized) WindowState = FormWindowState.Maximized;
        showDisabled.Checked = settings.ShowDisabled;
        high.Checked = settings.Stances.Contains(nameof(Stance.High));
        mid.Checked = settings.Stances.Contains(nameof(Stance.Mid));
        low.Checked = settings.Stances.Contains(nameof(Stance.Low));
        keep.Checked = settings.PriorityMode == nameof(PriorityMode.Keep);
        offset.Checked = settings.PriorityMode == nameof(PriorityMode.Offset);
        band.Checked = !keep.Checked && !offset.Checked;
        priorityValue.Enabled = !keep.Checked;
        priorityValue.Value = offset.Checked ? settings.OffsetValue : settings.BandBase;
        darKeep.Checked = settings.DarMode == nameof(DarMode.KeepDar);
        darUpgrade.Checked = !darKeep.Checked;
        replaceExisting.Checked = settings.ReplaceExisting;
        readableNames.Checked = settings.ReadableNames;
    }

    /// <summary>Stores the option controls in the settings file.</summary>
    void SaveOptions()
    {
        settings.Stances = SelectedStances().Select(s => s.ToString()).ToList();
        settings.PriorityMode = keep.Checked ? nameof(PriorityMode.Keep) : offset.Checked ? nameof(PriorityMode.Offset) : nameof(PriorityMode.Band);
        settings.DarMode = darKeep.Checked ? nameof(DarMode.KeepDar) : nameof(DarMode.Upgrade);
        settings.ReplaceExisting = replaceExisting.Checked;
        settings.ReadableNames = readableNames.Checked;
        settings.Save();
    }

    void PriorityValueChanged()
    {
        if (updating) return;
        if (offset.Checked) settings.OffsetValue = (int)priorityValue.Value;
        else if (band.Checked) settings.BandBase = (int)priorityValue.Value;
        settings.Save();
        Recompute();
    }

    // --- layout helpers ---------------------------------------------------------------------

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    static FlowLayoutPanel Flow(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        p.Controls.AddRange(controls);
        return p;
    }

    static GroupBox Group(string title, params Control[] controls)
    {
        var g = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 4, 6, 4) };
        g.Controls.Add(Flow(controls));
        return g;
    }

    static ContextMenuStrip RightClickMenu(params (string Text, Action Action)[] items)
    {
        var menu = new ContextMenuStrip();
        foreach (var (text, action) in items) menu.Items.Add(text, null, (_, _) => action());
        return menu;
    }

    static void OpenFolder(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    void BuildGrid()
    {
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "sel", HeaderText = "Patch", Width = 50 });
        foreach (var (name, header, width) in new[] {
            ("kind", "Type", 45), ("view", "View", 40), ("name", "Submod", 250), ("anims", "Anims", 50),
            ("now", "Stance now", 75), ("orig", "Priority", 95), ("new", "New priority", 105), ("oarname", "Name in OAR", 200), ("notes", "Notes", 400) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = name is not ("new" or "oarname") });
        grid.Columns["orig"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["new"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["notes"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += GridValueChanged;
        // Right-click selects the row under the mouse, then shows the menu.
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0)
                grid.CurrentCell = grid.Rows[e.RowIndex].Cells[Math.Max(e.ColumnIndex, 0)];
        };
        grid.ContextMenuStrip = RightClickMenu(("Open submod folder in Explorer", () =>
        {
            if (grid.CurrentRow?.Tag is Row r && current is not null)
                OpenFolder(Path.Combine(current.Root, r.RelativeDir.Replace('/', Path.DirectorySeparatorChar)));
        }));
    }

    // --- MO2 instance and scanning ------------------------------------------------------------

    /// <summary>
    /// The last used folder if it still exists, else MO2's own settings (global instances, or the portable MO2 the tool
    /// sits in). Several candidates or none: the user is told to choose.
    /// </summary>
    bool FindInstance()
    {
        var detected = Mo2.Detect(AppContext.BaseDirectory);
        instances.Items.Clear();
        foreach (var i in detected) instances.Items.Add(i);
        if (settings.ModsDir.Length > 0 && Mo2.FromFolder(settings.ModsDir) is { } saved)
        {
            var match = detected.FirstOrDefault(i => SamePath(i.ModsDir, saved.ModsDir));
            if (match is null) instances.Items.Add(match = saved);
            instances.SelectedItem = match;
            return true;
        }
        if (detected.Count == 1)
        {
            instances.SelectedItem = detected[0];
            Log($"Using the MO2 instance found in MO2's settings: {detected[0]}");
            return true;
        }
        var message = detected.Count == 0
            ? "No Mod Organizer 2 installation was found.\n\nClick \"Choose folder…\" and pick your MO2 mods folder (the folder that holds all mod folders)."
            : "Several MO2 instances were found. Choose yours in the \"MO2 instance\" list (or use \"Choose folder…\").";
        Log(message.Replace("\n\n", " "));
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    void ChooseFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "MO2 mods folder (the folder with all mod folders) or the MO2 base folder" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (Mo2.FromFolder(dlg.SelectedPath) is not { } chosen)
        {
            MessageBox.Show(this, "That doesn't look like an MO2 folder: no \"profiles\" folder was found next to it.\n\n" +
                                  "Choose MO2's mods folder or the MO2 base folder that holds mods and profiles.", Text,
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var existing = instances.Items.Cast<Mo2Instance>().FirstOrDefault(i => SamePath(i.ModsDir, chosen.ModsDir));
        if (existing is null) instances.Items.Add(existing = chosen);
        instances.SelectedItem = existing;
    }

    /// <summary>Fills the profile list (last used profile preselected); after startup a new choice rescans at once.</summary>
    async void InstanceChanged()
    {
        instance = instances.SelectedItem as Mo2Instance;
        fillingProfiles = true;
        profile.Items.Clear();
        if (instance is not null)
        {
            foreach (var p in Mo2.Profiles(instance)) profile.Items.Add(p);
            profile.SelectedItem = profile.Items.Contains(settings.Profile) ? settings.Profile : profile.Items.Cast<object>().FirstOrDefault();
            if (profile.Items.Count == 0) Log($"No profiles with a modlist.txt in {instance.ProfilesDir}.");
        }
        fillingProfiles = false;
        if (started && instance is not null && profile.SelectedItem is not null) await ScanAsync();
    }

    async Task ScanAsync()
    {
        if (instance is null || profile.SelectedItem is null)
        {
            MessageBox.Show(this, "Choose the MO2 instance (or folder) and a profile first.", Text);
            return;
        }
        settings.ModsDir = instance.ModsDir;
        settings.Profile = (string)profile.SelectedItem;
        settings.Save();
        if (scanning) return;
        scanning = true;
        UseWaitCursor = true;
        var inst = instance;
        var profileDir = Path.Combine(inst.ProfilesDir, settings.Profile);
        var withDisabled = showDisabled.Checked;
        Log(withDisabled ? "Scanning all mods of the profile…" : "Scanning the enabled mods of the profile…");
        try
        {
            scans = [];
            disabledScanned = false;
            profileMods = ModList.All(profileDir);
            enabledMods = profileMods.Where(m => m.Enabled).Select(m => m.Name).ToList();
            var found = await ScanModsAsync(inst, profileMods.Where(m => m.Enabled || withDisabled).ToList());
            scans = found;
            disabledScanned = withDisabled;
            allPriorities = scans.Where(s => s.Enabled).SelectMany(s =>
                s.Scan.Submods.Where(x => !x.Disabled).Select(x => new PriorityUse(x.Project, x.Priority, x.Key))
                 .Concat(s.Scan.DarFolders.Select(d => new PriorityUse(d.Project, d.Priority, d.Key)))).ToList();
            LogScanResult(found);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Scan failed: {e.Message}");
        }
        finally { scanning = false; UseWaitCursor = false; }
        FillModList();
        if (showDisabled.Checked && !disabledScanned) await ScanDisabledAsync();   // ticked during the scan
    }

    /// <summary>
    /// Ticking "Show disabled mods" after a scan without them scans only the disabled mods and adds them to the list.
    /// They don't change anything else: priorities and providers come from the enabled mods only.
    /// </summary>
    async Task ScanDisabledAsync()
    {
        if (scanning || disabledScanned || instance is null || profileMods.Count == 0) return;
        scanning = true;
        UseWaitCursor = true;
        Log("Scanning the disabled mods of the profile…");
        try
        {
            var found = await ScanModsAsync(instance, profileMods.Where(m => !m.Enabled).ToList());
            scans.AddRange(found);
            disabledScanned = true;
            LogScanResult(found);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Scan failed: {e.Message}");
        }
        finally { scanning = false; UseWaitCursor = false; }
        FillModList();
    }

    async Task<List<(ModScan Scan, bool Enabled)>> ScanModsAsync(Mo2Instance inst, List<(string Name, bool Enabled)> mods)
    {
        var title = Text;
        IProgress<int> progress = new Progress<int>(n => { if (scanning) Text = $"{title} - scanning {n}/{mods.Count}"; });
        var done = 0;
        try
        {
            return await Task.Run(() => mods
                .Where(m => Directory.Exists(Path.Combine(inst.ModsDir, m.Name)))
                .Select(m =>
                {
                    var scan = Scanner.ScanMod(Path.Combine(inst.ModsDir, m.Name), m.Name);
                    if (++done % 25 == 0) progress.Report(done);
                    return (Scan: scan, m.Enabled);
                })
                .Where(x => x.Scan.HasAnimations)
                .ToList());
        }
        finally { Text = title; }
    }

    void LogScanResult(List<(ModScan Scan, bool Enabled)> found)
    {
        Log(disabledScanned
            ? $"Profile '{settings.Profile}': {scans.Count(s => s.Enabled)} enabled and {scans.Count(s => !s.Enabled)} disabled mods with OAR/DAR animations."
            : $"Profile '{settings.Profile}': {scans.Count(s => s.Enabled)} enabled mods with OAR/DAR animations (disabled mods not scanned).");
        foreach (var e in found.SelectMany(s => s.Scan.Errors).Take(20)) Log($"  read error: {e}");
    }

    void FillModList()
    {
        modList.BeginUpdate();
        modList.Items.Clear();
        foreach (var (s, enabled) in scans.Where(x => (x.Enabled || showDisabled.Checked)
                                                      && (filter.Text.Length == 0 || x.Scan.ModName.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)))
                                          .OrderBy(x => x.Scan.ModName, StringComparer.OrdinalIgnoreCase))
        {
            var gated = s.Submods.Count(x => x.StancePerks.Count > 0);
            modList.Items.Add(new ListViewItem([s.ModName, s.Submods.Count.ToString(), s.DarFolders.Count.ToString(),
                                                gated > 0 ? gated.ToString() : "", enabled ? "yes" : "off"])
            {
                Tag = s, ForeColor = enabled ? SystemColors.WindowText : SystemColors.GrayText,
            });
        }
        modList.EndUpdate();
    }

    void SelectMod()
    {
        if (modList.SelectedItems.Count == 0 || instance is null) return;
        current = (ModScan)modList.SelectedItems[0].Tag!;
        currentEnabled = enabledMods.Contains(current.ModName);
        providers = new Providers(instance.ModsDir, enabledMods, current.ModName, instance.OverwriteDir);
        manual.Clear();
        manualNames.Clear();
        rows.Clear();
        rows.AddRange(current.Submods.OrderBy(s => s.Project).ThenBy(s => s.Pack).ThenByDescending(s => s.Priority)
                             .Select(s => new Row { Key = s.Key, RelativeDir = s.RelativeDir, Oar = s }));
        rows.AddRange(current.DarFolders.OrderBy(d => d.Project).ThenByDescending(d => d.Priority)
                             .Select(d => new Row { Key = d.Key, RelativeDir = d.RelativeDir, Dar = d }));
        outName.Text = DefaultOutName();
        FillGrid();
        Recompute();
        if (!currentEnabled) Log($"'{current.ModName}' is disabled in this profile; the patch only works once both are enabled.");
    }

    // --- grid / plan ------------------------------------------------------------------------

    void FillGrid()
    {
        updating = true;
        grid.Rows.Clear();
        foreach (var r in rows)
        {
            var i = grid.Rows.Add();
            var cells = grid.Rows[i].Cells;
            grid.Rows[i].Tag = r;
            cells["sel"].Value = r.Selected;
            if (r.Oar is { } s)
            {
                cells["kind"].Value = "OAR";
                cells["view"].Value = ViewOf(s.Project);
                cells["name"].Value = $"{s.Pack} / {s.Name}{(s.Disabled ? " (disabled)" : "")}";
                cells["anims"].Value = s.AnimationCount;
                cells["now"].Value = s.StancePerks.Count > 0 ? string.Join("/", s.StancePerks) : "";
                cells["orig"].Value = s.Priority.ToString("N0");
            }
            else if (r.Dar is { } d)
            {
                cells["kind"].Value = "DAR";
                cells["view"].Value = ViewOf(d.Project);
                cells["name"].Value = d.IsActorBase ? $"{d.ActorPlugin} / {d.Name}" : $"_CustomConditions / {d.Name}";
                cells["anims"].Value = d.AnimationCount;
                cells["orig"].Value = d.Priority.ToString("N0");
            }
        }
        updating = false;
    }

    static string ViewOf(string project) => project.Contains("_1stperson") ? "1st" : project == "character" ? "3rd" : project;

    List<Stance> SelectedStances() =>
        new[] { (high, Stance.High), (mid, Stance.Mid), (low, Stance.Low) }.Where(x => x.Item1.Checked).Select(x => x.Item2).ToList();

    PatchOptions Options(List<Stance> stances) => new()
    {
        Stances = stances,
        Mode = keep.Checked ? PriorityMode.Keep : offset.Checked ? PriorityMode.Offset : PriorityMode.Band,
        Offset = (int)priorityValue.Value,
        BandBase = (int)priorityValue.Value,
        Manual = new Dictionary<string, int>(manual),
        ManualNames = new Dictionary<string, string>(manualNames),
        ReadableNames = readableNames.Checked,
        ReplaceExistingStanceConditions = replaceExisting.Checked,
        Dar = darUpgrade.Checked ? DarMode.Upgrade : DarMode.KeepDar,
    };

    PatchPlan? BuildPlan(out string? problem)
    {
        problem = null;
        var stances = SelectedStances();
        if (current is null) { problem = "Choose a mod on the left."; return null; }
        if (stances.Count == 0) { problem = "Tick at least one stance."; return null; }
        var selected = rows.Where(r => r.Selected).ToList();
        if (selected.Count == 0) { problem = "Tick at least one submod."; return null; }
        var plan = Planner.Build(selected.Where(r => r.Oar is not null).Select(r => r.Oar!),
                                 selected.Where(r => r.Dar is not null).Select(r => r.Dar!),
                                 Options(stances), allPriorities);
        providers?.Annotate(plan, outName.Text.Trim());
        return plan;
    }

    void Recompute()
    {
        if (updating) return;
        var plan = BuildPlan(out var problem);
        var items = plan?.Items.ToDictionary(i => i.SourceKey) ?? [];
        updating = true;
        foreach (DataGridViewRow gr in grid.Rows)
        {
            var r = (Row)gr.Tag!;
            if (items.TryGetValue(r.Key, out var item))
            {
                gr.Cells["new"].Value = item.NewPriority.ToString("N0");
                gr.Cells["new"].ReadOnly = !item.PriorityEditable;
                gr.Cells["new"].Style.ForeColor = manual.ContainsKey(r.Key) ? Color.DarkBlue : SystemColors.ControlText;
                gr.Cells["oarname"].Value = item.DisplayName ?? "(priority number)";
                gr.Cells["oarname"].ReadOnly = !item.NameEditable;
                gr.Cells["oarname"].Style.ForeColor = manualNames.ContainsKey(r.Key) ? Color.DarkBlue : SystemColors.ControlText;
                gr.Cells["notes"].Value = string.Join("; ", item.Notes);
                gr.DefaultCellStyle.ForeColor = SystemColors.ControlText;
            }
            else
            {
                gr.Cells["new"].Value = "";
                gr.Cells["new"].ReadOnly = true;
                gr.Cells["oarname"].Value = "";
                gr.Cells["oarname"].ReadOnly = true;
                gr.Cells["notes"].Value = r.Selected ? "" : "not patched (plays in every stance)";
                gr.DefaultCellStyle.ForeColor = SystemColors.GrayText;
            }
        }
        updating = false;
        log.Clear();
        if (problem is not null) Log(problem);
        foreach (var w in plan?.Warnings ?? []) Log($"Warning: {w}");
    }

    void GridValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (updating || e.RowIndex < 0) return;
        var gr = grid.Rows[e.RowIndex];
        var r = (Row)gr.Tag!;
        var col = grid.Columns[e.ColumnIndex].Name;
        if (col == "sel")
            r.Selected = gr.Cells["sel"].Value is true;
        else if (col == "new")
        {
            var text = new string((gr.Cells["new"].Value as string ?? "").Where(ch => char.IsDigit(ch) || ch == '-').ToArray());
            if (int.TryParse(text, out var p)) manual[r.Key] = p;
            else if (text.Length == 0) manual.Remove(r.Key);
            else Log($"'{gr.Cells["new"].Value}' is not a whole number.");
        }
        else if (col == "oarname")
        {
            var text = (gr.Cells["oarname"].Value as string ?? "").Trim();
            if (text.Length == 0) manualNames.Remove(r.Key);
            else manualNames[r.Key] = text;
        }
        BeginInvoke(Recompute);
    }

    void SetAll(bool value)
    {
        foreach (var r in rows) r.Selected = value;
        FillGrid();
        Recompute();
    }

    void OptionsChanged(Control source)
    {
        if (source == keep || source == offset || source == band)
        {
            priorityValue.Enabled = !keep.Checked;
            updating = true;
            priorityValue.Value = offset.Checked ? settings.OffsetValue : settings.BandBase;
            updating = false;
        }
        if (source is CheckBox cb && (cb == high || cb == mid || cb == low) && current is not null)
            outName.Text = DefaultOutName();
        SaveOptions();
        Recompute();
    }

    string DefaultOutName()
    {
        var stances = SelectedStances();
        return current is null ? "" : $"Stances Patch - {current.ModName}{(stances.Count > 0 ? $" ({string.Join(", ", stances)})" : "")}";
    }

    // --- writing ----------------------------------------------------------------------------

    void WritePatch()
    {
        var plan = BuildPlan(out var problem);
        if (plan is null || instance is null) { MessageBox.Show(this, problem ?? "Choose the MO2 instance first.", Text); return; }
        var name = outName.Text.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show(this, "Enter a valid output mod name.", Text);
            return;
        }
        var outDir = Path.Combine(instance.ModsDir, name);
        var overwrite = false;
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
        {
            if (!File.Exists(Path.Combine(outDir, Writer.ManifestFile)))
            {
                MessageBox.Show(this, $"'{name}' already exists and isn't a Stances patch. Choose another name.", Text);
                return;
            }
            if (MessageBox.Show(this, $"'{name}' exists. Replace the files it wrote last time?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            overwrite = true;
        }
        try
        {
            Writer.Write(plan, current!.ModName, outDir, overwrite);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Writing failed: {e.Message}", Text);
            return;
        }
        Log($"Wrote {plan.Items.Count} submods to {outDir}");
        MessageBox.Show(this,
            $"Done: {plan.Items.Count} submods patched into the new mod\n\n{name}\n\n" +
            $"In MO2: refresh (F5), enable it, and keep it BELOW '{current.ModName}' in the left pane (higher priority), " +
            "so its files win. Disable or delete it to undo." +
            (currentEnabled ? "" : $"\n\n'{current.ModName}' is disabled in this profile: enable it too."), Text);
    }

    void Log(string line) => log.AppendText(line + Environment.NewLine);
}
