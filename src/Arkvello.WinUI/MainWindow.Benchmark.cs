using System.Collections.Concurrent;
using System.Text;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Arkvello;

public sealed partial class MainWindow
{
    private async void OnBenchmark(object sender, RoutedEventArgs e) =>
        await ShowBenchmark(sender is MenuFlyoutItem { Tag: "Total" });

    private async Task ShowBenchmark(bool total, uint milliseconds = 4000)
    {
        if (!SelectionReady || currentDialog != null) return;
        int mode = total ? 1 : 0;
        int processorCount = Environment.ProcessorCount;
        var threads = new NumberBox
        {
            Header = "Потоки", Minimum = 1, Maximum = Math.Min(4096, processorCount * 2), Value = Math.Min(4, processorCount),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var dictionary = new ComboBox { Header = "Словарь", HorizontalAlignment = HorizontalAlignment.Stretch };
        // The upstream dialog offers powers of two and the steps between them.
        for (int step = 34; step <= 62; step++)
        {
            ulong bytes = (2UL + (uint)(step & 1)) << (step / 2);
            dictionary.Items.Add(new ComboBoxItem
            {
                Content = bytes < 1048576 ? $"{bytes >> 10} КиБ" : $"{bytes / 1048576d:0.#} МиБ",
                Tag = bytes
            });
        }
        dictionary.SelectedIndex = 10; // 8 MiB
        var passes = new NumberBox
        {
            Header = "Проходы", Minimum = 1, Maximum = 10, Value = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var settings = new Grid { ColumnSpacing = 12 };
        foreach (var control in new FrameworkElement[] { threads, dictionary, passes })
        {
            Grid.SetColumn(control, settings.ColumnDefinitions.Count);
            settings.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
            settings.Children.Add(control);
        }
        var memory = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var start = new Button { Content = "Запустить" };
        var stop = new Button { Content = "Остановить", IsEnabled = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(start);
        buttons.Children.Add(stop);
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var log = new TextBox
        {
            Header = "Журнал 7-Zip", AcceptsReturn = true, IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
            Height = 190, TextWrapping = TextWrapping.NoWrap
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(log, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(log, ScrollBarVisibility.Auto);
        var body = new StackPanel { Spacing = 10 };
        foreach (var element in new UIElement[] { settings, memory, buttons, status, result, log }) body.Children.Add(element);
        var dialog = NewDialog(total ? "Тест всех методов" : "Тест производительности", body, close: "Закрыть");
        dialog.Resources["ContentDialogMaxWidth"] = 760d;
        dialog.Opened += (_, _) => start.Focus(FocusState.Programmatic);

        ArchiveJob? running = null;
        bool closeAfterStop = false;
        uint ThreadCount() => double.IsFinite(threads.Value) ? (uint)Math.Clamp(threads.Value, 1, threads.Maximum) : 1;
        ulong DictionarySize() => (ulong)((ComboBoxItem)dictionary.SelectedItem).Tag;
        void UpdateMemory()
        {
            ulong estimate = NativeApi.av_bench_memory(ThreadCount(), DictionarySize(), mode);
            memory.Text = $"Оценка памяти: {estimate / 1048576d:N0} МиБ";
        }
        void Stop()
        {
            running?.Cancel();
            stop.IsEnabled = false;
            status.Text = "Остановка теста…";
        }
        threads.ValueChanged += (_, _) => UpdateMemory();
        dictionary.SelectionChanged += (_, _) => UpdateMemory();
        stop.Click += (_, _) => Stop();
        dialog.Closing += (_, e) =>
        {
            if (running == null) return;
            e.Cancel = true;
            closeAfterStop = true;
            Stop();
        };
        try { UpdateMemory(); }
        catch (Exception error) { ShowError(error.Message); return; }

        start.Click += async (_, _) =>
        {
            if (running != null) return;
            var events = new ConcurrentQueue<ArchiveEvent>();
            var text = new StringBuilder();
            var encode = new List<ArchiveEvent>();
            var decode = new List<ArchiveEvent>();
            void RefreshOutput()
            {
                bool logChanged = false;
                bool samplesChanged = false;
                while (events.TryDequeue(out var e))
                {
                    if (e.Kind == ArchiveEventKind.BenchmarkLog)
                    {
                        text.AppendLine(e.Path1);
                        logChanged = true;
                    }
                    else
                    {
                        (e.Code == 0 ? encode : decode).Add(e);
                        samplesChanged = true;
                    }
                }
                if (logChanged) log.Text = text.ToString();
                if (samplesChanged)
                {
                    result.Text = string.Join("\n", new[] { FormatBenchmarkSample("Сжатие", encode), FormatBenchmarkSample("Распаковка", decode) }
                        .Where(line => line.Length != 0));
                }
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += (_, _) => RefreshOutput();
            uint threadCount = ThreadCount();
            ulong dictionarySize = DictionarySize();
            int passCount = double.IsFinite(passes.Value) ? (int)Math.Clamp(passes.Value, 1, 10) : 1;
            start.IsEnabled = threads.IsEnabled = dictionary.IsEnabled = passes.IsEnabled = false;
            stop.IsEnabled = true;
            result.Text = log.Text = "";
            status.Text = "Подготовка теста…";
            try
            {
                using var job = new ArchiveJob(e => { events.Enqueue(e); return new(); });
                running = job;
                timer.Start();
                int hr = await Task.Run(() =>
                {
                    for (int pass = 1; pass <= passCount; pass++)
                    {
                        events.Enqueue(new(ArchiveEventKind.BenchmarkLog, 0, 0, 0, 0, 0, 0, 0, 0, 0, $"Проход {pass}/{passCount}", ""));
                        int code = NativeApi.av_bench(job, threadCount, dictionarySize, milliseconds, mode);
                        if (code != 0) return code;
                    }
                    return 0;
                });
                if (job.CallbackError is { } callbackError) throw callbackError;
                status.Text = hr switch
                {
                    0 => "Тест завершён.",
                    unchecked((int)0x80004004) => "Тест остановлен.",
                    unchecked((int)0x8007000E) => "Недостаточно памяти. Уменьшите словарь или число потоков.",
                    _ => $"Тест завершился с ошибкой (0x{hr:X8})."
                };
            }
            catch (Exception error) { status.Text = error.Message; }
            finally
            {
                timer.Stop();
                running = null;
                RefreshOutput();
                stop.IsEnabled = false;
                start.IsEnabled = threads.IsEnabled = dictionary.IsEnabled = passes.IsEnabled = true;
                start.Content = "Повторить";
                if (closeAfterStop || closing) dialog.Hide();
            }
        };
        configuring = true;
        try { await dialog.ShowAsync(); }
        finally { configuring = false; }
        if (!closing) FocusFileList();
    }

    private static string FormatBenchmarkSample(string phase, IReadOnlyList<ArchiveEvent> samples) =>
        samples.Count == 0 ? "" : $"{phase} · {samples.Average(e => (double)e.Size1) / 1024:N0} КиБ/с · " +
            $"{samples.Average(e => (double)e.Size2) / 1000000:N0} MIPS · " +
            $"{samples.Average(e => (double)e.Time1) / 1000000:N0} MIPS на 100% ЦП · {samples.Average(e => (double)e.Completed):N0}% ЦП";
}
