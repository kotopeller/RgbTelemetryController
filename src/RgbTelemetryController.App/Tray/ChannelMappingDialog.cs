using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.App.Tray;

public sealed class ChannelMappingDialog : Form
{
    private readonly ComboBox _frontSelector = CreateSelector();
    private readonly ComboBox _waterBlockSelector = CreateSelector();
    private readonly ComboBox _internalSelector = CreateSelector();
    private readonly Label _validationMessage = new()
    {
        AutoSize = true,
        ForeColor = Color.Firebrick,
        Dock = DockStyle.Fill
    };

    public ChannelMappingDialog(ChannelMapping? current)
    {
        Text = "Identify ARGB channels";
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new(360, 210);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;

        SetSelection(_frontSelector, current?.Front ?? ArgbChannel.Strip1);
        SetSelection(_waterBlockSelector, current?.WaterBlock ?? ArgbChannel.Strip2);
        SetSelection(_internalSelector, current?.Internal ?? ArgbChannel.Strip3);

        var saveButton = new Button { Text = "Save", AutoSize = true };
        saveButton.Click += OnSave;
        var cancelButton = new Button
        {
            Text = "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel
        };

        AcceptButton = saveButton;
        CancelButton = cancelButton;
        Controls.Add(CreateLayout(saveButton, cancelButton));
    }

    public ChannelMapping? Mapping { get; private set; }

    private static ComboBox CreateSelector()
    {
        var selector = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        selector.Items.AddRange(["Strip 1", "Strip 2", "Strip 3"]);
        return selector;
    }

    private TableLayoutPanel CreateLayout(Button saveButton, Button cancelButton)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new(12),
            ColumnCount = 2,
            RowCount = 5
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 42));
        layout.ColumnStyles.Add(new(SizeType.Percent, 58));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));

        AddRow(layout, 0, "Front", _frontSelector);
        AddRow(layout, 1, "Water block", _waterBlockSelector);
        AddRow(layout, 2, "Internal zone", _internalSelector);
        layout.Controls.Add(_validationMessage, 0, 3);
        layout.SetColumnSpan(_validationMessage, 2);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        buttons.Controls.Add(cancelButton);
        buttons.Controls.Add(saveButton);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);
        return layout;
    }

    private static void AddRow(
        TableLayoutPanel layout,
        int row,
        string label,
        ComboBox selector)
    {
        layout.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left
        }, 0, row);
        layout.Controls.Add(selector, 1, row);
    }

    private void OnSave(object? sender, EventArgs e)
    {
        if (!ChannelMappingValidator.TryCreate(
                _frontSelector.SelectedIndex + 1,
                _waterBlockSelector.SelectedIndex + 1,
                _internalSelector.SelectedIndex + 1,
                out var mapping,
                out var error))
        {
            _validationMessage.Text = error;
            return;
        }

        Mapping = mapping;
        DialogResult = DialogResult.OK;
        Close();
    }

    private static void SetSelection(ComboBox selector, ArgbChannel channel) =>
        selector.SelectedIndex = (int)channel - 1;
}

internal interface IChannelMappingModalView : IDisposable
{
    ChannelMapping? Mapping { get; }

    DialogResult ShowDialog();

    void PostCancel();
}

internal interface IChannelMappingModalViewFactory
{
    IChannelMappingModalView Create(ChannelMapping? current);
}

internal sealed class ChannelMappingModalViewFactory : IChannelMappingModalViewFactory
{
    public IChannelMappingModalView Create(ChannelMapping? current) => new ChannelMappingModalView(current);
}

internal sealed class ChannelMappingModalView : IChannelMappingModalView
{
    private readonly ChannelMappingDialog _dialog;
    private readonly SynchronizationContext _uiContext;

    public ChannelMappingModalView(ChannelMapping? current)
    {
        _dialog = new(current);
        _uiContext = SynchronizationContext.Current
            ?? throw new InvalidOperationException("The channel mapping dialog requires a UI synchronization context.");
    }

    public ChannelMapping? Mapping => _dialog.Mapping;

    public DialogResult ShowDialog() => _dialog.ShowDialog();

    public void PostCancel() =>
        _uiContext.Post(static state => ((ChannelMappingModalView)state!).CancelOnUiThread(), this);

    public void Dispose() => _dialog.Dispose();

    private void CancelOnUiThread()
    {
        if (_dialog.IsDisposed)
        {
            return;
        }

        _dialog.DialogResult = DialogResult.Cancel;
        _dialog.Close();
    }
}

public sealed class ChannelMappingDialogService : IChannelMappingDialog
{
    private readonly IChannelMappingModalViewFactory _viewFactory;

    public ChannelMappingDialogService()
        : this(new ChannelMappingModalViewFactory())
    {
    }

    internal ChannelMappingDialogService(IChannelMappingModalViewFactory viewFactory)
    {
        _viewFactory = viewFactory ?? throw new ArgumentNullException(nameof(viewFactory));
    }

    public ValueTask<ChannelMapping?> ShowAsync(
        ChannelMapping? current,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var view = _viewFactory.Create(current);
        using var registration = cancellationToken.Register(
            static state => ((IChannelMappingModalView)state!).PostCancel(),
            view);
        var result = view.ShowDialog();
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(result == DialogResult.OK ? view.Mapping : null);
    }
}
