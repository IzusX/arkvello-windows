using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Arkvello.Services;

public enum ArchiveOpenMode : uint { Automatic, Single, Parser }
internal enum FileLinkKind : uint { Hard, SymbolicFile, SymbolicFolder, Junction, Wsl }

public enum ArchiveEventKind : uint { Item = 1, Progress, Password, Overwrite, Issue, CurrentPath, Paused, Memory, Column, Property, WriteFormat, PublishBeforeDeleting, Detail, HashSummary, Digest, BenchmarkLog, BenchmarkSample }
public sealed record ArchiveColumn(uint Id, uint Type, string Name);
public sealed record ArchiveDetail(uint Level, ArchiveColumn Column, string Value);
public sealed record ArchiveProperty(uint Type, string Text, ulong Raw)
{
    public object? SortKey => Type switch
    {
        0 => null,
        17 or 18 or 19 or 21 or 11 or 64 => (decimal)Raw,
        16 or 2 or 3 or 20 => (decimal)unchecked((long)Raw),
        4 when float.IsFinite(BitConverter.Int32BitsToSingle((int)Raw)) => (double)BitConverter.Int32BitsToSingle((int)Raw),
        5 when double.IsFinite(BitConverter.Int64BitsToDouble((long)Raw)) => BitConverter.Int64BitsToDouble((long)Raw),
        _ => Text
    };
}
public sealed record ArchiveEvent(ArchiveEventKind Kind, uint Code, uint Index, uint Flags,
    ulong Completed, ulong Total, ulong Size1, ulong Size2, ulong Time1, ulong Time2, string Path1, string Path2);
public sealed record PromptReply(int Value = 0, string? Password = null);
public sealed record ArchiveEntry(uint Index, string Path, bool IsDirectory, ulong? Size, ulong PackedSize, DateTime? Modified);
public sealed record FileDigest(string Method, string Data, string DataAndNames);
public sealed record FileHashSummary(string FirstFile, ulong Files, ulong Folders, ulong Bytes, IReadOnlyList<FileDigest> Digests);
public sealed record ArchiveResult(int HResult, IReadOnlyList<ArchiveEvent> Issues)
{
    public bool Cancelled => HResult == unchecked((int)0x80004004);
    public bool Succeeded => HResult == 0 && Issues.Count == 0;
}
public enum ArchiveExtractPath : uint { Full, Current, Flat, Absolute }
public enum ArchiveOverwrite : uint { Ask, Replace, Skip, RenameIncoming, RenameExisting }
public sealed record ArchiveExtractSettings(ArchiveExtractPath PathMode = ArchiveExtractPath.Full,
    ArchiveOverwrite Overwrite = ArchiveOverwrite.Ask, bool Permissions = false, bool Streams = true,
    string RelativePrefix = "", bool RegularFilesOnly = false);

