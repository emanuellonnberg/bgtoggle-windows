namespace BgToggle;

public sealed class ProfilePreviewDialog : Form
{
    private readonly Config _config;
    private readonly ComboBox _profiles = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ListView _items = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };

    public Profile? SelectedProfile { get; private set; }
    public ProfilePreview? Preview { get; private set; }

    public ProfilePreviewDialog(Config config)
    {
        _config = config;
        Text = "BgToggle — Preview profile";
        Width = 760;
        Height = 520;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;

        _items.Columns.Add("Action", 80);
        _items.Columns.Add("App", 170);
        _items.Columns.Add("Identity", 110);
        _items.Columns.Add("Warnings", 340);
        _profiles.Items.AddRange(config.Profiles.Cast<object>().ToArray());
        _profiles.DisplayMember = nameof(Profile.Name);
        _profiles.SelectedIndexChanged += (_, _) => Render();

        var apply = new Button { Text = "Apply shown changes", DialogResult = DialogResult.OK, Width = 140 };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Width = 80 };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 48,
            Padding = new Padding(8)
        };
        buttons.Controls.Add(apply);
        buttons.Controls.Add(close);

        Controls.Add(_items);
        Controls.Add(buttons);
        Controls.Add(_profiles);
        AcceptButton = apply;
        CancelButton = close;

        if (_profiles.Items.Count > 0)
            _profiles.SelectedIndex = Math.Max(
                0,
                config.Profiles.FindIndex(p =>
                    string.Equals(p.Name, config.ActiveProfile, StringComparison.OrdinalIgnoreCase)));
    }

    private void Render()
    {
        SelectedProfile = _profiles.SelectedItem as Profile;
        if (SelectedProfile is null) return;

        Preview = ProfilePreviewBuilder.Build(SelectedProfile, _config);
        Text = $"BgToggle — Preview profile ({Preview.ChangeCount} change(s))";
        _items.BeginUpdate();
        _items.Items.Clear();
        foreach (var app in Preview.Apps)
        {
            var action = app.Action switch
            {
                PreviewAction.Start => "Start",
                PreviewAction.Stop => "Stop",
                _ => "No change"
            };
            var row = new ListViewItem(new[]
            {
                action,
                app.App.DisplayName,
                app.HasIdentityConstraint ? "Trusted rule" : "Name only",
                string.Join("; ", app.Warnings)
            });
            if (app.Warnings.Count > 0) row.ForeColor = Color.DarkOrange;
            _items.Items.Add(row);
        }
        _items.EndUpdate();
    }
}
