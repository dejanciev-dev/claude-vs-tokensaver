using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeVS.UiTests
{
    /// <summary>A running Visual Studio: its DTE (from the running object table) and its main window (UI Automation).</summary>
    internal sealed class VsInstance
    {
        public Process Process { get; }
        public EnvDTE.DTE Dte { get; }
        public AutomationElement Main { get; }

        private VsInstance(Process process, EnvDTE.DTE dte, AutomationElement main)
        {
            Process = process; Dte = dte; Main = main;
        }

        public static VsInstance Attach(int processId)
        {
            var process = Process.GetProcessById(processId);
            var dte = Rot.Find($"!VisualStudio.DTE.18.0:{processId}") as EnvDTE.DTE
                ?? throw new InvalidOperationException($"no DTE for process {processId} in the running object table");
            return new VsInstance(process, dte, WaitForMainWindow(process));
        }

        /// <summary>
        /// The main window once its menu bar is filled in. A few seconds after start the solution is open, but the
        /// process's main window can still be a startup one, or the menu bar can be there without its items.
        /// </summary>
        private static AutomationElement WaitForMainWindow(Process process, int seconds = 90)
        {
            var bar = Ui.MainMenuBar;
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                try
                {
                    process.Refresh();
                    if (process.MainWindowHandle != IntPtr.Zero)
                    {
                        var main = AutomationElement.FromHandle(process.MainWindowHandle);
                        var menu = main.FindFirst(TreeScope.Descendants, bar);
                        if (menu?.FindFirst(TreeScope.Children, Ui.MenuItem("Tools")) != null) return main;
                    }
                }
                catch (ElementNotAvailableException) { }
                if (DateTime.UtcNow >= deadline)
                {
                    string seen;
                    try { seen = $"window {process.MainWindowHandle}:{Environment.NewLine}{Ui.Dump(AutomationElement.FromHandle(process.MainWindowHandle), 1)}"; }
                    catch (Exception ex) { seen = ex.Message; }
                    throw new TimeoutException($"Visual Studio's menu bar (with Tools) not seen within {seconds} s; {seen}");
                }
                Thread.Sleep(500);
            }
        }

        /// <summary>Visual Studio to the front: menus open only in the active window.</summary>
        public void Activate()
        {
            SetForegroundWindow(Process.MainWindowHandle);
            Thread.Sleep(300);
            if (!BackInFront())
                throw new InvalidOperationException($"Visual Studio isn't in front (a window of {FrontProcess()} has the focus), so its menus wouldn't open: is the PC in use?");
        }

        /// <summary>
        /// Waits up to 10 s for Visual Studio to be in front, then asks Windows for it once (Windows refuses while
        /// someone types elsewhere). False when another program's window is still in front.
        /// </summary>
        public bool BackInFront()
        {
            if (Ui.WaitUntil(() => InFront, 10)) return true;
            SetForegroundWindow(Process.MainWindowHandle);
            return Ui.WaitUntil(() => InFront, 2);
        }

        /// <summary>The program whose window is in front, by its process name only.</summary>
        public static string FrontProcess()
        {
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                using (var p = Process.GetProcessById((int)pid)) return p.ProcessName;
            }
            catch (Exception) { return "another program"; }
        }

        /// <summary>The window in front is one of this Visual Studio's (its main window, a dialog or a menu).</summary>
        public bool InFront
        {
            get
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                return pid == (uint)Process.Id;
            }
        }

        /// <summary>
        /// Calls DTE, retrying while Visual Studio rejects calls (RPC_E_CALL_REJECTED, busy) or a command isn't
        /// available yet (E_FAIL just after start).
        /// </summary>
        public T Call<T>(Func<EnvDTE.DTE, T> call, int seconds = 60)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            Ui.Doing = "DTE call";
            while (true)
            {
                try { return call(Dte); }
                catch (COMException ex) when (DateTime.UtcNow < deadline &&
                    (ex.HResult == unchecked((int)0x80010001) || ex.HResult == unchecked((int)0x80004005) || ex.HResult == unchecked((int)0x8001010A)))
                {
                    Thread.Sleep(1000);
                }
            }
        }

        public void Command(string name, string args = "") => Call(d => { d.ExecuteCommand(name, args); return true; });

        /// <summary>Opens a menu path from the menu bar ("View", "Other Windows") and returns the last item, expanded.</summary>
        public AutomationElement OpenMenu(params string[] path)
        {
            Activate();
            var bar = Ui.WaitFor(() => Main.FindFirst(TreeScope.Descendants,
                Ui.MainMenuBar), 10, "the menu bar");
            AutomationElement current = bar;
            foreach (var name in path)
            {
                var parent = current;
                var item = Ui.WaitFor(() => parent.FindFirst(TreeScope.Descendants, Ui.MenuItem(name)), 10, $"menu item \"{name}\"");
                if (item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p))
                {
                    ((ExpandCollapsePattern)p).Expand();
                    Thread.Sleep(500);
                }
                current = item;
            }
            return current;
        }

        /// <summary>The items of an open submenu, by name, in order.</summary>
        public static List<string> MenuItems(AutomationElement menu)
        {
            var items = menu.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            if (items.Count == 0)
                items = menu.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            return items.Cast<AutomationElement>().Select(e => e.Current.Name).ToList();
        }

        /// <summary>Closes every open menu: collapses the top-level items (no keys sent, so no other window gets them).</summary>
        public void CloseMenus()
        {
            var bar = Main.FindFirst(TreeScope.Descendants, Ui.MainMenuBar);
            if (bar == null) return;
            foreach (AutomationElement top in bar.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
            {
                if (top.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p)
                    && ((ExpandCollapsePattern)p).Current.ExpandCollapseState != ExpandCollapseState.Collapsed)
                {
                    try { ((ExpandCollapsePattern)p).Collapse(); } catch (InvalidOperationException) { }
                }
            }
            Thread.Sleep(300);
        }

        /// <summary>Top-level windows of this process other than the main one (dialogs, floating windows).</summary>
        public List<AutomationElement> OtherWindows()
        {
            var mine = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, Process.Id));
            var list = mine.Cast<AutomationElement>().Where(w => w.Current.NativeWindowHandle != Main.Current.NativeWindowHandle).ToList();
            // A modal dialog can also be a child window of the main one.
            list.AddRange(Main.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)).Cast<AutomationElement>());
            return list;
        }

        /// <summary>A screenshot of Visual Studio's window, for a failure or the docs.</summary>
        public string Screenshot(string folder, string name)
        {
            // The screen inside VS's bounds: with another window in front, that would be someone else's window.
            if (!InFront) return null;
            try
            {
                var r = Main.Current.BoundingRectangle;
                if (r.IsEmpty || r.Width < 10) return null;
                using (var bmp = new Bitmap((int)r.Width, (int)r.Height))
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen((int)r.X, (int)r.Y, 0, 0, bmp.Size);
                    var path = System.IO.Path.Combine(folder, name + ".png");
                    bmp.Save(path, ImageFormat.Png);
                    return path;
                }
            }
            catch (Exception) { return null; }
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private static class Rot
        {
            [DllImport("ole32.dll")] private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);
            [DllImport("ole32.dll")] private static extern int CreateBindCtx(int reserved, out IBindCtx context);

            public static object Find(string name)
            {
                GetRunningObjectTable(0, out var rot);
                rot.EnumRunning(out var monikers);
                CreateBindCtx(0, out var context);
                var one = new IMoniker[1];
                while (monikers.Next(1, one, IntPtr.Zero) == 0)
                {
                    one[0].GetDisplayName(context, null, out var display);
                    if (display == name) { rot.GetObject(one[0], out var found); return found; }
                }
                return null;
            }
        }
    }

    /// <summary>UI Automation helpers.</summary>
    internal static class Ui
    {
        public static Condition Id(string automationId) => new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
        public static Condition ClassName(string className) => new PropertyCondition(AutomationElement.ClassNameProperty, className);
        public static Condition Name(string name) =>new PropertyCondition(AutomationElement.NameProperty, name);
        /// <summary>Visual Studio's menu bar (File, Edit, …), not the title bar's "System Menu Bar", which comes first.</summary>
        public static readonly Condition MainMenuBar = new AndCondition(Id("MenuBar"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuBar));

        public static Condition MenuItem(string name) => new AndCondition(Name(name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));

        /// <summary>Polls until <paramref name="find"/> returns an element; throws with <paramref name="what"/> after the timeout.</summary>
        public static AutomationElement WaitFor(Func<AutomationElement> find, double seconds, string what)
        {
            Doing = "look for " + what;
            var found = TryWaitFor(find, seconds);
            return found ?? throw new TimeoutException($"{what} not found within {seconds:0} s");
        }

        public static AutomationElement TryWaitFor(Func<AutomationElement> find, double seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                AutomationElement found = null;
                try { found = find(); } catch (ElementNotAvailableException) { }
                if (found != null) return found;
                if (DateTime.UtcNow >= deadline) return null;
                Thread.Sleep(250);
            }
        }

        public static bool WaitUntil(Func<bool> condition, double seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                try { if (condition()) return true; } catch (ElementNotAvailableException) { }
                if (DateTime.UtcNow >= deadline) return false;
                Thread.Sleep(250);
            }
        }

        /// <summary>What the test does now, for <see cref="Stalls"/>.</summary>
        public static volatile string Doing = "start";

        public static void Invoke(AutomationElement e)
        {
            Doing = "press " + e.Current.Name;
            ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Doing = "after press " + e.Current.Name;
        }

        /// <summary>The text of a document (RichTextBox) or an edit box.</summary>
        public static string Text(AutomationElement e)
        {
            if (e.TryGetCurrentPattern(TextPattern.Pattern, out var t)) return ((TextPattern)t).DocumentRange.GetText(-1);
            if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var v)) return ((ValuePattern)v).Current.Value;
            return e.Current.Name;
        }

        /// <summary>Every name under <paramref name="e"/>, joined: what a panel of text blocks shows.</summary>
        public static string Names(AutomationElement e) =>
            string.Join(" ", e.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                .Select(x => x.Current.Name).Where(n => !string.IsNullOrWhiteSpace(n)));

        /// <summary>
        /// Each element under <paramref name="e"/> as it reads: a text box's value, else its name; one per line. An
        /// answer's footer is a read-only text box with no name.
        /// </summary>
        public static string Shown(AutomationElement e)
        {
            var lines = new List<string>();
            foreach (AutomationElement x in e.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                try
                {
                    string s = x.TryGetCurrentPattern(ValuePattern.Pattern, out var v) ? ((ValuePattern)v).Current.Value : null;
                    if (string.IsNullOrWhiteSpace(s)) s = x.Current.Name;
                    if (!string.IsNullOrWhiteSpace(s)) lines.Add(s);
                }
                catch (ElementNotAvailableException) { }
            }
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>The text of every document under <paramref name="e"/>: a tool row's output is a rich text box, which <see cref="Shown"/> gives no text for.</summary>
        public static string Documents(AutomationElement e)
        {
            var texts = new List<string>();
            foreach (AutomationElement x in e.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true)))
            {
                try { texts.Add(((TextPattern)x.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1)); }
                catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException) { }
            }
            return string.Join(Environment.NewLine, texts);
        }

        /// <summary>Names of elements under <paramref name="e"/> (two levels deep by default): for a failure's report.</summary>
        public static string Dump(AutomationElement e, int depth = 2)
        {
            var lines = new List<string>();
            void Walk(AutomationElement x, int level)
            {
                if (level > depth) return;
                foreach (AutomationElement child in x.FindAll(TreeScope.Children, Condition.TrueCondition))
                {
                    var c = child.Current;
                    lines.Add($"{new string(' ', level * 2)}{c.ControlType.ProgrammaticName.Replace("ControlType.", "")} \"{c.Name}\" id={c.AutomationId} class={c.ClassName}");
                    Walk(child, level + 1);
                }
            }
            Walk(e, 0);
            return string.Join(Environment.NewLine, lines.Take(120));
        }
    }
}