// The delegate and callback state live as long as the job. Callbacks are
// synchronous on native workers and may not throw across the C ABI.
public sealed class ArchiveJob : SafeHandleZeroOrMinusOneIsInvalid
{
    internal const uint RetryPassword = 1u << 31;
    private readonly NativeApi.Callback callback;
    private readonly Func<ArchiveEvent, PromptReply> handler;
    private readonly List<ArchiveEvent> issues = [];
    private readonly List<ArchiveEntry> items = [];
    private readonly Dictionary<uint, ArchiveProperty> properties = [];
    internal List<ArchiveDetail> Details { get; } = [];
    internal List<ArchiveEvent> HashEvents { get; } = [];
    internal FileHashSummary ReadHashSummary()
    {
        var summary = HashEvents.Single(e => e.Kind == ArchiveEventKind.HashSummary);
        var digests = HashEvents.Where(e => e.Kind == ArchiveEventKind.Digest).GroupBy(e => e.Path1)
            .Select(group => new FileDigest(group.Key, group.Single(e => e.Code == 1).Path2, group.Single(e => e.Code == 2).Path2)).ToArray();
        return new(summary.Path1, summary.Completed, summary.Total, summary.Size1, digests);
    }
    private int passwordRequests;
    private bool retryPassword;
    private bool rememberPassword;
    private string? operationPassword;
    internal IReadOnlyDictionary<uint, ArchiveProperty> Properties => new Dictionary<uint, ArchiveProperty>(properties);
    internal void ResetProperties() => properties.Clear();
    public Exception? CallbackError { get; private set; }
    internal Func<bool>? PublishBeforeDeleting { get; set; }
    private int cancellationRequested;
    public bool CancellationRequested => Volatile.Read(ref cancellationRequested) != 0;
    public void ThrowIfCancellationRequested()
    {
        if (CancellationRequested) throw new OperationCanceledException();
        int result = NativeApi.av_job_check(this);
        if (result == unchecked((int)0x80004004)) throw new OperationCanceledException();
        Marshal.ThrowExceptionForHR(result);
    }
    public IReadOnlyList<ArchiveEvent> Issues { get { lock (issues) return issues.ToArray(); } }
    internal void ReportIssue(uint code, string text)
    {
        lock (issues) issues.Add(new(ArchiveEventKind.Issue, code, 0, 0, 0, 0, 0, 0, 0, 0, text, ""));
    }
    internal void ReportFileProgress(ulong completed, ulong total, string path)
    {
        handler(new(ArchiveEventKind.CurrentPath, 0, 0, 0, 0, 0, 0, 0, 0, 0, path, ""));
        handler(new(ArchiveEventKind.Progress, 0, 0, 0, completed, total, 0, 0, 0, 0, "", ""));
    }
    internal (T? Value, ArchiveResult Result) OpenWithPasswordRetry<T>(Func<(T? Value, ArchiveResult Result)> open)
        where T : class
    {
        int previousIssues = Issues.Count;
        try
        {
            while (true)
            {
                int previousRequests = passwordRequests;
                var opened = open();
                if (opened.Value != null || opened.Result.Cancelled || passwordRequests == previousRequests ||
                    opened.Result.HResult is not (1 or unchecked((int)0x80004005))) return opened;
                lock (issues) issues.RemoveRange(previousIssues, issues.Count - previousIssues);
                retryPassword = true;
            }
        }
        finally { retryPassword = false; }
    }
    internal ArchiveResult ExtractWithPasswordRetry(Func<ArchiveResult> test, Func<ArchiveResult>? extract)
    {
        int previousIssues = Issues.Count;
        rememberPassword = true;
        try
        {
            while (true)
            {
                int previousRequests = passwordRequests;
                var result = test();
                var failures = result.Issues.Skip(previousIssues).ToArray();
                if (result.HResult == 0 && failures.Length == 0)
                    return extract?.Invoke() ?? result;
                if (result.Cancelled || passwordRequests == previousRequests || failures.Length == 0 ||
                    failures.Any(e => (e.Flags & 0x10001u) != 0x10001u || e.Code is not (2 or 3 or 9)))
                    return result;
                lock (issues) issues.RemoveRange(previousIssues, issues.Count - previousIssues);
                operationPassword = null;
                retryPassword = true;
            }
        }
        finally { rememberPassword = retryPassword = false; operationPassword = null; }
    }
    internal IReadOnlyList<ArchiveEntry> Items => items.ToArray();
    internal void ResetItems() => items.Clear();
    public ArchiveJob(Func<ArchiveEvent, PromptReply> handler) : base(true)
    {
        if (NativeApi.av_abi() != NativeApi.Abi) throw new InvalidOperationException("Версия Arkvello.Native.dll не соответствует приложению. Восстановите полную сборку Arkvello.");
        this.handler = handler;
        callback = OnEvent;
        SetHandle(NativeApi.av_job_create(callback, IntPtr.Zero));
        if (IsInvalid) throw new OutOfMemoryException("Cannot create archive job.");
    }
    private int OnEvent(IntPtr context, in NativeApi.Event value, IntPtr reply, uint capacity)
    {
        try
        {
            var e = new ArchiveEvent((ArchiveEventKind)value.Kind, value.Code, value.Index, value.Flags,
                value.Completed, value.Total, value.Size1, value.Size2, value.Time1, value.Time2,
                Marshal.PtrToStringUni(value.Path1) ?? "", Marshal.PtrToStringUni(value.Path2) ?? "");
            if (e.Kind == ArchiveEventKind.Password)
            {
                passwordRequests++;
                if (retryPassword)
                {
                    e = e with { Flags = e.Flags | RetryPassword };
                    retryPassword = false;
                }
            }
            if (e.Kind == ArchiveEventKind.Issue) lock (issues) issues.Add(e);
            if (e.Kind == ArchiveEventKind.Property) properties[e.Index] = new(e.Flags, e.Path1, e.Size1);
            if (e.Kind == ArchiveEventKind.Detail) Details.Add(new(e.Index, new(e.Code, e.Flags, e.Path2), e.Path1));
            if (e.Kind is ArchiveEventKind.HashSummary or ArchiveEventKind.Digest) HashEvents.Add(e);
            if (e.Kind == ArchiveEventKind.Item)
                items.Add(new(e.Index, e.Path1, (e.Flags & 1) != 0, (e.Flags & 2) != 0 ? e.Size1 : null, e.Size2,
                    (e.Flags & 4) != 0 ? DateTime.FromFileTimeUtc(checked((long)e.Time1)) : null));
            if (e.Kind == ArchiveEventKind.PublishBeforeDeleting) return PublishBeforeDeleting?.Invoke() == true ? 1 : 0;
            var response = e.Kind == ArchiveEventKind.Password && operationPassword != null
                ? new(0, operationPassword) : handler(e);
            if (e.Kind == ArchiveEventKind.Password && response.Value >= 0)
            {
                if (rememberPassword) operationPassword = response.Password ?? "";
                var secret = (response.Password ?? "").ToCharArray();
                try
                {
                    if (secret.Length >= capacity) throw new ArgumentException("Password exceeds native transport capacity.");
                    Marshal.Copy(secret, 0, reply, secret.Length);
                    Marshal.WriteInt16(reply, secret.Length * 2, 0);
                }
                finally { Array.Clear(secret); }
            }
            return response.Value;
        }
        catch (Exception error) { CallbackError = error; return -1; }
    }
    public void Cancel() { Interlocked.Exchange(ref cancellationRequested, 1); if (!IsClosed) NativeApi.av_job_cancel(this); }
    public void SetMemoryLimit(ulong bytes) => NativeApi.av_job_memory_limit(this, bytes);
    public void Pause(bool pause) { if (!IsClosed) NativeApi.av_job_pause(this, pause ? 1 : 0); }
    protected override bool ReleaseHandle() { NativeApi.av_job_close(handle); return true; }
}

