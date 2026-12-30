namespace BgToggle;

/// <summary>
/// Manages profiles without leaving the app: create / rename / delete on the
/// left, app membership checklist on the right. Edits are held in memory and
/// only persisted when the user clicks Save.
/// </summary>
public class ProfileEditor : Form
{
    private readonly List<Profile> _profiles;
    private readonly List<AppDefinition> _apps;
    private readonly Dictionary<string, string> _renames =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ListBox _profileList;
    private readonly CheckedListBox _appList;
    private readonly TextBox _hotkeyBox;
    private readonly TextBox _undoHotkeyBox;
    private readonly ComboBox _hotkeyModeCombo;
    private readonly CheckBox _allAppsCheck;
    private readonly Button _newBtn, _renameBtn, _deleteBtn, _saveBtn, _cancelBtn;
    private readonly Label _hint;
    private readonly Label _validation;

    private int _currentIndex = -1;
    private bool _suppressItemCheck;

    public IReadOnlyList<Profile> Result => _profiles;
    public IReadOnlyDictionary<string, string> Renames => _renames;
    public string? UndoHotkeyResult =>
        string.IsNullOrWhiteSpace(_undoHotkeyBox.Text) ? null : _undoHotkeyBox.Text.Trim();

    public ProfileEditor(
        IEnumerable<Profile> profiles,
        IEnumerable<AppDefinition> apps,
        string? undoHotkey = null)
    {
        // Deep-copy profiles so Cancel really cancels.
        _profiles = profiles.Select(p => p with { AppIds = new HashSet<string>(p.AppIds) }).ToList();
        _apps = apps.ToList();

        Text = "BgToggle — Manage profiles";
        Width = 720;
        Height = 480;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel1,
            SplitterDistance = 240,
            Panel1MinSize = 200
        };

        // --- left: profile list + buttons ---
        _profileList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        _profileList.SelectedIndexChanged += (_, _) => OnProfileSelected();

