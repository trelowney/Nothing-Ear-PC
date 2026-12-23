using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EarPC.App.Interop;
using EarPC.App.Services;
using EarPC.Bluetooth;
using static EarPC.Bluetooth.UiText;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace EarPC.App.Dialogs;

/// <summary>Edits copies of the program profiles, saved EQ curves and shortcuts; settings change only on Save.</summary>
public partial class ProfilesDialog : Window
{
    private sealed record Choice(string Label, string? Value)
    {
        public override string ToString() => Label;
    }

    private readonly AppSettings _settings;
    private readonly Func<FlyoutState> _getState;
    private readonly Action<EqTarget> _tryEq;
    private readonly ObservableCollection<AppProfile> _profiles;
    private readonly ObservableCollection<EqProfile> _eqProfiles;
    private readonly Dictionary<string, TextBox> _hotkeyBoxes = [];
    private readonly Slider[] _gainSliders = new Slider[EqProfileFormat.BandRanges.Count];
    private readonly TextBlock[] _frequencyLabels = new TextBlock[EqProfileFormat.BandRanges.Count];
    private readonly IReadOnlyList<FlyoutEqMode> _presets;
    private AppProfile? _profile;
    private EqProfile? _eq;
    private bool _loading;

    public ProfilesDialog(AppSettings settings, Func<FlyoutState> getState, Action<EqTarget> tryEq)
    {
        _settings = settings;
        _getState = getState;
        _tryEq = tryEq;
        _profiles = new ObservableCollection<AppProfile>(Clone(settings.AppProfiles));
        _eqProfiles = new ObservableCollection<EqProfile>(Clone(settings.EqProfiles));

        FlyoutEqualizerState eq = getState().Equalizer;
        _presets = eq.Modes.Count > 0
            ? eq.Modes.Where(m => m.Index != eq.AdvancedIndex).ToList()
            : new[] { "Balanced", "More Bass", "More Treble", "Voice", "Custom" }.Select((n, i) => new FlyoutEqMode(i, n, false)).ToList();

        _loading = true;
        InitializeComponent();
        SourceInitialized += (_, _) => NativeWindowChrome.ApplyThemeFrame(this, settings.IsLightTheme);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        };

        BuildChoices();
        BuildBandSliders();
        BuildHotkeyRows();
        ProfilesEnabledCheck.IsChecked = settings.AppProfilesEnabled;
        HotkeysEnabledCheck.IsChecked = settings.GlobalHotkeysEnabled;
        ProfilesList.ItemsSource = _profiles;
        EqList.ItemsSource = _eqProfiles;
        _loading = false;

