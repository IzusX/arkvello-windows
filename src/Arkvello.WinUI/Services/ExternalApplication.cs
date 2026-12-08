using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Arkvello.Services;

internal sealed record ExternalApplication(string Executable, string Arguments)
{
    public static bool TryParse(string command, out ExternalApplication? application)
    {
        string executable = command.Trim();
        string arguments = "";
        application = null;
        if (executable.StartsWith('"'))
        {
            int end = executable.IndexOf('"', 1);
            if (end < 0 || (end + 1 < executable.Length && !char.IsWhiteSpace(executable[end + 1]))) return false;
            arguments = executable[(end + 1)..].Trim();
            executable = executable[1..end];
        }
        if (!WorkFolder.IsValidPath(executable) || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return false;
        application = new(executable, arguments);
        return true;
    }

    public ProcessStartInfo CreateStartInfo(params string[] files)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false };
        if (Arguments.Length > 0)
        {
            // Give the Win32 parser a separate executable token. Its first
            // token follows different quoting rules from all later arguments.
            IntPtr argv = CommandLineToArgvW("app " + Arguments, out int count);
            if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            try
            {
                for (int i = 1; i < count; i++)
                    start.ArgumentList.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!);
            }
            finally { LocalFree(argv); }
        }
        foreach (string file in files) start.ArgumentList.Add(file);
        return start;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
