using System;
using System.IO;

namespace DeskCaption.Platform
{
    /// Where things live on the PC. Everything is under the user's local (not roaming) profile, so no admin rights are
    /// needed and gigabytes of models never follow a roaming profile.
    public static class AppPaths
    {
        /// DESKCAPTION_HOME moves everything elsewhere (tests, portable use).
        public static readonly string Home =
            Environment.GetEnvironmentVariable("DESKCAPTION_HOME") is string h && h.Length > 0
                ? Path.GetFullPath(h)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskCaption");
        public static string InstalledExe => Path.Combine(Home, "DeskCaption.exe");
        public static string SettingsFile => Path.Combine(Home, "settings.json");

        /// Version 1.x had another name and folder (Predecessor); a copy with a folder of its own looks for it in there.
        public static readonly string PredecessorHome = Path.Combine(
            Environment.GetEnvironmentVariable("DESKCAPTION_HOME") is string h && h.Length > 0
                ? Home
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LanCaption"
        );
        public static string PredecessorSettingsFile => Path.Combine(PredecessorHome, "settings.txt");
        public static string LogFile => Path.Combine(Home, "app.log");

        /// Default folder for models; the user can choose another drive in the settings.
        public static string DefaultModelHome => Home;
    }
}
