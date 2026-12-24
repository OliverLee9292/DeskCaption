using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using System.Windows.Forms;

namespace DeskCaption
{
    /// What screen readers and UI tests see of the drawn window: the header controls and one list item per visible sentence.
    /// Errors and mode changes are announced; captions are not read aloud over the speech they come from.
    sealed partial class CaptionForm
    {
        Root root;

        bool Accessibility(ref Message m)
        {
            if ((int)m.LParam.ToInt64() != AutomationInteropProvider.RootObjectId)
                return false;
            m.Result = AutomationInteropProvider.ReturnRawElementProvider(Handle, m.WParam, m.LParam, root = root ?? new Root(this));
            return true;
        }

        void FocusChanged()
        {
            if (root == null || focused == null || !AutomationInteropProvider.ClientsAreListening)
                return;
            AutomationInteropProvider.RaiseAutomationEvent(
                AutomationElementIdentifiers.AutomationFocusChangedEvent,
                root.For(focused),
                new AutomationEventArgs(AutomationElementIdentifiers.AutomationFocusChangedEvent)
            );
        }

        void Announce(string text)
        {
            if (root == null || string.IsNullOrEmpty(text) || !AutomationInteropProvider.ClientsAreListening)
                return;
            try
            {
                UiaRaiseNotificationEvent(
                    root,
                    4 /* other */
                    ,
                    1 /* most recent of these only */
                    ,
                    text,
                    "DeskCaption.Status"
                );
            }
            catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException) { } // before Windows 10 1709
        }

        [DllImport("UIAutomationCore.dll", CharSet = CharSet.Unicode)]
        static extern int UiaRaiseNotificationEvent(
            IRawElementProviderSimple provider,
            int kind,
            int processing,
            [MarshalAs(UnmanagedType.BStr)] string text,
            [MarshalAs(UnmanagedType.BStr)] string id
        );

        Rect ToScreen(System.Drawing.Rectangle r)
        {
            var p = PointToScreen(r.Location);
            return new Rect(p.X, p.Y, r.Width, r.Height);
        }

        /// Common to everything inside the window. Calls arrive on the window's thread (UseComThreading).
        abstract class Node : IRawElementProviderFragment
        {
            protected readonly CaptionForm F;

            protected Node(CaptionForm f)
            {
                F = f;
            }

            protected abstract int Key { get; }
            protected abstract Rect Box { get; }
            protected abstract Node Parent { get; }
            protected virtual List<Node> Children => new List<Node>();
            protected abstract object Property(int id);

            protected virtual object Pattern(int id) => null;

            public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;
            public virtual IRawElementProviderSimple HostRawElementProvider => null;

            public object GetPropertyValue(int id) =>
                Property(id) ?? (id == AutomationElementIdentifiers.FrameworkIdProperty.Id ? "DeskCaption" : null);

            public object GetPatternProvider(int id) => Pattern(id);

            public virtual int[] GetRuntimeId() => new[] { AutomationInteropProvider.AppendRuntimeId, Key };

            public Rect BoundingRectangle => Box;

            public IRawElementProviderSimple[] GetEmbeddedFragmentRoots() => null;

            public virtual void SetFocus() { }

            public IRawElementProviderFragmentRoot FragmentRoot => F.root;

            public IRawElementProviderFragment Navigate(NavigateDirection d)
            {
                if (d == NavigateDirection.Parent)
                    return Parent;
                if (d == NavigateDirection.FirstChild)
                    return Children.FirstOrDefault();
                if (d == NavigateDirection.LastChild)
                    return Children.LastOrDefault();
                var all = Parent?.Children;
                int at = all?.FindIndex(n => n.Key == Key) ?? -1;
                if (at < 0)
                    return null;
                at += d == NavigateDirection.NextSibling ? 1 : -1;
                return at >= 0 && at < all.Count ? all[at] : null;
            }

            internal IEnumerable<Node> All => Children.SelectMany(n => new[] { n }.Concat(n.All));

            internal bool Contains(double x, double y) => Box.Contains(x, y);
        }

        sealed class Root : Node, IRawElementProviderFragmentRoot
        {
            readonly Dictionary<Part, PartNode> known = new Dictionary<Part, PartNode>();

            public Root(CaptionForm f)
                : base(f) { }

            protected override int Key => 0;
            protected override Rect Box => Rect.Empty; // from the host window
            protected override Node Parent => null;

            public override int[] GetRuntimeId() => null; // from the host window

            public override IRawElementProviderSimple HostRawElementProvider => AutomationInteropProvider.HostProviderFromHandle(F.Handle);
            protected override List<Node> Children =>
                F.parts.Where(p => p.Visible).Select(p => (Node)For(p)).Concat(new Node[] { new StatusNode(F), new ListNode(F) }).ToList();

            public PartNode For(Part p) => known.TryGetValue(p, out var n) ? n : known[p] = new PartNode(F, p);

            protected override object Property(int id) =>
                id == AutomationElementIdentifiers.NameProperty.Id ? T.AppName
                : id == AutomationElementIdentifiers.AutomationIdProperty.Id ? "captionWindow"
                : id == AutomationElementIdentifiers.ControlTypeProperty.Id ? ControlType.Window.Id
                : (object)null;

            public IRawElementProviderFragment ElementProviderFromPoint(double x, double y) =>
                All.LastOrDefault(n => n.Contains(x, y)) ?? this;

            public IRawElementProviderFragment GetFocus() => F.showFocus && F.focused != null ? For(F.focused) : null;
        }

