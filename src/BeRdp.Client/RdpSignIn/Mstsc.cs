using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace BeRdp.Client.RdpSignIn;

/// <summary>Starts the Remote Desktop client of Windows.</summary>
public static class Mstsc
{
    /// <summary>The task ends when the window is closed.</summary>
    public static Task Start(RdpLaunch launch)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe"))
        {
            UseShellExecute = false
        };
        string? file = null;
        try
        {
            if (launch.Profile is not null)
            {
                var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "BeRDP", "RdpSessions")).FullName;
                file = Path.Combine(folder, $"BeRDP-{Guid.NewGuid():N}.rdp");
                File.WriteAllText(file, launch.Profile, Encoding.Unicode);
                start.ArgumentList.Add(file);
            }
            foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);
            var process = Process.Start(start) ?? throw new InvalidOperationException("Uzak Masaüstü başlatılamadı.");
            return WaitAsync(process, file);
        }
        catch
        {
            Delete(file);
            throw;
        }
    }

    private static async Task WaitAsync(Process process, string? file)
    {
        try { await process.WaitForExitAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning($"Remote Desktop could not be followed: {ex.Message}");
        }
        finally
        {
            process.Dispose();
            Delete(file);
        }
    }

    private static void Delete(string? file)
    {
        if (file is null) return;
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Temporary .rdp file could not be deleted: {file}. {ex.Message}");
        }
    }
}
