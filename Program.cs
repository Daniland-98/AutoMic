using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Serialization;
using Microsoft.Win32;

namespace AutoMic
{
    public sealed class Settings
    {
        internal const int MaxMicrophones = 62;
        public bool UseVirtualOutput;
        public bool MuteStopsOutput;
        public string OutputId;
        public string Language = LocalText.Russian;
        public List<string> MicrophoneIds = new List<string>();
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoMic");
        private static readonly string Filename = Path.Combine(Folder, "settings.xml");
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Settings));

        internal static Settings Load()
        {
            if (!File.Exists(Filename)) return null;
            using (var file = File.OpenRead(Filename)) return (Settings)Serializer.Deserialize(file);
        }

        internal void Save()
        {
            Directory.CreateDirectory(Folder);
            string temporary = Filename + ".new";
            using (var file = File.Create(temporary)) Serializer.Serialize(file, this);
            if (File.Exists(Filename)) File.Replace(temporary, Filename, null);
            else File.Move(temporary, Filename);
        }
    }

    internal static class WindowsStartup
    {
        internal const string Argument = "--startup";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string EntryName = "AutoMic";

        private static string Command
        {
            get { return "\"" + Application.ExecutablePath + "\" " + Argument; }
        }

        internal static bool IsEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && string.Equals(key.GetValue(EntryName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }

        internal static void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                string command = Command;
                if (command.Length > 260)
                    throw new PathTooLongException(Application.ExecutablePath);
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                    key.SetValue(EntryName, command, RegistryValueKind.String);
            }
            else
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (key != null) key.DeleteValue(EntryName, false);
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] arguments)
        {
            bool launchAtSignIn = Array.IndexOf(arguments, WindowsStartup.Argument) >= 0;
            using (var instance = new Mutex(false, "Local\\AutoMic.Switcher"))
            {
                try
                {
                    if (!instance.WaitOne(0))
                    {
                        if (launchAtSignIn) return;
                        string language = LocalText.Russian;
                        try
                        {
                            Settings settings = Settings.Load();
                            if (settings != null) language = settings.Language;
                        }
                        catch (Exception) { }
                        MessageBox.Show(Texts.AlreadyRunning.In(language), "AutoMic");
                        return;
                    }
                }
                catch (AbandonedMutexException) { }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var iconStream = typeof(Program).Assembly.GetManifestResourceStream("AutoMic.Icon"))
                    using (var trayIconStream = typeof(Program).Assembly.GetManifestResourceStream("AutoMic.TrayIcon"))
                    using (var windowIcon = new Icon(iconStream, SystemInformation.IconSize))
                    using (var trayIcon = new Icon(trayIconStream, SystemInformation.SmallIconSize))
                    using (var window = new SettingsWindow(windowIcon, trayIcon))
                    using (var context = new ApplicationContext())
                    {
                        window.FormClosed += (sender, args) => context.ExitThread();
                        if (launchAtSignIn) window.StartAtSignIn();
                        else window.Show();
                        Application.Run(context);
                    }
                }
                finally { instance.ReleaseMutex(); }
            }
        }
    }

    internal sealed class SettingsWindow : Form
    {
        private readonly ComboBox language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ComboBox mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly CheckedListBox inputs = new CheckedListBox { CheckOnClick = true, Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly ComboBox cable = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ComboBox mute = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly CheckBox startup = new CheckBox { AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        private readonly Label active = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        private readonly Label cableHint = new Label { Dock = DockStyle.Fill, AutoSize = true };
        private readonly Label languageCaption = Caption();
        private readonly Label modeCaption = Caption();
        private readonly Label inputsCaption = Caption();
        private readonly Label cableCaption = Caption();
        private readonly Label muteCaption = Caption();
        private readonly Button apply = new Button { AutoSize = true };
        private readonly Button startStop = new Button { AutoSize = true };
        private readonly Button refresh = new Button { AutoSize = true };
        private readonly Button toggleMute = new Button { AutoSize = true };
        private readonly ToolStripMenuItem traySettings = new ToolStripMenuItem();
        private readonly ToolStripMenuItem trayStart = new ToolStripMenuItem();
        private readonly ToolStripMenuItem trayMute = new ToolStripMenuItem();
        private readonly ToolStripMenuItem trayExit = new ToolStripMenuItem();
        private readonly NotifyIcon tray;
        private readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer { Interval = 250 };
        private Settings saved;
        private AudioEngine engine;
        private LocalText windowStatus = Texts.SwitchingStopped;
        private string appliedLanguage;
        private bool virtualActive;
        private bool exiting;
        private bool hotkeyRegistered;
        private const int MuteHotkey = 1;

        internal SettingsWindow(Icon windowIcon, Icon trayIcon)
        {
            Text = "AutoMic";
            Icon = windowIcon;
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 532);
            MinimumSize = new Size(550, 557);
            AutoScaleMode = AutoScaleMode.Dpi;

            language.Items.AddRange(new object[] { "Русский", "English" });

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(18),
                ColumnCount = 1, RowCount = 14
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(layout, languageCaption, 22);
            AddRow(layout, language, 32);
            AddRow(layout, modeCaption, 22);
            AddRow(layout, mode, 32);
            AddRow(layout, inputsCaption, 22);
            AddRow(layout, inputs, 0);
            AddRow(layout, cableCaption, 23);
            AddRow(layout, cable, 32);
            AddRow(layout, cableHint, 37);
            AddRow(layout, muteCaption, 22);
            AddRow(layout, mute, 32);
            AddRow(layout, startup, 28);

            var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            controls.Controls.AddRange(new Control[] { startStop, apply, refresh, toggleMute });
            AddRow(layout, controls, 36);
            var activity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            activity.RowStyles.Add(new RowStyle(SizeType.Absolute, 19));
            activity.Controls.Add(active, 0, 0);
            activity.Controls.Add(status, 0, 1);
            AddRow(layout, activity, 42);
            Controls.Add(layout);

            var menu = new ContextMenuStrip();
            menu.Items.Add(traySettings);
            menu.Items.Add(trayStart);
            menu.Items.Add(trayMute);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(trayExit);
            tray = new NotifyIcon { Icon = trayIcon, ContextMenuStrip = menu, Text = "AutoMic", Visible = true };
            tray.DoubleClick += (sender, args) => ShowSettings();

            mode.SelectedIndexChanged += (sender, args) => UpdateMode();
            refresh.Click += (sender, args) => RefreshDevices(ReadSelection(), false);
            apply.Click += (sender, args) => SaveFromWindow();
            startStop.Click += (sender, args) => ToggleEngine(true);
            trayStart.Click += (sender, args) => ToggleEngine(false);
            traySettings.Click += (sender, args) => ShowSettings();
            trayExit.Click += (sender, args) => { exiting = true; Close(); };
            toggleMute.Click += (sender, args) => ToggleMute();
            trayMute.Click += (sender, args) => ToggleMute();
            statusTimer.Tick += (sender, args) => ShowState();

            LocalText loadError = null;
            try { saved = Settings.Load(); }
            catch (Exception error) { loadError = Texts.ReadSettingsFailed.Format(error.Message); }
            bool firstRun = saved == null;
            saved = saved ?? new Settings();
            appliedLanguage = saved.Language == LocalText.English ? LocalText.English : LocalText.Russian;
            language.SelectedIndex = appliedLanguage == LocalText.English ? 1 : 0;
            ApplyLanguage();
            mode.SelectedIndex = saved.UseVirtualOutput ? 1 : 0;
            mute.SelectedIndex = saved.MuteStopsOutput ? 1 : 0;
            RefreshDevices(saved, firstRun);
            saved = ReadSelection();
            try { startup.Checked = WindowsStartup.IsEnabled(); }
            catch (Exception error) { windowStatus = Texts.ReadStartupFailed.Format(error.Message); }
            if (loadError != null) windowStatus = loadError;
            language.SelectionChangeCommitted += (sender, args) => CommitLanguage();
            startup.Click += (sender, args) => ChangeStartup();
            ShowState();
            statusTimer.Start();
        }

        private static Label Caption()
        {
            return new Label { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
        }

        private string Translate(LocalText text) { return text.In(appliedLanguage); }

        private void CommitLanguage()
        {
            string selectedLanguage = language.SelectedIndex == 1 ? LocalText.English : LocalText.Russian;
            if (selectedLanguage == appliedLanguage) return;
            appliedLanguage = selectedLanguage;
            saved.Language = selectedLanguage;
            ApplyLanguage();
            try { saved.Save(); }
            catch (Exception error) { ValidationMessage(Texts.SaveSettingsFailed.Format(error.Message)); }
        }

        private void ChangeStartup()
        {
            try { WindowsStartup.SetEnabled(startup.Checked); }
            catch (Exception error)
            {
                startup.Checked = !startup.Checked;
                ValidationMessage(Texts.SaveStartupFailed.Format(error.Message));
            }
        }

        private void ApplyLanguage()
        {
            languageCaption.Text = Translate(Texts.Language);
            modeCaption.Text = Translate(Texts.Mode);
            inputsCaption.Text = Translate(Texts.Inputs);
            cableCaption.Text = Translate(Texts.Cable);
            muteCaption.Text = Translate(Texts.MuteBehavior);
            startup.Text = Translate(Texts.StartWithWindows);
            apply.Text = Translate(Texts.Save);
            refresh.Text = Translate(Texts.Refresh);
            traySettings.Text = Translate(Texts.Settings);
            trayExit.Text = Translate(Texts.Exit);

            UpdateChoices(mode, Translate(Texts.WindowsMode), Translate(Texts.VirtualMode));
            UpdateChoices(mute, Translate(Texts.SwitchOnMute), Translate(Texts.SilenceOnMute));
            for (int index = 0; index < inputs.Items.Count; index++)
            {
                var device = (AudioDevice)inputs.Items[index];
                if (!device.IsPlaceholder) continue;
                bool selected = inputs.GetItemChecked(index);
                inputs.Items[index] = new AudioDevice(device.Id, Translate(Texts.DisconnectedInput), true);
                inputs.SetItemChecked(index, selected);
            }
            int selectedOutput = cable.SelectedIndex;
            for (int index = 0; index < cable.Items.Count; index++)
            {
                var device = (AudioDevice)cable.Items[index];
                if (device.IsPlaceholder)
                    cable.Items[index] = new AudioDevice(device.Id, Translate(Texts.DisconnectedOutput), true);
            }
            cable.SelectedIndex = selectedOutput;
            UpdateMode();
            ShowState();
        }

        private static void UpdateChoices(ComboBox selector, string first, string second)
        {
            int index = selector.SelectedIndex;
            selector.BeginUpdate();
            try
            {
                selector.Items.Clear();
                selector.Items.AddRange(new object[] { first, second });
                selector.SelectedIndex = index;
            }
            finally { selector.EndUpdate(); }
        }

        private static void AddRow(TableLayoutPanel layout, Control control, int height)
        {
            int row = layout.RowStyles.Count;
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(control, 0, row);
        }

        private Settings ReadSelection()
        {
            var output = cable.SelectedItem as AudioDevice;
            return new Settings
            {
                Language = appliedLanguage,
                UseVirtualOutput = mode.SelectedIndex == 1,
                MuteStopsOutput = mute.SelectedIndex == 1,
                OutputId = output == null ? null : output.Id,
                MicrophoneIds = inputs.CheckedItems.Cast<AudioDevice>().Select(device => device.Id).ToList()
            };
        }

        private void RefreshDevices(Settings selection, bool firstRun)
        {
            try
            {
                using (var devices = new AudioDevices())
                {
                    var microphones = devices.List(AudioDevices.Recording);
                    var outputs = devices.List(AudioDevices.Playback);
                    var checkedIds = new HashSet<string>(selection.MicrophoneIds);
                    string[] knownNames = { "PD200X", "HyperX Cloud Stinger 2 Wireless" };
                    inputs.BeginUpdate();
                    try
                    {
                        var previous = inputs.Items.Cast<AudioDevice>().ToList();
                        inputs.Items.Clear();
                        foreach (AudioDevice device in microphones)
                        {
                            bool check = checkedIds.Remove(device.Id) ||
                                firstRun && knownNames.Any(name => device.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
                            inputs.Items.Add(device, check);
                        }
                        foreach (string id in checkedIds)
                        {
                            AudioDevice previousDevice = previous.Find(device => device.Id == id);
                            inputs.Items.Add(previousDevice ?? new AudioDevice(id, Translate(Texts.DisconnectedInput), true), true);
                        }
                    }
                    finally { inputs.EndUpdate(); }

                    if (selection.OutputId != null && !outputs.Exists(device => device.Id == selection.OutputId))
                        outputs.Add(new AudioDevice(selection.OutputId, Translate(Texts.DisconnectedOutput), true));
                    cable.Items.Clear();
                    cable.Items.AddRange(outputs.ToArray());
                    AudioDevice selectedOutput = outputs.Find(device => device.Id == selection.OutputId);
                    cable.SelectedItem = selectedOutput ?? outputs.Find(IsKnownCable);
                }
            }
            catch (Exception error)
            {
                windowStatus = Texts.ListDevicesFailed.Format(error.Message);
                ShowState();
            }
        }

        private static bool IsKnownCable(AudioDevice device)
        {
            return device.Name.IndexOf("CABLE Input", StringComparison.OrdinalIgnoreCase) >= 0 ||
                device.Name.IndexOf("Virtual Audio Cable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                device.Name.IndexOf("Voicemeeter Input", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void UpdateMode()
        {
            bool isVirtual = mode.SelectedIndex == 1;
            cable.Enabled = isVirtual;
            mute.Enabled = isVirtual;
            cableHint.Text = Translate(isVirtual ? Texts.VirtualHint : Texts.WindowsHint);
        }

        private static LocalText ConfigurationError(Settings candidate)
        {
            if (candidate.MicrophoneIds.Count == 0) return Texts.InputRequired;
            if (candidate.MicrophoneIds.Count > Settings.MaxMicrophones)
                return Texts.InputLimit.Format(Settings.MaxMicrophones);
            if (candidate.UseVirtualOutput && candidate.OutputId == null)
                return Texts.CableRequired;
            return null;
        }

        private bool Validate(Settings candidate)
        {
            LocalText error = ConfigurationError(candidate);
            return error == null || ValidationMessage(error);
        }

        private bool ValidationMessage(LocalText message)
        {
            ShowSettings();
            MessageBox.Show(this, Translate(message), "AutoMic", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private void SaveFromWindow()
        {
            Settings next = ReadSelection();
            if (!Validate(next)) return;
            try
            {
                next.Save();
                saved = next;
                if (engine != null && !engine.Finished)
                {
                    bool wasMuted = engine.ManualMute;
                    StopEngine();
                    StartEngine(saved, wasMuted);
                }
                else
                {
                    if (engine != null) StopEngine();
                    windowStatus = Texts.SettingsSaved;
                    ShowState();
                }
            }
            catch (Exception error) { ValidationMessage(Texts.SaveSettingsFailed.Format(error.Message)); }
        }

        private void ToggleEngine(bool fromWindow)
        {
            if (engine != null && !engine.Finished) { StopEngine(); return; }
            Settings next = fromWindow ? ReadSelection() : saved;
            if (!Validate(next)) return;
            StartEngine(next, false);
        }

        internal void StartAtSignIn()
        {
            // A hidden form still needs a handle to receive the tray's Exit command.
            CreateHandle();
            if (ConfigurationError(saved) == null) StartEngine(saved, false);
        }

        private void StartEngine(Settings next, bool muted)
        {
            if (engine != null) StopEngine();
            virtualActive = next.UseVirtualOutput;
            engine = new AudioEngine(next, muted && virtualActive);
            if (virtualActive)
                hotkeyRegistered = RegisterHotKey(Handle, MuteHotkey, 0x4003, (uint)Keys.M);
            ShowState();
        }

        private void StopEngine()
        {
            if (engine != null) engine.Dispose();
            engine = null;
            ReleaseHotkey();
            windowStatus = Texts.SwitchingStopped;
            ShowState();
        }

        private void ToggleMute()
        {
            if (engine == null || engine.Finished || !virtualActive) return;
            engine.ManualMute = !engine.ManualMute;
            ShowState();
        }

        private void ShowState()
        {
            bool running = engine != null && !engine.Finished;
            bool canMute = running && virtualActive;
            if (!canMute) ReleaseHotkey();
            bool muted = canMute && engine.ManualMute;
            status.Text = Translate(engine == null ? windowStatus : engine.Status);
            active.Text = running && engine.ActiveName != null
                ? string.Format(Translate(Texts.Source), engine.ActiveName) : Translate(Texts.NoSource);
            string action = Translate(running ? Texts.Stop : Texts.Start);
            string muteAction = Translate(muted ? Texts.Unmute : Texts.Mute);
            startStop.Text = trayStart.Text = action;
            toggleMute.Text = trayMute.Text = muteAction;
            toggleMute.Enabled = trayMute.Enabled = canMute;
            trayMute.ShortcutKeyDisplayString = hotkeyRegistered ? "Ctrl+Alt+M" : "";
            string tooltip = "AutoMic · " + (!running ? Translate(Texts.StoppedShort) :
                engine.OutputMuted ? Translate(Texts.MutedShort) : engine.ActiveName ?? Translate(Texts.WaitingShort));
            if (tooltip.Length > 63) tooltip = tooltip.Substring(0, 63);
            if (tray.Text != tooltip) tray.Text = tooltip;
        }

        private void ShowSettings()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void ReleaseHotkey()
        {
            if (!hotkeyRegistered) return;
            UnregisterHotKey(Handle, MuteHotkey);
            hotkeyRegistered = false;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam.ToInt32() == MuteHotkey) ToggleMute();
            else base.WndProc(ref message);
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            if (!exiting && args.CloseReason == CloseReason.UserClosing)
            {
                args.Cancel = true;
                Hide();
            }
            else
            {
                statusTimer.Stop();
                StopEngine();
                tray.Visible = false;
                tray.ContextMenuStrip.Dispose();
                tray.Dispose();
                statusTimer.Dispose();
            }
            base.OnFormClosing(args);
        }
    }
}