        sealed class PartNode : Node, IInvokeProvider, IToggleProvider, IRangeValueProvider
        {
            readonly Part p;

            public PartNode(CaptionForm f, Part p)
                : base(f)
            {
                this.p = p;
            }

            protected override int Key => 10 + F.parts.IndexOf(p);
            protected override Rect Box => F.ToScreen(p.R);
            protected override Node Parent => F.root;

            protected override object Property(int id)
            {
                if (id == AutomationElementIdentifiers.NameProperty.Id)
                    return p == F.btnSmaller ? T.SmallerText
                        : p == F.btnBigger ? T.LargerText
                        : p == F.btnTr ? T.Translation
                        : p.Text;
                if (id == AutomationElementIdentifiers.HelpTextProperty.Id)
                    return p.Tip;
                if (id == AutomationElementIdentifiers.AutomationIdProperty.Id)
                    return p.Id;
                if (id == AutomationElementIdentifiers.ControlTypeProperty.Id)
                    return (
                        p.Slider ? ControlType.Slider
                        : p.Toggle ? ControlType.CheckBox
                        : ControlType.Button
                    ).Id;
                if (
                    id == AutomationElementIdentifiers.IsKeyboardFocusableProperty.Id
                    || id == AutomationElementIdentifiers.IsEnabledProperty.Id
                )
                    return true;
                if (id == AutomationElementIdentifiers.HasKeyboardFocusProperty.Id)
                    return F.showFocus && F.focused == p && F.Focused;
                if (id == AutomationElementIdentifiers.IsOffscreenProperty.Id)
                    return !p.Visible;
                return null;
            }

            protected override object Pattern(int id) =>
                p.Slider ? (id == RangeValuePatternIdentifiers.Pattern.Id ? this : null)
                : p.Toggle ? (id == TogglePatternIdentifiers.Pattern.Id ? this : null)
                : id == InvokePatternIdentifiers.Pattern.Id ? this
                : null;

            public override void SetFocus()
            {
                F.focused = p;
                F.showFocus = true;
                F.Redraw();
            }

            public void Invoke() => F.UI(() => p.Click?.Invoke()); // answers at once, as the pattern asks: a click may open a window

            public void Toggle() => F.UI(() => p.Click?.Invoke());

            public ToggleState ToggleState => p.On ? ToggleState.On : ToggleState.Off;

            public void SetValue(double v) => F.SetOpacity((int)Math.Round(v), true);

            public double Value => F.cfg.Opacity;
            public bool IsReadOnly => false;
            public double Minimum => Config.Settings.MinOpacity;
            public double Maximum => 100;
            public double LargeChange => 10;
            public double SmallChange => 5;
        }

        sealed class StatusNode : Node
        {
            public StatusNode(CaptionForm f)
                : base(f) { }

            protected override int Key => 5;
            protected override Rect Box => F.ToScreen(F.statusRect);
            protected override Node Parent => F.root;

            protected override object Property(int id) =>
                id == AutomationElementIdentifiers.NameProperty.Id ? F.CurrentStatus().Text
                : id == AutomationElementIdentifiers.AutomationIdProperty.Id ? "status"
                : id == AutomationElementIdentifiers.ControlTypeProperty.Id ? ControlType.Text.Id
                : (object)null;
        }

        sealed class ListNode : Node
        {
            public ListNode(CaptionForm f)
                : base(f) { }

            protected override int Key => 6;
            protected override Rect Box =>
                F.ToScreen(
                    new System.Drawing.Rectangle(0, F.HeaderHeight, F.ClientSize.Width, Math.Max(0, F.ClientSize.Height - F.HeaderHeight))
                );
            protected override Node Parent => F.root;
            protected override List<Node> Children =>
                F.visLines.Select(v => v.E).Distinct().Select(e => (Node)new SentenceNode(F, this, e)).ToList();

            protected override object Property(int id) =>
                id == AutomationElementIdentifiers.NameProperty.Id ? T.CaptionsRegion
                : id == AutomationElementIdentifiers.AutomationIdProperty.Id ? "captions"
                : id == AutomationElementIdentifiers.ControlTypeProperty.Id ? ControlType.List.Id
                : (object)null;
        }

        sealed class SentenceNode : Node
        {
            readonly Entry e;
            readonly ListNode list;

            public SentenceNode(CaptionForm f, ListNode list, Entry e)
                : base(f)
            {
                this.list = list;
                this.e = e;
            }

            protected override int Key => 1000 + e.Id;
            protected override Node Parent => list;
            protected override Rect Box
            {
                get
                {
                    var l = F.visLines.Where(v => v.E == e).ToList();
                    return l.Count == 0
                        ? Rect.Empty
                        : F.ToScreen(
                            new System.Drawing.Rectangle(
                                l[0].X,
                                Math.Max(l[0].Y, F.viewTop),
                                Math.Max(1, F.LineWidth),
                                Math.Max(1, l[l.Count - 1].Y + l[l.Count - 1].H - Math.Max(l[0].Y, F.viewTop))
                            )
                        );
                }
            }

            protected override object Property(int id) =>
                id == AutomationElementIdentifiers.NameProperty.Id
                    ? e.Original + (F.cfg.Translate && e.Translated != null && !e.SameLanguage ? "\n" + e.Translated : "")
                : id == AutomationElementIdentifiers.ControlTypeProperty.Id ? ControlType.ListItem.Id
                : (object)null;
        }
    }
}
