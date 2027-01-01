using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using LibHac.Common.Keys;
using SwitchSaveExtractor.Emummc;
using SwitchSaveExtractor.Export;
using SwitchSaveExtractor.Nand;
using SwitchSaveExtractor.Saves;

namespace SwitchSaveExtractor.UI;

public sealed class MainForm : Form
{
    // Source
    private readonly ComboBox _driveBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly Button _refreshButton = new() { Text = "Refresh", AutoSize = true };
    private readonly Button _imageButton = new() { Text = "Open NAND image…", AutoSize = true };
    private readonly ComboBox _emuBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly TextBox _keysBox = new() { Width = 420 };
    private readonly Button _keysButton = new() { Text = "Browse…", AutoSize = true };
    private readonly ComboBox _langBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly CheckBox _systemCheck = new() { Text = "Show system saves", AutoSize = true };
    private readonly Button _scanButton = new() { Text = "Scan saves", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };

    // List
    private readonly TextBox _filterBox = new() { Width = 260, PlaceholderText = "Filter by game, user or title ID" };
    private readonly Button _allButton = new() { Text = "Select all", AutoSize = true };
    private readonly Button _noneButton = new() { Text = "Select none", AutoSize = true };
    private readonly Label _countLabel = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
        GridLines = true, HideSelection = false
    };

    // Output
    private readonly TextBox _outBox = new() { Width = 420 };
    private readonly Button _outButton = new() { Text = "Browse…", AutoSize = true };
    private readonly Button _extractButton = new() { Text = "Extract selected", AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill, Height = 18 };
    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = new Font(FontFamily.GenericMonospace, 8.5f), BackColor = SystemColors.Window
    };

    private EmuNand? _nand;
    private KeySet? _keys;
    private ScanResult? _scan;
    private readonly HashSet<SaveEntry> _checked = new();
    private bool _updatingList;
    private bool _busy;
    private int _sortColumn;
    private bool _sortDescending;
    private readonly string? _initialDrive;
    private int _keyCheckToken;

    public MainForm(string? initialDrive, string? initialKeys, string? initialOut)
    {
        _initialDrive = initialDrive;
        Text = "Switch Save Extractor — emuMMC → JKSV" + (Native.IsAdministrator() ? " (Administrator)" : "");
        Width = 1150;
        Height = 820;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = SystemFonts.MessageBoxFont!;

        BuildLayout();

        _langBox.Items.AddRange(TitleNames.Languages);
        _langBox.SelectedIndex = 0;
        _outBox.Text = initialOut ?? AppContext.BaseDirectory.TrimEnd('\\');
        if (initialKeys != null) _keysBox.Text = initialKeys;

        _list.Columns.Add("Game", 300);
        _list.Columns.Add("Title ID", 140);
        _list.Columns.Add("User", 130);
        _list.Columns.Add("Type", 80);
        _list.Columns.Add("Size", 80, HorizontalAlignment.Right);
        _list.Columns.Add("Last modified", 130);
        _list.Columns.Add("Save ID", 140);
        _list.Columns.Add("NAND", 60);

        _refreshButton.Click += (_, _) => RefreshDrives();
        _imageButton.Click += (_, _) => PickImage();
        _driveBox.SelectedIndexChanged += (_, _) => OnDriveChanged();
        _emuBox.SelectedIndexChanged += async (_, _) => await CheckKeysAsync(onlyCurrent: false);
        _keysButton.Click += async (_, _) => await PickKeysAsync();
        _scanButton.Click += async (_, _) => await ScanAsync();
        _systemCheck.CheckedChanged += (_, _) => FillList();
        _langBox.SelectedIndexChanged += (_, _) => { ApplyNames(); FillList(); };
        _filterBox.TextChanged += (_, _) => FillList();
        _allButton.Click += (_, _) => SetAllVisibleChecked(true);
        _noneButton.Click += (_, _) => SetAllVisibleChecked(false);
        _list.ItemChecked += OnItemChecked;
        _list.ColumnClick += OnColumnClick;
        _outButton.Click += (_, _) => PickOutput();
        _extractButton.Click += async (_, _) => await ExtractAsync();
        FormClosed += (_, _) => _nand?.Dispose();

        RefreshDrives();
        UpdateButtons();
        Log("Select your SD card and click \"Scan saves\". Keys files on the SD card are found and checked automatically.");
    }

    private void BuildLayout()
    {
        static FlowLayoutPanel Row(params Control[] controls)
        {
            var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            foreach (var c in controls)
            {
                c.Margin = new Padding(3, 3, 3, 3);
                p.Controls.Add(c);
            }
            return p;
        }

        static Label L(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(0, 6, 0, 0), Width = 110 };

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(6) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.Controls.Add(L("SD card:"), 0, 0);
        top.Controls.Add(Row(_driveBox, _refreshButton, _imageButton), 1, 0);
        top.Controls.Add(L("emuMMC:"), 0, 1);
        top.Controls.Add(Row(_emuBox), 1, 1);
        top.Controls.Add(L("Keys (prod.keys):"), 0, 2);
        top.Controls.Add(Row(_keysBox, _keysButton), 1, 2);
        top.Controls.Add(L("Name language:"), 0, 3);
        top.Controls.Add(Row(_langBox, _systemCheck, _scanButton), 1, 3);

        var filterRow = Row(new Label { Text = "Filter:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, _filterBox, _allButton, _noneButton, _countLabel);
        filterRow.Dock = DockStyle.Top;
        filterRow.Padding = new Padding(6, 0, 6, 0);

        var listPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(9, 3, 9, 3) };
        listPanel.Controls.Add(_list);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 250, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bottom.Controls.Add(Row(new Label { Text = "Output folder (a JKSV folder is created inside):", AutoSize = true, Padding = new Padding(0, 6, 0, 0) },
            _outBox, _outButton, _extractButton), 0, 0);
        bottom.Controls.Add(_progress, 0, 1);
        bottom.Controls.Add(_log, 0, 2);

        Controls.Add(listPanel);
        Controls.Add(filterRow);
        Controls.Add(top);
        Controls.Add(bottom);
    }

    // ---------------------------------------------------------------- source selection

    private sealed record DriveItem(string Root, string Label)
    {
        public override string ToString() => Label;
    }

    private void RefreshDrives()
    {
        _driveBox.Items.Clear();
        _emuBox.Items.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                bool hasEmu = Directory.Exists(Path.Combine(d.RootDirectory.FullName, "emuMMC"));
                if (!hasEmu && d.DriveType != DriveType.Removable) continue;
                string label = $"{d.Name} {d.VolumeLabel} ({d.DriveFormat}, {Fmt.Size(d.TotalSize)})" + (hasEmu ? " — emuMMC found" : "");
                _driveBox.Items.Add(new DriveItem(d.RootDirectory.FullName, label));
            }
            catch
            {
                // drive vanished
            }
        }

        if (_driveBox.Items.Count == 0)
        {
            Log("No SD card with an emuMMC folder found. Insert the SD card and click Refresh, or open a NAND image.");
            return;
        }

        int pick = 0;
        for (int i = 0; i < _driveBox.Items.Count; i++)
        {
            var item = (DriveItem)_driveBox.Items[i]!;
            if (_initialDrive != null && item.Root.StartsWith(_initialDrive.TrimEnd('\\', ':'), StringComparison.OrdinalIgnoreCase)) { pick = i; break; }
            if (item.Label.EndsWith("emuMMC found") && !((DriveItem)_driveBox.Items[pick]!).Label.EndsWith("emuMMC found")) pick = i;
        }
        _driveBox.SelectedIndex = pick;
    }

    private void OnDriveChanged()
    {
        _emuBox.Items.Clear();
        if (_driveBox.SelectedItem is not DriveItem d) return;
        try
        {
            var found = EmummcLocator.Find(d.Root);
            foreach (var f in found) _emuBox.Items.Add(f);
            if (found.Count > 0) _emuBox.SelectedIndex = 0;
            else Log($"{d.Root}: no emuMMC found (looked in {d.Root}emuMMC).");
        }
        catch (Exception ex)
        {
            Log($"{d.Root}: {ex.Message}");
        }
        UpdateButtons();
    }

    private void PickImage()
    {
        using var dlg = new OpenFileDialog { Title = "Open a decrypted-container NAND image (rawnand.bin)", Filter = "NAND image|*.bin;*.img;*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var src = EmummcLocator.FromImage(dlg.FileName);
        _emuBox.Items.Insert(0, src);
        _emuBox.SelectedIndex = 0;
        UpdateButtons();
    }

    private async Task PickKeysAsync()
    {
        using var dlg = new OpenFileDialog { Title = "Select prod.keys", Filter = "Keys|*.keys;*.txt;*.*" };
        if (File.Exists(_keysBox.Text)) dlg.InitialDirectory = Path.GetDirectoryName(_keysBox.Text);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _keysBox.Text = dlg.FileName;
        await CheckKeysAsync(onlyCurrent: true);
    }

    /// <summary>
    /// Tests keys files against the selected emuMMC and fills in the one that matches.
    /// Checks the current keys box first, then (unless <paramref name="onlyCurrent"/>) every keys file on the SD card.
    /// </summary>
    private async Task CheckKeysAsync(bool onlyCurrent)
    {
        if (_emuBox.SelectedItem is not EmummcSource src) return;
        int token = ++_keyCheckToken;

        var candidates = new List<string>();
        string current = _keysBox.Text.Trim();
        if (File.Exists(current)) candidates.Add(current);
        if (!onlyCurrent && src.DriveRoot != null)
        {
            var onSd = await Task.Run(() => KeyLoader.CandidatePaths(src.DriveRoot));
            if (token != _keyCheckToken) return;
            candidates.AddRange(onSd.Where(p => !candidates.Contains(p, StringComparer.OrdinalIgnoreCase)));
        }

        if (candidates.Count == 0)
        {
            if (src.DriveRoot != null)
                Log("No keys file found on the SD card. Use Browse… to pick this console's prod.keys, or click \"Scan saves\" for help.");
            return;
        }

        List<KeyCheck> results;
        try
        {
            results = await Task.Run(() =>
            {
                using Stream gpp = EmummcLocator.OpenGpp(src);
                return KeyLoader.CheckAll(gpp, candidates);
            });
        }
        catch (Exception ex)
        {
            // e.g. partition-based emuMMC without admin rights: can't verify, just take the most likely file.
            if (token != _keyCheckToken) return;
            if (!File.Exists(current)) _keysBox.Text = candidates[0];
            Log($"Found {candidates.Count} keys file(s); they can't be checked yet ({ex.Message}). They will be checked when scanning.");
            return;
        }
        if (token != _keyCheckToken) return;

        var match = results.FirstOrDefault(r => r.Status == KeyStatus.Match);
        if (match != null)
        {
            _keysBox.Text = match.Path;
            Log($"✔ Keys match this console: {match.Path}");
            return;
        }

        Log(results.Count == 1
            ? "✖ The keys file doesn't match this emuMMC:"
            : $"✖ None of the {results.Count} keys files match this emuMMC:");
        foreach (var r in results) Log($"    {r.Path}: {r.StatusText}");
        Log("  Click \"Scan saves\" for ways to get the right keys.");
    }

    private void ShowNoKeysHelp(EmummcSource src, string problem)
    {
        var msg = new System.Text.StringBuilder();
        msg.AppendLine(problem);
        msg.AppendLine();
        msg.AppendLine("Saves in an emuMMC are encrypted with keys that are unique to the Switch it came from. " +
                       "The emuMMC doesn't contain them, and keys from another console or an emulator won't work.");
        msg.AppendLine();
        msg.AppendLine("Ways to get this console's keys:");
        msg.AppendLine("• Look for an old prod.keys from Lockpick_RCM (PC, cloud storage, old SD cards) and pick it with Browse….");
        msg.AppendLine("• If the Switch still powers on (even with a broken screen, battery or USB port), run Lockpick_RCM through RCM, " +
                       "or rename it to payload.bin on a modchipped console. It saves SD:\\switch\\prod.keys.");
        msg.AppendLine("• If the board is dead, the keys are gone unless it can be repaired.");
        msg.AppendLine();

        var backups = src.DriveRoot != null ? ExistingBackups.Find(src.DriveRoot) : [];
        if (backups.Count > 0)
        {
            msg.AppendLine("Backups already on this SD card (no keys needed, restore them with the same app):");
            foreach (var b in backups) msg.AppendLine($"• {b.Tool}: {b.Games} game(s) in {b.Path}");
        }
        else if (src.DriveRoot != null)
        {
            msg.AppendLine("No JKSV or Checkpoint backups were found on this SD card.");
        }
        msg.Append("Nintendo Switch Online cloud saves are another option if the console had a subscription.");

        Log(problem);
        foreach (var b in backups) Log($"  Existing {b.Tool} backups: {b.Games} game(s) in {b.Path}");
        MessageBox.Show(this, msg.ToString(), "Keys needed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void PickOutput()
    {
        using var dlg = new FolderBrowserDialog { Description = "Folder to create the JKSV backup folder in", UseDescriptionForTitle = true };
        if (Directory.Exists(_outBox.Text)) dlg.SelectedPath = _outBox.Text;
        if (dlg.ShowDialog(this) == DialogResult.OK) _outBox.Text = dlg.SelectedPath;
    }

    // ---------------------------------------------------------------- scanning

    private async Task ScanAsync()
    {
        if (_emuBox.SelectedItem is not EmummcSource src)
        {
            MessageBox.Show(this, "Select an SD card with an emuMMC (or open a NAND image) first.", Text);
            return;
        }
        string keysPath = _keysBox.Text.Trim();
        if (!File.Exists(keysPath))
        {
            ShowNoKeysHelp(src, src.DriveRoot != null
                ? "No keys file (prod.keys) was found on the SD card."
                : "Select this console's prod.keys with Browse….");
            return;
        }

        _keyCheckToken++; // don't let a background key check change the keys box mid-scan
        SetBusy(true);
        _nand?.Dispose();
        _nand = null;
        _scan = null;
        _checked.Clear();
        _list.Items.Clear();
        _progress.Style = ProgressBarStyle.Marquee;
        Log($"Opening {src.DisplayName} …");

        try
        {
            var progress = new Progress<int>(n => _countLabel.Text = $"Reading saves… {n}");
            var (nand, keys, scan) = await Task.Run(() =>
            {
                KeySet keys = KeyLoader.Load(keysPath);
                Stream gpp = EmummcLocator.OpenGpp(src);
                EmuNand nand;
                try
                {
                    nand = new EmuNand(gpp, keys);
                }
                catch
                {
                    gpp.Dispose();
                    throw;
                }
                LogSafe($"NAND opened ({nand.Partitions.Count} partitions).");
                var scan = SaveScanner.Scan(nand, keys, src.NintendoRoot, LogSafe, progress);
                return (nand, keys, scan);
            });

            _nand = nand;
            _keys = keys;
            _scan = scan;
            ApplyNames();
            FillList();
            int unnamed = scan.Saves.Count(s => s.GameName == null && s.Extra.Type is not (SaveType.System or SaveType.SystemBcat));
            Log($"Done: {scan.Saves.Count} saves found." + (unnamed > 0 ? $" {unnamed} have no game name (game not installed?); their folder will use the title ID." : ""));
        }
        catch (UnauthorizedAccessException ex) when (src.Kind == EmummcKind.PartitionBased && !Native.IsAdministrator())
        {
            Log(ex.Message);
            OfferElevation(src);
        }
        catch (BisKeyException ex)
        {
            Log("ERROR: " + ex.Message);
            ShowNoKeysHelp(src, ex.Missing
                ? $"{Path.GetFileName(keysPath)} has no bis_key_02, so it can't decrypt the emuMMC."
                : $"{keysPath} is from a different console than this emuMMC.");
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Scan failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progress.Style = ProgressBarStyle.Blocks;
            SetBusy(false);
        }
    }

    private void OfferElevation(EmummcSource src)
    {
        var answer = MessageBox.Show(this,
            "Partition-based emuMMC is stored outside the normal SD card file system, so reading it needs administrator rights.\n\n" +
            "Restart Switch Save Extractor as administrator?\n(The SD card is only ever read, never written.)",
            "Administrator rights needed", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;

        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            psi.ArgumentList.Add("--drive");
            psi.ArgumentList.Add(src.DriveRoot!.TrimEnd('\\'));
            psi.ArgumentList.Add("--keys");
            psi.ArgumentList.Add(_keysBox.Text);
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(_outBox.Text);
            Process.Start(psi);
            Close();
        }
        catch (Win32Exception)
        {
            Log("Elevation was cancelled.");
        }
    }

    private void ApplyNames()
    {
        if (_scan == null) return;
        int lang = Math.Max(0, _langBox.SelectedIndex);
        foreach (var s in _scan.Saves)
            s.GameName = s.Extra.Type is SaveType.System or SaveType.SystemBcat ? null : _scan.Names.Get(s.Extra.TitleFolderId, lang);
    }

    // ---------------------------------------------------------------- list

    private IEnumerable<SaveEntry> VisibleSaves()
    {
        if (_scan == null) return [];
        string filter = _filterBox.Text.Trim();
        bool showSystem = _systemCheck.Checked;

        var q = _scan.Saves.Where(s => showSystem || (s.Partition == "USER" && s.Extra.Type is not (SaveType.System or SaveType.SystemBcat or SaveType.Temporary)));
        if (filter.Length > 0)
            q = q.Where(s => s.GameDisplay.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                             s.UserDisplay.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                             $"{s.Extra.TitleFolderId:X16}".Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                             s.SaveId.Contains(filter, StringComparison.OrdinalIgnoreCase));

        Func<SaveEntry, IComparable> key = _sortColumn switch
        {
            1 => s => s.Extra.TitleFolderId,
            2 => s => s.UserDisplay,
            3 => s => s.TypeName,
            4 => s => s.File.Size,
            5 => s => s.File.Modified ?? DateTime.MinValue,
            6 => s => s.SaveId,
            7 => s => s.Partition,
            _ => s => s.GameDisplay,
        };
        var ordered = _sortDescending ? q.OrderByDescending(key) : q.OrderBy(key);
        return ordered.ThenBy(s => s.GameDisplay).ThenBy(s => s.UserDisplay);
    }

    private void FillList()
    {
        _updatingList = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var s in VisibleSaves())
            {
                var item = new ListViewItem(s.GameDisplay) { Tag = s, Checked = _checked.Contains(s) };
                if (s.GameName == null) item.ForeColor = SystemColors.GrayText;
                item.SubItems.Add($"{s.Extra.TitleFolderId:X16}");
                item.SubItems.Add(s.UserDisplay);
                item.SubItems.Add(s.TypeName);
                item.SubItems.Add(Fmt.Size(s.File.Size));
                item.SubItems.Add(s.File.Modified?.ToString("yyyy-MM-dd HH:mm") ?? "");
                item.SubItems.Add(s.SaveId);
                item.SubItems.Add(s.Partition);
                _list.Items.Add(item);
            }
        }
        finally
        {
            _list.EndUpdate();
            _updatingList = false;
        }
        UpdateCount();
    }

    private void OnItemChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (_updatingList || e.Item.Tag is not SaveEntry s) return;
        if (e.Item.Checked) _checked.Add(s);
        else _checked.Remove(s);
        UpdateCount();
    }

    private void SetAllVisibleChecked(bool value)
    {
        _updatingList = true;
        _list.BeginUpdate();
        foreach (ListViewItem item in _list.Items)
        {
            item.Checked = value;
            var s = (SaveEntry)item.Tag!;
            if (value) _checked.Add(s);
            else _checked.Remove(s);
        }
        _list.EndUpdate();
        _updatingList = false;
        UpdateCount();
    }

    private void OnColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (_sortColumn == e.Column) _sortDescending = !_sortDescending;
        else
        {
            _sortColumn = e.Column;
            _sortDescending = false;
        }
        FillList();
    }

    private void UpdateCount()
    {
        _countLabel.Text = _scan == null ? "" : $"{_list.Items.Count} shown, {_checked.Count} selected";
        UpdateButtons();
    }

    // ---------------------------------------------------------------- extraction

    private async Task ExtractAsync()
    {
        if (_nand == null || _keys == null || _checked.Count == 0) return;
        string outRoot = _outBox.Text.Trim();
        if (outRoot.Length == 0)
        {
            MessageBox.Show(this, "Choose an output folder.", Text);
            return;
        }

        var selected = _checked.OrderBy(s => s.GameDisplay).ThenBy(s => s.UserDisplay).ToList();
        SetBusy(true);
        _progress.Style = ProgressBarStyle.Blocks;
        _progress.Maximum = selected.Count;
        _progress.Value = 0;
        var time = DateTime.Now;
        var nand = _nand;
        var keys = _keys;
        var results = new List<ExportResult>();

        try
        {
            Directory.CreateDirectory(outRoot);
            Log($"Extracting {selected.Count} save(s) to {Path.Combine(outRoot, "JKSV")} …");
            foreach (var s in selected)
            {
                Log($"{s.GameDisplay} — {s.UserDisplay} ({s.TypeName}, {s.SaveId})");
                var r = await Task.Run(() => JksvExporter.Export(nand, keys, s, outRoot, time, LogSafe));
                if (r.Error == null) Log($"  ok: {r.Files} file(s), {Fmt.Size(r.Bytes)} → {r.Folder}");
                results.Add(r);
                _progress.Value++;
            }
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }

        int ok = results.Count(r => r.Error == null);
        int failed = results.Count - ok;
        Log($"Finished: {ok} extracted, {failed} failed.");
        string msg = $"{ok} save(s) extracted to:\n{Path.Combine(outRoot, "JKSV")}" +
                     (failed > 0 ? $"\n\n{failed} failed — see the log." : "") +
                     "\n\nTo restore: copy the JKSV folder to the root of your SD card, open JKSV, pick the game and user, and restore the backup." +
                     "\n\nOpen the output folder now?";
        if (MessageBox.Show(this, msg, "Extraction complete", MessageBoxButtons.YesNo, failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information) == DialogResult.Yes)
        {
            string jksv = Path.Combine(outRoot, "JKSV");
            if (Directory.Exists(jksv)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{jksv}\"") { UseShellExecute = true });
        }
    }

    // ---------------------------------------------------------------- helpers

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UseWaitCursor = busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _scanButton.Enabled = !_busy && _emuBox.SelectedItem != null;
        _extractButton.Enabled = !_busy && _nand != null && _checked.Count > 0;
        _driveBox.Enabled = _refreshButton.Enabled = _imageButton.Enabled = _emuBox.Enabled = _keysButton.Enabled = !_busy;
        _allButton.Enabled = _noneButton.Enabled = !_busy && _scan != null;
        _list.Enabled = !_busy || _scan != null;
    }

    private void Log(string line) => _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");

    private void LogSafe(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(() => Log(line));
        else Log(line);
    }
}

internal static class Fmt
{
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes} B" : $"{v:0.#} {units[u]}";
    }
}
