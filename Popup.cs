// Quick Ask popup window (WPF): app switcher, model/effort chips, themes, and the frosted or solid look.
// The sending itself lives in QuickAsk.cs (Sender); this file only handles the window and its settings.
using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using WF = System.Windows.Forms;
using GDI = System.Drawing;

namespace QuickAsk
{
    // ---------------------------------------------------------------- color themes
    class Theme
    {
        public string Name;
        public bool Light;
        public Color Bg, Surface, Chip, ChipHover, Text, Muted, Line, Menu, Error;

        static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        static Theme Make(string name, bool light, string bg, string surface, string chip, string hover,
                          string text, string muted, string line, string menu, string error)
        {
            return new Theme
            {
                Name = name, Light = light, Bg = C(bg), Surface = C(surface), Chip = C(chip), ChipHover = C(hover),
                Text = C(text), Muted = C(muted), Line = C(line), Menu = C(menu), Error = C(error)
            };
        }

        // To add a theme, add a line here: name, light?, background, text box, chip, chip hover,
        // text, muted text, lines, menu background, error text.
        public static readonly Theme[] All =
        {
            // Mostly neutral grays (like macOS), each with only a hint of its color.
            Make("Midnight", false, "#1E1E20", "#252527", "#2E2E31", "#3A3A3E", "#F5F5F7", "#8E8E93", "#38383C", "#232325", "#FF6B6B"),
            Make("Graphite", false, "#141414", "#1C1C1C", "#262626", "#323232", "#FFFFFF", "#8A8A8A", "#2E2E2E", "#1A1A1A", "#FF6B6B"),
            Make("Ocean",    false, "#171C22", "#1E242B", "#262D35", "#313A45", "#EEF3F8", "#8B98A6", "#2E3641", "#1B2027", "#FF7B7B"),
            Make("Forest",   false, "#181D1A", "#1F2521", "#272E29", "#323B35", "#EFF4F0", "#8C9A90", "#2F3832", "#1C211E", "#FF7B7B"),
            Make("Sunset",   false, "#211B1A", "#29211F", "#322826", "#3E3330", "#F8F0EE", "#A6938E", "#3A302D", "#251E1D", "#FF9A8A"),
            Make("Lavender", false, "#1D1B22", "#24212A", "#2D2934", "#383341", "#F3F0F8", "#9A93A7", "#34303D", "#211F27", "#FF8FA8"),
            Make("Light",    true,  "#F5F5F7", "#FFFFFF", "#E8E8ED", "#DCDCE1", "#1D1D1F", "#6E6E73", "#D2D2D7", "#FFFFFF", "#D70015"),
        };
    }

    // ---------------------------------------------------------------- the popup
    class PopupWindow : Window
    {
        const int HotkeyId = 1;
        static readonly Color ClaudeColor = Color.FromRgb(217, 119, 87);
        static readonly Color GptColor = Color.FromRgb(16, 163, 127);

        readonly ResourceDictionary themeDict = new ResourceDictionary();
        readonly ResourceDictionary styles;
        readonly SolidColorBrush accent = new SolidColorBrush(ClaudeColor);
        readonly FrameworkElement layout;
        const int MaxInputLines = 6;
        readonly Border panel;
        readonly FrameworkElement panelLine;
        readonly StackPanel modelList, effortRow;
        readonly TextBlock effortTitle, themeValue;
        readonly Button themeButton;
        bool panelOpen;
        readonly Border root, sendKey;
        readonly ScaleTransform zoom;
        readonly FrameworkElement footer;
        readonly Image appIcon;
        readonly FrameworkElement appDot;
        readonly ImageSource[] icons = new ImageSource[2];   // Claude, ChatGPT (null = show the dot)
        readonly System.Collections.Generic.List<string> history = new System.Collections.Generic.List<string>();
        int historyPos;          // == history.Count while editing a new prompt
        string draft = "";       // what was typed before browsing history
        double lineHeight, inputTarget;
        readonly TextBlock placeholder, status, appName, modelText, effortText, effortLabel, sendGlyph;
        readonly TextBox input;
        readonly Button appChip, modelChip, effortChip, optionsButton, sendButton;
        readonly WF.NotifyIcon tray = new WF.NotifyIcon();
        readonly string settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickAsk", "settings.txt");

        int target;                                  // 0 = Claude, 1 = ChatGPT
        readonly int[] modelIndex = new int[2];      // per app, index into Config model lists
        int effortIndex = Array.IndexOf(Config.ClaudeEfforts, Config.ClaudeDefaultEffort);
        int powerIndex = Array.IndexOf(Config.ChatGptPowers, Config.ChatGptDefaultPower);
        int themeIndex;
        bool frosted = true;
        bool busy, menuOpen, showingError;
        IntPtr hwnd;

        Theme T { get { return Theme.All[themeIndex]; } }

        public PopupWindow()
        {
            Title = "Quick Ask";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 660;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = new Thickness(-1),   // lets the frosted backdrop show through
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false,
            });

            styles = (ResourceDictionary)XamlReader.Parse(StylesXaml);
            Resources.MergedDictionaries.Add(themeDict);
            Resources.MergedDictionaries.Add(styles);
            themeDict["Accent"] = accent;

