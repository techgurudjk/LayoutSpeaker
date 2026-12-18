using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LayoutSpeaker
{
    internal enum SilenceTimerMode
    {
        FromLastKey = 0,
        FromFirstKey = 1
    }

    internal enum VoiceLanguageMode
    {
        LayoutLanguage = 0,
        SystemLanguage = 1,
        English = 2
    }

    internal enum SpeechSpeed
    {
        Normal = 0,
        Fast = 1,
        VeryFast = 2
    }

    internal struct LayoutInfo
    {
        public int LangId;
        public string TwoLetterCode;
        public string Badge;
        public string NativeLanguageName;
        public string SystemLanguageName;
        public string EnglishLanguageName;
    }

    internal static class Program
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "Local\\LayoutSpeaker_SingleInstance_Mutex", out createdNew);
            if (!createdNew)
            {
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LayoutSpeakerContext());
        }
    }

    internal sealed class LayoutSpeakerContext : ApplicationContext
    {
        private const string RegPath = @"Software\LayoutSpeaker";
        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "LayoutSpeaker";

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly bool _isRussianUI;
        private readonly SpeechSynthesizer _synthesizer;
        private readonly NotifyIcon _trayIcon;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private readonly LowLevelKeyboardProc _hookCallback;
        private readonly HashSet<int> _pressedKeys = new HashSet<int>();

        private IntPtr _hookId = IntPtr.Zero;
        private IntPtr _currentIconHandle = IntPtr.Zero;
        private string _currentBadgeText = "";

        // Settings
        private bool _isEnabled = true;
        private double _silenceSeconds = 10.0;
        private SilenceTimerMode _timerMode = SilenceTimerMode.FromLastKey;
        private VoiceLanguageMode _voiceLanguageMode = VoiceLanguageMode.LayoutLanguage;
        private bool _announceOnLayoutSwitch = false;
        private SpeechSpeed _speechSpeed = SpeechSpeed.Fast;

        // Runtime state
        private DateTime? _lastKeyTime = null;
        private DateTime? _mutedUntil = null;
        private int _lastKnownLangId = 0;

        // Menu items
        private ToolStripMenuItem _statusInfoItem;
        private ToolStripMenuItem _toggleEnabledItem;
        private ToolStripMenuItem _modeLastKeyItem;
        private ToolStripMenuItem _modeFirstKeyItem;
        private ToolStripMenuItem _voiceLayoutItem;
        private ToolStripMenuItem _voiceSystemItem;
        private ToolStripMenuItem _voiceEnglishItem;
        private ToolStripMenuItem _announceSwitchItem;
        private ToolStripMenuItem _customTimerItem;
        private ToolStripMenuItem _speedNormalItem;
        private ToolStripMenuItem _speedFastItem;
        private ToolStripMenuItem _speedVeryFastItem;
        private ToolStripMenuItem _startupItem;
        private readonly List<KeyValuePair<double, ToolStripMenuItem>> _presetItems = new List<KeyValuePair<double, ToolStripMenuItem>>();

        public LayoutSpeakerContext()
        {
            _isRussianUI = string.Equals(
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
                "ru",
                StringComparison.OrdinalIgnoreCase
            );

            _synthesizer = new SpeechSynthesizer();
            _synthesizer.SetOutputToDefaultAudioDevice();

            LoadSettings();

            _trayIcon = new NotifyIcon();
            _trayIcon.Visible = true;
            _trayIcon.Text = "LayoutSpeaker";
            _trayIcon.ContextMenuStrip = BuildContextMenu();
            _trayIcon.DoubleClick += OnTrayDoubleClick;

            LayoutInfo initialLayout = GetCurrentLayout();
            _lastKnownLangId = initialLayout.LangId;
            UpdateTrayIcon(initialLayout.Badge);
            RefreshMenuState();

            _hookCallback = HookCallback;
            InstallKeyboardHook();

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 250;
            _pollTimer.Tick += OnPollTimerTick;
            _pollTimer.Start();
        }

        private string Tr(string ru, string en)
        {
            return _isRussianUI ? ru : en;
        }

        private void LoadSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegPath, false))
                {
                    if (key == null) return;

                    object secObj = key.GetValue("SilenceSeconds");
                    if (secObj != null)
                    {
                        double val;
                        if (double.TryParse(secObj.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                        {
                            if (val >= 1.0 && val <= 86400.0) _silenceSeconds = val;
                        }
                    }

                    object modeObj = key.GetValue("TimerMode");
                    if (modeObj is int)
                    {
                        int m = (int)modeObj;
                        if (Enum.IsDefined(typeof(SilenceTimerMode), m)) _timerMode = (SilenceTimerMode)m;
                    }

                    object voiceObj = key.GetValue("VoiceLanguageMode");
                    if (voiceObj is int)
                    {
                        int v = (int)voiceObj;
                        if (Enum.IsDefined(typeof(VoiceLanguageMode), v)) _voiceLanguageMode = (VoiceLanguageMode)v;
                    }

                    object switchObj = key.GetValue("AnnounceOnLayoutSwitch");
                    if (switchObj is int)
                    {
                        _announceOnLayoutSwitch = ((int)switchObj) != 0;
                    }

                    object speedObj = key.GetValue("SpeechSpeed");
                    if (speedObj is int)
                    {
                        int s = (int)speedObj;
                        if (Enum.IsDefined(typeof(SpeechSpeed), s)) _speechSpeed = (SpeechSpeed)s;
                    }
                }
            }
            catch
            {
            }
        }

        private void SaveSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegPath))
                {
                    if (key == null) return;
                    key.SetValue("SilenceSeconds", _silenceSeconds.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
                    key.SetValue("TimerMode", (int)_timerMode, RegistryValueKind.DWord);
                    key.SetValue("VoiceLanguageMode", (int)_voiceLanguageMode, RegistryValueKind.DWord);
                    key.SetValue("AnnounceOnLayoutSwitch", _announceOnLayoutSwitch ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("SpeechSpeed", (int)_speechSpeed, RegistryValueKind.DWord);
                }
            }
            catch
            {
            }
        }

        private bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
                {
                    if (key == null) return false;
                    return key.GetValue(RunValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private void SetStartupEnabled(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
            }
        }

        private ContextMenuStrip BuildContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            _statusInfoItem = new ToolStripMenuItem();
            _statusInfoItem.Enabled = false;
            menu.Items.Add(_statusInfoItem);

            _toggleEnabledItem = new ToolStripMenuItem(Tr("Пауза", "Pause"), null, OnToggleEnabled);
            menu.Items.Add(_toggleEnabledItem);

            ToolStripMenuItem resetItem = new ToolStripMenuItem(Tr("Сбросить таймер молчания", "Reset silence timer"), null, OnResetTimer);
            menu.Items.Add(resetItem);

            menu.Items.Add(new ToolStripSeparator());

            // Silence timer submenu
            ToolStripMenuItem timerRoot = new ToolStripMenuItem(Tr("Таймер молчания", "Silence Timer"));
            double[] presets = new double[] { 3, 5, 10, 15, 30, 60, 120 };
            for (int i = 0; i < presets.Length; i++)
            {
                double sec = presets[i];
                string label = sec < 60
                    ? string.Format("{0} {1}", (int)sec, Tr("сек", "sec"))
                    : string.Format("{0} {1}", (int)(sec / 60), Tr("мин", "min"));
                ToolStripMenuItem item = new ToolStripMenuItem(label);
                item.Tag = sec;
                item.Click += OnSelectPresetTimer;
                timerRoot.DropDownItems.Add(item);
                _presetItems.Add(new KeyValuePair<double, ToolStripMenuItem>(sec, item));
            }
            timerRoot.DropDownItems.Add(new ToolStripSeparator());
            _customTimerItem = new ToolStripMenuItem(Tr("Задать вручную...", "Custom..."), null, OnPromptCustomTimer);
            timerRoot.DropDownItems.Add(_customTimerItem);
            menu.Items.Add(timerRoot);

            // Timer mode submenu
            ToolStripMenuItem modeRoot = new ToolStripMenuItem(Tr("Режим таймера", "Timer Mode"));
            _modeLastKeyItem = new ToolStripMenuItem(
                Tr("От последнего нажатия (молчит, пока печатаешь)", "From last key (quiet while typing)"),
                null,
                OnSelectModeLastKey
            );
            _modeFirstKeyItem = new ToolStripMenuItem(
                Tr("От первого нажатия (молчит ровно N секунд)", "From first key (quiet for N seconds)"),
                null,
                OnSelectModeFirstKey
            );
            modeRoot.DropDownItems.Add(_modeLastKeyItem);
            modeRoot.DropDownItems.Add(_modeFirstKeyItem);
            menu.Items.Add(modeRoot);

            // Voice language submenu
            ToolStripMenuItem voiceRoot = new ToolStripMenuItem(Tr("Язык озвучки", "Voice Language"));
            _voiceLayoutItem = new ToolStripMenuItem(
                Tr("На языке раскладки (авто)", "Layout's own language (auto)"),
                null,
                OnSelectVoiceLayout
            );
            _voiceSystemItem = new ToolStripMenuItem(
                Tr("На языке системы Windows", "Windows system language"),
                null,
                OnSelectVoiceSystem
            );
            _voiceEnglishItem = new ToolStripMenuItem(
                Tr("Всегда на английском", "Always English"),
                null,
                OnSelectVoiceEnglish
            );
            voiceRoot.DropDownItems.Add(_voiceLayoutItem);
            voiceRoot.DropDownItems.Add(_voiceSystemItem);
            voiceRoot.DropDownItems.Add(_voiceEnglishItem);
            menu.Items.Add(voiceRoot);

            _announceSwitchItem = new ToolStripMenuItem(
                Tr("Озвучивать сразу при смене раскладки", "Speak immediately on layout switch"),
                null,
                OnToggleAnnounceOnSwitch
            );
            menu.Items.Add(_announceSwitchItem);

            // Speech speed submenu
            ToolStripMenuItem speedRoot = new ToolStripMenuItem(Tr("Скорость речи", "Speech Speed"));
            _speedNormalItem = new ToolStripMenuItem(Tr("Обычная", "Normal"), null, OnSelectSpeedNormal);
            _speedFastItem = new ToolStripMenuItem(Tr("Быстрая", "Fast"), null, OnSelectSpeedFast);
            _speedVeryFastItem = new ToolStripMenuItem(Tr("Очень быстрая", "Very Fast"), null, OnSelectSpeedVeryFast);
            speedRoot.DropDownItems.Add(_speedNormalItem);
            speedRoot.DropDownItems.Add(_speedFastItem);
            speedRoot.DropDownItems.Add(_speedVeryFastItem);
            menu.Items.Add(speedRoot);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem testItem = new ToolStripMenuItem(Tr("Проверить озвучку", "Test Speech"), null, OnTestSpeech);
            menu.Items.Add(testItem);

            _startupItem = new ToolStripMenuItem(Tr("Запускать вместе с Windows", "Run at Windows startup"), null, OnToggleStartup);
            menu.Items.Add(_startupItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem quitItem = new ToolStripMenuItem(Tr("Выход", "Quit"), null, OnQuit);
            menu.Items.Add(quitItem);

            return menu;
        }

        private string FormatSeconds(double value)
        {
            string unit = Tr("сек", "s");
            if (Math.Abs(value - Math.Round(value)) < 0.001)
            {
                return string.Format("{0} {1}", (int)Math.Round(value), unit);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} {1}", value, unit);
        }

        private void RefreshMenuState()
        {
            _toggleEnabledItem.Text = _isEnabled ? Tr("Пауза", "Pause") : Tr("Возобновить", "Resume");
            _modeLastKeyItem.Checked = (_timerMode == SilenceTimerMode.FromLastKey);
            _modeFirstKeyItem.Checked = (_timerMode == SilenceTimerMode.FromFirstKey);

            _voiceLayoutItem.Checked = (_voiceLanguageMode == VoiceLanguageMode.LayoutLanguage);
            _voiceSystemItem.Checked = (_voiceLanguageMode == VoiceLanguageMode.SystemLanguage);
            _voiceEnglishItem.Checked = (_voiceLanguageMode == VoiceLanguageMode.English);

            _announceSwitchItem.Checked = _announceOnLayoutSwitch;

            bool matchedPreset = false;
            for (int i = 0; i < _presetItems.Count; i++)
            {
                double sec = _presetItems[i].Key;
                ToolStripMenuItem item = _presetItems[i].Value;
                bool match = Math.Abs(sec - _silenceSeconds) < 0.001;
                item.Checked = match;
                if (match) matchedPreset = true;
            }
            _customTimerItem.Checked = !matchedPreset;
            _customTimerItem.Text = matchedPreset
                ? Tr("Задать вручную...", "Custom...")
                : string.Format(Tr("Задать вручную (сейчас: {0})...", "Custom ({0})..."), FormatSeconds(_silenceSeconds));

            _speedNormalItem.Checked = (_speechSpeed == SpeechSpeed.Normal);
            _speedFastItem.Checked = (_speechSpeed == SpeechSpeed.Fast);
            _speedVeryFastItem.Checked = (_speechSpeed == SpeechSpeed.VeryFast);

            _startupItem.Checked = IsStartupEnabled();

            string modeShort = (_timerMode == SilenceTimerMode.FromLastKey)
                ? Tr("от последнего", "from last")
                : Tr("от первого", "from first");
            string stateText = _isEnabled ? Tr("Активна", "Active") : Tr("На паузе", "Paused");
            _statusInfoItem.Text = string.Format("{0} • {1} ({2})", stateText, FormatSeconds(_silenceSeconds), modeShort);

            UpdateTrayIcon(GetCurrentLayout().Badge);
        }

        private void UpdateTrayIcon(string badge)
        {
            string display = string.IsNullOrEmpty(badge) ? "??" : badge;
            string key = (_isEnabled ? "ON:" : "OFF:") + display;
            if (key == _currentBadgeText && _currentIconHandle != IntPtr.Zero)
            {
                return;
            }
            _currentBadgeText = key;

            Color bg = _isEnabled ? Color.FromArgb(30, 100, 200) : Color.FromArgb(110, 110, 110);
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            using (SolidBrush bgBrush = new SolidBrush(bg))
            using (SolidBrush fgBrush = new SolidBrush(Color.White))
            using (Font font = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                g.Clear(Color.Transparent);
                g.FillRectangle(bgBrush, 1, 1, 30, 30);
                StringFormat sf = new StringFormat();
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(display, font, fgBrush, new RectangleF(0, 1, 32, 30), sf);

                IntPtr newHandle = bmp.GetHicon();
                Icon newIcon = Icon.FromHandle(newHandle);
                _trayIcon.Icon = (Icon)newIcon.Clone();
                DestroyIcon(newHandle);
                _currentIconHandle = newHandle;
            }
            _trayIcon.Text = "LayoutSpeaker (" + display + ")";
        }

        private void InstallKeyboardHook()
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr moduleHandle = GetModuleHandle(curModule.ModuleName);
                _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookCallback, moduleHandle, 0);
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int vkCode = Marshal.ReadInt32(lParam);

                if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    _pressedKeys.Remove(vkCode);
                }
                else if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    bool isRepeat = !_pressedKeys.Add(vkCode);
                    HandleKeyDown(isRepeat);
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static string CleanLanguageName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int idx = name.IndexOf(" (");
            if (idx > 0) return name.Substring(0, idx).Trim();
            return name.Trim();
        }

        private LayoutInfo GetCurrentLayout()
        {
            LayoutInfo info = new LayoutInfo();
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                uint pid;
                uint tid = GetWindowThreadProcessId(hwnd, out pid);
                IntPtr hkl = GetKeyboardLayout(tid);
                int langId = unchecked((int)(hkl.ToInt64() & 0xFFFF));
                if (langId == 0) langId = CultureInfo.CurrentCulture.LCID & 0xFFFF;

                CultureInfo ci = new CultureInfo(langId);
                CultureInfo neutral = (ci.Parent != null && !ci.Parent.Equals(CultureInfo.InvariantCulture)) ? ci.Parent : ci;

                info.LangId = langId;
                info.TwoLetterCode = neutral.TwoLetterISOLanguageName.ToLowerInvariant();
                info.Badge = info.TwoLetterCode.ToUpperInvariant();
                info.NativeLanguageName = CleanLanguageName(neutral.NativeName);
                info.SystemLanguageName = CleanLanguageName(neutral.DisplayName);
                info.EnglishLanguageName = CleanLanguageName(neutral.EnglishName);
            }
            catch
            {
                info.LangId = 0;
                info.TwoLetterCode = "";
                info.Badge = "??";
                info.NativeLanguageName = "";
                info.SystemLanguageName = "";
                info.EnglishLanguageName = "";
            }
            return info;
        }

        private string FindInstalledVoice(string twoLetterLang)
        {
            if (string.IsNullOrEmpty(twoLetterLang)) return null;
            foreach (InstalledVoice v in _synthesizer.GetInstalledVoices())
            {
                if (!v.Enabled) continue;
                if (string.Equals(v.VoiceInfo.Culture.TwoLetterISOLanguageName, twoLetterLang, StringComparison.OrdinalIgnoreCase))
                {
                    return v.VoiceInfo.Name;
                }
            }
            return null;
        }

        private int GetSpeechRate()
        {
            switch (_speechSpeed)
            {
                case SpeechSpeed.Normal: return 0;
                case SpeechSpeed.Fast: return 3;
                case SpeechSpeed.VeryFast: return 6;
                default: return 3;
            }
        }

        private void AnnounceLayout(LayoutInfo layout)
        {
            string text = "";
            string voiceName = null;
            string sysLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();

            switch (_voiceLanguageMode)
            {
                case VoiceLanguageMode.LayoutLanguage:
                    voiceName = FindInstalledVoice(layout.TwoLetterCode);
                    if (voiceName != null)
                    {
                        text = layout.NativeLanguageName;
                    }
                    else
                    {
                        voiceName = FindInstalledVoice(sysLang) ?? FindInstalledVoice("en");
                        text = (voiceName != null && FindInstalledVoice(sysLang) != null)
                            ? layout.SystemLanguageName
                            : layout.EnglishLanguageName;
                    }
                    break;

                case VoiceLanguageMode.SystemLanguage:
                    voiceName = FindInstalledVoice(sysLang) ?? FindInstalledVoice("en");
                    text = (FindInstalledVoice(sysLang) != null)
                        ? layout.SystemLanguageName
                        : layout.EnglishLanguageName;
                    break;

                case VoiceLanguageMode.English:
                    voiceName = FindInstalledVoice("en") ?? FindInstalledVoice(sysLang);
                    text = layout.EnglishLanguageName;
                    break;
            }

            if (string.IsNullOrEmpty(text)) return;

            try
            {
                _synthesizer.SpeakAsyncCancelAll();
                if (!string.IsNullOrEmpty(voiceName))
                {
                    _synthesizer.SelectVoice(voiceName);
                }
                _synthesizer.Rate = GetSpeechRate();
                _synthesizer.SpeakAsync(text);
            }
            catch
            {
            }
        }

        private void HandleKeyDown(bool isRepeat)
        {
            if (!_isEnabled) return;
            DateTime now = DateTime.UtcNow;

            if (_timerMode == SilenceTimerMode.FromLastKey)
            {
                bool shouldSpeak = !_lastKeyTime.HasValue || (now - _lastKeyTime.Value).TotalSeconds >= _silenceSeconds;
                _lastKeyTime = now;
                if (shouldSpeak && !isRepeat)
                {
                    LayoutInfo layout = GetCurrentLayout();
                    _lastKnownLangId = layout.LangId;
                    UpdateTrayIcon(layout.Badge);
                    AnnounceLayout(layout);
                }
            }
            else
            {
                bool shouldSpeak = !_mutedUntil.HasValue || now >= _mutedUntil.Value;
                if (shouldSpeak && !isRepeat)
                {
                    _mutedUntil = now.AddSeconds(_silenceSeconds);
                    LayoutInfo layout = GetCurrentLayout();
                    _lastKnownLangId = layout.LangId;
                    UpdateTrayIcon(layout.Badge);
                    AnnounceLayout(layout);
                }
            }
        }

        private void OnPollTimerTick(object sender, EventArgs e)
        {
            LayoutInfo layout = GetCurrentLayout();
            UpdateTrayIcon(layout.Badge);

            if (layout.LangId != 0 && layout.LangId != _lastKnownLangId)
            {
                _lastKnownLangId = layout.LangId;
                if (_isEnabled && _announceOnLayoutSwitch)
                {
                    AnnounceLayout(layout);
                    DateTime now = DateTime.UtcNow;
                    _lastKeyTime = now;
                    _mutedUntil = now.AddSeconds(_silenceSeconds);
                }
            }
        }

        // Menu handlers
        private void OnTrayDoubleClick(object sender, EventArgs e)
        {
            OnToggleEnabled(sender, e);
        }

        private void OnToggleEnabled(object sender, EventArgs e)
        {
            _isEnabled = !_isEnabled;
            if (_isEnabled)
            {
                _lastKeyTime = null;
                _mutedUntil = null;
            }
            RefreshMenuState();
        }

        private void OnResetTimer(object sender, EventArgs e)
        {
            _lastKeyTime = null;
            _mutedUntil = null;
        }

        private void OnSelectPresetTimer(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            if (item != null && item.Tag is double)
            {
                _silenceSeconds = (double)item.Tag;
                _lastKeyTime = null;
                _mutedUntil = null;
                SaveSettings();
                RefreshMenuState();
            }
        }

        private void OnPromptCustomTimer(object sender, EventArgs e)
        {
            using (Form dialog = new Form())
            {
                dialog.Width = 300;
                dialog.Height = 140;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.Text = Tr("Таймер молчания (сек)", "Silence Timer (sec)");
                dialog.StartPosition = FormStartPosition.CenterScreen;
                dialog.MaximizeBox = false;
                dialog.MinimizeBox = false;

                Label label = new Label();
                label.Left = 12;
                label.Top = 12;
                label.Width = 260;
                label.Text = Tr("Введите количество секунд (например, 7 или 45):", "Enter number of seconds (e.g. 7 or 45):");

                TextBox input = new TextBox();
                input.Left = 12;
                input.Top = 36;
                input.Width = 260;
                input.Text = ((int)Math.Round(_silenceSeconds)).ToString(CultureInfo.InvariantCulture);

                Button okBtn = new Button();
                okBtn.Text = Tr("Сохранить", "Save");
                okBtn.Left = 112;
                okBtn.Top = 68;
                okBtn.Width = 75;
                okBtn.DialogResult = DialogResult.OK;

                Button cancelBtn = new Button();
                cancelBtn.Text = Tr("Отмена", "Cancel");
                cancelBtn.Left = 197;
                cancelBtn.Top = 68;
                cancelBtn.Width = 75;
                cancelBtn.DialogResult = DialogResult.Cancel;

                dialog.Controls.Add(label);
                dialog.Controls.Add(input);
                dialog.Controls.Add(okBtn);
                dialog.Controls.Add(cancelBtn);
                dialog.AcceptButton = okBtn;
                dialog.CancelButton = cancelBtn;

                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    string raw = input.Text.Replace(',', '.').Trim();
                    double val;
                    if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && val >= 1.0 && val <= 86400.0)
                    {
                        _silenceSeconds = val;
                        _lastKeyTime = null;
                        _mutedUntil = null;
                        SaveSettings();
                        RefreshMenuState();
                    }
                }
            }
        }

        private void OnSelectModeLastKey(object sender, EventArgs e)
        {
            _timerMode = SilenceTimerMode.FromLastKey;
            _lastKeyTime = null;
            _mutedUntil = null;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectModeFirstKey(object sender, EventArgs e)
        {
            _timerMode = SilenceTimerMode.FromFirstKey;
            _lastKeyTime = null;
            _mutedUntil = null;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectVoiceLayout(object sender, EventArgs e)
        {
            _voiceLanguageMode = VoiceLanguageMode.LayoutLanguage;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectVoiceSystem(object sender, EventArgs e)
        {
            _voiceLanguageMode = VoiceLanguageMode.SystemLanguage;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectVoiceEnglish(object sender, EventArgs e)
        {
            _voiceLanguageMode = VoiceLanguageMode.English;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnToggleAnnounceOnSwitch(object sender, EventArgs e)
        {
            _announceOnLayoutSwitch = !_announceOnLayoutSwitch;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectSpeedNormal(object sender, EventArgs e)
        {
            _speechSpeed = SpeechSpeed.Normal;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectSpeedFast(object sender, EventArgs e)
        {
            _speechSpeed = SpeechSpeed.Fast;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnSelectSpeedVeryFast(object sender, EventArgs e)
        {
            _speechSpeed = SpeechSpeed.VeryFast;
            SaveSettings();
            RefreshMenuState();
        }

        private void OnTestSpeech(object sender, EventArgs e)
        {
            AnnounceLayout(GetCurrentLayout());
        }

        private void OnToggleStartup(object sender, EventArgs e)
        {
            SetStartupEnabled(!IsStartupEnabled());
            RefreshMenuState();
        }

        private void OnQuit(object sender, EventArgs e)
        {
            ExitThread();
        }

        protected override void ExitThreadCore()
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _synthesizer.Dispose();
            base.ExitThreadCore();
        }
    }
}