public sealed class NativeArchive : SafeHandleZeroOrMinusOneIsInvalid
{
    private NativeArchive(IntPtr value) : base(true) => SetHandle(value);
    public static (NativeArchive? Archive, ArchiveResult Result) Open(string path, ArchiveJob job)
        => Open(path, job, checksum: false);

    internal static (NativeArchive? Archive, ArchiveResult Result) Open(string path, ArchiveJob job, bool checksum, ArchiveOpenMode mode = ArchiveOpenMode.Automatic)
    {
        if (NativeApi.av_abi() != NativeApi.Abi) throw new InvalidOperationException("Unsupported Arkvello native ABI.");
        int result = checksum ? NativeApi.av_open_checksum(path, job, out var value) :
            mode == ArchiveOpenMode.Automatic ? NativeApi.av_open(path, job, out value) :
            NativeApi.av_open_mode(path, job, mode, out value);
        return (result == 0 ? new NativeArchive(value) : null, new(result, job.Issues));
    }
    public static (NativeArchive? Archive, ArchiveResult Result) OpenMemory(byte[] data, string name, ArchiveJob job)
    {
        int result = NativeApi.av_open_memory(data, (ulong)data.LongLength, name, job, out var value);
        return (result == 0 ? new NativeArchive(value) : null, new(result, job.Issues));
    }
    public IReadOnlyList<ArchiveEntry> ReadEntries(ArchiveJob? caller = null)
    {
        using var owned = caller == null ? new ArchiveJob(_ => new()) : null;
        var job = caller ?? owned!;
        job.ResetItems();
        int result = NativeApi.av_list(this, job);
        if (job.CallbackError is { } error) throw new InvalidOperationException("Archive listing callback failed.", error);
        if (result != 0) throw new COMException("Cannot list archive.", result);
        return job.Items;
    }
    public ArchiveResult Extract(IEnumerable<uint> indices, string destination, ArchiveJob job, bool test = false,
        ArchiveExtractSettings? settings = null)
        => ExtractCore(indices, destination, job, test, settings ?? new(), false);

