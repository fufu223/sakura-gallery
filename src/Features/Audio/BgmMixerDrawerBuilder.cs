using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PrismShelf.Features.Audio.Engine;

namespace PrismShelf.Features.Audio;

/// <summary>构建原声右侧抽屉中的 6 路氛围混音、输出设备切换、交叉淡入、ReplayGain 与 10 段均衡器面板。</summary>
internal static class BgmMixerDrawerBuilder
{
    private static readonly (string Name, double[] Gains)[] EqPresets =
    [
        ("平直", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ("ACG 人声", [2, 1.5, 0, -1, 1.5, 3, 2.5, 1.5, 1, 0.5]),
        ("交响原声", [3, 2, 1, 0, -0.5, 0, 1, 2, 2.5, 2]),
        ("深夜柔和", [2.5, 2, 1, 0, -1, -1.5, -2, -3, -3.5, -4]),
    ];

    public static StackPanel Build(
        AudioPlaybackController controller,
        Action saveImmediate,
        Action saveDebounced,
        Action refreshChrome,
        Action rebuildDrawer)
    {
        var stack = new StackPanel();
        BuildAmbientSection(stack, controller, saveImmediate, saveDebounced, refreshChrome, rebuildDrawer);
        AddDivider(stack);
        BuildEngineSection(stack, controller, saveImmediate, saveDebounced);
        AddDivider(stack);
        BuildEqSection(stack, controller, saveImmediate, saveDebounced, rebuildDrawer);
        return stack;
    }

    private static void BuildAmbientSection(
        StackPanel stack,
        AudioPlaybackController controller,
        Action saveImmediate,
        Action saveDebounced,
        Action refreshChrome,
        Action rebuildDrawer)
    {
        var chipStyle = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"];
        var bareStyle = (Style)Application.Current.MainWindow.Resources["BareButton"];

        var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (key, label) in new[] { ("read", "雨夜读轻小说"), ("gallery", "午后逛画集"), ("focus", "深夜专注") })
        {
            string captured = key;
            var pBtn = new Button
            {
                Content = label,
                Style = chipStyle,
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 7, 7),
            };
            pBtn.Click += (_, _) =>
            {
                controller.Ambient.ApplyPreset(captured);
                saveImmediate();
                refreshChrome();
                rebuildDrawer();
            };
            presetRow.Children.Add(pBtn);
        }
        stack.Children.Add(presetRow);

