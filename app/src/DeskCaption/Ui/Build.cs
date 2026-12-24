using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskCaption.Ui
{
    /// Base of the setup and settings windows: colours, font, icon, a title bar that follows the theme, and short names for
    /// building pages. Pages are built in code because they are rebuilt when the language changes.
    abstract class Shell : Window
    {
        protected Shell(string title, double width, double height)
        {
            Resources = Theme.Create();
            Title = title;
            Width = width;
            Height = height;
            MinWidth = Math.Min(width, 560);
            MinHeight = Math.Min(height, 420);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI, Malgun Gothic");
            FontSize = 14;
            UseLayoutRounding = SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            SetResourceReference(BackgroundProperty, "Page");
            Icon = BitmapFrame.Create(Theme.Inside("app.ico"));
            SourceInitialized += (s, e) =>
            {
                int dark = Theme.IsDark && !SystemParameters.HighContrast ? 1 : 0;
                try
                {
                    DwmSetWindowAttribute(
                        new WindowInteropHelper(this).Handle,
                        20 /* dark title bar */
                        ,
                        ref dark,
                        4
                    );
                }
                catch (DllNotFoundException) { }
            };
            // never larger than the screen it opens on (small notebooks at 150 %)
            Loaded += (s, e) =>
            {
                var wa = SystemParameters.WorkArea;
                if (Height > wa.Height)
                {
                    Height = wa.Height;
                    Top = wa.Top;
                }
                if (Width > wa.Width)
                {
                    Width = wa.Width;
                    Left = wa.Left;
                }
            };
        }

        /// A second start of the app while this window is all there is of it.
        public void ComeForward() =>
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    if (WindowState == WindowState.Minimized)
                        WindowState = WindowState.Normal;
                    Activate();
                })
            );

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // ---------------- building blocks ----------------

        protected static TextBlock Text(string text, string style = null, string id = null, Thickness? margin = null)
        {
            var t = new TextBlock();
            Put(t, text);
            if (style != null)
                t.SetResourceReference(StyleProperty, style);
            else
            {
                t.TextWrapping = TextWrapping.Wrap;
                t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            } // the theme's style for all text blocks does not reach the ones in a Grid
            if (margin.HasValue)
                t.Margin = margin.Value;
            if (id != null)
                AutomationProperties.SetAutomationId(t, id);
            return t;
        }

        /// Korean lines end between words, as in print; Windows would break them inside any word. Screen readers get the plain text.
        protected static void Put(TextBlock t, string text)
        {
            t.Text = T.IsEnglish ? text : Regex.Replace(text ?? "", @"(?<=\S)(?=[가-힣])|(?<=[가-힣])(?=\S)", "\u2060");
            AutomationProperties.SetName(t, text ?? "");
        }

        /// Text that appears after an action; read out when it changes.
        protected static TextBlock Live(string id, string style = "Soft")
        {
            var t = Text("", style, id, new Thickness(0, 8, 0, 0));
            t.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite);
            return t;
        }

        protected static void Say(TextBlock t, string text, string colour = "TextSoft")
        {
            Put(t, text);
            t.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            t.SetResourceReference(TextBlock.ForegroundProperty, colour);
            if (t.Visibility == Visibility.Visible)
                System
                    .Windows.Automation.Peers.UIElementAutomationPeer.FromElement(t)
                    ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }

        protected static Button Button(string text, string id, Action click, string style = null)
        {
            var b = new Button { Content = text };
            if (style != null)
                b.SetResourceReference(StyleProperty, style);
            AutomationProperties.SetAutomationId(b, id);
            AutomationProperties.SetName(b, text);
            b.Click += (s, e) => click();
            return b;
        }

        /// Another text on a button, for the eye and for screen readers.
        protected static void Rename(Button b, string text)
        {
            b.Content = text;
            AutomationProperties.SetName(b, text);
        }

        protected static CheckBox Check(string text, string id, bool on, Action<bool> changed)
        {
            var c = new CheckBox { Content = Text(text), IsChecked = on };
            AutomationProperties.SetAutomationId(c, id);
            AutomationProperties.SetName(c, text);
            c.Checked += (s, e) => changed(true);
            c.Unchecked += (s, e) => changed(false);
            return c;
        }

        protected sealed class Choice
        {
            public string Key,
                Label;

            public override string ToString() => Label;
        }

        protected static ComboBox Combo(string id, string name, IEnumerable<Choice> items, string selected, Action<string> changed)
        {
            var c = new ComboBox { ItemsSource = items.ToList(), MinWidth = 180 };
            c.SelectedItem = ((List<Choice>)c.ItemsSource).FirstOrDefault(i => i.Key == selected)
                ?? ((List<Choice>)c.ItemsSource).FirstOrDefault();
            AutomationProperties.SetAutomationId(c, id);
            AutomationProperties.SetName(c, name);
            c.SelectionChanged += (s, e) =>
            {
                if (c.SelectedItem is Choice x)
                    changed(x.Key);
            };
            return c;
        }

        protected static Choice Item(string key, string label) => new Choice { Key = key, Label = label };

        protected static TextBox Input(string id, string name, string text, Action<string> changed)
        {
            var t = new TextBox { Text = text ?? "" };
            AutomationProperties.SetAutomationId(t, id);
            AutomationProperties.SetName(t, name);
            if (changed != null)
                t.TextChanged += (s, e) => changed(t.Text);
            return t;
        }

        /// A key field: hidden by default, never shown by itself.
        protected static PasswordBox Secret(string id, string name, string text, Action<string> changed)
        {
            var p = new PasswordBox { Password = text ?? "" };
            AutomationProperties.SetAutomationId(p, id);
            AutomationProperties.SetName(p, name);
            if (changed != null)
                p.PasswordChanged += (s, e) => changed(p.Password);
            return p;
        }

        protected static StackPanel Stack(params UIElement[] items) => Fill(new StackPanel(), items);

        protected static StackPanel Across(params UIElement[] items) =>
            Fill(new StackPanel { Orientation = Orientation.Horizontal }, items);

        static StackPanel Fill(StackPanel p, UIElement[] items)
        {
            foreach (var i in items)
                if (i != null)
                    p.Children.Add(i);
            return p;
        }

        /// Label on the left, control on the right; one line of a form.
        protected static Grid Row(string label, FrameworkElement control, UIElement after = null, double labelWidth = 150)
        {
            var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var l = Text(label);
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(0, 0, 12, 0);
            g.Children.Add(l);
            if (!(control is Panel))
                AutomationProperties.SetLabeledBy(control, l);
            if (control is ComboBox)
            {
                control.HorizontalAlignment = HorizontalAlignment.Left;
            }
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            if (after != null)
            {
                Grid.SetColumn(after, 2);
                if (after is FrameworkElement f && f.Margin.Left == 0)
                    f.Margin = new Thickness(10, 0, 0, 0);
                g.Children.Add(after);
            }
            return g;
        }

        protected static Border Panel(UIElement content, Thickness? margin = null)
        {
            var b = new Border { Child = content, Margin = margin ?? new Thickness(0, 0, 0, 10) };
            b.SetResourceReference(StyleProperty, "Panel");
            return b;
        }

        protected static Border Note(string text)
        {
            var t = Text(text);
            t.SetResourceReference(TextBlock.ForegroundProperty, "WarnText");
            var b = new Border { Child = t };
            b.SetResourceReference(StyleProperty, "Note");
            return b;
        }

        protected static IEnumerable<Choice> LanguageChoices(string first = null) =>
            (first == null ? new Choice[0] : new[] { Item("", first) }).Concat(Config.Languages.All.Select(l => Item(l.Code, l.Native)));

        /// Rebuilds a page and puts the keyboard back on the control it was on, found by its id; else on "otherwise".
        protected void KeepFocus(Action rebuild, string otherwise = null)
        {
            var at = Keyboard.FocusedElement as DependencyObject;
            if (at is ComboBoxItem item)
                at = ItemsControl.ItemsControlFromItemContainer(item); // its list is about to close
            string id = at == null || GetWindow(at) != this ? "" : AutomationProperties.GetAutomationId(at);
            rebuild();
            if (IsLoaded)
                Dispatcher.BeginInvoke(new Action(() => (Find(this, id) ?? Find(this, otherwise))?.Focus()), DispatcherPriority.Input);
        }

        static FrameworkElement Find(DependencyObject at, string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            if (at is FrameworkElement e && AutomationProperties.GetAutomationId(e) == id)
                return e.IsVisible && e.IsEnabled ? e : null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
                if (Find(VisualTreeHelper.GetChild(at, i), id) is FrameworkElement found)
                    return found;
            return null;
        }

        protected bool Ask(string question) =>
            MessageBox.Show(this, question, T.AppName, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    /// Windows' folder dialog; the one in Windows Forms for .NET Framework is the old tree.
    static class FolderPicker
    {
        public static string Pick(Window owner, string start)
        {
            var d = (IFileOpenDialog)new FileOpenDialog();
            d.GetOptions(out uint o);
            d.SetOptions(
                o
                    | 0x20 /* folders */
                    | 0x40 /* real folders only */
            );
            if (!string.IsNullOrEmpty(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, typeof(IShellItem).GUID, out var at) == 0)
                d.SetFolder(at);
            if (d.Show(new WindowInteropHelper(owner).Handle) != 0)
                return null;
            d.GetResult(out var r);
            r.GetDisplayName(
                0x80058000 /* path */
                ,
                out string path
            );
            return path;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(
            string path,
            IntPtr context,
            [MarshalAs(UnmanagedType.LPStruct)] Guid id,
            out IShellItem item
        );

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig]
            int Show(IntPtr owner);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint o);
            void GetOptions(out uint o);
            void SetDefaultFolder(IShellItem i);
            void SetFolder(IShellItem i);
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle();
            void SetOkButtonLabel();
            void SetFileNameLabel();
            void GetResult(out IShellItem i);
        }
    }
}
