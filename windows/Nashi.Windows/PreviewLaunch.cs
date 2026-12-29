using System.Diagnostics;
using Nashi.Core;

namespace Nashi.Windows;

/// Opt-in build-time sandbox for a locally published visual preview.
/// Official release builds keep their normal single-instance and data paths.
internal static class PreviewLaunch
{
    internal static bool Enabled
    {
        get
        {
#if NASHI_VISUAL_PREVIEW
            return true;
#else
            return false;
#endif
        }
    }

    internal static string InstanceName=>"Nashi.FluentPreview.v1."+Process.GetCurrentProcess().SessionId;

    internal static string DataDirectory=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Nashi.FluentPreview");

    // Use the same per-build directory for preferences, diagnostics and wheel audio.
    internal static string ApplicationDataDirectory=>Enabled?DataDirectory:
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Nashi");

    // Preview installations must never touch the official app media, Office, or metadata tools.
    internal static string ToolsDirectory=>Enabled?Path.Combine(DataDirectory,"Tools"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Nashi","Tools");

    // Only official builds may reuse user-installed tools from PATH.
    internal static Toolchain CreateMediaToolchain(string directory)=>
        new(directory,Enabled?null:Environment.GetEnvironmentVariable("PATH"));
}
