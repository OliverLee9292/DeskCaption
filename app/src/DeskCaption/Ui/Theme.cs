using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeskCaption.Ui
{
    /// Colours for the setup and settings windows: follow the Windows light/dark choice, and the system colours in high
    /// contrast. The control styles are in Controls.xaml and refer to these names.
    static class Theme
    {
        public static ResourceDictionary Create()
        {
            var r = new ResourceDictionary();
            const int back = 0,
                text = 1,
                highlight = 2,
                onHighlight = 3,
                grey = 4;
            var system = ForceContrast
                ?? (
                    SystemParameters.HighContrast
                        ? new[]
                        {
                            SystemColors.WindowColor,
                            SystemColors.WindowTextColor,
                            SystemColors.HighlightColor,
                            SystemColors.HighlightTextColor,
                            SystemColors.GrayTextColor,
                        }
                        : null
                );
            void C(string name, string light, string dark, int contrast) =>
                r[name] = Frozen(system != null ? system[contrast] : (Color)ColorConverter.ConvertFromString(IsDark ? dark : light));
            C("Page", "#F5F6F8", "#1F2023", back);
            C("Card", "#FFFFFF", "#2A2C30", back);
            C("CardHot", "#F0F4FA", "#32353B", back);
            C("CardOn", "#E8F0FB", "#26384F", back);
            C("Line", "#D5D9E0", "#43474F", text);
            C("LineStrong", "#7C838F", "#8A919D", text);
            C("Text", "#1B1D21", "#F2F3F5", text);
            C("TextSoft", "#555B66", "#B9BEC8", text);
            C("Accent", "#1F5FAE", "#6FB1FF", highlight);
            C("AccentHot", "#184D8F", "#8CC1FF", highlight);
            C("OnAccent", "#FFFFFF", "#0D1B2B", onHighlight);
            C("Good", "#1B7A3D", "#6BD58F", text);
            C("Bad", "#B3261E", "#FF9A92", text);
            C("WarnBack", "#FFF4DC", "#40351B", back);
            C("WarnText", "#6B4A00", "#FFD98A", text);
            C("Track", "#DDE1E8", "#43474F", grey);
            C("Mark", "#00FFFFFF", "#00FFFFFF", highlight); // outline of the selected page where backgrounds are all the same
            r.MergedDictionaries.Add(new ResourceDictionary { Source = Inside("Ui/Controls.xaml") });
            return r;
        }

        /// The address of a file inside the program. .NET knows this kind of address only after WPF has started, which a caption
        /// window without any WPF window may come before; asking for the name of the scheme makes it known.
        public static Uri Inside(string file) =>
            new Uri(System.IO.Packaging.PackUriHelper.UriSchemePack + "://application:,,,/DeskCaption;component/" + file);

        static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // self-test pictures of all looks
        public static bool? ForceDark;
        public static Color[] ForceContrast;

        public static bool IsDark
        {
            get
            {
                if (ForceDark.HasValue)
                    return ForceDark.Value;
                try
                {
                    return Registry.GetValue(
                            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                            "AppsUseLightTheme",
                            1
                        )
                            is int v
                        && v == 0;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
    }
}
