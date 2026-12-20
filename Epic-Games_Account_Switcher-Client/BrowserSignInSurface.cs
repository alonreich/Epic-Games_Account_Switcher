using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_Client
{
    public sealed class BrowserSignInSurface : ISignInSurface
    {
        private const string DocumentId = "RootWebArea";
        private const string BrowserWindowClass = "Chrome_WidgetWin_1";
        private const string LauncherWindowClass = "Tauri Window";
        private const string LauncherHost = "tauri.localhost";
        private const string LauncherSignInName = "Sign in";
        private const string LauncherCreateAccountName = "Create account";
        private const int WalkLimit = 1500;
        private static readonly string[] BrowserProcesses = { "chrome", "msedge" };
        private static readonly string[] LauncherProcesses = { "EpicGamesLauncher" };

        private readonly int? _onlyProcessId;

        public BrowserSignInSurface(int? onlyProcessId = null) => _onlyProcessId = onlyProcessId;

        public bool PressLauncherSignIn(Func<bool> allowed)
        {
            try
            {
                foreach (var window in Windows(LauncherProcesses, LauncherWindowClass, null))
                foreach (var document in TopDocuments(window))
                {
                    if (!Uri.TryCreate(UrlOf(document), UriKind.Absolute, out var uri) || !string.Equals(uri.Host, LauncherHost, StringComparison.OrdinalIgnoreCase)) continue;
                    var buttons = document.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().ToList();
                    var signIn = buttons.Where(b => IsNamed(b, LauncherSignInName)).ToList();
                    if (signIn.Count != 1 || !buttons.Any(b => IsNamed(b, LauncherCreateAccountName))) continue;
                    if (!signIn[0].Current.IsEnabled || !signIn[0].TryGetCurrentPattern(InvokePattern.Pattern, out var press) || !allowed()) return false;
                    ((InvokePattern)press).Invoke();
                    Globals.WriteToLog("[RECOVERY] Pressed Sign in in Epic Games Launcher.");
                    return true;
                }
            }
            catch (Exception ex) when (IsPageGone(ex)) { }
            return false;
        }

        public ISignInPageHandle FindPage(Func<string, bool> accepted)
        {
            var matches = new List<AutomationElement>();
            foreach (var window in Windows(BrowserProcesses, BrowserWindowClass, _onlyProcessId))
            {
                try { matches.AddRange(TopDocuments(window).Where(d => accepted(UrlOf(d)))); }
                catch (Exception ex) when (IsPageGone(ex)) { }
            }
            return matches.Count == 1 ? new Page(matches[0]) : null;
        }

        private static bool IsNamed(AutomationElement element, string name) => string.Equals(element.Current.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);

        internal static bool IsPageGone(Exception ex) => ex is ElementNotAvailableException || ex is ElementNotEnabledException || ex is InvalidOperationException || ex is COMException || ex is TimeoutException;

        private static IEnumerable<AutomationElement> Windows(string[] processNames, string className, int? onlyProcessId)
        {
            var ids = new HashSet<int>();
            foreach (var process in processNames.SelectMany(Process.GetProcessesByName)) using (process) ids.Add(process.Id);
            if (onlyProcessId.HasValue) ids.IntersectWith(new[] { onlyProcessId.Value });
            if (ids.Count == 0) return Enumerable.Empty<AutomationElement>();
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, className));
            return windows.Cast<AutomationElement>().Where(w => { try { return ids.Contains(w.Current.ProcessId); } catch (Exception ex) when (IsPageGone(ex)) { return false; } }).ToList();
        }

        private static List<AutomationElement> TopDocuments(AutomationElement window)
        {
            var found = new List<AutomationElement>();
            var queue = new Queue<AutomationElement>();
            queue.Enqueue(window);
            var visited = 0;
            while (queue.Count > 0 && visited < WalkLimit)
            {
                for (var child = TreeWalker.RawViewWalker.GetFirstChild(queue.Dequeue()); child != null && visited < WalkLimit; child = TreeWalker.RawViewWalker.GetNextSibling(child))
                {
                    visited++;
                    if (child.Current.ControlType == ControlType.Document)
                    {
                        if (child.Current.AutomationId == DocumentId) found.Add(child);
                    }
                    else queue.Enqueue(child);
                }
            }
            return found;
        }

        private static string UrlOf(AutomationElement document) => document.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ? ((ValuePattern)value).Current.Value : null;

        private sealed class Page : ISignInPageHandle
        {
            private readonly AutomationElement _document;

            public Page(AutomationElement document) => _document = document;

            public SignInPageState Read()
            {
                try
                {
                    return new SignInPageState
                    {
                        Url = UrlOf(_document),
                        EmailReady = FindField(SignInField.Email) != null,
                        PasswordReady = FindField(SignInField.Password) != null,
                        ContinueReady = FindContinue() != null
                    };
                }
                catch (Exception ex) when (IsPageGone(ex)) { return null; }
            }

            public PageAction Fill(SignInField field, string value, Func<string, bool> allowed)
            {
                try
                {
                    var element = FindField(field);
                    if (element == null || !element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)) return PageAction.PageMoved;
                    if (!allowed(UrlOf(_document))) return PageAction.PageMoved;
                    ((ValuePattern)pattern).SetValue(value);
                    if (field == SignInField.Password) return PageAction.Done;
                    for (var tries = 0; tries < 15; tries++)
                    {
                        if (string.Equals(((ValuePattern)pattern).Current.Value, value, StringComparison.OrdinalIgnoreCase)) return PageAction.Done;
                        Thread.Sleep(100);
                    }
                    return PageAction.Refused;
                }
                catch (Exception ex) when (IsPageGone(ex)) { return PageAction.PageMoved; }
            }

            public PageAction Continue(Func<string, bool> allowed)
            {
                try
                {
                    for (var tries = 0; tries < 10; tries++)
                    {
                        var button = FindContinue();
                        if (button != null && button.TryGetCurrentPattern(InvokePattern.Pattern, out var press))
                        {
                            if (!allowed(UrlOf(_document))) return PageAction.PageMoved;
                            ((InvokePattern)press).Invoke();
                            return PageAction.Done;
                        }
                        Thread.Sleep(200);
                    }
                    return PageAction.Refused;
                }
                catch (Exception ex) when (IsPageGone(ex)) { return PageAction.PageMoved; }
            }

            private AutomationElement FindField(SignInField field)
            {
                var element = FindOwn(field == SignInField.Email ? "email" : "password", ControlType.Edit);
                if (element == null) return null;
                var current = element.Current;
                if (current.IsPassword != (field == SignInField.Password)) return null;
                return element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && !((ValuePattern)value).Current.IsReadOnly ? element : null;
            }

            private AutomationElement FindContinue() => FindOwn("continue", ControlType.Button);

            private AutomationElement FindOwn(string id, ControlType type)
            {
                var all = _document.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                if (all.Count != 1) return null;
                var element = all[0];
                var current = element.Current;
                if (current.ControlType != type || !current.IsEnabled) return null;
                var box = current.BoundingRectangle;
                if (box.IsEmpty || box.Width < 2 || box.Height < 2) return null;
                return IsDirectlyOn(element) ? element : null;
            }

            private bool IsDirectlyOn(AutomationElement element)
            {
                for (var parent = TreeWalker.RawViewWalker.GetParent(element); parent != null; parent = TreeWalker.RawViewWalker.GetParent(parent))
                {
                    if (parent.Current.ControlType != ControlType.Document) continue;
                    return Automation.Compare(parent, _document);
                }
                return false;
            }
        }
    }
}