        ProgramsTab.IsChecked = true;
        ProfilesList.SelectedIndex = _profiles.Count > 0 ? 0 : -1;
        EqList.SelectedIndex = _eqProfiles.Count > 0 ? 0 : -1;
        ShowProfile();
        ShowEq();
    }

    private static List<TItem> Clone<TItem>(List<TItem> source) =>
        JsonSerializer.Deserialize<List<TItem>>(JsonSerializer.Serialize(source)) ?? [];

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        CommitProfile();
        CommitEq();
        StatusText.Text = "";
        ProgramsPage.Visibility = ProgramsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        EqPage.Visibility = EqTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HotkeysPage.Visibility = HotkeysTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShowProfile(); // saved EQ names may have changed
    }

    // ---- Program profiles ----

    private void BuildChoices()
    {
        var keep = new Choice(T("Don't change"), null);
        TriggerCombo.ItemsSource = new[]
        {
            new Choice(T("Its window is active"), AppProfile.TriggerForeground),
            new Choice(T("The program is running"), AppProfile.TriggerRunning)
        };
        AncCombo.ItemsSource = new[]
        {
            keep, new Choice(T("Off"), "off"), new Choice(T("Transparency"), "transparency"),
            new Choice(T("Low"), "low"), new Choice(T("Mid"), "mid"), new Choice(T("High"), "high"),
            new Choice(T("Adaptive"), "adaptive")
        };
        BassCombo.ItemsSource = new[] { keep, new Choice(T("Off"), "0") }
            .Concat(Enumerable.Range(1, 5).Select(i => new Choice(T("Level {0}", i), i.ToString()))).ToArray();
        LatencyCombo.ItemsSource = new[] { keep, new Choice(T("On"), "true"), new Choice(T("Off"), "false") };
    }

    private static void Select(ComboBox combo, string? value) =>
        combo.SelectedItem = combo.Items.Cast<Choice>().FirstOrDefault(c => c.Value == value) ?? combo.Items[0];

    private static string? Selected(ComboBox combo) => (combo.SelectedItem as Choice)?.Value;

    private void ShowProfile()
    {
        _profile = ProfilesList.SelectedItem as AppProfile;
        bool any = _profile is not null;
        ProfileEditor.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        NoProfileText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        DeleteProfileButton.IsEnabled = any;
        UpButton.IsEnabled = ProfilesList.SelectedIndex > 0;
        DownButton.IsEnabled = any && ProfilesList.SelectedIndex < _profiles.Count - 1;
        if (_profile is not { } p)
        {
            return;
        }

        EqCombo.ItemsSource = new[] { new Choice(T("Don't change"), null) }
            .Concat(_presets.Select(m => new Choice(T(m.Name), $"preset:{m.Index}")))
            .Concat(_eqProfiles.Select(q => new Choice(T("Saved: {0}", q.Name), $"saved:{q.Id}"))).ToArray();
        ProfileEnabledCheck.IsChecked = p.Enabled;
        ProfileNameBox.Text = p.Name;
        ProgramsBox.Text = p.Programs;
        Select(TriggerCombo, p.Trigger);
        Select(AncCombo, p.Anc);
        Select(BassCombo, p.Bass?.ToString());
        Select(LatencyCombo, p.LowLatency switch { true => "true", false => "false", _ => null });
        Select(EqCombo, p.EqProfileId is { } id ? $"saved:{id}" : p.EqPreset is int n ? $"preset:{n}" : null);
    }

    private void CommitProfile()
    {
        if (_profile is not { } p)
        {
            return;
        }
        p.Enabled = ProfileEnabledCheck.IsChecked == true;
        p.Name = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? T("New profile") : ProfileNameBox.Text.Trim();
        p.Programs = ProgramsBox.Text.Trim();
        p.Trigger = Selected(TriggerCombo) ?? AppProfile.TriggerForeground;
        p.Anc = Selected(AncCombo);
        p.Bass = int.TryParse(Selected(BassCombo), out int bass) ? bass : null;
        p.LowLatency = bool.TryParse(Selected(LatencyCombo), out bool latency) ? latency : null;
        string? eq = Selected(EqCombo);
        p.EqProfileId = eq?.StartsWith("saved:", StringComparison.Ordinal) == true ? eq[6..] : null;
        p.EqPreset = eq?.StartsWith("preset:", StringComparison.Ordinal) == true ? int.Parse(eq[7..]) : null;
        ProfilesList.Items.Refresh();
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _loading = true;
        if (_profile is not null && _profiles.Contains(_profile))
        {
            CommitProfile();
        }
        ShowProfile();
        _loading = false;
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        CommitProfile();
        var profile = new AppProfile { Name = EqProfileFormat.UniqueName(T("New profile"), _profiles.Select(p => p.Name)) };
        _profiles.Add(profile);
        ProfilesList.SelectedItem = profile;
        ProfileNameBox.Focus();
        ProfileNameBox.SelectAll();
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e) => RemoveSelected(ProfilesList, _profiles);

    private static void RemoveSelected<TItem>(System.Windows.Controls.ListBox list, ObservableCollection<TItem> items)
    {
        int i = list.SelectedIndex;
        if (i >= 0)
        {
            items.RemoveAt(i);
            list.SelectedIndex = Math.Min(i, items.Count - 1);
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        int from = ProfilesList.SelectedIndex, to = from + delta;
        if (from < 0 || to < 0 || to >= _profiles.Count)
        {
            return;
        }
        CommitProfile();
        _profiles.Move(from, to);
        ProfilesList.SelectedIndex = to;
        ShowProfile();
    }

    private void AddProgram(string name)
    {
        string text = ProgramsBox.Text.Trim().TrimEnd(',', ';');
        ProgramsBox.Text = text.Length == 0 ? name : $"{text}, {name}";
    }

    private void AddRunning_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddRunningButton, MaxHeight = 420 };
        foreach (string name in ProgramMonitor.GetWindowedPrograms())
        {
            // A TextBlock header keeps underscores in program names from becoming access keys.
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            item.Click += (_, _) => AddProgram(name + ".exe");
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void BrowseProgram_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = T("Programs (*.exe)|*.exe") };
        if (picker.ShowDialog(this) == true)
        {
            AddProgram(Path.GetFileName(picker.FileName));
        }
    }

    // ---- Saved EQ ----

    private void BuildBandSliders()
    {
        for (int i = 0; i < _gainSliders.Length; i++)
        {
            var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11, Text = "0" };
            var label = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11 };
            label.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextMutedBrush");
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = EqProfileFormat.MinGain,
                Maximum = EqProfileFormat.MaxGain,
                TickFrequency = 0.5,
                IsSnapToTickEnabled = true,
                SmallChange = 0.5,
                LargeChange = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 6)
            };
            slider.ValueChanged += (_, _) => value.Text = slider.Value.ToString("+0.0;-0.0;0");
            _gainSliders[i] = slider;
            _frequencyLabels[i] = label;

            var column = new DockPanel();
            DockPanel.SetDock(value, Dock.Top);
            DockPanel.SetDock(label, Dock.Bottom);
            column.Children.Add(value);
            column.Children.Add(label);
            column.Children.Add(slider);
            BandsGrid.Children.Add(column);
        }
    }

    private void ShowEq()
    {
        _eq = EqList.SelectedItem as EqProfile;
        bool any = _eq is not null;
        EqEditor.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        NoEqText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        DeleteEqButton.IsEnabled = any;
        ExportEqButton.IsEnabled = _eqProfiles.Count > 0;
        if (_eq is not { } eq)
        {
            return;
        }
        eq.Bands = EqProfileFormat.Normalize(eq.Bands) ?? EqProfileFormat.FlatBands();
        EqNameBox.Text = eq.Name;
        for (int i = 0; i < _gainSliders.Length; i++)
        {
            _gainSliders[i].Value = eq.Bands[i].Gain;
            double hz = eq.Bands[i].Frequency;
            _frequencyLabels[i].Text = hz >= 1000 ? $"{hz / 1000:0.#} kHz" : $"{hz:0} Hz";
            _gainSliders[i].ToolTip = $"{hz:0} Hz · Q {eq.Bands[i].Quality:0.##}";
        }
    }

    private void CommitEq()
    {
        if (_eq is not { } eq)
        {
            return;
        }
        eq.Name = string.IsNullOrWhiteSpace(EqNameBox.Text) ? T("New EQ") : EqNameBox.Text.Trim();
        eq.Bands = eq.Bands.Select((b, i) => b with { Gain = _gainSliders[i].Value }).ToList();
        EqList.Items.Refresh();
    }

    private void EqList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _loading = true;
        if (_eq is not null && _eqProfiles.Contains(_eq))
        {
            CommitEq();
        }
        ShowEq();
        _loading = false;
    }

    private void NewEq_Click(object sender, RoutedEventArgs e)
    {
        CommitEq();
        var eq = new EqProfile { Name = EqProfileFormat.UniqueName(T("New EQ"), _eqProfiles.Select(p => p.Name)) };
        _eqProfiles.Add(eq);
        EqList.SelectedItem = eq;
        EqNameBox.Focus();
        EqNameBox.SelectAll();
    }

    private void DeleteEq_Click(object sender, RoutedEventArgs e) => RemoveSelected(EqList, _eqProfiles);

    private void TryEq_Click(object sender, RoutedEventArgs e)
    {
        CommitEq();
        if (_eq is null || _getState() is not { IsConnected: true, Equalizer.AdvancedIndex: int advanced })
        {
            StatusText.Text = T("Headphones with the advanced equalizer are not connected.");
            return;
        }
        _tryEq(new EqTarget(advanced, _eq.Bands));
        StatusText.Text = T("Sent to the headphones.");
    }

    private void ReadEq_Click(object sender, RoutedEventArgs e)
    {
        if (_eq is null || EqProfileFormat.Normalize(_getState().Equalizer.AdvancedBands) is not { } bands)
        {
            StatusText.Text = T("Headphones with the advanced equalizer are not connected.");
            return;
        }
        CommitEq();
        _eq.Bands = bands;
        ShowEq();
        StatusText.Text = T("Loaded the equalizer stored in the headphones.");
    }

    private void ImportEq_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = T("EQ profiles (*.json)|*.json") };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            if (!EqProfileFormat.TryImport(File.ReadAllText(picker.FileName), out List<EqProfile> imported))
            {
                StatusText.Text = T("This file is not a valid EQ profile export.");
                return;
            }
            CommitEq();
            foreach (EqProfile eq in imported)
            {
                eq.Name = EqProfileFormat.UniqueName(eq.Name, _eqProfiles.Select(p => p.Name));
                _eqProfiles.Add(eq);
            }
            EqList.SelectedItem = imported[0];
            StatusText.Text = T("Imported profiles: {0}", imported.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = T("The file could not be opened or saved: {0}", ex.Message);
        }
    }

    private void ExportEq_Click(object sender, RoutedEventArgs e)
    {
        CommitEq();
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = T("EQ profiles (*.json)|*.json"), FileName = "nothing-ear-eq.json" };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            File.WriteAllText(picker.FileName, EqProfileFormat.Export(_eqProfiles));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = T("The file could not be opened or saved: {0}", ex.Message);
        }
    }

    // ---- Shortcuts ----

    private void BuildHotkeyRows()
    {
        foreach ((string id, string label, _) in HotkeyActions.All)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            var text = new TextBlock { Text = T(label), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var box = new TextBox
            {
                Style = (Style)FindResource("Field"),
                IsReadOnly = true,
                Text = HotkeyActions.Resolve(_settings.Hotkeys, id)
            };
            box.PreviewKeyDown += HotkeyBox_PreviewKeyDown;
            Grid.SetColumn(box, 1);
            row.Children.Add(text);
            row.Children.Add(box);
            HotkeyRows.Children.Add(row);
            _hotkeyBoxes[id] = box;
        }
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.None && key is Key.Tab or Key.Escape)
        {
            return;
        }
        e.Handled = true;
        var box = (TextBox)sender;
        if (key is Key.Delete or Key.Back)
        {
            box.Text = "";
            return;
        }
        // WPF's ModifierKeys values match the Win32 MOD_* flags.
        if (HotkeyGesture.Create((uint)Keyboard.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key)) is { } gesture)
        {
            box.Text = gesture.ToString();
        }
    }

    private void RestoreHotkeys_Click(object sender, RoutedEventArgs e)
    {
        foreach ((string id, _, string shortcut) in HotkeyActions.All)
        {
            _hotkeyBoxes[id].Text = shortcut;
        }
    }

    // ---- Save ----

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitProfile();
        CommitEq();

        if (_profiles.FirstOrDefault(p => p.Enabled && !p.ProgramNames().Any()) is { } incomplete)
        {
            ProgramsTab.IsChecked = true;
            ProfilesList.SelectedItem = incomplete;
            StatusText.Text = T("Every profile needs at least one program: {0}", incomplete.Name);
            return;
        }
        string? duplicate = _hotkeyBoxes.Values.Select(b => b.Text).Where(t => t.Length > 0)
            .GroupBy(t => t).FirstOrDefault(g => g.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            HotkeysTab.IsChecked = true;
            StatusText.Text = T("Shortcut {0} is used twice.", duplicate);
            return;
        }

        _settings.AppProfilesEnabled = ProfilesEnabledCheck.IsChecked == true;
        _settings.GlobalHotkeysEnabled = HotkeysEnabledCheck.IsChecked == true;
        _settings.AppProfiles = _profiles.ToList();
        _settings.EqProfiles = _eqProfiles.ToList();
        _settings.Hotkeys = _hotkeyBoxes.ToDictionary(b => b.Key, b => b.Value.Text);
        DialogResult = true;
    }
}
