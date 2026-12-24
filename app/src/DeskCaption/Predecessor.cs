using System;
using System.IO;
using System.Linq;
using System.Threading;
using DeskCaption.Platform;

namespace DeskCaption
{
    /// Up to version 1.x the app was called LAN Caption and lived in a folder of that name. Such an app replaces itself with this one
    /// when its team server offers the update. The first start takes over its settings (Settings.Load), then removes what it left.
    static class Predecessor
    {
        public static string Exe => Path.Combine(AppPaths.PredecessorHome, "LanCaption.exe");
        public static bool Installed => File.Exists(Exe);

        public static bool Is(string exe) =>
            string.Equals(Path.GetFullPath(exe), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);

        /// Only files it is known to have made, and only when its settings are safe in the new file. What is still in use stays until the
        /// next start: a window that asks its user something is never closed by force.
        public static void Remove()
        {
            try
            {
                if (!Directory.Exists(AppPaths.PredecessorHome) || !File.Exists(AppPaths.SettingsFile))
                    return;
                foreach (var p in Installer.Running(Exe))
                    if (!Installer.Close(p, 10))
                        return;
                if (!Installer.Portable)
                    // one of the same name leads here by now
                    foreach (var name in new[] { "자막 번역", "LAN Caption" }.Where(n => n != T.AppName))
                    foreach (var f in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                        File.Delete(Path.Combine(Environment.GetFolderPath(f), name + ".lnk"));
                foreach (
                    var name in new[]
                    {
                        "LanCaption.exe",
                        "LanCaption.exe.old",
                        "LanCaption.exe.new",
                        "settings.txt",
                        "app.log",
                        "app.log.1",
                    }
                )
                    for (int i = 0; i < 25; i++) // the program that started this one may need a moment to end
                        try
                        {
                            File.Delete(Path.Combine(AppPaths.PredecessorHome, name));
                            break;
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            Thread.Sleep(200);
                        }
                Installer.RemoveIfEmpty(AppPaths.PredecessorHome);
                Log.Write("settings of LAN Caption 1.x taken over");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Write("LAN Caption 1.x not removed: " + e.Message);
            }
        }
    }
}