    internal ArchiveResult ExtractInteractive(uint[] indices, string destination, ArchiveJob job, bool test,
        ArchiveExtractSettings settings) => job.ExtractWithPasswordRetry(
            () => ExtractCore(indices, "", job, true, settings, !test),
            test ? null : () => ExtractCore(indices, destination, job, false, settings, false));

    private ArchiveResult ExtractCore(IEnumerable<uint> indices, string destination, ArchiveJob job, bool test,
        ArchiveExtractSettings settings, bool encryptedOnly)
    {
        uint[] selected = indices.Distinct().Order().ToArray();
        if (selected.Length == 0) throw new ArgumentException("An explicit item selection is required.", nameof(indices));
        uint flags = (settings.Permissions ? 1u : 0) | (settings.Streams ? 2u : 0) | (encryptedOnly ? 4u : 0) |
            (settings.RegularFilesOnly ? 8u : 0);
        int result = NativeApi.av_extract(this, job, selected, (uint)selected.Length, destination, test ? 1 : 0,
            (uint)settings.PathMode, (uint)settings.Overwrite, flags, settings.RelativePrefix);
        return new(result, job.Issues);
    }
    public ArchiveResult ExportItem(uint index, string output, ArchiveJob job) =>
        new(NativeApi.av_export_item(this, job, index, output), job.Issues);
    public (FileHashSummary? Summary, ArchiveResult Result) CalculateHashes(uint[] indices, string method, ArchiveJob job)
    {
        uint[] selected = indices.Distinct().Order().ToArray();
        var result = job.ExtractWithPasswordRetry(() =>
        {
            job.HashEvents.Clear();
            return new(NativeApi.av_hash_members(this, job, selected, (uint)selected.Length, method), job.Issues);
        }, null);
        return (result.Succeeded ? job.ReadHashSummary() : null, result);
    }
    public ArchiveResult ReplaceItem(uint index, string replacement, string output, ArchiveJob job) =>
        new(NativeApi.av_replace_item(this, job, index, replacement, output), job.Issues);
    internal bool CanDeleteItems => NativeApi.av_can_delete_items(this) != 0;
    internal ArchiveResult DeleteItems(uint[] indices, string output, ArchiveJob job) =>
        new(NativeApi.av_delete_items(this, job, indices, (uint)indices.Length, output), job.Issues);
    public IReadOnlyList<ArchiveColumn> ReadColumns()
    {
        var columns = new List<ArchiveColumn>();
        using var job = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Column) columns.Add(new(e.Code, e.Flags, e.Path1)); return new(); });
        Marshal.ThrowExceptionForHR(NativeApi.av_columns(this, job));
        return columns;
    }
    public (IReadOnlyDictionary<uint, ArchiveProperty> Values, ArchiveResult Result) ReadProperty(uint property, ArchiveJob job)
    {
        // Property callbacks belong to the caller's job, keeping cancellation and
        // progress on the same boundary as other operations.
        job.ResetProperties();
        int result = NativeApi.av_property(this, job, property);
        return (job.Properties, new(result, job.Issues));
    }
    public (IReadOnlyList<ArchiveDetail> Values, ArchiveResult Result) ReadDetails(ArchiveJob job, uint? item = null)
    {
        job.Details.Clear();
        int result = NativeApi.av_details(this, job, item is uint index ? index : -1L);
        return (result == 0 ? job.Details.ToArray() : [], new(result, job.Issues));
    }
    protected override bool ReleaseHandle() { NativeApi.av_close(handle); return true; }
}

