using StancesPatcher.Core;

namespace StancesPatcher.App;

/// <summary>Pick a moveset, tick submods, choose stances and priorities, write the patch mod.</summary>
sealed class MainForm : Form
{
    readonly Settings settings = Settings.Load();
    List<ModScan> scans = [];
    List<PriorityUse> allPriorities = [];
    List<string> enabledMods = [];
    Providers? providers;
    ModScan? current;
    readonly List<Row> rows = [];
    readonly Dictionary<string, int> manual = [];
    readonly Dictionary<string, string> manualNames = [];
    bool updating;

    // --- controls ---------------------------------------------------------------------------
    readonly TextBox modsDir = new() { Width = 420 };
    readonly ComboBox profile = new() { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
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
    readonly TextBox outName = new() { Width = 360 };
    readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };

    sealed class Row
    {
        public required string Key { get; init; }
        public OarSubmod? Oar { get; init; }
        public DarFolder? Dar { get; init; }
        public bool Selected { get; set; } = true;
    }

    public MainForm()
    {
        Text = $"Stances OAR Patcher {Writer.ToolVersion}";
        Width = 1400; Height = 860;
        StartPosition = FormStartPosition.CenterScreen;

        var browse = new Button { Text = "Browse…", AutoSize = true };
        var scan = new Button { Text = "Scan", AutoSize = true };
        var top = Flow(new Label { Text = "MO2 mods folder:", AutoSize = true, Anchor = AnchorStyles.Left }, modsDir, browse,
                       new Label { Text = "Profile:", AutoSize = true, Anchor = AnchorStyles.Left }, profile, scan);

        modList.Columns.Add("Mod", 290);
        modList.Columns.Add("OAR", 50, HorizontalAlignment.Right);
        modList.Columns.Add("DAR", 50, HorizontalAlignment.Right);
        modList.Columns.Add("Stance", 55, HorizontalAlignment.Right);
        var left = new Panel { Dock = DockStyle.Fill };
        left.Controls.Add(modList);
        left.Controls.Add(filter);

        BuildGrid();
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(grid);

        var selectAll = new Button { Text = "Select all", AutoSize = true };
        var selectNone = new Button { Text = "Select none", AutoSize = true };
        var resetPrio = new Button { Text = "Reset edits", AutoSize = true };
        var write = new Button { Text = "Write patch", AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        options.Controls.AddRange([
            Group("Stance(s) - any of", high, mid, low),
            Group("Priority", keep, offset, band, priorityValue),
            Group("DAR folders", darUpgrade, darKeep),
            Group("Options", replaceExisting, readableNames),
            Group("Output mod (in the mods folder)", outName),
            Group("", selectAll, selectNone, resetPrio, write),
        ]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(split, 0, 1);
        layout.Controls.Add(options, 0, 2);
        layout.Controls.Add(log, 0, 3);
        Controls.Add(layout);

        modsDir.Text = settings.ModsDir;
        browse.Click += (_, _) => Browse();
        modsDir.Leave += (_, _) => FillProfiles();
        scan.Click += async (_, _) => await ScanAsync();
        filter.TextChanged += (_, _) => FillModList();
        modList.SelectedIndexChanged += (_, _) => SelectMod();
        foreach (var c in new Control[] { high, mid, low, keep, offset, band, priorityValue, darUpgrade, darKeep, replaceExisting, readableNames })
            switch (c)
            {
                case CheckBox cb: cb.CheckedChanged += (_, _) => OptionsChanged(c); break;
                case RadioButton rb: rb.CheckedChanged += (_, _) => { if (rb.Checked) OptionsChanged(c); }; break;
                case NumericUpDown n: n.ValueChanged += (_, _) => Recompute(); break;
            }
        selectAll.Click += (_, _) => SetAll(true);
        selectNone.Click += (_, _) => SetAll(false);
        resetPrio.Click += (_, _) => { manual.Clear(); manualNames.Clear(); Recompute(); };
        write.Click += (_, _) => WritePatch();
        // The splitter position only sticks once the window has its size.
        Shown += async (_, _) =>
        {
            split.SplitterDistance = 470;
            FillProfiles();
            if (profile.SelectedItem is not null) await ScanAsync();
        };
    }

    // --- layout helpers ---------------------------------------------------------------------

    static FlowLayoutPanel Flow(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        p.Controls.AddRange(controls);
        return p;
    }

    static GroupBox Group(string title, params Control[] controls)
    {
        var g = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 4, 6, 4) };
        var p = Flow(controls);
        g.Controls.Add(p);
        return g;
    }

