using System.Runtime.InteropServices;
using Arkvello.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Arkvello;

public sealed partial class MainWindow
{
    private bool CanCopyToClipboard => SelectionReady && (FilesystemReady || archiveSession != null) &&
        (list.SelectedItems.Count > 0 || CurrentItem() != null);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetClipboardSequenceNumber();

    private async Task CopyArchiveToClipboard(TemporaryCopies catalog, Action<DataPackage>? publish = null)
    {
        if (!CanCopyToClipboard || archiveSession is not { } session) return;
        var files = OperatedFiles();
        uint[] indices = ArchiveIndices(files);
        if (indices.Length == 0) return;
        string prefix = archivePrefix;
        string label = files.Length == 1 ? files[0].Name : $"Элементов: {files.Length:N0}";
        string? temporary = null;
        ClipboardItem[] tree = [];
        IDisposable? tracking = null;
        bool published = false;
        uint originalClipboard = GetClipboardSequenceNumber();
        try
        {
            var result = await RunOperation("Подготовка файлов для буфера обмена", job =>
            {
                var selected = indices.ToHashSet();
                tree = ArchiveClipboard.Describe(session.Entries.Where(entry => selected.Contains(entry.Index)), prefix, job);
                temporary = new ArchiveTemporaryFile("clipboard", archiveWorkFolder.Resolve(session.RootPath)).DirectoryPath;
                tracking = catalog.TrackClipboard(temporary, tree, label, session.RootPath);
                var settings = new ArchiveExtractSettings(prefix.Length == 0 ? ArchiveExtractPath.Full : ArchiveExtractPath.Current,
                    ArchiveOverwrite.Skip, Streams: false, RelativePrefix: prefix.TrimEnd('/'), RegularFilesOnly: true);
                var extracted = session.Archive.ExtractInteractive(indices, temporary, job, test: false, settings);
                if (extracted.HResult == unchecked((int)0x80004001) && extracted.Issues.Count == 0)
                    job.ReportIssue(0, "В буфер можно копировать обычные файлы и папки. Для ссылок и потоков используйте «Извлечь».");
                if (extracted.Succeeded) ArchiveClipboard.Verify(temporary, tree, job);
                return new(extracted.HResult, job.Issues);
            }, showSuccess: false, delayProgress: true, cancellationMessage: "Буфер обмена не изменился.");
            if (closing || result?.Succeeded != true || temporary == null) return;

            configuring = true;
            UpdateStatus();
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetStorageItems(await StorageItems(ArchiveClipboard.RootItems(temporary, tree)), readOnly: true);
            if (closing) return;
            if (publish == null)
            {
                if (GetClipboardSequenceNumber() != originalClipboard)
                    throw new IOException("Содержимое буфера обмена изменилось во время подготовки файлов. Повторите копирование.");
                Clipboard.SetContent(package);
                published = true;
                Clipboard.Flush();
            }
            else
            {
                publish(package);
                published = true;
            }
            Status.Text = $"Скопировано в буфер: {files.Length:N0}.";
        }
        catch (Exception error) { if (!closing) ShowError(error.Message); }
        finally
        {
            if (!published && temporary != null)
            {
                try { ArchiveClipboard.Delete(temporary, tree); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (!closing) ShowError("Не удалось удалить временную папку: " + temporary + "\n" + error.Message);
                }
            }
            tracking?.Dispose();
            configuring = false;
            UpdateFileCommands();
            if (closing) Close();
        }
    }

    private static async Task<bool> ClipboardUsesCopy(TemporaryCopy copy)
    {
        if (copy.ClipboardTree == null) return false;
        var data = Clipboard.GetContent();
        if (!data.Contains(StandardDataFormats.StorageItems)) return false;
        var items = await data.GetStorageItemsAsync();
        string prefix = Path.TrimEndingDirectorySeparator(copy.Folder) + Path.DirectorySeparatorChar;
        return items.Any(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