            layout = (FrameworkElement)XamlReader.Parse(LayoutXaml);
            Content = layout;
            root = (Border)layout.FindName("Root");
            sendKey = (Border)layout.FindName("SendKey");
            zoom = (ScaleTransform)layout.FindName("Zoom");
            footer = (FrameworkElement)layout.FindName("Footer");
            appIcon = (Image)layout.FindName("AppIcon");
            appDot = (FrameworkElement)layout.FindName("AppDot");
            placeholder = (TextBlock)layout.FindName("Placeholder");
            status = (TextBlock)layout.FindName("Status");
            appName = (TextBlock)layout.FindName("AppName");
            modelText = (TextBlock)layout.FindName("ModelText");
            effortText = (TextBlock)layout.FindName("EffortText");
            effortLabel = (TextBlock)layout.FindName("EffortLabel");
            sendGlyph = (TextBlock)layout.FindName("SendGlyph");
            input = (TextBox)layout.FindName("Input");
            appChip = (Button)layout.FindName("AppChip");
            modelChip = (Button)layout.FindName("ModelChip");
            effortChip = (Button)layout.FindName("EffortChip");
            optionsButton = (Button)layout.FindName("OptionsButton");
            sendButton = (Button)layout.FindName("SendButton");
            panel = (Border)layout.FindName("Panel");
            panelLine = (FrameworkElement)layout.FindName("PanelLine");
            modelList = (StackPanel)layout.FindName("ModelList");
            effortRow = (StackPanel)layout.FindName("EffortRow");
            effortTitle = (TextBlock)layout.FindName("EffortTitle");
            themeValue = (TextBlock)layout.FindName("ThemeValue");
            themeButton = (Button)layout.FindName("ThemeButton");