    void BuildGrid()
    {
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "sel", HeaderText = "Patch", Width = 50 });
        foreach (var (name, header, width) in new[] {
            ("kind", "Type", 45), ("view", "View", 45), ("name", "Submod", 250), ("anims", "Anims", 50),
            ("now", "Stance now", 80), ("orig", "Priority", 95), ("new", "New priority", 105), ("oarname", "Name in OAR", 200), ("notes", "Notes", 400) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = name is not ("new" or "oarname") });
        grid.Columns["orig"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["new"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["notes"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += GridValueChanged;
    }

    // --- scanning ---------------------------------------------------------------------------

    void Browse()
    {
        using var dlg = new FolderBrowserDialog { Description = "MO2 mods folder (the one with all mod folders)", SelectedPath = modsDir.Text };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        modsDir.Text = dlg.SelectedPath;
        FillProfiles();
    }

    /// <summary>MO2 keeps "profiles" next to "mods" in the same base folder.</summary>
    void FillProfiles()
    {
        profile.Items.Clear();
        var parent = Directory.Exists(modsDir.Text) ? Path.GetDirectoryName(Path.GetFullPath(modsDir.Text)) : null;
        var profilesDir = parent is null ? null : Directory.EnumerateDirectories(parent, "profiles", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault();
        if (profilesDir is null) return;
        foreach (var p in Directory.EnumerateDirectories(profilesDir).Where(d => File.Exists(Path.Combine(d, "modlist.txt"))))
            profile.Items.Add(Path.GetFileName(p));
        profile.SelectedItem = profile.Items.Contains(settings.Profile) ? settings.Profile : profile.Items.Cast<object>().FirstOrDefault();
    }

    string ProfileDir => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modsDir.Text))!, "profiles", (string)profile.SelectedItem!);

    async Task ScanAsync()
    {
        if (!Directory.Exists(modsDir.Text) || profile.SelectedItem is null)
        {
            Log("Choose the MO2 mods folder and a profile first.");
            return;
        }
        settings.ModsDir = modsDir.Text;
        settings.Profile = (string)profile.SelectedItem;
        settings.Save();
        UseWaitCursor = true;
        var mods = modsDir.Text;
        var profileDir = ProfileDir;
        try
        {
            enabledMods = ModList.Enabled(profileDir);
            scans = await Task.Run(() => enabledMods
                .Select(n => Path.Combine(mods, n))
                .Where(Directory.Exists)
                .Select(d => Scanner.ScanMod(d))
                .Where(s => s.HasAnimations)
                .ToList());
            allPriorities = scans.SelectMany(s =>
                s.Submods.Where(x => !x.Disabled).Select(x => new PriorityUse(x.Project, x.Priority, x.Key))
                 .Concat(s.DarFolders.Select(d => new PriorityUse(d.Project, d.Priority, d.Key)))).ToList();
            Log($"Profile '{settings.Profile}': {scans.Count} enabled mods with OAR/DAR animations.");
            foreach (var e in scans.SelectMany(s => s.Errors).Take(20)) Log($"  read error: {e}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Scan failed: {e.Message}");
        }
        finally { UseWaitCursor = false; }
        FillModList();
    }

    void FillModList()
    {
        modList.BeginUpdate();
        modList.Items.Clear();
        foreach (var s in scans.Where(s => filter.Text.Length == 0 || s.ModName.Contains(filter.Text, StringComparison.OrdinalIgnoreCase))
                               .OrderBy(s => s.ModName, StringComparer.OrdinalIgnoreCase))
        {
            var gated = s.Submods.Count(x => x.StancePerks.Count > 0);
            modList.Items.Add(new ListViewItem([s.ModName, s.Submods.Count.ToString(), s.DarFolders.Count.ToString(), gated > 0 ? gated.ToString() : ""]) { Tag = s });
        }
        modList.EndUpdate();
    }

    void SelectMod()
    {
        if (modList.SelectedItems.Count == 0) return;
        current = (ModScan)modList.SelectedItems[0].Tag!;
        providers = new Providers(modsDir.Text, enabledMods, current.ModName);
        manual.Clear();
        manualNames.Clear();
        rows.Clear();
        rows.AddRange(current.Submods.OrderBy(s => s.Project).ThenBy(s => s.Pack).ThenByDescending(s => s.Priority)
                             .Select(s => new Row { Key = s.Key, Oar = s }));
        rows.AddRange(current.DarFolders.OrderBy(d => d.Project).ThenByDescending(d => d.Priority)
                             .Select(d => new Row { Key = d.Key, Dar = d }));
        outName.Text = DefaultOutName();
        FillGrid();
        Recompute();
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
            var text = (gr.Cells["new"].Value as string ?? "").Replace(",", "").Replace(".", "").Replace(" ", "").Replace(" ", "");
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
            priorityValue.Value = offset.Checked ? 100_000_000 : PatchOptions.DefaultBandBase;
            updating = false;
        }
        if (source is CheckBox cb && (cb == high || cb == mid || cb == low) && current is not null)
            outName.Text = DefaultOutName();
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
        if (plan is null) { MessageBox.Show(this, problem, Text); return; }
        var name = outName.Text.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show(this, "Enter a valid output mod name.", Text);
            return;
        }
        var outDir = Path.Combine(modsDir.Text, name);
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
        Log($"Wrote {plan.Items.Count} files to {outDir}");
        MessageBox.Show(this,
            $"Done: {plan.Items.Count} submods patched into the new mod\n\n{name}\n\n" +
            $"In MO2: refresh (F5), enable it, and keep it BELOW '{current.ModName}' in the left pane (higher priority), " +
            "so its files win. Disable or delete it to undo.", Text);
    }

    void Log(string line) => log.AppendText(line + Environment.NewLine);
}
