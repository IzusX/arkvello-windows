using Arkvello.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private readonly bool shellAction = Environment.GetCommandLineArgs() is [_, "--shell", ..];

    private async Task LaunchShellAction(string[] args)
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        double scale = Root.XamlRoot.RasterizationScale;
        int width = Math.Min(work.Width, (int)(660 * scale));
        int height = Math.Min(work.Height, (int)((args.ElementAtOrDefault(2) is "add" or "extract" ? 760 : 560) * scale));
        AppWindow.MoveAndResize(new(area.OuterBounds.X + work.X + (work.Width - width) / 2,
            area.OuterBounds.Y + work.Y + (work.Height - height) / 2, width, height));
        try
        {
            if (NativeDependencies.Check(AppContext.BaseDirectory) is { } issue) throw new IOException(issue);
            if (args.Length < 4) throw new ArgumentException("Не переданы файлы для операции.");
            if (!closing) await RunShellAction(args[2], args[3..]);
        }
        catch (Exception error) { ShowError(error.Message); }
        if (closing) return;
        if (Notice.IsOpen)
        {
            Environment.ExitCode = 2;
            await NewDialog("Не удалось выполнить действие", new TextBlock
            {
                Text = Notice.Message, MaxWidth = 440, TextWrapping = TextWrapping.Wrap
            }, close: "Закрыть").ShowAsync();
        }
        if (!closing) Close();
    }

    private async Task RunShellAction(string verb, string[] paths)
    {
        if (paths.Length == 0 || paths.Any(p => !Path.IsPathFullyQualified(p)))
            throw new ArgumentException("Выберите файлы или папки с полными путями.");
        paths = paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToArray();
        string folder = Path.GetDirectoryName(paths[0]) ?? throw new IOException("Выберите файлы или папки на диске.");
        if (paths.Any(p => !string.Equals(Path.GetDirectoryName(p), folder, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Выберите элементы из одной папки.");
        var attributes = await Task.Run(() => paths.Select(File.GetAttributes).ToArray());
        if (closing) return;
        bool folders = attributes.Any(a => a.HasFlag(FileAttributes.Directory));
        if (folders && verb is not ("add" or "7z" or "zip" or "hash" or "checksum"))
            throw new IOException("Для этой операции выберите только файлы.");
        if (shellAction) activePanel.Directory = folder;
        string stem = paths.Length == 1 ? folders ? Path.GetFileName(paths[0]) : Path.GetFileNameWithoutExtension(paths[0])
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (string.IsNullOrWhiteSpace(stem)) stem = "Archive";

        switch (verb)
        {
            case "add":
            case "7z":
            case "zip":
                string output = Path.Combine(folder, stem + "." + verb);
                bool configure = verb == "add" || File.Exists(output) || Directory.Exists(output);
                if (configure && verb != "add") lastArchiveFormat = verb;
                ArchiveWriteRequest? write = configure
                    ? await ConfigureArchiveWrite(paths, paths.Length == 1 && !folders,
                        attributes.All(a => !a.HasFlag(FileAttributes.ReparsePoint)))
                    : new(output, verb, paths, new Dictionary<string, string>(), []);
                if (write != null && !closing) await WriteArchive(write);
                break;
            case "extract":
            case "here":
            case "to":
            case "test":
                bool test = verb == "test";
                var request = verb == "extract"
                    ? await ConfigureExtraction(paths.Length > 1 ? folder : Path.Combine(folder, ExtractedFolderName(paths[0])),
                        paths.Length > 1, "", paths.Length, false)
                    : new ExtractionRequest(folder, new(), null, verb == "to", verb == "to");
                if (request != null && !closing)
                    await RunOperation(test ? "Проверка архива" : "Извлечение",
                        job => ExtractFiles(paths, request, test, job), showSuccess: test || !shellAction, initialPassword: request.Password);
                break;
            case "hash":
                FileHashSummary? summary = null;
                var result = await RunOperation("Контрольные суммы", job =>
                {
                    var calculated = FileSystemOperations.CalculateHashes(folder, paths, "*", job);
                    summary = calculated.Summary;
                    return calculated.Result;
                }, showSuccess: false, delayProgress: true);
                if (!closing && result?.Succeeded == true && summary != null) await ShowHashSummary(summary);
                break;
            case "checksum":
                string manifest = Path.Combine(folder, (paths.Length == 1 ? Path.GetFileName(paths[0]) : "checksums") + ".sha256");
                await RunOperation("Создание файла SHA-256", job => ChecksumFiles.Create(manifest, paths, job), showSuccess: !shellAction);
                break;
            case "verify" when paths.Length == 1:
                await RunOperation("Проверка файла контрольных сумм", job => ChecksumFiles.Verify(paths[0], job));
                break;
            default: throw new ArgumentException("Неизвестная команда Проводника или неподходящее выделение.");
        }
    }
}