            appChip.Click += delegate { SetTarget(1 - target); };
            modelChip.Click += delegate { OpenPanel(); };
            effortChip.Click += delegate { OpenPanel(); };
            optionsButton.Click += delegate { OpenPanel(); };
            themeButton.Click += delegate { ShowThemeMenu(); };
            sendButton.Click += delegate { Submit(); };
            input.TextChanged += delegate
            {
                bool empty = input.Text.Length == 0;
                placeholder.Visibility = empty ? Visibility.Visible : Visibility.Hidden;
                // The Enter key cap lights up in the app's color once there's something to send.
                if (empty) { sendKey.ClearValue(Border.BackgroundProperty); sendGlyph.ClearValue(TextBlock.ForegroundProperty); }
                else { sendKey.Background = accent; sendGlyph.Foreground = Brushes.White; }
                if (showingError) ShowHints();
                // Let the text re-wrap first, then grow or shrink the box to fit.
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)FitInputHeight);
            };

            // One line tall to start; FitInputHeight grows it as lines are added.
            lineHeight = Math.Ceiling(input.FontFamily.LineSpacing * input.FontSize);
            inputTarget = lineHeight;
            input.Height = lineHeight;
            icons[0] = AppIcon.Load(Config.ClaudeAppId, 48);
            icons[1] = AppIcon.Load(Config.ChatGptAppId, 48);
            PreviewKeyDown += OnKey;
            Deactivated += delegate { if (!busy && !menuOpen) Hide(); };
            SourceInitialized += OnSourceInitialized;

            LoadSettings();
            SetupTray();
            ApplyTheme();
            ApplyTarget(false);
            new WindowInteropHelper(this).EnsureHandle();   // registers the hotkey while still hidden
        }

        // ------------------------------------------------ native window setup
        void OnSourceInitialized(object sender, EventArgs e)
        {
            hwnd = new WindowInteropHelper(this).Handle;
            HwndSource source = HwndSource.FromHwnd(hwnd);
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            source.AddHook(WndProc);
            if (!Native.RegisterHotKey(hwnd, HotkeyId, Config.HotkeyModifiers | Native.MOD_NOREPEAT, (uint)Config.HotkeyKey))
                tray.ShowBalloonTip(5000, "Quick Ask", Config.HotkeyLabel + " is already used by another app.", WF.ToolTipIcon.Warning);
            ApplyBackdrop();
        }

        // Windows 11 window effects: dark/light frame, rounded corners, frosted (acrylic) backdrop, accent border.
        void ApplyBackdrop()
        {
            if (hwnd == IntPtr.Zero) return;
            int dark = T.Light ? 0 : 1;
            Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);        // DWMWA_USE_IMMERSIVE_DARK_MODE
            int round = 2;
            Native.DwmSetWindowAttribute(hwnd, 33, ref round, 4);       // DWMWA_WINDOW_CORNER_PREFERENCE: round
            int backdrop = frosted ? 3 : 1;
            Native.DwmSetWindowAttribute(hwnd, 38, ref backdrop, 4);    // DWMWA_SYSTEMBACKDROP_TYPE: acrylic / none
            Color c = T.Line;   // a quiet hairline border in the theme's line color
            int border = c.R | (c.G << 8) | (c.B << 16);
            Native.DwmSetWindowAttribute(hwnd, 34, ref border, 4);      // DWMWA_BORDER_COLOR
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                if (IsVisible && !busy) Hide(); else ShowAsk();
                handled = true;
            }
            else if (msg == Native.WM_QUICKASK_SHOW)
            {
                ShowAsk();
                handled = true;
            }
            return IntPtr.Zero;
        }

        protected override void OnClosed(EventArgs e)
        {
            Native.UnregisterHotKey(hwnd, HotkeyId);
            tray.Visible = false;
            tray.Dispose();
            base.OnClosed(e);
        }

        // ------------------------------------------------ show / hide
        void ShowAsk()
        {
            if (busy) return;
            ClosePanel();
            CenterOnCursorScreen();   // place it before showing to avoid a flash at the old spot
            Show();
            CenterOnCursorScreen();
            // Moving to a monitor with different scaling resizes the window; center again once that settles.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)CenterOnCursorScreen);
            Activate();
            input.Focus();
            Keyboard.Focus(input);
            input.SelectAll();
            Sender.WarmUp();   // get the apps ready while you type

            // Mac-style entrance: a quick fade while growing from 97% to full size.
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
            root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }

        // Smoothly resizes the text box to its number of lines (up to MaxInputLines, then it scrolls).
        void FitInputHeight()
        {
            int lines = input.LineCount;
            if (lines < 1) lines = 1;
            double target = Math.Min(lines, MaxInputLines) * lineHeight;
            if (target == inputTarget) return;
            inputTarget = target;
            input.BeginAnimation(HeightProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }


        // ------------------------------------------------ prompt history (this session only, never saved)
        void Remember(string text)
        {
            if (history.Count == 0 || history[history.Count - 1] != text) history.Add(text);
            if (history.Count > 50) history.RemoveAt(0);
            historyPos = history.Count;
        }

        void BrowseHistory(int step)
        {
            int pos = historyPos + step;
            if (pos < 0 || pos > history.Count) return;
            if (historyPos == history.Count) draft = input.Text;   // keep what was being typed
            historyPos = pos;
            input.Text = pos == history.Count ? draft : history[pos];
            input.CaretIndex = input.Text.Length;
        }

        // Centers horizontally on the monitor under the mouse, a bit above the middle, in real screen pixels.
        void CenterOnCursorScreen()
        {
            if (hwnd == IntPtr.Zero) return;
            System.Drawing.Rectangle area = WF.Screen.FromPoint(WF.Cursor.Position).WorkingArea;
            Native.RECT r;
            Native.GetWindowRect(hwnd, out r);
            int width = r.Right - r.Left;
            int x = area.Left + (area.Width - width) / 2;
            int y = area.Top + (int)(area.Height * 0.28);
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        // ------------------------------------------------ keyboard
        void OnKey(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys mods = Keyboard.Modifiers;
            bool handled = true;

            // While the model & effort panel is open: arrows choose, Enter/Esc/Ctrl+K close it.
            if (panelOpen && mods == ModifierKeys.None && (key == Key.Up || key == Key.Down))
                SetModel(Clamp(modelIndex[target] + (key == Key.Down ? 1 : -1), Models(target).Length));
            else if (panelOpen && mods == ModifierKeys.None && (key == Key.Left || key == Key.Right))
                SetEffort(Clamp(EffortIndex() + (key == Key.Right ? 1 : -1), EffortChoices().Length));
            else if (panelOpen && key == Key.Escape) ClosePanel();
            else if (mods == ModifierKeys.Control && key == Key.K) OpenPanel();

            else if (key == Key.Escape) Hide();
            else if (key == Key.Tab) SetTarget(1 - target);
            else if (key == Key.Enter && mods == ModifierKeys.None) Submit();
            else if (key == Key.Enter && mods == ModifierKeys.Shift)
            {
                // Shift+Enter: new line (sent to the app as Shift+Enter too, so it doesn't send early).
                input.SelectedText = Environment.NewLine;
                input.CaretIndex = input.SelectionStart + input.SelectionLength;
            }
            else if (key == Key.Up && mods == ModifierKeys.None &&
                     input.GetLineIndexFromCharacterIndex(input.CaretIndex) <= 0) BrowseHistory(-1);
            else if (key == Key.Down && mods == ModifierKeys.None && historyPos < history.Count &&
                     input.GetLineIndexFromCharacterIndex(input.CaretIndex) >= input.LineCount - 1) BrowseHistory(1);
            else if (mods == ModifierKeys.Control && key == Key.D1) SetTarget(0);
            else if (mods == ModifierKeys.Control && key == Key.D2) SetTarget(1);
            else if (mods == ModifierKeys.Control && key == Key.M) SetModel((modelIndex[target] + 1) % Models(target).Length);
            else if (mods == ModifierKeys.Control && key == Key.E) SetEffort((EffortIndex() + 1) % EffortChoices().Length);
            else if (mods == ModifierKeys.Control && key == Key.T) SetTheme((themeIndex + 1) % Theme.All.Length);
            else handled = false;

            e.Handled = handled;
        }

        static int Clamp(int i, int count) { return i < 0 ? 0 : i >= count ? count - 1 : i; }

        // ------------------------------------------------ model & effort panel (Ctrl+K)
        // Opens inside the popup, under the text: models in a list on the left (↑↓), effort or power as
        // a row of pills on the right (←→). Changes apply right away; typing and Enter keep working; Esc closes it.
        void OpenPanel()
        {
            if (panelOpen) { input.Focus(); return; }
            panelOpen = true;
            BuildPanel();
            panel.Visibility = Visibility.Visible;
            panelLine.Visibility = Visibility.Visible;
            panel.Measure(new Size(Math.Max(100, root.ActualWidth), double.PositiveInfinity));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            // FillBehavior.Stop: afterwards the panel sizes itself again (e.g. when Tab changes the model list).
            panel.BeginAnimation(HeightProperty, new DoubleAnimation(0, panel.DesiredSize.Height,
                TimeSpan.FromMilliseconds(170)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            input.Focus();
        }

        void ClosePanel()
        {
            panelOpen = false;
            panel.BeginAnimation(HeightProperty, null);
            panel.Visibility = Visibility.Collapsed;
            panelLine.Visibility = Visibility.Collapsed;
        }

        void BuildPanel()
        {
            // Models: one row each, the chosen one highlighted with a check mark.
            modelList.Children.Clear();
            string[] models = ModelLabels();
            for (int i = 0; i < models.Length; i++)
            {
                int index = i;
                bool chosen = i == modelIndex[target];
                var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 4, 10, 4), Cursor = Cursors.Hand };
                if (chosen) row.SetResourceReference(Border.BackgroundProperty, "ChipHover");
                else row.Background = Brushes.Transparent;
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                var check = new TextBlock { Text = chosen ? "✓" : "", Width = 18, FontWeight = FontWeights.Bold, Foreground = accent };
                var label = new TextBlock { Text = i == 0 ? "Keep current" : models[i] };
                if (i == 0) label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                if (chosen) label.FontWeight = FontWeights.SemiBold;
                line.Children.Add(check);
                line.Children.Add(label);
                row.Child = line;
                row.MouseLeftButtonDown += delegate { SetModel(index); };
                modelList.Children.Add(row);
            }

            // Effort / power: pills in a row, the chosen one filled with the app's color.
            effortRow.Children.Clear();
            string[] efforts = EffortChoices();
            for (int i = 0; i < efforts.Length; i++)
            {
                int index = i;
                bool chosen = i == EffortIndex();
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 10, 4),
                    Margin = new Thickness(0, 0, 5, 0), Cursor = Cursors.Hand
                };
                var text = new TextBlock { Text = i == 0 ? "Current" : efforts[i], FontSize = 12 };
                if (chosen) { pill.Background = accent; text.Foreground = Brushes.White; text.FontWeight = FontWeights.SemiBold; }
                else
                {
                    pill.SetResourceReference(Border.BackgroundProperty, "Chip");
                    pill.SetResourceReference(Border.BorderBrushProperty, "Line");
                    pill.BorderThickness = new Thickness(1);
                    pill.Padding = new Thickness(9, 2, 9, 3);   // keeps the same size as the filled pill
                }
                pill.Child = text;
                pill.MouseLeftButtonDown += delegate { SetEffort(index); };
                effortRow.Children.Add(pill);
            }
            effortTitle.Text = EffortName().ToUpper();
            themeValue.Text = T.Name;
        }

        // ------------------------------------------------ app, model, effort
        ModelOption[] Models(int app) { return app == 0 ? Config.ClaudeModels : Config.ChatGptModels; }
        string[] EffortChoices() { return target == 0 ? Config.ClaudeEfforts : Config.ChatGptPowers; }
        int EffortIndex() { return target == 0 ? effortIndex : powerIndex; }
        string EffortName() { return target == 0 ? "Effort" : "Power"; }
        string CurrentEffort() { int i = EffortIndex(); return i <= 0 ? null : EffortChoices()[i]; }

        void SetTarget(int t)
        {
            if (t == target) return;
            target = t;
            ApplyTarget(true);
            SaveSettings();
        }

        void SetModel(int index)
        {
            modelIndex[target] = index;
            ApplyTarget(false);
            SaveSettings();
        }

        void SetEffort(int index)
        {
            if (target == 0) effortIndex = index; else powerIndex = index;
            ApplyTarget(false);
            SaveSettings();
        }

        void ApplyTarget(bool animate)
        {
            Color c = target == 0 ? ClaudeColor : GptColor;
            var duration = TimeSpan.FromMilliseconds(animate ? 220 : 0);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            accent.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, duration) { EasingFunction = ease });

            // Footer: "[icon] Claude │ Opus 5.5 · Medium effort". Values left on "Keep current" show muted.
            appName.Text = target == 0 ? "Claude" : "ChatGPT";
            appIcon.Source = icons[target];
            appIcon.Visibility = icons[target] != null ? Visibility.Visible : Visibility.Collapsed;
            appDot.Visibility = icons[target] != null ? Visibility.Collapsed : Visibility.Visible;
            ModelOption model = Models(target)[modelIndex[target]];
            modelText.Text = model.AppName == null ? "Current model" : model.Label;
            SetMuted(modelText, model.AppName == null);
            string effort = CurrentEffort();
            effortText.Text = effort ?? "Current";
            SetMuted(effortText, effort == null);
            effortLabel.Text = " " + EffortName().ToLower();
            modelChip.ToolTip = "Model  (Ctrl+K, then ↑↓)";
            effortChip.ToolTip = EffortName() + "  (Ctrl+K, then ←→)";

            placeholder.Text = target == 0 ? "Ask Claude…" : "Ask ChatGPT…";
            if (panelOpen) BuildPanel();
            ApplyBackdrop();
        }

        void SetMuted(TextBlock text, bool muted)
        {
            if (muted) text.Foreground = (Brush)themeDict["Muted"];
            else text.ClearValue(TextBlock.ForegroundProperty);
        }

        void ShowHints()
        {
            showingError = false;
            status.BeginAnimation(HeightProperty, null);
            status.Visibility = Visibility.Collapsed;
        }

        // The error line slides open under the text instead of popping in.
        void ShowError(string message)
        {
            showingError = true;
            status.Foreground = new SolidColorBrush(T.Error);
            status.Text = "⚠  " + message;
            status.BeginAnimation(HeightProperty, null);
            status.Height = double.NaN;
            status.Visibility = Visibility.Visible;
            double width = Math.Max(100, root.ActualWidth - status.Margin.Left - status.Margin.Right);
            status.Measure(new Size(width, double.PositiveInfinity));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            status.BeginAnimation(HeightProperty, new DoubleAnimation(0, status.DesiredSize.Height,
                TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            status.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        }

        // ------------------------------------------------ drop-down menus
        string[] ModelLabels()
        {
            ModelOption[] models = Models(target);
            var labels = new string[models.Length];
            for (int i = 0; i < models.Length; i++) labels[i] = models[i].Label;
            return labels;
        }

        void ShowThemeMenu()
        {
            var names = new string[Theme.All.Length];
            for (int i = 0; i < names.Length; i++) names[i] = Theme.All[i].Name;
            ContextMenu menu = NewMenu(themeButton);
            AddTitle(menu, "Theme");
            AddChoices(menu, names, themeIndex, SetTheme, false);
            AddSeparator(menu);
            var glass = new MenuItem { Header = "Frosted glass", IsChecked = frosted, Style = (Style)styles["ItemStyle"] };
            glass.Click += delegate { SetFrosted(!frosted); };
            menu.Items.Add(glass);
            OpenMenu(menu);
        }

        ContextMenu NewMenu(FrameworkElement anchor)
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(themeDict);
            menu.Resources.MergedDictionaries.Add(styles);
            menu.Style = (Style)styles["MenuStyle"];
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
            menu.VerticalOffset = 8;
            return menu;
        }

        void AddTitle(ContextMenu menu, string title)
        {
            menu.Items.Add(new MenuItem { Header = title, IsEnabled = false, Style = (Style)styles["TitleStyle"] });
        }

        void AddSeparator(ContextMenu menu)
        {
            menu.Items.Add(new Separator { Style = (Style)styles["SepStyle"] });
        }

        // Adds one check-marked item per label. splitFirst puts a line under the "Keep current" entry.
        void AddChoices(ContextMenu menu, string[] labels, int current, Action<int> choose, bool splitFirst)
        {
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var item = new MenuItem { Header = labels[i], IsChecked = i == current, Style = (Style)styles["ItemStyle"] };
                item.Click += delegate { choose(index); };
                menu.Items.Add(item);
                if (i == 0 && splitFirst) AddSeparator(menu);
            }
        }

        void OpenMenu(ContextMenu menu)
        {
            menu.Opened += delegate { menuOpen = true; };
            menu.Closed += delegate
            {
                menuOpen = false;
                if (IsVisible) { Activate(); input.Focus(); }
            };
            menu.IsOpen = true;
        }

        // ------------------------------------------------ themes
        void SetTheme(int index)
        {
            themeIndex = index;
            ApplyTheme();
            ApplyTarget(false);
            SaveSettings();
        }

        void SetFrosted(bool on)
        {
            frosted = on;
            ApplyTheme();
            SaveSettings();
        }

        void ApplyTheme()
        {
            Theme t = T;
            // With frosted glass the backgrounds are partly see-through so the blurred desktop shows.
            byte bgAlpha = frosted ? (byte)(t.Light ? 0xB8 : 0xA8) : (byte)0xFF;
            byte surfaceAlpha = frosted ? (byte)0xD8 : (byte)0xFF;
            byte chipAlpha = frosted ? (byte)0xC0 : (byte)0xFF;
            themeDict["Bg"] = MakeBrush(t.Bg, bgAlpha);
            themeDict["Surface"] = MakeBrush(t.Surface, surfaceAlpha);
            themeDict["Chip"] = MakeBrush(t.Chip, chipAlpha);
            themeDict["ChipHover"] = MakeBrush(t.ChipHover, 0xFF);
            themeDict["Text"] = MakeBrush(t.Text, 0xFF);
            themeDict["Muted"] = MakeBrush(t.Muted, 0xFF);
            themeDict["Line"] = MakeBrush(t.Line, 0xFF);
            themeDict["Menu"] = MakeBrush(t.Menu, 0xFF);
            Background = frosted ? Brushes.Transparent : (Brush)themeDict["Bg"];
            if (showingError) status.Foreground = new SolidColorBrush(t.Error);
            ApplyBackdrop();
        }

        static SolidColorBrush MakeBrush(Color c, byte alpha)
        {
            var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        // ------------------------------------------------ sending
        void Submit()
        {
            string text = input.Text.Trim();
            if (text.Length == 0 || busy) return;
            busy = true;
            Remember(text);
            int to = target;
            string model = Models(to)[modelIndex[to]].AppName;
            string effort = CurrentEffort();

            // Move off-screen instead of hiding: Windows only lets the active app bring another window to
            // the front, so Quick Ask stays active (but out of sight) until the hand-off is done.
            Left = -30000;
            Log.Restart("send to " + (to == 0 ? "Claude" : "ChatGPT") + ", " + text.Length + " chars, model: " +
                        (model ?? "keep current") + (to == 0 ? ", effort: " : ", power: ") + (effort ?? "keep current"));

            var worker = new Thread(delegate()
            {
                string error;
                try { error = to == 0 ? Sender.ToClaude(text, model, effort) : Sender.ToChatGpt(text, model, effort); }
                catch (Exception ex) { error = ex.Message; }
                Dispatcher.BeginInvoke((Action)delegate { Finish(text, error); });
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        void Finish(string text, string error)
        {
            busy = false;
            Log.Write(error == null ? "done: sent" : "done: FAILED - " + error);
            if (error == null)
            {
                Hide();
                input.Clear();
                ShowHints();
                SaveSettings();
                return;
            }
            // Nothing was sent: bring the popup back with the text still in it and the reason underneath.
            try { Clipboard.SetText(text); } catch { }
            ShowAsk();
            ShowError(error + " Nothing was sent; your text is still here (and on the clipboard).");
        }

        // ------------------------------------------------ tray icon
        void SetupTray()
        {
            tray.Icon = MakeIcon();
            tray.Text = "Quick Ask (" + Config.HotkeyLabel + ")";
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("Open  (" + Config.HotkeyLabel + ")", null, delegate { ShowAsk(); });

            var themes = new WF.ToolStripMenuItem("Theme");
            menu.Items.Add(themes);
            var startup = new WF.ToolStripMenuItem("Start with Windows");
            startup.Click += delegate { Startup.Set(!startup.Checked); startup.Checked = Startup.IsEnabled(); };
            menu.Items.Add(startup);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate
            {
                tray.Visible = false;
                Application.Current.Shutdown();
            });

            // Refresh check marks each time the menu opens.
            menu.Opening += delegate
            {
                startup.Checked = Startup.IsEnabled();
                themes.DropDownItems.Clear();
                for (int i = 0; i < Theme.All.Length; i++)
                {
                    int index = i;
                    var item = new WF.ToolStripMenuItem(Theme.All[i].Name) { Checked = i == themeIndex };
                    item.Click += delegate { SetTheme(index); };
                    themes.DropDownItems.Add(item);
                }
                themes.DropDownItems.Add(new WF.ToolStripSeparator());
                var glass = new WF.ToolStripMenuItem("Frosted glass") { Checked = frosted };
                glass.Click += delegate { SetFrosted(!frosted); };
                themes.DropDownItems.Add(glass);
            };

            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object o, WF.MouseEventArgs e) { if (e.Button == WF.MouseButtons.Left) ShowAsk(); };
            tray.Visible = true;
        }

        static GDI.Icon MakeIcon()
        {
            var bmp = new GDI.Bitmap(32, 32);
            using (var g = GDI.Graphics.FromImage(bmp))
            using (var brush = new GDI.SolidBrush(GDI.Color.FromArgb(217, 119, 87)))
            using (var font = new GDI.Font("Segoe UI", 20f, GDI.FontStyle.Bold, GDI.GraphicsUnit.Pixel))
            using (var fmt = new GDI.StringFormat())
            {
                g.SmoothingMode = GDI.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = GDI.Text.TextRenderingHint.AntiAliasGridFit;
                g.FillEllipse(brush, 1, 1, 30, 30);
                fmt.Alignment = GDI.StringAlignment.Center;
                fmt.LineAlignment = GDI.StringAlignment.Center;
                g.DrawString("?", font, GDI.Brushes.White, new GDI.RectangleF(0, 1, 32, 32), fmt);
            }
            return GDI.Icon.FromHandle(bmp.GetHicon());
        }

        // ------------------------------------------------ settings (key=value lines in settings.txt)
        void LoadSettings()
        {
            try
            {
                if (!File.Exists(settingsPath)) return;
                foreach (string line in File.ReadAllLines(settingsPath))
                {
                    string l = line.Trim();
                    if (l == "chatgpt") { target = 1; continue; }   // oldest one-word format
                    int eq = l.IndexOf('=');
                    if (eq < 0) continue;
                    string key = l.Substring(0, eq), value = l.Substring(eq + 1);
                    switch (key)
                    {
                        case "target": target = value == "chatgpt" ? 1 : 0; break;
                        case "claudeModel": modelIndex[0] = FindModel(0, value); break;
                        case "chatgptModel": modelIndex[1] = FindModel(1, value); break;
                        case "claudeEffort": effortIndex = IndexOr(Config.ClaudeEfforts, value, effortIndex); break;
                        case "chatgptPower": powerIndex = IndexOr(Config.ChatGptPowers, value, powerIndex); break;
                        case "theme":
                            for (int i = 0; i < Theme.All.Length; i++) if (Theme.All[i].Name == value) themeIndex = i;
                            break;
                        case "frosted": frosted = value != "false"; break;
                    }
                }
            }
            catch { }
        }

        static int IndexOr(string[] list, string value, int fallback)
        {
            int i = Array.IndexOf(list, value);
            return i >= 0 ? i : fallback;
        }

        int FindModel(int app, string label)
        {
            ModelOption[] models = Models(app);
            for (int i = 0; i < models.Length; i++) if (models[i].Label == label) return i;
            return 0;
        }

        void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                File.WriteAllLines(settingsPath, new[]
                {
                    "target=" + (target == 1 ? "chatgpt" : "claude"),
                    "claudeModel=" + Models(0)[modelIndex[0]].Label,
                    "chatgptModel=" + Models(1)[modelIndex[1]].Label,
                    "claudeEffort=" + Config.ClaudeEfforts[effortIndex],
                    "chatgptPower=" + Config.ChatGptPowers[powerIndex],
                    "theme=" + T.Name,
                    "frosted=" + (frosted ? "true" : "false"),
                });
            }
            catch { }
        }

        // ------------------------------------------------ XAML: layout and styles
        const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                          "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

        static readonly string LayoutXaml = @"