internal static class NativeApi
{
    internal const uint Abi = 13;
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_write_memory(string format, string method, uint level, uint threads, ulong dictionary,
        ulong xzBlock, ulong limit, uint percent, out ulong compression, out ulong decompression, out ulong budget);
    private const string Library = "Arkvello.Native.dll";
    [StructLayout(LayoutKind.Sequential)]
    internal struct Event
    {
        internal uint Kind, Code, Index, Flags;
        internal ulong Completed, Total, Size1, Size2, Time1, Time2;
        internal IntPtr Path1, Path2;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Callback(IntPtr context, in Event value, IntPtr reply, uint capacity);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WriteOptions
    {
        internal string Format;
        internal string? Source;
        internal string Output;
        internal string? Password, SfxModule;
        internal uint NumProperties, NumVolumes, Action, PathMode, Flags;
    }
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern uint av_abi();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr av_job_create(Callback callback, IntPtr context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void av_job_close(IntPtr job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void av_job_cancel(ArchiveJob job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int av_job_check(ArchiveJob job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void av_job_pause(ArchiveJob job, int pause);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void av_job_memory_limit(ArchiveJob job, ulong bytes);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_open(string path, ArchiveJob job, out IntPtr session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_open_mode(string path, ArchiveJob job, ArchiveOpenMode mode, out IntPtr session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_open_checksum(string path, ArchiveJob job, out IntPtr session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_open_memory(byte[] data, ulong size, string name, ArchiveJob job, out IntPtr session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void av_close(IntPtr session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int av_list(NativeArchive session, ArchiveJob job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int av_columns(NativeArchive session, ArchiveJob job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int av_property(NativeArchive session, ArchiveJob job, uint property);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int av_details(NativeArchive session, ArchiveJob job, long index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_hash(ArchiveJob job, string directory,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] names, uint count, string method);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_hash_members(NativeArchive session, ArchiveJob job, uint[] indices, uint count, string method);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_fs_link_target(string path, ref FileLinkKind kind,
        [In, Out] System.Text.StringBuilder current, uint capacity, string? replacement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_fs_create_link(string path, string target, uint type);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_fs_rename_stream(string path, string name);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong av_bench_memory(uint threads, ulong dictionary, int total);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int av_bench(ArchiveJob job, uint threads, ulong dictionary, uint milliseconds, int total);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_extract(NativeArchive session, ArchiveJob job, uint[] indices, uint count, string destination, int test,
        uint pathMode, uint overwriteMode, uint flags, string relativePrefix);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_export_item(NativeArchive session, ArchiveJob job, uint index, string output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_replace_item(NativeArchive session, ArchiveJob job, uint index, string replacement, string output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int av_can_delete_items(NativeArchive session);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_delete_items(NativeArchive session, ArchiveJob job, uint[] indices, uint count, string output);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int av_write_formats(ArchiveJob job);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_write_archive(ArchiveJob job, in WriteOptions options,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] paths, uint count,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] names,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] values, ulong[] volumes);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_fs_transfer(ArchiveJob job, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] paths, uint count, string destination, int move);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal static extern int av_fs_delete(ArchiveJob job, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] paths, uint count, nuint owner, int recycle);
}
