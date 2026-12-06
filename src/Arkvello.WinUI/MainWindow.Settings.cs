using System.Globalization;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private const ulong BytesPerMiB = 1 << 20;
    private ulong extractionMemoryLimit = ulong.MaxValue;
    private bool realFileIcons = true;
    private bool gridLines;

    private async void OnSettings(object sender, RoutedEventArgs e) => await ShowSettings();

    private async Task ShowSettings()
    {
        if (!SelectionReady || currentDialog != null) return;
        var theme = new ComboBox { Header = "Тема", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (label, value) in new[]
        {
            ("Системная", ElementTheme.Default), ("Светлая", ElementTheme.Light), ("Тёмная", ElementTheme.Dark)
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            theme.Items.Add(item);
            if (value == WindowHost.RequestedTheme) theme.SelectedItem = item;
        }
        var scale = new ComboBox { Header = "Масштаб основного окна", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (int percent in InterfaceScale.Percentages)
        {
            var item = new ComboBoxItem { Content = percent + "%", Tag = percent };
            scale.Items.Add(item);
            if (percent == scalePercent) scale.SelectedItem = item;
        }
        var icons = new CheckBox { Content = "Значки файлов из Проводника", IsChecked = realFileIcons };
        var lines = new CheckBox { Content = "Линии сетки в таблице", IsChecked = gridLines };
        var refresh = new CheckBox { Content = "Автоматически обновлять список файлов", IsChecked = autoRefresh };
        var memory = new TextBox
        {
            Header = "Предел памяти распаковки, МиБ", PlaceholderText = "Пусто — по умолчанию",
            Text = extractionMemoryLimit == ulong.MaxValue ? "" : ((decimal)extractionMemoryLimit / BytesPerMiB).ToString(CultureInfo.CurrentCulture)
        };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var fields = new StackPanel { Spacing = 8 };
        foreach (var control in new UIElement[] { theme, scale, icons, lines, refresh, memory, error }) fields.Children.Add(control);
        var body = new ScrollViewer { Content = fields, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = NewDialog("Настройки", body, "Применить", "Отмена");

        WindowPreferences? saved = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            ulong limit = ulong.MaxValue;
            if (!string.IsNullOrWhiteSpace(memory.Text))
            {
                if (!decimal.TryParse(memory.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite |
                        NumberStyles.AllowTrailingWhite, CultureInfo.CurrentCulture, out decimal amount) ||
                    amount <= 0 || amount >= (decimal)ulong.MaxValue / BytesPerMiB ||
                    amount * BytesPerMiB % 1 != 0)
                {
                    error.Message = "Введите положительный предел в МиБ или оставьте поле пустым.";
                    error.IsOpen = true;
                    args.Cancel = true;
                    memory.Focus(FocusState.Programmatic);
                    return;
                }
                limit = (ulong)(amount * BytesPerMiB);
            }
            var preferences = CaptureWindowPreferences(twoPanels) with
            {
                Theme = ((ElementTheme)((ComboBoxItem)theme.SelectedItem).Tag).ToString(),
                ScalePercent = (int)((ComboBoxItem)scale.SelectedItem).Tag,
                ExtractionMemoryLimit = limit,
                RealFileIcons = icons.IsChecked == true,
                GridLines = lines.IsChecked == true,
                AutoRefresh = refresh.IsChecked == true
            };
            if (StoreWindowPreferences(preferences)) saved = preferences;
            else
            {
                error.Message = "Не удалось сохранить настройки. Проверьте доступ к папке настроек Arkvello.";
                error.IsOpen = true;
                args.Cancel = true;
            }
        };
        configuring = true;
        ContentDialogResult choice;
        try { choice = await dialog.ShowAsync(); }
        finally { configuring = false; }
        if (closing) return;
        if (choice == ContentDialogResult.Primary && saved != null)
        {
            bool rebuild = realFileIcons != saved.RealFileIcons || gridLines != saved.GridLines;
            realFileIcons = saved.RealFileIcons;
            gridLines = saved.GridLines;
            extractionMemoryLimit = saved.ExtractionMemoryLimit!.Value;
            WindowHost.RequestedTheme = Enum.Parse<ElementTheme>(saved.Theme);
            UpdateThemeMenu();
            RefreshColors();
            ApplyScale(saved.ScalePercent!.Value);
            SetAutoRefresh(saved.AutoRefresh);
            if (rebuild)
            {
                foreach (var pane in panels) BuildList(pane, preserveViewport: true);
            }
        }
        FocusFileList();
    }
}
