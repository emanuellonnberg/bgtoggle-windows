namespace BgToggle;

public sealed class OperationHistoryDialog : Form
{
    private readonly ListView _items = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false
    };

    public OperationHistoryEntry? SelectedRetry { get; private set; }

    public OperationHistoryDialog(IReadOnlyList<OperationHistoryEntry> entries)
    {
        Text = "BgToggle — Recent operations";
        Width = 820;
        Height = 500;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;

        _items.Columns.Add("Time", 110);
        _items.Columns.Add("Status", 70);
        _items.Columns.Add("Operation", 110);
        _items.Columns.Add("Target", 170);
        _items.Columns.Add("Details", 320);

        foreach (var entry in entries.Reverse())
        {
            var item = new ListViewItem(new[]
            {
                entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                entry.Success ? "Success" : "Failed",
                entry.Kind.ToString(),
                entry.Target,
                entry.Detail
            }) { Tag = entry };
            if (!entry.Success) item.ForeColor = Color.DarkRed;
            _items.Items.Add(item);
        }

        var retry = new Button { Text = "Retry selected", Width = 110 };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Width = 80 };
        retry.Click += (_, _) =>
        {
            if (_items.SelectedItems.Count != 1 ||
                _items.SelectedItems[0].Tag is not OperationHistoryEntry entry ||
                entry.Success ||
                !entry.CanRetry ||
                entry.AppId is null)
            {
                MessageBox.Show(
                    "Select a failed app operation that can be retried.",
                    "BgToggle",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            SelectedRetry = entry;
            DialogResult = DialogResult.OK;
        };
        _items.SelectedIndexChanged += (_, _) =>
        {
            var entry = _items.SelectedItems.Count == 1
                ? _items.SelectedItems[0].Tag as OperationHistoryEntry
                : null;
            retry.Enabled = entry is { Success: false, CanRetry: true } && entry.AppId is not null;
        };
        retry.Enabled = false;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 48,
            Padding = new Padding(8)
        };
        buttons.Controls.Add(retry);
        buttons.Controls.Add(close);
        Controls.Add(_items);
        Controls.Add(buttons);
        AcceptButton = retry;
        CancelButton = close;
    }
}