        var grid = new UniformGrid { Columns = 2 };
        foreach (var ch in AmbientMixerProvider.Channels)
        {
            string key = ch.Key;
            var cfg = controller.Ambient.GetChannel(key);
            var box = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 8, 8),
            };
            box.SetResourceReference(Border.BackgroundProperty, cfg.Enabled ? "BrandTint" : "CardSoftBg");
            box.SetResourceReference(Border.BorderBrushProperty, cfg.Enabled ? "BrandBlue" : "Hairline");

            var inner = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var volLabel = new TextBlock
            {
                Text = cfg.Enabled ? $"{cfg.Volume}%" : "OFF",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
            };
            volLabel.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            DockPanel.SetDock(volLabel, Dock.Right);
            top.Children.Add(volLabel);

            var toggle = new Button
            {
                Content = ch.Label,
                Style = bareStyle,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
            };
            toggle.SetResourceReference(Control.ForegroundProperty, "InkPrimary");
            toggle.Click += (_, _) =>
            {
                controller.Ambient.ToggleChannel(key);
                saveImmediate();
                refreshChrome();
                rebuildDrawer();
            };
            top.Children.Add(toggle);
            inner.Children.Add(top);

            var slider = new Slider { Minimum = 0, Maximum = 100, Value = cfg.Volume };
            slider.ValueChanged += (_, args) =>
            {
                int vol = (int)Math.Round(args.NewValue);
                controller.Ambient.SetChannelVolume(key, vol);
                volLabel.Text = controller.Ambient.GetChannel(key).Enabled ? $"{vol}%" : "OFF";
                saveDebounced();
                refreshChrome();
            };
            inner.Children.Add(slider);
            box.Child = inner;
            grid.Children.Add(box);
        }
        stack.Children.Add(grid);
    }

    private static void BuildEngineSection(
        StackPanel stack,
        AudioPlaybackController controller,
        Action saveImmediate,
        Action saveDebounced)
    {
        stack.Children.Add(MakeHeading("音频输出与无缝播控"));

        var devLabel = new TextBlock { Text = "输出设备（WASAPI）", FontSize = 11.5, Margin = new Thickness(0, 4, 0, 5) };
        devLabel.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
        stack.Children.Add(devLabel);

        var devices = controller.ListOutputDevices();
        var combo = new ComboBox
        {
            ItemsSource = devices,
            DisplayMemberPath = nameof(AudioOutputDeviceInfo.FriendlyName),
            SelectedValuePath = nameof(AudioOutputDeviceInfo.Id),
            SelectedValue = controller.OutputDeviceId,
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (combo.SelectedIndex < 0 && devices.Count > 0) combo.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(combo, "AtelierBgmDeviceCombo");

        var exclCheck = new CheckBox
        {
            Content = "WASAPI 独占模式（失败自动回退共享模式）",
            IsChecked = controller.WasapiExclusive,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 8),
        };
        exclCheck.SetResourceReference(Control.ForegroundProperty, "InkSecondary");

        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is AudioOutputDeviceInfo info)
            {
                controller.SetOutputDevice(info.Id, exclCheck.IsChecked == true);
                saveImmediate();
            }
        };
        exclCheck.Checked += (_, _) => { controller.SetOutputDevice(controller.OutputDeviceId, true); saveImmediate(); };
        exclCheck.Unchecked += (_, _) => { controller.SetOutputDevice(controller.OutputDeviceId, false); saveImmediate(); };
        stack.Children.Add(combo);
        stack.Children.Add(exclCheck);

        var rgCheck = new CheckBox
        {
            Content = "启用 ReplayGain 音量平衡（防削波）",
            IsChecked = controller.ReplayGainEnabled,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 10),
        };
        rgCheck.SetResourceReference(Control.ForegroundProperty, "InkSecondary");
        rgCheck.Checked += (_, _) => { controller.SetReplayGain(true); saveImmediate(); };
        rgCheck.Unchecked += (_, _) => { controller.SetReplayGain(false); saveImmediate(); };
        stack.Children.Add(rgCheck);

        var xfadeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var xfadeVal = new TextBlock
        {
            Text = controller.CrossfadeSeconds <= 0.05 ? "关闭（无间隙）" : $"{controller.CrossfadeSeconds:0.0} 秒",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
        };
        xfadeVal.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        DockPanel.SetDock(xfadeVal, Dock.Right);
        xfadeRow.Children.Add(xfadeVal);
        var xfadeLabel = new TextBlock { Text = "交叉淡入淡出", FontSize = 11.5 };
        xfadeLabel.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
        xfadeRow.Children.Add(xfadeLabel);
        stack.Children.Add(xfadeRow);

        var xfadeSlider = new Slider { Minimum = 0, Maximum = 8, TickFrequency = 0.5, IsSnapToTickEnabled = true, Value = controller.CrossfadeSeconds };
        xfadeSlider.ValueChanged += (_, args) =>
        {
            controller.SetCrossfade(args.NewValue);
            xfadeVal.Text = args.NewValue <= 0.05 ? "关闭（无间隙）" : $"{args.NewValue:0.0} 秒";
            saveDebounced();
        };
        stack.Children.Add(xfadeSlider);
    }

    private static void BuildEqSection(
        StackPanel stack,
        AudioPlaybackController controller,
        Action saveImmediate,
        Action saveDebounced,
        Action rebuildDrawer)
    {
        var chipStyle = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"];
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var eqToggle = new CheckBox
        {
            Content = "启用",
            IsChecked = controller.EqEnabled,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
        };
        eqToggle.SetResourceReference(Control.ForegroundProperty, "InkSecondary");
        eqToggle.Checked += (_, _) => { controller.SetEqEnabled(true); saveImmediate(); };
        eqToggle.Unchecked += (_, _) => { controller.SetEqEnabled(false); saveImmediate(); };
        DockPanel.SetDock(eqToggle, Dock.Right);
        header.Children.Add(eqToggle);
        header.Children.Add(MakeHeading("10 段参量均衡器（±12 dB）"));
        stack.Children.Add(header);

        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (name, gains) in EqPresets)
        {
            var captured = gains;
            var btn = new Button
            {
                Content = name,
                Style = chipStyle,
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 6),
            };
            btn.Click += (_, _) =>
            {
                controller.SetEqAllBands(captured);
                controller.SetEqEnabled(captured.Any(g => Math.Abs(g) > 0.05));
                saveImmediate();
                rebuildDrawer();
            };
            presets.Children.Add(btn);
        }
        stack.Children.Add(presets);

        double[] currentBands = controller.EqBands;
        var bandsGrid = new UniformGrid { Columns = 10, Margin = new Thickness(0, 4, 0, 4) };
        for (int i = 0; i < 10; i++)
        {
            int idx = i;
            var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var dbText = new TextBlock
            {
                Text = FormatDb(currentBands[i]),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 8.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4),
            };
            dbText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Height = 96,
                Minimum = -12,
                Maximum = 12,
                Value = currentBands[i],
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            slider.ValueChanged += (_, args) =>
            {
                double val = Math.Round(args.NewValue * 2) / 2.0;
                controller.SetEqBand(idx, val);
                dbText.Text = FormatDb(val);
                saveDebounced();
            };
            var freqText = new TextBlock
            {
                Text = Equalizer10BandSampleProvider.BandLabels[i],
                FontFamily = new FontFamily("Consolas"),
                FontSize = 8.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            };
            freqText.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
            col.Children.Add(dbText);
            col.Children.Add(slider);
            col.Children.Add(freqText);
            bandsGrid.Children.Add(col);
        }
        stack.Children.Add(bandsGrid);
    }

    private static string FormatDb(double db) =>
        Math.Abs(db) < 0.05 ? "0" : db > 0 ? $"+{db:0.#}" : $"{db:0.#}";

    private static TextBlock MakeHeading(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        return tb;
    }

    private static void AddDivider(StackPanel stack)
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 12, 0, 12) };
        line.SetResourceReference(Border.BackgroundProperty, "Hairline");
        stack.Children.Add(line);
    }
}
