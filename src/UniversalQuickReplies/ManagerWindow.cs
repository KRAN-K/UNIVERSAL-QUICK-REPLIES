using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UniversalQuickReplies.Core;

namespace UniversalQuickReplies;

/// <summary>Editor for the shared reply list. Edits a working copy; nothing is applied until Save.</summary>
internal sealed class ManagerWindow : Window
{
    private static readonly string[] IconPresets =
        { "", "▶", "⏩", "⏸", "⏹", "💬", "❓", "👍", "👎", "✅", "❌", "🔁", "💡", "📝", "🛑", "⚠", "🙏", "🚀" };

    private readonly ListBox _list = new();
    private readonly TextBox _label = new();
    private readonly ComboBox _icon = new() { IsEditable = true };
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly CheckBox _enabled = new() { Content = "Enabled (show on the toolbar)" };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray };
    private readonly List<QuickReply> _items;
    private bool _loading;
    private bool _dirty;

    /// <summary>Raised with the validated list when the user presses Save. Return false to keep the window dirty.</summary>
    public Func<List<QuickReply>, bool>? SaveRequested;

    public ManagerWindow(IEnumerable<QuickReply> current)
    {
        _items = current.Select(r => r.Clone()).ToList();
        Title = "Universal Quick Replies — Manage replies";
        Width = 780; Height = 560; MinWidth = 640; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        foreach (var p in IconPresets) _icon.Items.Add(p);

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;

        // --- body ---
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(body, 0); root.Children.Add(body);

        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition());
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _list.SelectionChanged += (_, _) => LoadSelected();
        Grid.SetRow(_list, 0); left.Children.Add(_list);

        var listButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        listButtons.Children.Add(Btn("Add", () => AddReply()));
        listButtons.Children.Add(Btn("Delete", DeleteSelected));
        listButtons.Children.Add(Btn("▲ Up", () => Move(-1)));
        listButtons.Children.Add(Btn("▼ Down", () => Move(1)));
        Grid.SetRow(listButtons, 1); left.Children.Add(listButtons);
        Grid.SetColumn(left, 0); body.Children.Add(left);

        var form = new Grid();
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition());
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddField(form, 0, "Label (shown on the button)", _label);
        AddField(form, 1, "Icon (emoji or short text; optional)", _icon);
        _enabled.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(_enabled, 2); form.Children.Add(_enabled);
        var textBox = new StackPanel();
        textBox.Children.Add(new TextBlock { Text = "Message text (what gets typed into the chat)", Margin = new Thickness(0, 0, 0, 3) });
        var tg = new Grid(); tg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); tg.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(textBox, 0); tg.Children.Add(textBox);
        Grid.SetRow(_text, 1); tg.Children.Add(_text);
        Grid.SetRow(tg, 3); form.Children.Add(tg);
        _hint.Margin = new Thickness(0, 8, 0, 0);
        _hint.Text = "Insert = main button (puts the text in the message box). ➤ = inserts and sends. Changes apply after Save.";
        Grid.SetRow(_hint, 4); form.Children.Add(_hint);
        Grid.SetColumn(form, 2); body.Children.Add(form);

        _label.TextChanged += (_, _) => FieldChanged();
        _text.TextChanged += (_, _) => FieldChanged();
        _icon.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => FieldChanged()));
        _icon.SelectionChanged += (_, _) => { if (!_loading && _icon.SelectedItem is string s) { _icon.Text = s; FieldChanged(); } };
        _enabled.Click += (_, _) => FieldChanged();

        // --- bottom bar ---
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var leftBar = new StackPanel { Orientation = Orientation.Horizontal };
        leftBar.Children.Add(Btn("Import…", Import));
        leftBar.Children.Add(Btn("Export…", Export));
        leftBar.Children.Add(Btn("Restore defaults", RestoreDefaults));
        DockPanel.SetDock(leftBar, Dock.Left); bar.Children.Add(leftBar);
        var rightBar = new StackPanel { Orientation = Orientation.Horizontal };
        rightBar.Children.Add(Btn("Save", () => Save(), true));
        rightBar.Children.Add(Btn("Close", Close));
        DockPanel.SetDock(rightBar, Dock.Right); bar.Children.Add(rightBar);
        Grid.SetRow(bar, 1); root.Children.Add(bar);

        Closing += OnClosing;
        RefreshList(0);
    }

    private static void AddField(Grid g, int row, string caption, UIElement input)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        sp.Children.Add(new TextBlock { Text = caption, Margin = new Thickness(0, 0, 0, 3) });
        sp.Children.Add(input);
        Grid.SetRow(sp, row); g.Children.Add(sp);
    }

    private static Button Btn(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 6), IsDefault = false };
        if (primary) b.FontWeight = FontWeights.SemiBold;
        b.Click += (_, _) => click();
        return b;
    }

    private static string Display(QuickReply r) =>
        (r.Enabled ? "" : "(off) ") + (string.IsNullOrEmpty(r.Icon) ? "" : r.Icon + " ") + (string.IsNullOrWhiteSpace(r.Label) ? "(no label)" : r.Label);

    private void RefreshList(int select)
    {
        _loading = true;
        _list.Items.Clear();
        foreach (var r in _items) _list.Items.Add(Display(r));
        _loading = false;
        if (_items.Count > 0) _list.SelectedIndex = Math.Clamp(select, 0, _items.Count - 1);
        else LoadSelected();
    }

    private QuickReply? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _items.Count ? _items[_list.SelectedIndex] : null;

    private void LoadSelected()
    {
        if (_loading) return;
        _loading = true;
        var r = Selected;
        bool has = r != null;
        _label.IsEnabled = _icon.IsEnabled = _text.IsEnabled = _enabled.IsEnabled = has;
        _label.Text = r?.Label ?? ""; _icon.Text = r?.Icon ?? ""; _text.Text = r?.Text ?? ""; _enabled.IsChecked = r?.Enabled ?? false;
        _loading = false;
    }

    private void FieldChanged()
    {
        if (_loading || Selected is not { } r) return;
        r.Label = _label.Text; r.Icon = _icon.Text ?? ""; r.Text = _text.Text; r.Enabled = _enabled.IsChecked == true;
        _dirty = true;
        int i = _list.SelectedIndex;
        _loading = true; _list.Items[i] = Display(r); _list.SelectedIndex = i; _loading = false;
    }

    private void AddReply()
    {
        _items.Add(new QuickReply { Label = "New reply", Text = "", Icon = "" });
        _dirty = true; RefreshList(_items.Count - 1);
        _label.Focus(); _label.SelectAll();
    }

    private void DeleteSelected()
    {
        if (Selected is not { } r) return;
        if (MessageBox.Show(this, $"Delete \"{r.Label}\"?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int i = _list.SelectedIndex; _items.RemoveAt(i); _dirty = true; RefreshList(i);
    }

    private void Move(int delta)
    {
        int i = _list.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _items.Count) return;
        (_items[i], _items[j]) = (_items[j], _items[i]);
        _dirty = true; RefreshList(j);
    }

    private void RestoreDefaults()
    {
        if (MessageBox.Show(this, "Replace all replies with the 5 defaults? (Not applied until you press Save.)", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _items.Clear(); _items.AddRange(AppSettings.DefaultReplies());
        _dirty = true; RefreshList(0);
    }

    private void Import()
    {
        var dlg = new OpenFileDialog { Filter = "JSON files (*.json)|*.json|All files|*.*", Title = "Import quick replies" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var imported = SettingsStore.ImportReplies(dlg.FileName);
            if (imported.Count == 0) { MessageBox.Show(this, "That file contains no replies.", Title); return; }
            var res = MessageBox.Show(this,
                $"Found {imported.Count} replies.\n\nYes = replace the current list\nNo = add them to the end\nCancel = do nothing",
                Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (res == MessageBoxResult.Cancel) return;
            if (res == MessageBoxResult.Yes) _items.Clear();
            var ids = new HashSet<string>(_items.Select(i => i.Id));
            foreach (var r in imported) { if (!ids.Add(r.Id)) r.Id = Guid.NewGuid().ToString("N"); _items.Add(r); }
            _dirty = true; RefreshList(0);
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't import: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Export()
    {
        var dlg = new SaveFileDialog { Filter = "JSON files (*.json)|*.json", FileName = "quick-replies-export.json", Title = "Export quick replies" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var s = AppSettings.CreateDefaults();
            s.Replies = _items.Select(r => r.Clone()).ToList();
            SettingsStore.Export(dlg.FileName, s);
            MessageBox.Show(this, "Exported " + s.Replies.Count + " replies.", Title);
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't export: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private bool Save()
    {
        foreach (var r in _items)
        {
            if (string.IsNullOrWhiteSpace(r.Label))
            { MessageBox.Show(this, "Every reply needs a label.", Title, MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (r.Enabled && string.IsNullOrWhiteSpace(r.Text))
            { MessageBox.Show(this, $"\"{r.Label}\" is enabled but has no message text.", Title, MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        }
        bool ok = SaveRequested?.Invoke(_items.Select(r => r.Clone()).ToList()) ?? false;
        if (ok) _dirty = false;
        return ok;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_dirty) return;
        var res = MessageBox.Show(this, "Save your changes?", Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (res == MessageBoxResult.Cancel) e.Cancel = true;
        else if (res == MessageBoxResult.Yes && !Save()) e.Cancel = true;
    }
}