<Grid " + Ns + @" TextElement.FontFamily='Segoe UI Variable Text, Segoe UI'>
  <Border x:Name='Root' Background='{DynamicResource Bg}' RenderTransformOrigin='0.5,0.5'
          TextElement.Foreground='{DynamicResource Text}'>
    <Border.RenderTransform><ScaleTransform x:Name='Zoom'/></Border.RenderTransform>
    <StackPanel>
      <!-- The text field: big, quiet, nothing around it -->
      <Grid Margin='20,15,20,15'>
        <TextBlock x:Name='Placeholder' FontFamily='Segoe UI Variable Display, Segoe UI' FontSize='19'
                   Foreground='{DynamicResource Muted}' VerticalAlignment='Top' IsHitTestVisible='False' Margin='2,0,0,0'/>
        <TextBox x:Name='Input' FontFamily='Segoe UI Variable Display, Segoe UI' FontSize='19'
                 Background='Transparent' BorderThickness='0' Padding='0' VerticalContentAlignment='Top'
                 TextWrapping='Wrap' VerticalScrollBarVisibility='Hidden'
                 Foreground='{DynamicResource Text}' CaretBrush='{DynamicResource Accent}'
                 SelectionBrush='{DynamicResource Accent}'/>
      </Grid>

      <!-- Error line, only shown when a send fails -->
      <TextBlock x:Name='Status' Margin='22,-5,20,12' FontSize='12' TextWrapping='Wrap' Visibility='Collapsed'/>

      <Border Height='1' Background='{DynamicResource Line}'/>

      <!-- Model & effort panel (Ctrl+K): models on the left (up/down), effort pills on the right (left/right) -->
      <Border x:Name='Panel' Visibility='Collapsed' ClipToBounds='True'>
        <StackPanel Margin='14,10,14,6'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <StackPanel Grid.Column='0' Margin='0,0,16,0'>
              <TextBlock Style='{DynamicResource SectionStyle}' Text='MODEL   &#x2191; &#x2193;'/>
              <StackPanel x:Name='ModelList' TextElement.FontSize='13'/>
            </StackPanel>
            <StackPanel Grid.Column='1'>
              <StackPanel Orientation='Horizontal'>
                <TextBlock x:Name='EffortTitle' Style='{DynamicResource SectionStyle}'/>
                <TextBlock Style='{DynamicResource SectionStyle}' Text='   &#x2190; &#x2192;'/>
              </StackPanel>
              <StackPanel x:Name='EffortRow' Orientation='Horizontal' Margin='2,2,0,0'/>
            </StackPanel>
          </Grid>
          <DockPanel Margin='0,6,0,0' LastChildFill='False'>
            <TextBlock DockPanel.Dock='Left' VerticalAlignment='Center' Margin='4,0,0,0' FontSize='11.5'
                       Foreground='{DynamicResource Muted}' Text='Esc to close'/>
            <Button x:Name='ThemeButton' DockPanel.Dock='Right' Style='{DynamicResource FootStyle}' ToolTip='Theme  (Ctrl+T to cycle)'>
              <StackPanel Orientation='Horizontal'>
                <TextBlock Text='Theme  ' Foreground='{DynamicResource Muted}' VerticalAlignment='Center'/>
                <TextBlock x:Name='ThemeValue' VerticalAlignment='Center'/>
                <TextBlock Text='  &#x203A;' Foreground='{DynamicResource Muted}' VerticalAlignment='Center'/>
              </StackPanel>
            </Button>
          </DockPanel>
        </StackPanel>
      </Border>
      <Border x:Name='PanelLine' Height='1' Background='{DynamicResource Line}' Visibility='Collapsed'/>

      <!-- Footer: app, model, effort on the left; shortcuts on the right -->
      <DockPanel x:Name='Footer' Margin='8,5,8,5' LastChildFill='False' Background='Transparent'>
        <Button x:Name='AppChip' DockPanel.Dock='Left' Style='{DynamicResource FootStyle}' ToolTip='Switch app  (Tab)'>
          <StackPanel Orientation='Horizontal'>
            <Image x:Name='AppIcon' Width='16' Height='16' Margin='0,0,8,0' VerticalAlignment='Center'
                   RenderOptions.BitmapScalingMode='HighQuality'/>
            <Ellipse x:Name='AppDot' Width='8' Height='8' Fill='{DynamicResource Accent}' VerticalAlignment='Center' Margin='0,1,8,0'/>
            <TextBlock x:Name='AppName' FontWeight='SemiBold' VerticalAlignment='Center'/>
          </StackPanel>
        </Button>
        <Border DockPanel.Dock='Left' Width='1' Height='14' Margin='4,0' Background='{DynamicResource Line}'/>
        <Button x:Name='ModelChip' DockPanel.Dock='Left' Style='{DynamicResource FootStyle}'>
          <TextBlock x:Name='ModelText' VerticalAlignment='Center'/>
        </Button>
        <TextBlock DockPanel.Dock='Left' Text='&#x00B7;' Foreground='{DynamicResource Muted}' VerticalAlignment='Center'/>
        <Button x:Name='EffortChip' DockPanel.Dock='Left' Style='{DynamicResource FootStyle}'>
          <StackPanel Orientation='Horizontal'>
            <TextBlock x:Name='EffortText' VerticalAlignment='Center'/>
            <TextBlock x:Name='EffortLabel' Foreground='{DynamicResource Muted}' VerticalAlignment='Center'/>
          </StackPanel>
        </Button>

        <Button x:Name='OptionsButton' DockPanel.Dock='Right' Style='{DynamicResource FootStyle}' ToolTip='Choose model and effort (arrow keys), and the theme'>
          <StackPanel Orientation='Horizontal'>
            <TextBlock Text='Model &amp; effort' Foreground='{DynamicResource Muted}' VerticalAlignment='Center'/>
            <Border Style='{DynamicResource KeyStyle}'><TextBlock Text='Ctrl K'/></Border>
          </StackPanel>
        </Button>
        <Button x:Name='SendButton' DockPanel.Dock='Right' Style='{DynamicResource FootStyle}'>
          <StackPanel Orientation='Horizontal'>
            <TextBlock Text='Send' Foreground='{DynamicResource Muted}' VerticalAlignment='Center'/>
            <Border x:Name='SendKey' Style='{DynamicResource KeyStyle}'>
              <TextBlock x:Name='SendGlyph' Text='&#x21B5;' FontSize='13' FontWeight='Bold' Margin='0,-2,0,-1'/>
            </Border>
          </StackPanel>
        </Button>
      </DockPanel>
    </StackPanel>
  </Border>
