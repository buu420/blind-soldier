using System;
using System.IO;

namespace FF7_Launcher.Proton;

/// <summary>Blind-Soldier\Logs\Blind-Soldier-Proton.log, beside the bootstrap's own logs.</summary>
internal sealed class StartLog
{
    private readonly string path;

    internal StartLog(string path)
    {
        this.path = path;
    }

    internal void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
