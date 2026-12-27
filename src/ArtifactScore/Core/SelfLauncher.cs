using System.Diagnostics;

namespace ArtifactScore.Core;

public static class SelfLauncher
{
    /// <summary>Builds a start info for another copy of this app, handling both the
    /// published single-file exe and `dotnet GenshinArtifactScore.dll` during development.</summary>
    public static ProcessStartInfo Create(string extraArgs, bool elevate)
    {
        string processPath = Environment.ProcessPath ?? AppPaths.ExeDir;
        string name = Path.GetFileNameWithoutExtension(processPath);
        var psi = new ProcessStartInfo
        {
            UseShellExecute = elevate,
            Verb = elevate ? "runas" : "",
        };

        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            // Only used during development (`dotnet ...dll`); the published app is
            // a single-file exe and takes the else branch above.
            string dll = Path.Combine(AppContext.BaseDirectory, "GenshinArtifactScore.dll");
            psi.FileName = processPath;
            psi.Arguments = $"\"{dll}\" {extraArgs}".Trim();
        }
        else
        {
            psi.FileName = processPath;
            psi.Arguments = extraArgs;
        }

        if (!elevate)
        {
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
        }
        return psi;
    }
}
