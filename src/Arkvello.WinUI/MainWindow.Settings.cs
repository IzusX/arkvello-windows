using System.Globalization;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Arkvello;

public sealed partial class MainWindow
{
    private const ulong BytesPerMiB = 1 << 20;
    private ulong extractionMemoryLimit = ulong.MaxValue;
    private bool realFileIcons = true;
    private bool gridLines;
    private bool singleClick;

    private void ApplyListOptions(WindowPreferences settings)
    {
        singleClick = settings.SingleClick;
        CommandBand.Visibility = settings.ShowCommands ? Visibility.Visible : Visibility.Collapsed;
        StatusBand.Visibility = settings.ShowStatus ? Visibility.Visible : Visibility.Collapsed;
    }
    private WorkFolder archiveWorkFolder = new();
    private string viewerCommand = "";
    private string editorCommand = "";
    private string diffCommand = "";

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
        var click = new CheckBox { Content = "Открывать одним щелчком", IsChecked = singleClick };
        var commands = new CheckBox { Content = "Панель команд", IsChecked = CommandBand.Visibility == Visibility.Visible };
        var status = new CheckBox { Content = "Строка состояния", IsChecked = StatusBand.Visibility == Visibility.Visible };
        var lines = new CheckBox { Content = "Линии сетки в таблице", IsChecked = gridLines };
        var refresh = new CheckBox { Content = "Автоматически обновлять список файлов", IsChecked = autoRefresh };
        var memory = new TextBox
        {
            Header = "Предел памяти распаковки, МиБ", PlaceholderText = "Пусто — по умолчанию",
            Text = extractionMemoryLimit == ulong.MaxValue ? "" : ((decimal)extractionMemoryLimit / BytesPerMiB).ToString(CultureInfo.CurrentCulture)
        };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var workMode = new ComboBox { Header = "Рабочая папка", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (label, mode) in new[]
        {
            ("Системная временная папка", WorkFolderMode.System), ("Папка исходного архива", WorkFolderMode.Current),
            ("Указанная папка", WorkFolderMode.Custom)
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = mode };
            workMode.Items.Add(item);
            if (mode == archiveWorkFolder.Mode) workMode.SelectedItem = item;
        }
        workMode.SelectedItem ??= workMode.Items[0];
        WorkFolderMode SelectedWorkMode() => (WorkFolderMode)((ComboBoxItem)workMode.SelectedItem).Tag;
        var workPath = new TextBox { Header = "Путь к рабочей папке", Text = archiveWorkFolder.Folder };
        var workRow = AddSettingsPicker(workPath, PickFolder, error);
        workMode.SelectionChanged += (_, _) => workRow.Visibility =
            SelectedWorkMode() == WorkFolderMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        workRow.Visibility = SelectedWorkMode() == WorkFolderMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        var removable = new CheckBox
        {
            Content = "Применять выбор только для съёмных дисков и CD/DVD",
            IsChecked = archiveWorkFolder.RemovableOnly
        };
        var viewer = new TextBox { Header = "Программа просмотра (F3)", Text = viewerCommand, PlaceholderText = "Блокнот" };
        var editor = new TextBox { Header = "Редактор (F4)", Text = editorCommand, PlaceholderText = "Блокнот" };
        var diff = new TextBox { Header = "Программа сравнения", Text = diffCommand };
        var fields = new StackPanel { Spacing = 8 };
        foreach (var control in new UIElement[]
        {
            theme, scale, icons, lines, click, commands, status, refresh, memory, workMode, workRow, removable,
            AddSettingsPicker(viewer, PickExecutable, error), AddSettingsPicker(editor, PickExecutable, error),
            AddSettingsPicker(diff, PickExecutable, error)
        }) fields.Children.Add(control);
        var body = new Grid { RowSpacing = 8, MaxHeight = 440 };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new(1, GridUnitType.Star) });
        var scroll = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        body.Children.Add(error);
        body.Children.Add(scroll);
        var dialog = NewDialog("Настройки", body, "Применить", "Отмена");

        WindowPreferences? saved = null;
        dialog.PrimaryButtonClick += (sender, args) =>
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
            if (SelectedWorkMode() == WorkFolderMode.Custom &&
                (!WorkFolder.IsValidPath(workPath.Text.Trim()) || File.Exists(workPath.Text.Trim())))
            {
                error.Message = "Введите полный путь к рабочей папке.";
                error.IsOpen = true;
                args.Cancel = true;
                workPath.Focus(FocusState.Programmatic);
                workPath.StartBringIntoView();
                return;
            }
            foreach (var field in new[] { viewer, editor, diff })
            {
                if (string.IsNullOrWhiteSpace(field.Text) || ExternalApplication.TryParse(field.Text, out _)) continue;
                error.Message = "Укажите полный путь к программе. При наличии аргументов заключите путь в кавычки.";
                error.IsOpen = true;
                args.Cancel = true;
                field.Focus(FocusState.Programmatic);
                field.StartBringIntoView();
                return;
            }
            var preferences = CaptureWindowPreferences(twoPanels) with
            {
                Theme = ((ElementTheme)((ComboBoxItem)theme.SelectedItem).Tag).ToString(),
                ScalePercent = (int)((ComboBoxItem)scale.SelectedItem).Tag,
                ExtractionMemoryLimit = limit,
                RealFileIcons = icons.IsChecked == true,
                GridLines = lines.IsChecked == true,
                SingleClick = click.IsChecked == true,
                ShowCommands = commands.IsChecked == true,
                ShowStatus = status.IsChecked == true,
                AutoRefresh = refresh.IsChecked == true,
                ArchiveWorkFolder = new(SelectedWorkMode(), workPath.Text.Trim(), removable.IsChecked == true),
                Viewer = viewer.Text.Trim(),
                Editor = editor.Text.Trim(),
                Diff = diff.Text.Trim()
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
            ApplyListOptions(saved);
            extractionMemoryLimit = saved.ExtractionMemoryLimit!.Value;
            archiveWorkFolder = saved.ArchiveWorkFolder!;
            viewerCommand = saved.Viewer!;
            editorCommand = saved.Editor!;
            diffCommand = saved.Diff!;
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

    private void InitSettingsPicker(object picker) =>
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

    private async Task<string?> PickExecutable()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        InitSettingsPicker(picker);
        return await picker.PickSingleFileAsync() is { } file ? "\"" + file.Path + "\"" : null;
    }

    private static Grid AddSettingsPicker(TextBox field, Func<Task<string?>> pick, InfoBar error)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var button = new Button { Content = "Обзор…", VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(button, $"Обзор — {field.Header}");
        Grid.SetColumn(button, 1);
        row.Children.Add(field);
        row.Children.Add(button);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { if (await pick() is { } value) field.Text = value; }
            catch (Exception failure)
            {
                error.Message = failure.Message;
                error.IsOpen = true;
                error.StartBringIntoView();
            }
            finally { button.IsEnabled = true; }
        };
        return row;
    }
}
