// Quick Ask: a hotkey popup that sends a question to the Claude or ChatGPT desktop app as a new chat.
// It uses UI Automation to open a new chat, waits until that chat's message box is empty and focused,
// types the text, checks it arrived, and only then presses Enter. Build with build.ps1 (native ARM64).
// This file: startup, settings lists, and the code that drives the two apps. Popup.cs: the window.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

// Marks the app as targeting .NET Framework 4.8.1, which turns on WPF's per-monitor scaling support.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8.1")]

namespace QuickAsk
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Test hook: QuickAsk.exe --test-model claude|chatgpt "<model>" runs only the model-selection
            // step against the app's open window (no new chat, no typing) and logs the result.
            if (args.Length == 2 && args[0] == "--test-power")
            {
                Log.Restart("test-power \"" + args[1] + "\"");
                string result = Sender.TestPower(args[1]);
                Log.Write("test-power result: " + (result ?? "OK"));
                return;
            }
            if (args.Length == 2 && args[0] == "--test-effort")
            {
                Log.Restart("test-effort \"" + args[1] + "\"");
                string result = Sender.TestEffort(args[1]);
                Log.Write("test-effort result: " + (result ?? "OK"));
                return;
            }
            // QuickAsk.exe --test-settings chatgpt "<model>" "<power>": the model step, then the power step,
            // back to back as in a real send (no new chat, no typing).
            if (args.Length == 4 && args[0] == "--test-settings" && args[1] == "chatgpt")
            {
                Log.Restart("test-settings chatgpt \"" + args[2] + "\" \"" + args[3] + "\"");
                string result = Sender.TestModel("chatgpt", args[2]) ?? Sender.TestPower(args[3]);
                Log.Write("test-settings result: " + (result ?? "OK"));
                return;
            }
            if (args.Length == 3 && args[0] == "--test-model")
            {
                Log.Restart("test-model " + args[1] + " \"" + args[2] + "\"");
                string result = Sender.TestModel(args[1], args[2]);
                Log.Write("test-model result: " + (result ?? "OK"));
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, "QuickAsk.SingleInstance.v1", out created))
            {
                if (!created)
                {
                    // Already running: ask the running copy to show its window.
                    Native.ShowRunningCopy();
                    return;
                }
                Application.EnableVisualStyles();   // for the tray menu
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Write("CRASH: " + e.ExceptionObject);
                };
                try
                {
                    var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                    app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                    {
                        Log.Write("ERROR (kept running): " + e.Exception);
                        e.Handled = true;
                    };
                    var popup = new PopupWindow();       // stays hidden until the hotkey is pressed
                    app.Run();
                    GC.KeepAlive(popup);
                }
                catch (Exception ex)
                {
                    Log.Write("CRASH at startup: " + ex);
                    throw;
                }
            }
        }
    }

    // ---------------------------------------------------------------- settings you may want to change
    static class Config
    {
        // Global hotkey that opens Quick Ask: Ctrl+Alt+Shift+Space.
        public const uint HotkeyModifiers = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_SHIFT;
        public const Keys HotkeyKey = Keys.Space;
        public const string HotkeyLabel = "Ctrl+Alt+Shift+Space";

        // Claude's own "New Chat" link (the same one its taskbar jump list uses).
        // Quick Ask waits until Claude's page address is claude.ai/new before typing.
        public const string ClaudeNewChatUrl = "claude://claude.ai/new?surface=chat&source=desktop_action";

        // ChatGPT: Quick Ask clicks the app's "New chat" button, then waits for this page title.
        public const string ChatGptNewChatButton = "New chat";
        public const string ChatGptNewChatTitle = "ChatGPT";
        // Fallback if the button can't be found: ChatGPT's "New Chat" shortcut, Ctrl+N.
        public static readonly Keys[] ChatGptNewChat = { Keys.ControlKey, Keys.N };

        // Models offered in Quick Ask's model chip. The first entry ("Keep current") leaves the app's model
        // alone. Each entry is "label|name in the app's model menu"; the app name must match the start of
        // the menu entry (e.g. ChatGPT's menu shows "Default Recommended set of models").
        // Note: picking a model in an app also makes it that app's model for later chats, as clicking it would.
        public static readonly ModelOption[] ClaudeModels = ModelOption.Parse(
            "Keep current|",
            "Opus 5.5|Opus 5.5",
            "Sonnet 5.5|Sonnet 5.5",
            "Haiku 5.5|Haiku 5.5",
            "Opus 5|Opus 5",
            "Sonnet 5|Sonnet 5");

        public static readonly ModelOption[] ChatGptModels = ModelOption.Parse(
            "Keep current|",
            "Auto (Default)|Default",
            "GPT-6.2 Sol|GPT-6.2 Sol",
            "GPT-6.2 Astra|GPT-6.2 Astra",
            "GPT-6.1 Terra|GPT-6.1 Terra",
            "GPT-6.1 Sol|GPT-6.1 Sol",
            "GPT-6 Luna|GPT-6 Luna");

        // Claude effort levels offered by the effort chip (menu entries start with these names,
        // e.g. "Medium Recommended"). "Keep current" leaves Claude's effort alone.
        public static readonly string[] ClaudeEfforts = { "Keep current", "Low", "Medium", "High", "Extra", "Max" };
        public const string ClaudeDefaultEffort = "Medium";
        public const string ClaudeEffortMenu = "Effort";

        // ChatGPT "Power" is a slider in the model menu ("GPT-6.2 Sol Light, 2 of 5"). These names map to
        // evenly spaced slider positions (Lowest = first, Highest = last). With the model on "Default",
        // the slider also picks the model (e.g. Luna / Sol / Astra).
        // ChatGPT's own names for the power slider's steps (its model button shows these; the slider's own
        // text says "Standard" for Medium and "Extended" for High). Specific models have exactly these 4
        // steps; Auto has 5, which these are spread across.
        public static readonly string[] ChatGptPowers = { "Keep current", "Light", "Medium", "High", "Extra High" };
        public const string ChatGptDefaultPower = "Medium";
        public const string ChatGptPowerItem = "Power";

        // How Quick Ask recognizes each app's model picker button.
        public const string ClaudePickerPrefix = "Model:";                         // e.g. "Model: Opus 5.5 High"
        public const string ChatGptPickerPattern = @"^(GPT|Auto|Default|o\d)";     // e.g. "GPT-6.2 Sol Light"
        public const string ClaudeMoreModels = "More models";
        public const string ChatGptSelectModel = "Select model";

        public const string ClaudeAppId = @"shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude";
        public const string ChatGptAppId = @"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App";
        public const string ClaudeExeMarker = @"\WindowsApps\Claude_";
        public const string ChatGptExeMarker = @"\WindowsApps\OpenAI.Codex_";
    }

    class ModelOption
    {
        public string Label;     // shown in Quick Ask
        public string AppName;   // start of the entry in the app's model menu; null = keep current

        public static ModelOption[] Parse(params string[] entries)
        {
            var list = new List<ModelOption>();
            foreach (string e in entries)
            {
                string[] parts = e.Split('|');
                list.Add(new ModelOption { Label = parts[0], AppName = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null });
            }
            return list.ToArray();
        }
    }

    // ---------------------------------------------------------------- driving the two apps
    static class Sender
    {
        // Each method returns null on success, or a message saying what went wrong. Nothing is
        // sent unless the app is showing a new, empty chat and the typed text arrived intact.

        public static string ToClaude(string text, string model, string effort)
        {
            bool wasRunning = AppRunning("claude", Config.ClaudeExeMarker);

            // Opening the link starts Claude if needed and switches its main window to a new chat.
            Process.Start(new ProcessStartInfo(Config.ClaudeNewChatUrl) { UseShellExecute = true });

            IntPtr w = IntPtr.Zero;
            if (!WaitFor(delegate { w = FindMainWindow(Config.ClaudeExeMarker, 500); return w != IntPtr.Zero; },
                         wasRunning ? 5000 : 20000))
                return "Couldn't find the Claude window.";
            BringToFront(w);

            AutomationElement root = AutomationElement.FromHandle(w);
            if (!WaitForNewChat(root, delegate { return ClaudeShowsNewChat(root); }, wasRunning ? 8000 : 25000))
                return "Claude didn't show a new, empty chat in time.";
            Log.Write("claude: new empty chat ready");

            if (model != null)
            {
                // When effort is also being set, leave the menu open so the effort step can reuse it.
                string modelError = Retry(delegate { return SelectClaudeModel(root, model, effort != null); });
                if (modelError != null) return modelError;
            }
            if (effort != null)
            {
                string effortError = Retry(delegate { return SelectClaudeEffort(root, effort); });
                if (effortError != null) return effortError;
            }
            return TypeAndSend(w, root, text, Config.ClaudeExeMarker);
        }

        public static string ToChatGpt(string text, string model, string power)
        {
            // Only consider a full-size window, so the small companion window isn't picked.
            IntPtr w = FindMainWindow(Config.ChatGptExeMarker, 500);
            bool cold = false;
            if (w == IntPtr.Zero)
            {
                cold = !AppRunning("ChatGPT", Config.ChatGptExeMarker);
                Launch(Config.ChatGptAppId); // starts the app, or brings back a window hidden in the tray
                if (!WaitFor(delegate { w = FindMainWindow(Config.ChatGptExeMarker, 500); return w != IntPtr.Zero; }, 20000))
                    return "Couldn't find the ChatGPT window.";
            }
            BringToFront(w);
            AutomationElement root = AutomationElement.FromHandle(w);

            // Click ChatGPT's own "New chat" button; fall back to Ctrl+N if it can't be found.
            AutomationElement button = null;
            WaitFor(delegate { button = FindNewChatButton(root); return button != null; }, cold ? 20000 : 2000);
            bool clicked = false;
            if (button != null)
            {
                try
                {
                    object pattern;
                    if (button.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                    {
                        ((InvokePattern)pattern).Invoke();
                        clicked = true;
                    }
                }
                catch { }
            }
            if (!clicked)
            {
                if (!WaitFor(delegate { return Native.GetForegroundWindow() == w; }, 2000))
                    return "Couldn't bring ChatGPT to the front.";
                WaitForModifiersReleased();
                Input.Chord(Config.ChatGptNewChat);
            }

            if (!WaitForNewChat(root, delegate { return AnyPageTitled(root, Config.ChatGptNewChatTitle); }, 6000))
                return "ChatGPT didn't show a new, empty chat in time.";
            Log.Write("chatgpt: new empty chat ready (" + (clicked ? "clicked New chat" : "used Ctrl+N") + ")");

            if (model != null)
            {
                string modelError = Retry(delegate { return SelectChatGptModel(root, model); });
                if (modelError != null) return modelError;
            }
            if (power != null)
            {
                string powerError = Retry(delegate { return SelectChatGptPower(root, w, power); });
                if (powerError != null) return powerError;
            }
            return TypeAndSend(w, root, text, Config.ChatGptExeMarker);
        }

        // Menus that are still opening or closing can briefly refuse clicks ("Operation is not valid due
        // to the current state of the object"). Such a step is tried again, up to three times in all.
        static string Retry(Func<string> step)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return step(); }
                catch (Exception ex) when (attempt < 3 &&
                    (ex is InvalidOperationException || ex is ElementNotAvailableException))
                {
                    Log.Write("retrying after: " + ex.Message);
                    Thread.Sleep(250);
                }
            }
        }

        // Called when the popup opens, while the user is still typing: finds both app windows and reads
        // their pages once. Chromium only builds its accessibility tree when something asks for it, so
        // doing this early makes the real send faster. It only reads; nothing in the apps changes.
        static int lastWarmUp;
        static int warming;

        public static void WarmUp()
        {
            if (lastWarmUp != 0 && Environment.TickCount - lastWarmUp < 15000) return;
            if (Interlocked.Exchange(ref warming, 1) == 1) return;
            lastWarmUp = Environment.TickCount;
            var t = new Thread(delegate()
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    var found = new List<string>();
                    foreach (string marker in new[] { Config.ClaudeExeMarker, Config.ChatGptExeMarker })
                    {
                        IntPtr w = FindMainWindow(marker, 500);
                        if (w == IntPtr.Zero) continue;
                        FindComposer(AutomationElement.FromHandle(w));
                        found.Add(marker == Config.ClaudeExeMarker ? "Claude" : "ChatGPT");
                    }
                    Log.Write("warm-up: " + (found.Count == 0 ? "no app windows" : string.Join(", ", found)) +
                              " in " + sw.ElapsedMilliseconds + " ms");
                }
                catch { }
                finally { Interlocked.Exchange(ref warming, 0); }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        public static string TestModel(string app, string model)
        {
            bool claude = app == "claude";
            IntPtr w = FindMainWindow(claude ? Config.ClaudeExeMarker : Config.ChatGptExeMarker, 500);
            if (w == IntPtr.Zero) return "window not found";
            AutomationElement root = AutomationElement.FromHandle(w);
            return Retry(delegate { return claude ? SelectClaudeModel(root, model, false) : SelectChatGptModel(root, model); });
        }

        public static string TestEffort(string effort)
        {
            IntPtr w = FindMainWindow(Config.ClaudeExeMarker, 500);
            if (w == IntPtr.Zero) return "window not found";
            AutomationElement root = AutomationElement.FromHandle(w);
            return Retry(delegate { return SelectClaudeEffort(root, effort); });
        }

        public static string TestPower(string power)
        {
            IntPtr w = FindMainWindow(Config.ChatGptExeMarker, 500);
            if (w == IntPtr.Zero) return "window not found";
            AutomationElement root = AutomationElement.FromHandle(w);
            return Retry(delegate { return SelectChatGptPower(root, w, power); });
        }

        // ------------------------------------------------ model selection
        // Claude: picker button "Model: Opus 5.5 High" -> menu with the main model; others under "More models".
        static string SelectClaudeModel(AutomationElement root, string model, bool keepMenuOpen)
        {
            bool done = false;
            AutomationElement picker = FindVisible(root, ControlType.Button,
                delegate(string n) { return n.StartsWith(Config.ClaudePickerPrefix); });
            if (picker == null) return "Couldn't find Claude's model picker.";
            if (NameIs(CurrentClaudeModel(picker), model))
            {
                Log.Write("model: Claude already on " + model);
                return null;
            }

            try
            {
                Expand(picker);
                // Wait for the menu: either the model is in the top level, or "More models" has appeared.
                AutomationElement option = null, more = null;
                Func<string, bool> isMore = delegate(string n) { return n.StartsWith(Config.ClaudeMoreModels); };
                WaitFor(delegate
                {
                    option = FindVisible(root, ControlType.RadioButton, delegate(string n) { return NameIs(n, model); });
                    if (option != null) return true;
                    more = FindVisible(root, ControlType.MenuItem, isMore);
                    return more != null;
                }, 1500);
                if (option == null && more != null)
                {
                    Thread.Sleep(80); // let the top level finish rendering before deciding the model isn't there
                    option = FindVisible(root, ControlType.RadioButton, delegate(string n) { return NameIs(n, model); });
                    if (option == null)
                    {
                        Expand(more);
                        option = WaitForOption(root, model, 1500);
                    }
                }
                if (option == null) return "Claude's model menu has no \"" + model + "\".";
                if (!IsSelected(option)) Click(option);

                // Confirm via the picker's label, e.g. "Model: Sonnet 5.5 High".
                bool switched = WaitFor(delegate
                {
                    AutomationElement p = FindVisible(root, ControlType.Button,
                        delegate(string n) { return n.StartsWith(Config.ClaudePickerPrefix); });
                    return p != null && NameIs(CurrentClaudeModel(p), model);
                }, 2000);
                Log.Write(switched ? "model: Claude switched to " + model : "model: Claude switch to " + model + " NOT confirmed");
                done = switched;
                return switched ? null : "Couldn't switch Claude to " + model + ".";
            }
            finally { if (!(done && keepMenuOpen)) CloseMenu(root, picker); }
        }

        // Claude effort: picker button ends with the effort ("Model: Opus 5.5 High") -> menu "Effort High" -> levels.
        // Models without effort levels have no "Effort" entry; then this step is skipped rather than failing.
        static string SelectClaudeEffort(AutomationElement root, string effort)
        {
            Func<string, bool> isPicker = delegate(string n) { return n.StartsWith(Config.ClaudePickerPrefix); };
            AutomationElement picker = FindVisible(root, ControlType.Button, isPicker);
            if (picker == null) return "Couldn't find Claude's model picker.";
            if (picker.Current.Name.EndsWith(" " + effort, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write("effort: Claude already on " + effort);
                CloseMenu(root, picker);   // the model step may have left it open for us
                return null;
            }

            try
            {
                Func<string, bool> isEffort = delegate(string n) { return n.StartsWith(Config.ClaudeEffortMenu + " "); };
                // Reuse the menu if the model step left it open; otherwise open it.
                AutomationElement effortMenu = FindVisible(root, ControlType.MenuItem, isEffort);
                if (effortMenu != null) Log.Write("effort: reusing the open menu");
                else
                {
                    Expand(picker);
                    effortMenu = WaitForVisible(root, ControlType.MenuItem, isEffort, 1200);
                }
                if (effortMenu == null)
                {
                    Log.Write("effort: this model has no effort setting, skipped");
                    return null;
                }
                Expand(effortMenu);
                AutomationElement option = WaitForVisible(root, ControlType.RadioButton,
                    delegate(string n) { return NameIs(n, effort); }, 1500);
                if (option == null) return "Claude's effort menu has no \"" + effort + "\".";
                if (!IsSelected(option)) Click(option);

                bool switched = WaitFor(delegate
                {
                    AutomationElement p = FindVisible(root, ControlType.Button, isPicker);
                    return p != null && p.Current.Name.EndsWith(" " + effort, StringComparison.OrdinalIgnoreCase);
                }, 2000);
                Log.Write(switched ? "effort: Claude switched to " + effort : "effort: Claude switch to " + effort + " NOT confirmed");
                return switched ? null : "Couldn't set Claude's effort to " + effort + ".";
            }
            finally { CloseMenu(root, picker); }
        }

        static string CurrentClaudeModel(AutomationElement picker)
        {
            return picker.Current.Name.Substring(Config.ClaudePickerPrefix.Length).Trim();
        }

        // ChatGPT: picker button (e.g. "GPT-6.2 Sol Light") -> "Select model" -> list of models.
        // The button shows the model in use rather than the menu choice, so the menu is always opened.
        static string SelectChatGptModel(AutomationElement root, string model)
        {
            var pickerPattern = new System.Text.RegularExpressions.Regex(Config.ChatGptPickerPattern);
            AutomationElement picker = FindVisible(root, ControlType.Button,
                delegate(string n) { return pickerPattern.IsMatch(n); }, true);
            if (picker == null) return "Couldn't find ChatGPT's model picker.";

            try
            {
                Func<string, bool> isSelect = delegate(string n) { return n == Config.ChatGptSelectModel; };
                if (!OpenMenu(root, picker, isSelect)) return "Couldn't open ChatGPT's model list.";
                AutomationElement select = FindVisible(root, ControlType.MenuItem, isSelect);
                if (select == null) return "Couldn't open ChatGPT's model list.";
                Click(select);

                AutomationElement option = WaitForOption(root, model, 1500);
                if (option == null) return "ChatGPT's model list has no \"" + model + "\".";
                // Click it even when it's already chosen: picking the same model changes nothing, and it
                // closes the menu properly. Backing out without a pick leaves the menu half-closed for a
                // few seconds, and then the power step can't open it.
                bool already = IsSelected(option);
                Click(option);
                Log.Write(already ? "model: ChatGPT already on " + model : "model: ChatGPT switched to " + model);
                return null;
            }
            finally { CloseMenu(root, picker); }
        }

        // ChatGPT power: a slider in the model menu, read from its "<label>, 2 of 5." text and moved with
        // Left/Right arrow keys sent straight to the page (works even if ChatGPT isn't in front).
        static string SelectChatGptPower(AutomationElement root, IntPtr w, string power)
        {
            int choice = Array.IndexOf(Config.ChatGptPowers, power);      // 1 = Light ... last = Extra High
            if (choice < 1) return "Unknown ChatGPT power \"" + power + "\".";
            double fraction = (choice - 1) / (double)(Config.ChatGptPowers.Length - 2);

            var pickerPattern = new System.Text.RegularExpressions.Regex(Config.ChatGptPickerPattern);
            AutomationElement picker = FindVisible(root, ControlType.Button,
                delegate(string n) { return pickerPattern.IsMatch(n); }, true);
            if (picker == null) return "Couldn't find ChatGPT's model picker.";

            try
            {
                // Wait for the menu itself ("Select model" is always there). Power sits next to it when the
                // model has one, so after that a short look is enough instead of waiting out a timeout.
                if (!OpenMenu(root, picker, delegate(string n) { return n == Config.ChatGptSelectModel; }))
                    return "Couldn't open ChatGPT's model menu.";
                AutomationElement slider = WaitForVisible(root, ControlType.MenuItem,
                    delegate(string n) { return n == Config.ChatGptPowerItem; }, 150);
                if (slider == null)
                {
                    Log.Write("power: this model has no power slider, skipped");
                    return null;
                }

                PowerReading now = null;
                if (!WaitFor(delegate { now = ReadPower(root); return now != null; }, 1000))
                    return "Couldn't read ChatGPT's power setting.";
                int goal = 1 + (int)Math.Round(fraction * (now.Max - 1));
                if (now.Position == goal)
                {
                    Log.Write("power: ChatGPT already at " + now.Label + " (" + goal + " of " + now.Max + ")");
                    return null;
                }

                IntPtr page = Native.FindRenderWidget(w);
                if (page == IntPtr.Zero) return "Couldn't find ChatGPT's page to adjust power.";
                slider.SetFocus();
                int misses = 0;
                for (int step = 0; step < now.Max * 2 + 2 && now.Position != goal; step++)
                {
                    int before = now.Position;
                    Input.PostArrow(page, now.Position < goal);
                    PowerReading next = null;
                    bool moved = WaitFor(delegate { next = ReadPower(root); return next != null && next.Position != before; }, 600);
                    if (next != null) now = next;
                    if (!moved)
                    {
                        // The key press didn't register (the slider can lose focus): focus it again and retry.
                        misses++;
                        try { slider.SetFocus(); } catch { }
                    }
                }
                if (misses > 0) Log.Write("power: " + misses + " key press(es) didn't register and were retried");
                if (now.Position != goal) return "Couldn't set ChatGPT's power to " + power + ".";
                Log.Write("power: ChatGPT set to " + now.Label + " (" + goal + " of " + now.Max + ")");
                return null;
            }
            finally { CloseMenu(root, picker); }
        }

        // Opens a picker's menu and waits for an entry that proves it's showing. A menu that was closed a
        // moment ago may still be animating shut and ignore the request, so: wait until no menu is on
        // screen, open, check, and try again (up to three times) if it didn't open.
        static bool OpenMenu(AutomationElement root, AutomationElement picker, Func<string, bool> shownEntry)
        {
            var menuCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                WaitFor(delegate { return root.FindFirst(TreeScope.Descendants, menuCondition) == null; }, 800);
                try { Expand(picker); }
                catch (InvalidOperationException)   // still closing from a moment ago: wait and try again
                {
                    Log.Write("menu: picker busy on try " + attempt);
                    Thread.Sleep(250);
                    continue;
                }
                if (WaitForVisible(root, ControlType.MenuItem, shownEntry, 700) != null)
                {
                    if (attempt > 1) Log.Write("menu: opened on try " + attempt);
                    return true;
                }
                LogMenuState(root, picker, attempt);
                CloseMenu(root, picker);
            }
            return false;
        }

        static void LogMenuState(AutomationElement root, AutomationElement picker, int attempt)
        {
            try
            {
                object p;
                string state = picker.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)
                    ? ((ExpandCollapsePattern)p).Current.ExpandCollapseState.ToString() : "?";
                var items = new List<string>();
                foreach (AutomationElement e in root.FindAll(TreeScope.Descendants,
                             new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
                    items.Add("'" + e.Current.Name + "'" + (e.Current.IsOffscreen ? " (offscreen)" : ""));
                int menus = root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu)).Count;
                Log.Write("menu: try " + attempt + " didn't open; picker '" + picker.Current.Name + "' " + state +
                          ", menus " + menus + ", items: " + (items.Count == 0 ? "none" : string.Join(", ", items)));
            }
            catch (Exception ex) { Log.Write("menu: try " + attempt + " didn't open (" + ex.Message + ")"); }
        }

        class PowerReading { public int Position, Max; public string Label; }

        static readonly System.Text.RegularExpressions.Regex PowerText =
            new System.Text.RegularExpressions.Regex(@"^(.*), (\d+) of (\d+)\.$");

        // Finds the slider's readout, e.g. "GPT-6.2 Sol Light, 2 of 5.", inside the open model menu.
        static PowerReading ReadPower(AutomationElement root)
        {
            AutomationElement menu = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu));
            if (menu == null) return null;
            foreach (AutomationElement t in menu.FindAll(TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
            {
                var m = PowerText.Match(t.Current.Name);
                if (m.Success)
                    return new PowerReading { Label = m.Groups[1].Value, Position = int.Parse(m.Groups[2].Value), Max = int.Parse(m.Groups[3].Value) };
            }
            return null;
        }

        // An entry in a model menu, e.g. "Opus 5.5 For complex work..." matches "Opus 5.5" (but not "Opus 5").
        static AutomationElement WaitForOption(AutomationElement root, string model, int timeoutMs)
        {
            return WaitForVisible(root, ControlType.RadioButton, delegate(string n) { return NameIs(n, model); }, timeoutMs);
        }

        static bool NameIs(string name, string model)
        {
            name = Normalize(name);
            return name == model || name.StartsWith(model + " ");
        }

        static AutomationElement FindVisible(AutomationElement root, ControlType type, Func<string, bool> nameTest,
                                             bool needsExpandCollapse = false)
        {
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
            {
                if (e.Current.IsOffscreen || !nameTest(e.Current.Name)) continue;
                object p;
                if (needsExpandCollapse && !e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) continue;
                return e;
            }
            return null;
        }

        static AutomationElement WaitForVisible(AutomationElement root, ControlType type, Func<string, bool> nameTest, int timeoutMs)
        {
            AutomationElement found = null;
            WaitFor(delegate { found = FindVisible(root, type, nameTest); return found != null; }, timeoutMs);
            return found;
        }

        static void Expand(AutomationElement e)
        {
            ((ExpandCollapsePattern)e.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        }

        static void Click(AutomationElement e)
        {
            object p;
            if (e.TryGetCurrentPattern(InvokePattern.Pattern, out p)) ((InvokePattern)p).Invoke();
            else if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) ((SelectionItemPattern)p).Select();
            else if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) ((ExpandCollapsePattern)p).Expand();
        }

        static bool IsSelected(AutomationElement e)
        {
            try
            {
                object p;
                return e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p) && ((SelectionItemPattern)p).Current.IsSelected;
            }
            catch { return false; }
        }

        // Close the picker's menu if it's still open (choosing an entry usually closes it already).
        static void CloseMenu(AutomationElement root, AutomationElement picker)
        {
            try
            {
                object p;
                if (picker.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p))
                {
                    var ec = (ExpandCollapsePattern)p;
                    if (ec.Current.ExpandCollapseState != ExpandCollapseState.Collapsed) ec.Collapse();
                }
            }
            catch { }
        }

        // Ready = the page check passes and the same empty message box stays in place for a short moment.
        // The settle time catches a page that is about to be rebuilt (e.g. already on a new chat when
        // "New chat" was clicked), whose message box would be replaced right after we found it.
        const int SettleMs = 250;

        static bool WaitForNewChat(AutomationElement root, Func<bool> pageIsNewChat, int timeoutMs)
        {
            int[] lastId = null;
            var stable = new Stopwatch();
            string reason = "not checked yet";
            bool ok = WaitFor(delegate
            {
                if (!pageIsNewChat()) { reason = "page isn't a new chat"; lastId = null; return false; }
                AutomationElement box = FindComposer(root);
                if (box == null) { reason = "message box not found"; lastId = null; return false; }
                if (!IsEmpty(box)) { reason = "message box isn't empty"; lastId = null; return false; }
                reason = "message box kept changing";
                int[] id = box.GetRuntimeId();
                if (lastId == null || !Automation.Compare(id, lastId))
                {
                    lastId = id;
                    stable.Restart();
                    return false;
                }
                return stable.ElapsedMilliseconds >= SettleMs;
            }, timeoutMs);
            if (!ok)
            {
                var pages = new List<string>();
                try
                {
                    foreach (AutomationElement doc in WebPages(root))
                    {
                        Uri u;
                        string addr = GetValue(doc);
                        pages.Add(addr != null && Uri.TryCreate(addr, UriKind.Absolute, out u) ? u.Scheme + "://" + u.Host + u.AbsolutePath : "?");
                    }
                }
                catch { }
                Log.Write("new-chat wait timed out: " + reason + "; pages: " + string.Join(", ", pages.ToArray()));
            }
            return ok;
        }

        static string TypeAndSend(IntPtr w, AutomationElement root, string text, string marker)
        {
            if (!BringToFront(w) || !ForegroundIs(marker))
                return "Windows wouldn't let Quick Ask bring the app to the front.";

            // Look the message box up fresh on every check, in case the page replaced it.
            bool sawBox = false;
            if (!WaitFor(delegate
            {
                AutomationElement b = FindComposer(root);
                if (b == null) return false;
                sawBox = true;
                if (b.Current.HasKeyboardFocus) return true;
                b.SetFocus();
                return false;
            }, 2000))
            {
                Log.Write("focus failed: message box " + (sawBox ? "found but never focused" : "not found"));
                return "Couldn't put the cursor in the message box.";
            }
            Log.Write("typing " + text.Length + " chars");

            WaitForModifiersReleased();
            Input.TypeText(text);

            string want = Normalize(text);
            string got = null;
            if (!WaitFor(delegate
            {
                AutomationElement b = FindComposer(root);
                got = b == null ? null : Normalize(GetValue(b));
                return got == want;
            }, 2500))
            {
                Log.Write("text check failed: expected " + want.Length + " chars, box has " + (got ?? "").Length);
                return "The text didn't arrive in the message box correctly, so it wasn't sent.";
            }

            Input.Chord(Keys.Return);
            return null;
        }

        // ------------------------------------------------ UI Automation helpers
        static readonly Condition RootWebAreaCondition =
            new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea");
        static readonly Condition EditCondition =
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);

        // A window can hold several web pages (e.g. Claude's own app frame plus the claude.ai page),
        // so these helpers look at all of them rather than the first one found.
        static AutomationElementCollection WebPages(AutomationElement root)
        {
            return root.FindAll(TreeScope.Descendants, RootWebAreaCondition);
        }

        // True if any page in the window is claude.ai/new (Chromium exposes a page's address as its value).
        static bool ClaudeShowsNewChat(AutomationElement root)
        {
            foreach (AutomationElement doc in WebPages(root))
                if (IsClaudeNewChat(GetValue(doc))) return true;
            return false;
        }

        // True if any page in the window has the given title.
        static bool AnyPageTitled(AutomationElement root, string title)
        {
            foreach (AutomationElement doc in WebPages(root))
                if (doc.Current.Name == title) return true;
            return false;
        }

        static bool IsClaudeNewChat(string address)
        {
            Uri uri;
            if (address == null || !Uri.TryCreate(address, UriKind.Absolute, out uri)) return false;
            return uri.Host.EndsWith("claude.ai", StringComparison.OrdinalIgnoreCase)
                && uri.AbsolutePath.TrimEnd('/') == "/new";
        }

        // The chat's message box: the rich-text editor both apps use (ProseMirror), else the first edit field.
        static AutomationElement FindComposer(AutomationElement root)
        {
            AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, EditCondition);
            AutomationElement first = null;
            foreach (AutomationElement e in edits)
            {
                if (e.Current.ClassName.IndexOf("ProseMirror", StringComparison.OrdinalIgnoreCase) >= 0) return e;
                if (first == null && e.Current.IsKeyboardFocusable) first = e;
            }
            return first;
        }

        static AutomationElement FindNewChatButton(AutomationElement root)
        {
            var condition = new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, Config.ChatGptNewChatButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            AutomationElement fallback = null;
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, condition))
            {
                if (!e.Current.IsOffscreen) return e;
                if (fallback == null) fallback = e;
            }
            return fallback;
        }

        static string GetValue(AutomationElement e)
        {
            try
            {
                object pattern;
                if (e.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                    return ((ValuePattern)pattern).Current.Value;
            }
            catch { }
            return null;
        }

        static bool IsEmpty(AutomationElement box)
        {
            string v = GetValue(box);
            return v != null && Normalize(v).Length == 0;
        }

        // Collapse whitespace (editors use non-breaking spaces and trailing newlines) for comparisons.
        static string Normalize(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c) || c == ' ' || c == '​' || c == '﻿')
                {
                    space = true;
                    continue;
                }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------ window helpers
        // Windows restricts which apps may switch the foreground window, so try progressively stronger ways.
        static bool BringToFront(IntPtr w)
        {
            if (Native.IsIconic(w)) Native.ShowWindow(w, Native.SW_RESTORE);
            if (Native.GetForegroundWindow() == w) return true;

            Native.SetForegroundWindow(w);
            if (WaitFor(delegate { return Native.GetForegroundWindow() == w; }, 300))
            {
                Log.Write("front: SetForegroundWindow ok");
                return true;
            }

            // Fallback 1: share input state with the current foreground window's thread, then switch.
            uint pid;
            uint fgThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
            uint me = Native.GetCurrentThreadId();
            if (fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true))
            {
                try
                {
                    Native.BringWindowToTop(w);
                    Native.SetForegroundWindow(w);
                }
                finally { Native.AttachThreadInput(me, fgThread, false); }
            }
            if (WaitFor(delegate { return Native.GetForegroundWindow() == w; }, 300))
            {
                Log.Write("front: AttachThreadInput fallback ok");
                return true;
            }

            // Fallback 2: the shell's own window-switch call.
            Native.SwitchToThisWindow(w, true);
            bool ok = WaitFor(delegate { return Native.GetForegroundWindow() == w; }, 500);
            Log.Write(ok ? "front: SwitchToThisWindow fallback ok" : "front: all methods FAILED");
            return ok;
        }

        static void Launch(string appId)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", appId) { UseShellExecute = false });
        }

        // Polls until the condition is true. Errors (e.g. a page element that just went away) count as "not yet".
        static bool WaitFor(Func<bool> condition, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                try { if (condition()) return true; }
                catch { }
                if (sw.ElapsedMilliseconds >= timeoutMs) return false;
                Thread.Sleep(40);
            }
        }

        static void WaitForModifiersReleased()
        {
            int[] mods = { 0x10, 0x11, 0x12, 0x5B, 0x5C }; // Shift, Ctrl, Alt, LWin, RWin
            WaitFor(delegate
            {
                foreach (int vk in mods) if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) return false;
                return true;
            }, 1500);
        }

        static bool AppRunning(string processName, string marker)
        {
            foreach (var p in Process.GetProcessesByName(processName))
                if (IsAppProcess((uint)p.Id, marker)) return true;
            return false;
        }

        static bool ForegroundIs(string marker)
        {
            uint pid;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
            return IsAppProcess(pid, marker);
        }

        // Largest visible top-level window that belongs to the app.
        static IntPtr FindMainWindow(string marker, int minWidth)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            var known = new Dictionary<uint, bool>();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
                if (Native.GetWindowTextLength(h) == 0) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                bool mine;
                if (!known.TryGetValue(pid, out mine)) { mine = IsAppProcess(pid, marker); known[pid] = mine; }
                if (!mine) return true;
                Native.RECT r;
                Native.GetWindowRect(h, out r);
                int width = r.Right - r.Left;
                long area = (long)width * (r.Bottom - r.Top);
                if ((width >= minWidth || Native.IsIconic(h)) && area >= bestArea) { best = h; bestArea = area; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        static bool IsAppProcess(uint pid, string marker)
        {
            IntPtr h = Native.OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref len)
                    && sb.ToString().IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            finally { Native.CloseHandle(h); }
        }
    }

    static class Input
    {
        public static void Chord(params Keys[] keys)
        {
            var list = new List<Native.INPUT>();
            foreach (var k in keys) list.Add(Make(k, false));
            for (int i = keys.Length - 1; i >= 0; i--) list.Add(Make(keys[i], true));
            Native.INPUT[] arr = list.ToArray();
            Native.SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        // Sends a Left or Right arrow key straight to a window, without needing it to be in front.
        public static void PostArrow(IntPtr window, bool right)
        {
            int vk = right ? 0x27 : 0x25, scan = right ? 0x4D : 0x4B;
            int lParam = 1 | (scan << 16) | (1 << 24);   // repeat count 1, scan code, extended key
            Native.PostMessage(window, 0x0100, (IntPtr)vk, (IntPtr)lParam);                              // WM_KEYDOWN
            Native.PostMessage(window, 0x0101, (IntPtr)vk, (IntPtr)(lParam | (1 << 30) | (1 << 31)));     // WM_KEYUP
        }

        // Types text as Unicode characters, so the clipboard is never used.
        public static void TypeText(string text)
        {
            var list = new List<Native.INPUT>();
            foreach (char c in text)
            {
                if (c == '\r') continue;
                if (c == '\n')
                {
                    // A new line is Shift+Enter in both apps; a plain Enter would send the message early.
                    list.Add(Make(Keys.ShiftKey, false));
                    list.Add(Make(Keys.Return, false));
                    list.Add(Make(Keys.Return, true));
                    list.Add(Make(Keys.ShiftKey, true));
                }
                else
                {
                    list.Add(MakeChar(c, false));
                    list.Add(MakeChar(c, true));
                }
                if (list.Count >= 400) Flush(list);
            }
            Flush(list);
        }

        static void Flush(List<Native.INPUT> list)
        {
            if (list.Count == 0) return;
            Native.INPUT[] arr = list.ToArray();
            Native.SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(Native.INPUT)));
            list.Clear();
            Thread.Sleep(5);
        }

        static Native.INPUT MakeChar(char c, bool up)
        {
            var inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            inp.u.ki.wVk = 0;
            inp.u.ki.wScan = c;
            inp.u.ki.dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0);
            return inp;
        }

        static Native.INPUT Make(Keys k, bool up)
        {
            var inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            inp.u.ki.wVk = (ushort)k;
            inp.u.ki.dwFlags = up ? Native.KEYEVENTF_KEYUP : 0;
            return inp;
        }
    }

    // Step-by-step log at %APPDATA%\QuickAsk\log.txt. Records steps and text lengths, never the text itself.
    static class Log
    {
        static readonly string PathName = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickAsk", "log.txt");
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName));
                    var info = new FileInfo(PathName);
                    if (info.Exists && info.Length > 512 * 1024) info.Delete();
                    File.AppendAllText(PathName, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") +
                        "  [+" + Clock.ElapsedMilliseconds + "ms]  " + message + Environment.NewLine);
                }
            }
            catch { }
        }

        public static void Restart(string message)
        {
            Clock.Restart();
            Write(message);
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue("QuickAsk") != null;
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("QuickAsk", "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue("QuickAsk", false);
            }
        }
    }

    // ---------------------------------------------------------------- Win32
    static class Native
    {
        public const int HWND_BROADCAST = 0xffff;
        public static readonly int WM_QUICKASK_SHOW = RegisterWindowMessage("QuickAsk.Show");
        public const int WM_HOTKEY = 0x0312;
        public const int EM_SETCUEBANNER = 0x1501;
        public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;
        public const int SW_RESTORE = 9;
        public const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4;

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        public const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        // Posts "show" to the popup of an already-running Quick Ask. (A broadcast doesn't reach it:
        // Windows skips owned windows, and the popup is owned because it has no taskbar button.)
        public static void ShowRunningCopy()
        {
            uint me = (uint)Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                var title = new StringBuilder(64);
                GetWindowText(h, title, title.Capacity);
                if (title.ToString() != "Quick Ask") return true;
                try { if (Process.GetProcessById((int)pid).ProcessName != "QuickAsk") return true; }
                catch { return true; }
                PostMessage(h, WM_QUICKASK_SHOW, IntPtr.Zero, IntPtr.Zero);
                return false;
            }, IntPtr.Zero);
        }

        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

        // The child window that hosts an Electron/Chromium app's web page and receives its keyboard input.
        public static IntPtr FindRenderWidget(IntPtr top)
        {
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(top, delegate(IntPtr h, IntPtr l)
            {
                var sb = new StringBuilder(256);
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() == "Chrome_RenderWidgetHostHWND" && IsWindowVisible(h)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion u; }
        [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    }
}
