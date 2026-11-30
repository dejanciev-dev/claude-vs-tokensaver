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
            var main = AutomationElement.FromHandle(process.MainWindowHandle);
            return new VsInstance(process, dte, main);
        }

        /// <summary>Visual Studio to the front: menus open only in the active window.</summary>
        public void Activate()
        {
            SetForegroundWindow(Process.MainWindowHandle);
            Thread.Sleep(300);
        }

        /// <summary>
        /// Calls DTE, retrying while Visual Studio rejects calls (RPC_E_CALL_REJECTED, busy) or a command isn't
        /// available yet (E_FAIL just after start).
        /// </summary>
        public T Call<T>(Func<EnvDTE.DTE, T> call, int seconds = 60)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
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
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuBar)), 10, "the menu bar");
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
            var bar = Main.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuBar));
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
        public static Condition Name(string name) => new PropertyCondition(AutomationElement.NameProperty, name);
        public static Condition MenuItem(string name) => new AndCondition(Name(name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));

        /// <summary>Polls until <paramref name="find"/> returns an element; throws with <paramref name="what"/> after the timeout.</summary>
        public static AutomationElement WaitFor(Func<AutomationElement> find, double seconds, string what)
        {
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

        public static void Invoke(AutomationElement e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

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
