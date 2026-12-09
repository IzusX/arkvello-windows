namespace Arkvello.Services;

internal sealed class ArchiveTransferBatch
{
    private IDisposable? tracking;
    private ClipboardItem[] tree = [];
    public string? Folder { get; private set; }
    public string[] Items => ArchiveClipboard.RootItems(Folder!, tree);

    public ArchiveResult Prepare(ArchiveSession session, uint[] indices, string prefix, string workFolder,
        TemporaryCopies catalog, string label, ArchiveJob job, bool drag = false)
    {
        var selected = indices.ToHashSet();
        tree = ArchiveClipboard.Describe(session.Entries.Where(entry => selected.Contains(entry.Index)), prefix, job);
        job.ThrowIfCancellationRequested();
        Folder = new ArchiveTemporaryFile("transfer", workFolder).DirectoryPath;
        tracking = catalog.TrackClipboard(Folder, tree, label, session.RootPath, drag);
        var settings = new ArchiveExtractSettings(prefix.Length == 0 ? ArchiveExtractPath.Full : ArchiveExtractPath.Current,
            ArchiveOverwrite.Skip, Streams: false, RelativePrefix: prefix.TrimEnd('/'), RegularFilesOnly: true);
        var result = session.Archive.ExtractInteractive(indices, Folder, job, test: false, settings);
        if (result.HResult == unchecked((int)0x80004001) && result.Issues.Count == 0)
            job.ReportIssue(0, "Поддерживаются обычные файлы и папки. Для ссылок и потоков используйте «Извлечь».");
        if (result.Succeeded) ArchiveClipboard.Verify(Folder, tree, job);
        return new(result.HResult, job.Issues);
    }

    public void Finish(bool preserve)
    {
        try { if (!preserve && Folder != null) ArchiveClipboard.Delete(Folder, tree); }
        finally { tracking?.Dispose(); }
    }
}