</Grid>";

        static readonly string StylesXaml = @"
<ResourceDictionary " + Ns + @">
  <!-- Footer items: plain text that gets a soft rounded highlight on hover -->
  <Style x:Key='FootStyle' TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='Transparent' CornerRadius='6' Padding='8,0' Height='28'>
            <ContentPresenter VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{DynamicResource ChipHover}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Small section titles in the Ctrl+K panel -->
  <Style x:Key='SectionStyle' TargetType='TextBlock'>
    <Setter Property='FontSize' Value='10.5'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Foreground' Value='{DynamicResource Muted}'/>
    <Setter Property='Margin' Value='6,0,0,6'/>
  </Style>

  <!-- Key caps such as [↵] and [Ctrl K] -->
  <Style x:Key='KeyStyle' TargetType='Border'>
    <Setter Property='Background' Value='{DynamicResource Chip}'/>
    <Setter Property='CornerRadius' Value='5'/>
    <Setter Property='Padding' Value='6,1,6,2'/>
    <Setter Property='Margin' Value='7,0,0,0'/>
    <Setter Property='MinWidth' Value='22'/>
    <Setter Property='VerticalAlignment' Value='Center'/>
    <Setter Property='TextElement.FontSize' Value='11'/>
    <Setter Property='TextElement.Foreground' Value='{DynamicResource Muted}'/>
  </Style>

  <Style x:Key='MenuStyle' TargetType='ContextMenu'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource Menu}' BorderBrush='{DynamicResource Line}' BorderThickness='1'
                  CornerRadius='12' Padding='6' Margin='4,0,12,12' MinWidth='190'>
            <Border.Effect><DropShadowEffect ShadowDepth='3' BlurRadius='14' Opacity='0.35'/></Border.Effect>
            <StackPanel IsItemsHost='True'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='ItemStyle' TargetType='MenuItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='b' CornerRadius='7' Padding='8,7,16,7' Background='Transparent'>
            <StackPanel Orientation='Horizontal'>
              <TextBlock x:Name='check' Text='&#x2713;' Width='20' FontWeight='Bold'
                         Foreground='{DynamicResource Accent}' Visibility='Hidden'/>
              <ContentPresenter ContentSource='Header' VerticalAlignment='Center'/>
            </StackPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{DynamicResource ChipHover}'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='check' Property='Visibility' Value='Visible'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='TitleStyle' TargetType='MenuItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <ContentPresenter ContentSource='Header' Margin='10,6,10,4' TextElement.FontSize='11'
                            TextElement.FontWeight='SemiBold' TextElement.Foreground='{DynamicResource Muted}'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='SepStyle' TargetType='Separator'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'>
          <Border Height='1' Margin='8,5' Background='{DynamicResource Line}'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }

    // ---------------------------------------------------------------- app icons
    // Gets an installed app's icon from Windows (the same one the Start menu shows), with transparency.
    static class AppIcon
    {
        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
         System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [System.Runtime.InteropServices.PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
        }

        struct SIZE { public int cx, cy; }

        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        struct DIBSECTION
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public short bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
            public BITMAPINFOHEADER dsBmih;
            public int ds1, ds2, ds3;
            public IntPtr dshSection;
            public int dsOffset;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid riid,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Interface)] out IShellItemImageFactory item);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref DIBSECTION ds);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        // appId like "shell:AppsFolder\Claude_...!Claude". Returns null if the icon can't be read.
        public static ImageSource Load(string appId, int pixels)
        {
            IntPtr bitmap = IntPtr.Zero;
            try
            {
                IShellItemImageFactory factory;
                SHCreateItemFromParsingName(appId, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
                const int IconOnly = 0x4, BiggerSizeOk = 0x1;
                if (factory.GetImage(new SIZE { cx = pixels, cy = pixels }, IconOnly | BiggerSizeOk, out bitmap) != 0) return null;

                var ds = new DIBSECTION();
                int size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(DIBSECTION));
                if (GetObject(bitmap, size, ref ds) == 0 || ds.bmBits == IntPtr.Zero || ds.bmBitsPixel != 32) return null;

                int w = ds.bmWidth, h = ds.bmHeight, stride = ds.bmWidthBytes;
                var pixelsData = new byte[stride * h];
                System.Runtime.InteropServices.Marshal.Copy(ds.bmBits, pixelsData, 0, pixelsData.Length);
                if (ds.dsBmih.biHeight > 0)   // stored bottom-up: flip so row 0 is the top
                {
                    var flipped = new byte[pixelsData.Length];
                    for (int y = 0; y < h; y++) Buffer.BlockCopy(pixelsData, (h - 1 - y) * stride, flipped, y * stride, stride);
                    pixelsData = flipped;
                }
                var image = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixelsData, stride);
                image.Freeze();
                return image;
            }
            catch (Exception ex)
            {
                Log.Write("icon: couldn't load (" + ex.GetType().Name + ")");
                return null;
            }
            finally
            {
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            }
        }
    }
}