        var leftButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.LeftToRight,
            Height = 36,
            Padding = new Padding(4)
        };
        _newBtn = new Button { Text = "New", Width = 64 };
        _renameBtn = new Button { Text = "Rename", Width = 72 };
        _deleteBtn = new Button { Text = "Delete", Width = 64 };
        _newBtn.Click += (_, _) => NewProfile();
        _renameBtn.Click += (_, _) => RenameProfile();
        _deleteBtn.Click += (_, _) => DeleteProfile();
        leftButtons.Controls.Add(_newBtn);
        leftButtons.Controls.Add(_renameBtn);
        leftButtons.Controls.Add(_deleteBtn);

        split.Panel1.Controls.Add(_profileList);
        split.Panel1.Controls.Add(leftButtons);

        // --- right: hint + app checklist ---
        _hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 32,
            Padding = new Padding(8, 8, 8, 0),
            Text = "Apps to keep running for this profile:"
        };
        _appList = new CheckedListBox
        {
            Dock = DockStyle.Fill,
            CheckOnClick = true,
            IntegralHeight = false
        };
        foreach (var a in _apps) _appList.Items.Add(a.DisplayName, false);
        _appList.ItemCheck += OnAppItemCheck;

        _allAppsCheck = new CheckBox
        {
            Dock = DockStyle.Top,
            Height = 28,
            Padding = new Padding(8, 0, 8, 0),
            Text = "All apps (including ones added later)"
        };
        _allAppsCheck.CheckedChanged += (_, _) =>
        {
            _appList.Enabled = !_allAppsCheck.Checked;
            if (_suppressItemCheck || _currentIndex < 0) return;
            _profiles[_currentIndex] = _profiles[_currentIndex] with { AllApps = _allAppsCheck.Checked };
        };

        var hotkeyPanel = new Panel { Dock = DockStyle.Bottom, Height = 100, Padding = new Padding(8, 6, 8, 6) };
        var hkLabel = new Label { Left = 0, Top = 6, Width = 110, Text = "Global hotkey:" };
        _hotkeyBox = new TextBox { Left = 110, Top = 4, Width = 200 };
        var hkHint = new Label { Left = 320, Top = 6, Width = 280, ForeColor = Color.Gray, Text = "e.g. Ctrl+Alt+1, Win+Shift+G" };
        _hotkeyBox.TextChanged += (_, _) =>
        {
            if (_currentIndex >= 0)
            {
                var p = _profiles[_currentIndex];
                _profiles[_currentIndex] = p with { Hotkey = string.IsNullOrWhiteSpace(_hotkeyBox.Text) ? null : _hotkeyBox.Text.Trim() };
            }
            RefreshValidation();
        };
        hotkeyPanel.Controls.Add(hkLabel);
        hotkeyPanel.Controls.Add(_hotkeyBox);
        hotkeyPanel.Controls.Add(hkHint);
        var recordProfile = new Button
        {
            Left = 320,
            Top = 4,
            Width = 105,
            Text = "Record…"
        };
        recordProfile.Click += (_, _) =>
        {
            if (HotkeyRecorder.TryCapture(this, out var hotkey))
            {
                _hotkeyBox.Text = hotkey;
                RefreshValidation();
            }
        };
        hotkeyPanel.Controls.Add(recordProfile);
        var modeLabel = new Label { Left = 0, Top = 36, Width = 110, Text = "Hotkey action:" };
        _hotkeyModeCombo = new ComboBox
        {
            Left = 110,
            Top = 34,
            Width = 200,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _hotkeyModeCombo.Items.AddRange(new object[] { "Apply profile", "Toggle profile / previous" });
        _hotkeyModeCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_currentIndex < 0 || _suppressItemCheck) return;
            var current = _profiles[_currentIndex];
            _profiles[_currentIndex] = current with { ToggleHotkey = _hotkeyModeCombo.SelectedIndex == 1 };
        };
        hotkeyPanel.Controls.Add(modeLabel);
        hotkeyPanel.Controls.Add(_hotkeyModeCombo);
        var undoLabel = new Label { Left = 0, Top = 66, Width = 110, Text = "Global Undo:" };
        _undoHotkeyBox = new TextBox { Left = 110, Top = 64, Width = 200, Text = undoHotkey ?? "" };
        _undoHotkeyBox.TextChanged += (_, _) => RefreshValidation();
        var undoHint = new Label
        {
            Left = 320,
            Top = 66,
            Width = 280,
            ForeColor = Color.Gray,
            Text = "Returns to the last successful previous profile"
        };
        hotkeyPanel.Controls.Add(undoLabel);
        hotkeyPanel.Controls.Add(_undoHotkeyBox);
        hotkeyPanel.Controls.Add(undoHint);
        var recordUndo = new Button
        {
            Left = 320,
            Top = 64,
            Width = 105,
            Text = "Record…"
        };
        recordUndo.Click += (_, _) =>
        {
            if (HotkeyRecorder.TryCapture(this, out var hotkey))
            {
                _undoHotkeyBox.Text = hotkey;
                RefreshValidation();
            }
        };
        hotkeyPanel.Controls.Add(recordUndo);
        _validation = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Padding = new Padding(8, 8, 8, 0),
            ForeColor = Color.DarkRed,
            AutoEllipsis = true
        };

        split.Panel2.Controls.Add(_appList);
        split.Panel2.Controls.Add(hotkeyPanel);
        split.Panel2.Controls.Add(_allAppsCheck);
        split.Panel2.Controls.Add(_hint);
        split.Panel2.Controls.Add(_validation);

        // --- bottom: save / cancel ---
        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8),
            Height = 48
        };
        _saveBtn = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = 96 };
        _cancelBtn = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 80 };
        bottom.Controls.Add(_saveBtn);
        bottom.Controls.Add(_cancelBtn);

        AcceptButton = _saveBtn;
        CancelButton = _cancelBtn;

        Controls.Add(split);
        Controls.Add(bottom);

        ReloadProfileList(selectIndex: _profiles.Count > 0 ? 0 : -1);
        RefreshValidation();
    }

    private void ReloadProfileList(int selectIndex)
    {
        _profileList.BeginUpdate();
        _profileList.Items.Clear();
        foreach (var p in _profiles) _profileList.Items.Add(p.Name);
        _profileList.EndUpdate();

        if (selectIndex >= 0 && selectIndex < _profiles.Count)
            _profileList.SelectedIndex = selectIndex;
        else
            ClearAppChecks();
    }

    private void OnProfileSelected()
    {
        _currentIndex = _profileList.SelectedIndex;
        if (_currentIndex < 0) { ClearAppChecks(); return; }

        var profile = _profiles[_currentIndex];
        _suppressItemCheck = true;
        for (int i = 0; i < _apps.Count; i++)
            _appList.SetItemChecked(i, profile.AppIds.Contains(_apps[i].Id));
        _hotkeyBox.Text = profile.Hotkey ?? "";
        _hotkeyModeCombo.SelectedIndex = profile.ToggleHotkey ? 1 : 0;
        _allAppsCheck.Enabled = true;
        _allAppsCheck.Checked = profile.AllApps;
        _hotkeyModeCombo.Enabled = true;
        _suppressItemCheck = false;
        _hint.Text = $"Apps to keep running for \"{profile.Name}\":";
        RefreshValidation();
    }

    private void ClearAppChecks()
    {
        _suppressItemCheck = true;
        for (int i = 0; i < _appList.Items.Count; i++)
            _appList.SetItemChecked(i, false);
        _allAppsCheck.Checked = false;
        _allAppsCheck.Enabled = false;
        _hotkeyModeCombo.Enabled = false;
        _suppressItemCheck = false;
        _hint.Text = "Select or create a profile.";
        RefreshValidation();
    }

    private void OnAppItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_suppressItemCheck || _currentIndex < 0) return;
        var appId = _apps[e.Index].Id;
        var set = _profiles[_currentIndex].AppIds;
        if (e.NewValue == CheckState.Checked) set.Add(appId);
        else set.Remove(appId);
    }

    private void NewProfile()
    {
        var name = Prompt("New profile name:", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (_profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show("A profile with that name already exists.", "BgToggle",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _profiles.Add(new Profile(name, new HashSet<string>(), null));
        ReloadProfileList(selectIndex: _profiles.Count - 1);
        RefreshValidation();
    }

    private void RenameProfile()
    {
        if (_currentIndex < 0) return;
        var current = _profiles[_currentIndex];
        var name = Prompt("Rename profile:", current.Name);
        if (string.IsNullOrWhiteSpace(name) || name == current.Name) return;
        if (_profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show("A profile with that name already exists.", "BgToggle",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var originalName = _renames.FirstOrDefault(p =>
            string.Equals(p.Value, current.Name, StringComparison.OrdinalIgnoreCase)).Key;
        _renames[originalName ?? current.Name] = name;
        _profiles[_currentIndex] = current with { Name = name };
        ReloadProfileList(selectIndex: _currentIndex);
        RefreshValidation();
    }

    private void DeleteProfile()
    {
        if (_currentIndex < 0) return;
        var current = _profiles[_currentIndex];
        var ok = MessageBox.Show($"Delete profile \"{current.Name}\"?", "BgToggle",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (ok != DialogResult.Yes) return;
        _profiles.RemoveAt(_currentIndex);
        var next = Math.Min(_currentIndex, _profiles.Count - 1);
        ReloadProfileList(selectIndex: next);
        RefreshValidation();
    }

    private void RefreshValidation()
    {
        var errors = new List<string>();
        var hotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Hotkey)) continue;
            if (!HotkeyManager.IsValidSpec(profile.Hotkey))
                errors.Add($"'{profile.Hotkey}' is not a valid hotkey.");
            else if (!hotkeys.TryAdd(profile.Hotkey, profile.Name))
                errors.Add($"Hotkey '{profile.Hotkey}' is used more than once.");
        }

        var undo = UndoHotkeyResult;
        if (undo is not null)
        {
            if (!HotkeyManager.IsValidSpec(undo))
                errors.Add($"'{undo}' is not a valid Undo hotkey.");
            else if (hotkeys.ContainsKey(undo))
                errors.Add("Undo hotkey is already assigned to a profile.");
        }

        _validation.Text = string.Join("  ", errors);
        _saveBtn.Enabled = errors.Count == 0;
    }

    private static class HotkeyRecorder
    {
        public static bool TryCapture(IWin32Window owner, out string spec)
        {
            var result = "";
            using var dialog = new Form
            {
                Text = "Record shortcut",
                Width = 380,
                Height = 150,
                StartPosition = FormStartPosition.CenterParent,
                KeyPreview = true,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false
            };
            var prompt = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Text = "Press the shortcut you want to use.\nEscape cancels."
            };
            var winPressed = false;
            dialog.Controls.Add(prompt);
            dialog.KeyDown += (_, e) =>
            {
                if (e.KeyCode is Keys.LWin or Keys.RWin)
                {
                    winPressed = true;
                    return;
                }
                if (e.KeyCode == Keys.Escape)
                {
                    dialog.DialogResult = DialogResult.Cancel;
                    return;
                }
                if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu)
                    return;

                var parts = new List<string>();
                if (e.Control) parts.Add("Ctrl");
                if (e.Alt) parts.Add("Alt");
                if (e.Shift) parts.Add("Shift");
                if (winPressed) parts.Add("Win");
                if (parts.Count == 0)
                {
                    prompt.Text = "Include Ctrl, Alt, Shift, or Win.";
                    return;
                }

                var key = e.KeyCode is >= Keys.D0 and <= Keys.D9
                    ? ((int)(e.KeyCode - Keys.D0)).ToString()
                    : e.KeyCode.ToString();
                parts.Add(key);
                result = string.Join("+", parts);
                dialog.DialogResult = DialogResult.OK;
                e.Handled = true;
                e.SuppressKeyPress = true;
            };
            dialog.KeyUp += (_, e) =>
            {
                if (e.KeyCode is Keys.LWin or Keys.RWin)
                    winPressed = false;
            };

            var captured = dialog.ShowDialog(owner) == DialogResult.OK;
            spec = result;
            return captured;
        }
    }

    /// <summary>Tiny inline prompt — WinForms has no built-in InputBox.</summary>
    private static string Prompt(string label, string initial)
    {
        using var dlg = new Form
        {
            Width = 360,
            Height = 150,
            Text = "BgToggle",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false
        };
        var lbl = new Label { Left = 12, Top = 12, Width = 320, Text = label };
        var box = new TextBox { Left = 12, Top = 36, Width = 320, Text = initial };
        var ok = new Button { Text = "OK", Left = 176, Top = 72, Width = 70, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 252, Top = 72, Width = 70, DialogResult = DialogResult.Cancel };
        dlg.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        return dlg.ShowDialog() == DialogResult.OK ? box.Text.Trim() : "";
    }
}
