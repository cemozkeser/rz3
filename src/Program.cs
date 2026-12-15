using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rz2;

namespace Rz3
{
    // One lighting zone as the mouse stores it: the effect record exactly as written (effect,
    // params, colour) plus the brightness that belongs with it.
    public class RgbState
    {
        public byte[] Payload = new byte[0];
        public int Brightness = -1;

        public RgbState Copy()
        {
            RgbState s = new RgbState();
            s.Payload = Payload == null ? new byte[0] : (byte[])Payload.Clone();
            s.Brightness = Brightness;
            return s;
        }
    }

    // A named colour/effect combination. Payload is a device effect record, so a preset restores
    // byte for byte what was saved - direction, speed and colour included.
    public class RgbPreset
    {
        public string Name = "";
        public byte[] Payload = new byte[0];
        public int Brightness = 80;
    }

    public class MainForm : Form
    {
        // 1.4: normal mode holds a DeviceProxy (every call routed through the DeviceWorker, the
        // single owner of the device); lab switches hold the raw RzDevice, exactly as before.
        Rz2.IRzDevice _dev;
        DeviceWorker _worker;
        bool _lab;
        bool _connected;
        readonly List<MapEntry> _map = MapTable.CreateDefaults();
        readonly bool[] _dirty = new bool[MapTable.InputKeys.Length];
        List<byte> _profileIds = new List<byte>();
        byte _profile = 1;
        byte _mode = 0;
        bool _loading;
        // True only when the last mapping read returned the whole table. A partial read leaves
        // rows looking "disabled", and writing those back would really disable them.
        bool _mapReadOk;
        readonly Dictionary<byte, string> _localNames = new Dictionary<byte, string>();
        readonly Dictionary<byte, int> _dpiWanted = new Dictionary<byte, int>();

        TabControl _tabs;
        readonly ComboBox[] _typeBox = new ComboBox[MapTable.InputKeys.Length];
        readonly ComboBox[] _paramBox = new ComboBox[MapTable.InputKeys.Length];
        readonly CheckBox[] _hsBox = new CheckBox[MapTable.InputKeys.Length];
        readonly CheckBox[][] _modBox = new CheckBox[MapTable.InputKeys.Length][];
        readonly ComboBox[] _shortcutBox = new ComboBox[MapTable.InputKeys.Length];
        Label _status, _bat, _charge, _dpiLabel;
        // Footer hover-help bar: describes the selected tab by default, and the control under
        // the cursor while a wired control is hovered (see HookHovers / TabHint).
        Label _hintBar;
        string _hintBase = "";
        TableLayoutPanel _footer;
        // The footer's prominent "which profile am I editing" badge (bold Razer green).
        Label _profBadge;
        // Hover/focus state for WireHover: which wired control is under the cursor, and which
        // one holds the keyboard focus. The footer resolves in that order - hover hint, then
        // focused-control hint, then the tab description - so a mouse leaving a focused control
        // cannot overwrite the keyboard user's hint.
        bool _hintHovered;
        Control _focusWired;
        NumericUpDown _dpi, _clutchDpi;
        ComboBox _poll, _scrollMode;
        TrackBar _bright;
        CheckBox _scrollAccel, _onlyDirty, _hsMode;
        ComboBox _zone, _effect, _dir, _profiles;
        TrackBar _accelLevel, _smartReel;
        CheckBox _smartReelOn;
        Label _scrollHint;
        Button _clearToggle;
        NumericUpDown _debounce;
        Label _btnBanner, _profBanner, _currentLbl;
        // Clutch DPI is not a settings block: it is the clutch button's own mapping record, so
        // the field has to show which record it is editing (profile + layer) at all times.
        Label _clutchState;
        int _activeProfile = -1;
        NumericUpDown _effRate;
        Button _colorBtn;
        Color _effectColor = Color.Cyan;
        // ---- lighting (per profile; see docs/RGB-MEKENIZMA.md) ----
        // The firmware keeps one lighting record per onboard profile and addresses it with the
        // first argument of every lighting command (0 = live only, 1..5 = that profile).
        Label _rgbEditing, _rgbStatus, _rgbBanner;
        ComboBox _rgbPreset;
        TextBox _rgbPresetName;
        CheckBox _rgbOverride, _rgbLive;
        System.Windows.Forms.Timer _rgbTimer;
        readonly Dictionary<byte, Dictionary<byte, RgbState>> _rgbDesired = new Dictionary<byte, Dictionary<byte, RgbState>>();
        readonly List<RgbPreset> _rgbPresets = new List<RgbPreset>();
        bool _rgbLoading;
        bool _rgbDirty;   // 1.4: the user has pending lighting edits - async refreshes must not repaint
        bool _rgbOverrideSaved;   // loaded before the Lighting page exists
        bool _rgbBattSaved;       // ditto, for the battery-colour checkbox
        bool _quietApply;         // headless tests must not open dialogs
        // ---- battery colours: the mouse's own charge state drives a colour ramp, the same idea
        // as OpenRGB's Hardware Sync, but the sensor is the mouse's battery instead of the CPU ----
        CheckBox _rgbBattOn;
        Button _battBtnCharge, _battBtnFull, _battBtnHigh, _battBtnMid, _battBtnLow, _battApply;
        NumericUpDown _battBright, _battMidPct, _battLowPct, _battCheckEvery;
        Label _battStatus, _zoneBattNote, _battNote;
        CheckBox _battZoneWheel, _battZoneLogo, _battZoneBase, _battGrad;
        int _battZoneMask = 7;        // bit0 scroll wheel, bit1 logo, bit2 base light
        bool _battGradient = true;    // blend between the state colours instead of jumping
        readonly Dictionary<string, byte[]> _battColours = new Dictionary<string, byte[]>();
        // Battery colours are per profile, exactly like the profile lighting: the same mouse
        // profile keeps its own ramp and its own zone selection. _battColours is only the
        // template/default set (older configs and fresh profiles start from it).
        readonly Dictionary<byte, Dictionary<string, byte[]>> _battByProfile = new Dictionary<byte, Dictionary<string, byte[]>>();
        readonly Dictionary<byte, int> _battZonesByProfile = new Dictionary<byte, int>();
        byte _battEditing = 1;        // profile shown in the Battery colours tab
        byte _battActive = 1;         // profile the mouse is actually running
        BatteryDriver _battDrv = new BatteryDriver();
        BattBand _battBand = BattBand.None;   // last band, for hysteresis
        BattDecision _battLastGood;           // last decision that was valid, for "level unreadable"
        string _battLastLogLine = "";
        TabControl _lightTabs;        // Profile colour / Battery colours sub-tabs
        int _battCheckSec = 15;       // how often the live layer is inspected for drift
        int _battBrightness = 85;
        int _battMidThreshold = 60;
        int _battLowThreshold = 20;
        string _battApplied = "";
        // "LED max brightness on battery mode" as reported by the device (0-100). Writing above it
        // makes the firmware pull the LED back, which shows up as a flicker, so lighting writes are
        // clamped to it while the mouse runs on its own battery.
        int _capBatt = 85;
        DateTime _lightAliveAt = DateTime.MinValue;
        // Zones the firmware exposes (0F/80 reports 01, 04, 0A). Zone 0 writes "all" but cannot
        // be read back, so every read walks these three.
        static readonly byte[] LightZones = { 0x01, 0x04, 0x0A };
        TextBox _rawOut, _rawArgs, _nameBox;
        ComboBox _rawCls, _rawCmd;
        System.Windows.Forms.Timer _battTimer;
        System.Windows.Forms.Timer _reconTimer;
        System.Windows.Forms.Timer _watchTimer;
        bool _lost;
        bool _tempSwitch;
        int _activeSel;
        int _activeProfileBefore;
        string _connText = "";

        // ---- turn 17: polling measurement + host action engine ----
        RateMeter _meter;
        HostEngine _host;
        readonly Dictionary<byte, HostAction[]> _hostTable = new Dictionary<byte, HostAction[]>();
        readonly Dictionary<int, int> _rateCal = new Dictionary<int, int>();
        bool _hostEnabled = true;
        bool _hsPollSupported;
        Label _hostStatus, _pollIdLbl;
        CheckBox _hostOn, _autoStart;
        NotifyIcon _tray;
        // tray display options (persisted in rz3_ui.json)
        bool _trayShowBattery;
        bool _trayShowTip;
        CheckBox _trayBattIcon, _trayBattTip;
        ToolStripMenuItem _miBattIcon, _miBattTip, _miAuto;
        int _lastBatt = -1;
        int _lastChg = -1;
        int _lastAc = -1;
        int _lastLink = Rz2.RzDevice.LinkNone;
        int _lastCharge = Rz2.RzDevice.ChargeUnknown;
        int _battFail;               // consecutive failed battery reads -> reconnect
        ComboBox[] _hostKind;
        TextBox[] _hostValue;
        NumericUpDown[] _hostParam;
        ComboBox[] _hostBind;
        ComboBox[] _hostWinCmd;
        Label[] _hostBindState;
        ToolTip _hostTip;
        public MainForm()
        {
            Text = VersionInfo.Title;
            Width = 1060; Height = 760;
            MinimumSize = new Size(1000, 700);
            StartPosition = FormStartPosition.CenterScreen;
            // Same logo as the exe/tray, for the title bar and Alt-Tab.
            try { Icon = TrayIconFactory.AppIcon(); } catch { }
            Font = new Font("Segoe UI", 9f);

            // 1.5.0: the state lives in one shared folder now (see AppPaths). Pull anything an older
            // version left next to its own exe across before the first read below - once, and
            // without overwriting what is already there.
            string movedSettings = AppPaths.MigrateLegacy();

            // Preferences and the action table must be loaded *before* the pages are built: the
            // checkboxes take their initial state from these fields.
            _trayShowBattery = UiPrefs.GetBool("tray.batteryOnIcon", false);
            _trayShowTip = UiPrefs.GetBool("tray.batteryInTip", true);
            LoadLocalNames();
            LoadDpiWanted();
            LoadRateCal();
            LoadHostTable();
            LoadPowerPolicy();
            LoadRgbConfig();
            if (movedSettings.Length > 0) HostLog(movedSettings);

            // Tab order follows ownership: per-profile things first (Profiles, Buttons, Host
            // actions, Profile settings, Lighting), then the two global device pages (Scroll
            // feel, Power & battery), then the debug page. The old layout had "Power" twice -
            // once as a sub-tab of "Device (global)" and once as its own tab - with the tray
            // checkboxes assigned in both places; 1.8.0 merges them into one page.
            _tabs = new TabControl { Dock = DockStyle.Fill };
            _tabs.TabPages.Add(BuildProfilesPage());
            _tabs.TabPages.Add(BuildButtonsPage());
            _tabs.TabPages.Add(BuildHostPage());
            _tabs.TabPages.Add(BuildProfileSettingsPage());
            _tabs.TabPages.Add(BuildLightingPage());
            _tabs.TabPages.Add(BuildDevicePage());
            _tabs.TabPages.Add(BuildPowerPage());
            _tabs.TabPages.Add(BuildRawPage());
            _tabs.SelectedIndexChanged += delegate { _hintBase = TabHint(_tabs.SelectedTab); ShowHint(_hintBase); };
            Controls.Add(_tabs);

            // The footer is a dark strip with three lines (1.8.1):
            //   [green hint bar]                 - hover help / the selected tab's description
            //   [profile badge][status][battery] - the profile being edited, bold Razer green,
            //                                      always visible instead of hiding in the gray
            //                                      status text
            //   [Save all][Reconnect]            - the two master actions. The tab primaries
            //                                      (Write mappings, Apply settings, Save actions)
            //                                      moved INTO their tabs: a mapping button
            //                                      sitting in the footer while another tab is
            //                                      open was the old inconsistency.
            TableLayoutPanel bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 94, ColumnCount = 1, BackColor = Color.FromArgb(37, 37, 38) };
            _footer = bottom;
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));   // hover-help bar
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));   // badge + status + battery
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));   // master actions
            _hintBar = new Label
            {
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(14, 0, 8, 0),
                BackColor = Color.FromArgb(43, 52, 43),
                ForeColor = Color.FromArgb(126, 222, 126),
                Text = ""
            };
            TableLayoutPanel statusRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Color.FromArgb(37, 37, 38), Margin = new Padding(0) };
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _profBadge = new Label
            {
                AutoSize = true,
                Padding = new Padding(14, 4, 12, 0),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(126, 222, 126),
                BackColor = Color.FromArgb(37, 37, 38),
                Text = "\u25CF Editing: -"
            };
            _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(0, 4, 8, 0), BackColor = Color.FromArgb(37, 37, 38), ForeColor = Color.FromArgb(214, 214, 214), Text = "Looking for device..." };
            _bat = new Label { AutoSize = true, Padding = new Padding(0, 4, 14, 0), BackColor = Color.FromArgb(37, 37, 38), ForeColor = Color.FromArgb(214, 214, 214), Text = "" };
            statusRow.Controls.Add(_profBadge, 0, 0);
            statusRow.Controls.Add(_status, 1, 0);
            statusRow.Controls.Add(_bat, 2, 0);
            FlowLayoutPanel row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.FromArgb(37, 37, 38), Padding = new Padding(10, 6, 0, 0) };
            Button saveAll = MkPrimary("Save all",
                "Writes every tab's current values to the mouse in one pass: dirty mapping rows, DPI/polling/debounce, scroll feel, power settings, lighting and the action table.",
                delegate { SaveAll(); });
            Button reload = MkButton("Reconnect",
                "Re-open the HID connection to the mouse. Use it after closing Razer Synapse, replugging the dongle, or after 'device stopped answering'.",
                delegate { Connect(); });
            row.Controls.Add(saveAll);
            row.Controls.Add(reload);
            bottom.Controls.Add(_hintBar, 0, 0);
            bottom.Controls.Add(statusRow, 0, 1);
            bottom.Controls.Add(row, 0, 2);
            Controls.Add(bottom);

            // Battery polling was 20 s, which left the UI showing a stale percentage for a long
            // time after the mouse changed link. 8 s is cheap (two feature reads) and keeps the
            // tray honest.
            // The mouse's charge state is polled on the same pace as the battery-colour check: a
            // query every couple of seconds is a lot of HID traffic for a value that changes once a
            // minute, and the user can stretch it further with "Check every" in the battery tab.
            _battTimer = new System.Windows.Forms.Timer { Interval = Math.Max(2, _battCheckSec) * 1000 };
            _battTimer.Tick += delegate { RefreshBattery(); HandleBatteryInterval(); RefreshPowerTabIfIdle(); };
            _reconTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            _reconTimer.Tick += delegate { TryReattach(); };
            _watchTimer = new System.Windows.Forms.Timer { Interval = 1200 };
            _watchTimer.Tick += delegate { WatchActiveProfile(); };

            // -------------------------------------------------------------------------------
            // Rz3 1.4: in normal mode (GUI / tray) the DeviceWorker owns the device; the UI
            // talks to a DeviceProxy that routes every call through it, so no thread but the
            // worker ever touches the HID handle. Lab switches (--probe, --selftest, ...) keep
            // the raw transport path: they test the transport itself and must not fight the
            // worker over the device.
            // -------------------------------------------------------------------------------
            string[] cla = Environment.GetCommandLineArgs();
            _lab = cla.Length > 1 && cla[1].StartsWith("--") && cla[1] != "--tray";
            if (!_lab)
            {
                _worker = new DeviceWorker(delegate { return RzDevice.Find(); });
                _worker.SnapshotChanged += delegate(DeviceSnapshot s) { OnSnapshot(s); };
                _dev = new DeviceProxy(_worker);
                _worker.BatteryPollSeconds = Math.Max(2, Math.Min(300, _battCheckSec));
                UpdateWorkerLightingPoll();
            }

            // Raw Input sinks (mouse reports for the rate meter, F13..F24 triggers for the engine)
            // and the engine itself. All of it starts with the window handle, never with a hook.
            _meter = new RateMeter();
            _host = new HostEngine();
            _host.Enabled = _hostEnabled;
            _host.Logged += delegate(string s) { HostLog(s); };
            _host.DeviceAction = new Func<string, string>(DeviceActionCore);
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                // Closing used to kill the host engine with no warning: every button that was
                // bound to a host action silently stopped working. Unless the user asks for a
                // real exit (tray menu / Shift on close), closing hides to the tray instead.
                // The comment promised Shift-on-close for a long time but nothing implemented
                // it; holding Shift is the conventional "really quit" gesture and is cheap to
                // honour, so it is now checked explicitly.
                bool shift = false;
                try { shift = (ModifierKeys & System.Windows.Forms.Keys.Shift) == System.Windows.Forms.Keys.Shift; } catch { }
                if (e.CloseReason == CloseReason.UserClosing && !_exitRequested && !shift)
                {
                    e.Cancel = true;
                    Hide();
                    EnterTray();
                    return;
                }
                try { if (_engineTimer != null) { _engineTimer.Stop(); _engineTimer.Dispose(); _engineTimer = null; } } catch { }
                try { if (_worker != null) { _worker.Dispose(); _worker = null; } } catch { }
                try { _host.Dispose(); } catch { }
                try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
                try { if (_showEvent != null) { _showEvent.Set(); _showEvent.Close(); _showEvent = null; } } catch { }
            };

            // Host actions need this process alive; the tray keeps it out of the way.
            _tray = new NotifyIcon();
            _tray.Text = "Rz3";
            UpdateTray();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open Rz3", null, delegate { RestoreFromTray(); });

            _miBattIcon = new ToolStripMenuItem("Show battery level on the icon");
            _miBattIcon.CheckOnClick = true;
            _miBattIcon.Checked = _trayShowBattery;
            _miBattIcon.Click += delegate { SetTrayOption(true, _miBattIcon.Checked); };
            menu.Items.Add(_miBattIcon);

            _miBattTip = new ToolStripMenuItem("Show battery in the tooltip");
            _miBattTip.CheckOnClick = true;
            _miBattTip.Checked = _trayShowTip;
            _miBattTip.Click += delegate { SetTrayOption(false, _miBattTip.Checked); };
            menu.Items.Add(_miBattTip);

            _miAuto = new ToolStripMenuItem("Start Rz3 with Windows (tray)");
            _miAuto.CheckOnClick = true;
            _miAuto.Checked = IsAutoStart();
            _miAuto.Click += delegate { SetAutoStart(_miAuto.Checked); SyncAutoStartUi(); };
            menu.Items.Add(_miAuto);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Refresh battery now", null, delegate { RefreshBattery(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit Rz3", null, delegate { RequestExit(); });
            _tray.ContextMenuStrip = menu;
            _tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) RestoreFromTray();
            };
            _tray.DoubleClick += delegate { RestoreFromTray(); };

            // Minimising the window parks Rz3 in the tray instead of the taskbar; the tray menu
            // brings it back and "Exit Rz3" really closes it.
            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized && !_inTray && _tray != null) EnterTray();
            };

            Load += delegate
            {
                // The icon is shown only once the window exists: a NotifyIcon made visible before
                // the form has a handle never registers with the shell, which is why the icon used
                // to appear only after the first minimise.
                EnsureTrayIcon();
                InitRuntime();
                Connect();
            };

            // 1.8.0 hover help: every control that carries an explanation in its Tag is wired
            // here - once, after all pages exist - so the footer hint bar guides the user.
            HookHovers(this);
            StyleFooterButton(reload);   // the footer's secondary button keeps the dark palette
            _hintBase = TabHint(_tabs.SelectedTab);
            ShowHint(_hintBase);
            UpdateProfileHeaders();      // name the edited profile in every header + the footer badge
        }

        // Makes sure the notification icon is registered with the shell, and re-registers it if
        // Windows dropped it (Explorer restart, icon overflow, a failed first attempt).
        void EnsureTrayIcon()
        {
            if (_tray == null) return;
            try
            {
                if (_tray.Icon == null) UpdateTray();
                _tray.Visible = true;
            }
            catch { }
        }

        bool _exitRequested;

        // Called by the tray menu's "Exit Rz3" and by the Shift-on-close shortcut: a real exit.
        void RequestExit()
        {
            _exitRequested = true;
            Close();
        }

        // A second Rz3.exe asks the running one to come back from the tray through this event.
        const string ShowEventName = "Rz3_ShowWindow_Event";
        EventWaitHandle _showEvent;
        Thread _showThread;

        void StartShowListener()
        {
            if (_showEvent != null) return;
            try
            {
                bool createdNew;
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out createdNew);
                _showThread = new Thread(delegate()
                {
                    while (true)
                    {
                        try { _showEvent.WaitOne(); } catch { return; }
                        try { BeginInvoke(new Action(delegate { RestoreFromTray(); })); } catch { }
                    }
                });
                _showThread.IsBackground = true;
                _showThread.Name = "rz3-show-window";
                _showThread.Start();
            }
            catch { }
        }

        // Rebuilds the tray icon and tooltip from the last battery reading.
        // The tray icon is drawn pixel by pixel, so it is re-rendered only when its inputs change
        // (battery %, charging state, battery display). The tooltip updates on every call.
        int _trayIconBatt = int.MinValue;
        int _trayIconChg = int.MinValue;
        bool _trayIconShow;
        bool _trayIconBuilt;

        void UpdateTray()
        {
            if (_tray == null) return;
            bool wasVisible = false;
            try { wasVisible = _tray.Visible; } catch { }
            bool needIcon = !_trayIconBuilt || _tray.Icon == null ||
                _trayIconBatt != _lastBatt || _trayIconChg != _lastChg || _trayIconShow != _trayShowBattery;
            if (needIcon)
            {
                try
                {
                    Icon old = _tray.Icon;
                    _tray.Icon = TrayIconFactory.Build(_trayShowBattery, _lastBatt, _lastChg == 1);
                    if (old != null) old.Dispose();
                    _trayIconBatt = _lastBatt;
                    _trayIconChg = _lastChg;
                    _trayIconShow = _trayShowBattery;
                    _trayIconBuilt = true;
                }
                catch { }
            }
            string tip = "Rz3 - host actions";
            if (_trayShowTip)
            {
                if (_lastBatt < 0 && _lastLink == Rz2.RzDevice.LinkNone)
                    tip = "Rz3 - mouse not connected";
                else
                {
                    string link = _lastLink == Rz2.RzDevice.LinkWired ? " (cable)"
                        : _lastLink == Rz2.RzDevice.LinkWireless ? " (2.4 GHz)"
                        : "";
                    string state = _lastCharge == Rz2.RzDevice.ChargeCharging ? ", charging"
                        : _lastCharge == Rz2.RzDevice.ChargeFull ? ", full"
                        : _lastCharge == Rz2.RzDevice.ChargeOnBattery ? ", on battery"
                        : "";
                    tip = "Rz3 - battery " + (_lastBatt >= 0 ? _lastBatt + "%" : "n/a") + state + link;
                }
            }
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            try { _tray.Text = tip; } catch { }
            // Swapping the icon sometimes makes the shell forget the entry; re-asserting Visible
            // re-adds it. Only when it was visible: a deliberately hidden icon stays hidden.
            if (wasVisible)
            {
                try { _tray.Visible = false; } catch { }
                try { _tray.Visible = true; } catch { }
            }
        }

        void SetTrayOption(bool onIcon, bool value)
        {
            if (onIcon) { _trayShowBattery = value; UiPrefs.SetBool("tray.batteryOnIcon", value); }
            else { _trayShowTip = value; UiPrefs.SetBool("tray.batteryInTip", value); }
            if (_trayBattIcon != null) _trayBattIcon.Checked = _trayShowBattery;
            if (_trayBattTip != null) _trayBattTip.Checked = _trayShowTip;
            if (_miBattIcon != null) _miBattIcon.Checked = _trayShowBattery;
            if (_miBattTip != null) _miBattTip.Checked = _trayShowTip;
            UpdateTray();
        }

        // Sets the checkboxes from the registry WITHOUT firing CheckedChanged again (that used to
        // bounce the box straight back when the write failed, so the click looked ignored).
        void SyncAutoStartUi()
        {
            bool on = IsAutoStart();
            if (_miAuto != null) _miAuto.Checked = on;
            if (_autoStart != null)
            {
                _loading = true;
                try { _autoStart.Checked = on; }
                finally { _loading = false; }
            }
        }

        // Flipping "Start with Windows" must either work or say why. A restricted token (an
        // unsigned exe started from a locked-down location) makes the HKCU Run write throw
        // SecurityException, and the old catch silently swallowed it.
        void OnAutoStartChanged()
        {
            if (_loading || _autoStart == null) return;
            bool want = _autoStart.Checked;
            SetAutoStart(want);
            bool actual = IsAutoStart();
            if (actual != want)
            {
                SyncAutoStartUi();
                string why = _autoStartError.Length > 0 ? _autoStartError : "the change was not saved";
                HostLog("autostart change failed: " + why);
                MessageBox.Show(
                    "Windows did not let Rz3 change the startup entry." + Environment.NewLine + Environment.NewLine +
                    "Reason: " + why + Environment.NewLine + Environment.NewLine +
                    "This happens when Rz3 runs from a location Windows treats as untrusted. Install Rz3 " +
                    "under your user profile (the \"Install to %LOCALAPPDATA%\" button does it) or run it " +
                    "as administrator.",
                    "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SyncAutoStartUi();
            HostLog(want ? "will start with Windows (tray)" : "no longer starts with Windows");
        }

        // Runs the app without a window: the host engine keeps working, the icon sits in the tray.
        bool _inTray;

        public void EnterTray()
        {
            if (_inTray) return;
            _inTray = true;
            if (_tray != null) _tray.Visible = true;
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            Hide();
            HostLog("running in the tray - host actions stay active");
            // Tell the user where the window went: the taskbar entry disappearing with no other
            // sign is what made it look like Rz3 had quit (and its buttons stopped working).
            try
            {
                if (_tray != null)
                    _tray.ShowBalloonTip(2500, "Rz3 is still running",
                        "The window is in the notification area. Click the icon to open it again; " +
                        "host actions keep working while this icon exists.", ToolTipIcon.Info);
            }
            catch { }
        }

        void LeaveTray()
        {
            _inTray = false;
        }

        void RestoreFromTray()
        {
            LeaveTray();
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static bool IsAutoStart()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (k == null) return false;
                    string v = k.GetValue("Rz3") as string;
                    return v != null && v.Length > 0;
                }
            }
            catch { return false; }
        }

        static string _autoStartError = "";

        static void SetAutoStart(bool on)
        {
            _autoStartError = "";
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) { _autoStartError = "Run key not writable (null)"; return; }
                    if (on) k.SetValue("Rz3", "\"" + Application.ExecutablePath + "\" --tray");
                    else k.DeleteValue("Rz3", false);
                }
            }
            catch (Exception ex) { _autoStartError = ex.GetType().Name + ": " + ex.Message; }
        }

        // Raw input arrives as WM_INPUT on our own window: no global hook, no swallowed keys.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF)
            {
                try { if (_meter != null) _meter.HandleRawInput(m.LParam); } catch { }
                try { if (_host != null) _host.HandleRawInput(m.LParam); } catch { }
            }
            base.WndProc(ref m);
        }

        void InitRuntime()
        {
            StartShowListener();
            try { if (_meter != null) _meter.Attach(Handle); } catch { }
            try { if (_host != null) { _host.Attach(Handle); _host.Enabled = _hostEnabled; } } catch { }
            RebuildHostTable();
            HostLog("engine " + (_host != null ? _host.Status : "n/a") +
                    ", meter " + (_meter != null ? _meter.Status : "n/a"));

            // Hook and status keep-alive: a dropped hook means the buttons go dead while the app
            // still looks fine, so re-install it. The status label itself is NOT refreshed on a
            // timer any more (feedback 10.12): labels only change on real events - profile
            // change, write/apply/reconnect, a fired trigger - never on a blind 4 s repaint.
            _engineTimer = new System.Windows.Forms.Timer();
            _engineTimer.Interval = 4000;
            _engineTimer.Tick += delegate
            {
                try { if (_host != null && !_host.HookAlive) _host.EnsureAttached(); } catch { }
                try { EnsureTrayIcon(); } catch { }
            };
            _engineTimer.Start();

            // Power tab: live battery/AC readout plus the low-battery balloon. The policy is also
            // re-evaluated here, so unplugging the mouse dims/turns off the lighting on its own.
            _pwTimer = new System.Windows.Forms.Timer();
            _pwTimer.Interval = 5000;
            _pwTimer.Tick += delegate
            {
                try { RefreshPowerLive(); } catch { }
                try { ApplyPowerPolicy(false); } catch { }
                try { CheckLowBatteryBalloon(); } catch { }
            };
            _pwTimer.Start();

            // Lighting dominance: cheap poll of the live LEDs so another RGB program cannot keep
            // Rz3's colour off for more than a tick or two. The battery colour rides on the same
            // timer: after the mouse wakes from sleep the firmware restores the profile's colour,
            // and a 2 s cadence gets the battery colour back before the user notices.
            _rgbTimer = new System.Windows.Forms.Timer();
            _rgbTimer.Interval = 2000;
            _rgbTimer.Tick += delegate
            {
                try { RgbOverrideTick(); } catch { }
                try { BatteryColourTick(); } catch { }
                try { KeepLightingAliveTick(); } catch { }
            };
            _rgbTimer.Start();
        }


        System.Windows.Forms.Timer _engineTimer;

        // ---------------- profiles ----------------
        TabPage BuildProfilesPage()
        {
            TabPage p = new TabPage("Profiles");
            p.Name = "tab.profiles";
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, Padding = new Padding(12), Height = 190 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            t.Controls.Add(new Label { Text = "Onboard profile", Dock = DockStyle.Fill }, 0, 0);
            t.Controls.Add(new Label { Text = "Name", Dock = DockStyle.Fill }, 1, 0);

            _profiles = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Tag = "The mouse's onboard profiles. Selecting one makes every per-profile tab (Buttons, Profile settings, Lighting) edit that profile." };
            _profiles.SelectedIndexChanged += delegate { SelectProfile(); };
            t.Controls.Add(_profiles, 0, 1);

            _nameBox = new TextBox { Dock = DockStyle.Fill, Tag = "The selected profile's name. Rename writes it to the device; names only stick on profiles Razer Synapse created - others are kept locally, shown with '(local)'." };
            t.Controls.Add(_nameBox, 1, 1);
            Button rename = new Button { Text = "Rename", Dock = DockStyle.Fill, Tag = "Rename the selected profile. Names only stick on profiles Razer Synapse created; the others are kept locally and shown with '(local)'." };
            rename.Click += delegate { RenameProfile(); };
            t.Controls.Add(rename, 2, 1);

            FlowLayoutPanel row1 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            // 1.8.1: the "Activate" button is gone - selecting a profile in the list above
            // activates it on the mouse (SelectProfile -> ActivateSelected). One less button
            // to discover, and the list always tells the truth about what the mouse runs.
            row1.Controls.Add(MkButton("New", "Create a new onboard profile (the mouse holds at most 5). The last profile cannot be deleted.", delegate { NewProfile(); }));
            row1.Controls.Add(MkButton("Clone", "Copy the selected profile - its mappings (both layers), DPI, polling rate and name ('X copy') - into a new profile.", delegate { CloneProfile(); }));
            row1.Controls.Add(MkButton("Delete", "Delete the selected profile. The device refuses to delete the last one.", delegate { DeleteProfile(); }));
            row1.Controls.Add(MkButton("Refresh", "Re-read the profile list and their names from the mouse.", delegate { LoadProfiles(); }));
            t.Controls.Add(row1, 0, 2);
            t.SetColumnSpan(row1, 3);

            FlowLayoutPanel row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            row2.Controls.Add(MkButton("Save profile to file", "Export the selected profile - name, DPI, polling and both mapping layers - to a .rz3p file as a backup or to share it.", delegate { SaveProfileFile(); }));
            row2.Controls.Add(MkButton("Load profile from file", "Import a .rz3p file (name, DPI, polling, mappings) onto the selected profile, overwriting its mappings.", delegate { LoadProfileFile(); }));
            row2.Controls.Add(MkButton("Reset to Razer defaults", "Restore the factory mapping table of the selected profile (all buttons back to their Razer defaults).", delegate { ResetDefaults(); }));
            t.Controls.Add(row2, 0, 3);
            t.SetColumnSpan(row2, 3);

            Label hint = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                Text = "Mappings, DPI, polling and debounce belong to the selected profile (green banners). " +
                       "Host actions, scroll feel and power are device-wide or PC-wide (orange banners); inside " +
                       "Lighting, the 'Battery colours' sub-tab is a master setting for every profile. The device " +
                       "refuses to delete the last profile; names only stick on profiles Razer Synapse created."
            };
            t.Controls.Add(hint, 0, 4);
            t.SetColumnSpan(hint, 3);

            p.Controls.Add(t);

            _currentLbl = new Label
            {
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(12, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                BackColor = Color.FromArgb(226, 240, 226),
                Text = "Current profile: -"
            };
            p.Controls.Add(_currentLbl);
            return p;
        }

        // Every app button is created through these factories: the hint argument is stored in
        // Tag (HookHovers wires it into the footer hint bar) and the width is measured from the
        // text, so buttons in a row have comfortable, consistent padding instead of a grid of
        // fixed 150 px boxes that clip long labels and leave short ones drowning in space.
        static readonly Font ButtonFont = new Font("Segoe UI", 9f);

        static Button MkButton(string text, string hint, EventHandler onClick)
        {
            Button b = new Button { Text = text, Height = 24, Margin = new Padding(0, 0, 8, 0), Tag = hint };
            b.Click += onClick;
            Size s = TextRenderer.MeasureText(text, ButtonFont);
            b.Width = Math.Max(64, s.Width + 26);
            return b;
        }

        // The primary action of a tab (Write mappings, Apply settings, Save actions, Save all):
        // Razer-green fill with bold white text, so it never gets lost among the secondary
        // buttons. Same Tag-hint contract; StyleAction skips it (its BackColor is not the
        // default control colour) and keeps this palette.
        static Button MkPrimary(string text, string hint, EventHandler onClick)
        {
            Button b = new Button { Text = text, Height = 26, Margin = new Padding(0, 0, 10, 0), Tag = hint };
            StylePrimary(b);
            b.Click += onClick;
            Size s = TextRenderer.MeasureText(text, ButtonFont);
            b.Width = Math.Max(90, s.Width + 30);
            return b;
        }

        static void StylePrimary(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(35, 100, 35);
            b.BackColor = Color.FromArgb(46, 125, 50);
            b.ForeColor = Color.White;
            b.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(61, 156, 66);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(38, 105, 42);
        }

        // ---------------- footer hover help (1.8.0) ----------------
        // The footer's top line is a hint bar. By default it describes the selected tab; while
        // the cursor rests on a wired control (a button, a checkbox) the bar shows that
        // control's explanation and the control itself highlights. This is the "which button
        // does what" guide: the user no longer has to click to find out.
        void ShowHint(string text)
        {
            if (_hintBar != null) _hintBar.Text = text;
        }

        // The default hint-bar text: one sentence per tab. Keyed by the page's stable Name
        // (tab.profiles, tab.buttons, ...) so renaming a tab's visible title cannot silently
        // break its hint; an unnamed page falls through to "".
        string TabHint(TabPage page)
        {
            if (page == null) return "";
            switch (page.Name)
            {
                case "tab.profiles":
                    return "Profiles - the mouse keeps mappings, DPI and lighting per onboard profile. Pick one here: it becomes the mouse's active profile immediately. Then work in the other tabs.";
                case "tab.buttons":
                    return "Buttons - map every mouse button per profile and layer. 'Write mappings to device' (footer) pushes the changes into the firmware.";
                case "tab.host":
                    return "Host actions - what the firmware cannot do (sequences, programs, text, turbo) runs here while Rz3 runs; the button sends a spare key (F13..F24).";
                case "tab.profile-settings":
                    return "Profile settings - DPI, clutch DPI, polling rate and debounce of the selected profile. They are stored inside the mouse, no activation needed.";
                case "tab.lighting":
                    return "Lighting - one colour record per profile. The 'Battery colours' sub-tab adds the master charge-driven LED ramp.";
                case "tab.scroll":
                    return "Scroll feel - global scroll behaviour: reel mode, smart reel sensitivity and virtual acceleration.";
                case "tab.power":
                    return "Power & battery - live battery level, sleep timeout, low-battery warning, on-battery lighting behaviour and tray options.";
                case "tab.raw":
                    return "Raw command - the lab page: send raw HID feature requests (class/cmd/args) and read the reply. It is how every protocol fact in docs/PROTOCOL.md was found; daily use never needs it.";
            }
            return "";
        }

        // Wires every control that carries an explanation in its Tag: hover shows the
        // explanation in the footer bar and highlights the control. Runs once from the
        // constructor, after all pages exist.
        void HookHovers(Control root)
        {
            foreach (Control c in root.Controls)
            {
                Button b = c as Button;
                if (b != null) StyleAction(b);
                string hint = c.Tag as string;
                if (hint != null && hint.Length > 0) WireHover(c, hint);
                if (c.HasChildren) HookHovers(c);
            }
        }

        void WireHover(Control c, string hint)
        {
            c.MouseEnter += delegate { _hintHovered = true; ShowHint(hint); };
            c.MouseLeave += delegate
            {
                _hintHovered = false;
                // Cursor gone: show the focused wired control's hint (the keyboard guide wins)
                // or fall back to the selected tab's description.
                ShowHint(c.ContainsFocus ? hint : HintOf(_focusWired));
            };
            // Keyboard users get the same guide: tabbing onto a control explains it.
            c.GotFocus += delegate { _focusWired = c; ShowHint(hint); };
            c.LostFocus += delegate
            {
                if (_focusWired == c) _focusWired = null;
                // While a wired control is hovered its hint is already on the bar; only the
                // un-hovered case restores the tab description.
                if (!_hintHovered) ShowHint(_hintBase);
            };
            CheckBox cb = c as CheckBox;
            // Only light-background checkboxes get the hover tint; the footer's dark checkbox
            // would turn unreadable with a light tint under light text.
            if (cb != null && cb.BackColor == SystemColors.Control)
            {
                Color baseColor = cb.BackColor;
                c.MouseEnter += delegate { cb.BackColor = Color.FromArgb(231, 244, 232); };
                c.MouseLeave += delegate { cb.BackColor = baseColor; };
            }
        }

        // The hint a control carries (its Tag), or the tab description when it has none.
        string HintOf(Control c)
        {
            string h = c != null ? c.Tag as string : null;
            return h != null && h.Length > 0 ? h : _hintBase;
        }

        // Flat buttons with a green hover tint: the highlight the user asked for. The system
        // theme's own hover is subtle; this one is unmistakable and matches the Razer accent.
        // Colour-swatch buttons (the lighting "Colour..." button, the five battery state
        // buttons) keep their own BackColor as the swatch, so they are skipped here - a green
        // hover fill would hide which colour is currently picked.
        static void StyleAction(Button b)
        {
            if (b.BackColor != SystemColors.Control) return;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(190, 190, 190);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(231, 244, 232);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(210, 235, 213);
        }

        // Dark palette for the two footer buttons (they sit on the dark strip).
        void StyleFooterButton(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(84, 84, 86);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(62, 82, 62);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(50, 68, 50);
            b.BackColor = Color.FromArgb(51, 51, 54);
            b.ForeColor = Color.White;
        }

        // ---------------- mappings ----------------
        TabPage BuildButtonsPage()
        {
            TabPage p = new TabPage("Buttons");
            p.Name = "tab.buttons";
            _btnBanner = Banner("Stored inside profile", true);
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, Padding = new Padding(8), AutoScroll = true };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            for (int i = 0; i < MapTable.InputKeys.Length; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            Font bold = new Font("Segoe UI", 9f, FontStyle.Bold);
            Label h0 = Head("Input", bold); t.Controls.Add(h0, 0, 0);
            Label h1 = Head("Output type", bold); t.Controls.Add(h1, 1, 0);
            Label h2 = Head("Value", bold); t.Controls.Add(h2, 2, 0);
            Label h3 = Head("Hypershift row", bold); t.Controls.Add(h3, 3, 0);
            Label h4 = Head("Modifiers", bold); t.Controls.Add(h4, 4, 0);
            Label h5 = Head("Windows shortcut / host slot", bold); t.Controls.Add(h5, 5, 0);

            for (int i = 0; i < MapTable.InputKeys.Length; i++)
            {
                int idx = i;
                t.Controls.Add(new Label { Text = MapTable.InputNames[i], TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, i + 1);

                ComboBox cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Tag = "What this button outputs: a keyboard key, mouse button, DPI action, profile switch, media key, lighting toggle or side-scroll. The Value column picks the concrete key." };
                cb.Items.AddRange(OutTypes.Names);
                cb.SelectedIndex = 0;
                _typeBox[i] = cb;
                t.Controls.Add(cb, 1, i + 1);

                ComboBox pb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Tag = "The concrete value for this row's output type - the pick list follows the type you chose (keys, mouse actions, media, DPI actions, ...)." };
                _paramBox[i] = pb;
                t.Controls.Add(pb, 2, i + 1);

                CheckBox hs = new CheckBox { Dock = DockStyle.Fill, Tag = "Hypershift row marker: this record belongs to the Hypershift layer (hold-shift). Tick it to redefine what the button does while Hypershift is held." };
                _hsBox[i] = hs;
                t.Controls.Add(hs, 3, i + 1);

                FlowLayoutPanel mods = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
                _modBox[i] = new CheckBox[Modifiers.Bits.Length];
                string[] modNames = new string[] { "Ctrl", "Shift", "Alt", "Win" };
                for (int m = 0; m < Modifiers.Bits.Length; m++)
                {
                    CheckBox mc = new CheckBox { Text = Modifiers.Labels[m], Width = 34, Height = 22, Margin = new Padding(0, 1, 2, 0), AutoSize = false, Tag = "Hold " + modNames[m] + " while this button sends its key (the Value column picks the key). Tick every modifier the combination needs." };
                    mc.CheckedChanged += delegate { if (!_loading) _dirty[idx] = true; };
                    _modBox[i][m] = mc;
                    mods.Controls.Add(mc);
                }
                t.Controls.Add(mods, 4, i + 1);

                ComboBox sc = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Tag = "One-click presets: a Windows shortcut (Win+D, Alt+Tab, ...) or a host-action trigger (F13..F24) fills the row's columns above. '(none)' leaves them manual." };
                sc.Items.Add("(none)");
                sc.Items.AddRange(WinShortcuts.Names);
                for (int hslot = 0; hslot < HostTrigger.Count; hslot++)
                    sc.Items.Add("Host action " + (hslot + 1) + " (" + HostTrigger.Name(hslot) + ")");
                sc.SelectedIndex = 0;
                _shortcutBox[i] = sc;
                sc.SelectedIndexChanged += delegate
                {
                    if (_loading) return;
                    int si2 = sc.SelectedIndex - 1;
                    if (si2 < 0) return;
                    if (si2 >= WinShortcuts.Names.Length)
                    {
                        // Host action trigger: the firmware writes the spare key, Rz3's engine
                        // runs the action defined for this profile in the "Host actions" tab.
                        int slot = si2 - WinShortcuts.Names.Length;
                        if (slot < 0 || slot >= HostTrigger.Count) return;
                        _loading = true;
                        _typeBox[idx].SelectedIndex = Array.IndexOf(OutTypes.Values, OutTypes.Keyboard);
                        FillParams(idx);
                        for (int b = 0; b < Modifiers.Bits.Length; b++) _modBox[idx][b].Checked = false;
                        _loading = false;
                        FillParams(idx);
                        SelectParam(idx, "f" + (13 + slot));
                        _dirty[idx] = true;
                        return;
                    }
                    _loading = true;
                    _typeBox[idx].SelectedIndex = Array.IndexOf(OutTypes.Values, OutTypes.Keyboard);
                    FillParams(idx);
                    for (int b = 0; b < Modifiers.Bits.Length; b++)
                        _modBox[idx][b].Checked = (WinShortcuts.Mods[si2] & Modifiers.Bits[b]) != 0;
                    _loading = false;
                    FillParams(idx);
                    SelectParam(idx, UsageToName(WinShortcuts.Usages[si2]));
                    _dirty[idx] = true;
                };
                t.Controls.Add(sc, 5, i + 1);

                FillParams(i);
                cb.SelectedIndexChanged += delegate { if (_loading) return; FillParams(idx); _dirty[idx] = true; };
                pb.SelectedIndexChanged += delegate { if (!_loading) _dirty[idx] = true; };
            }

            _hsMode = new CheckBox { Text = "Edit Hypershift layer (the checkbox in the row marks the record as Hypershift)", Dock = DockStyle.Top, Height = 24, Tag = "Switches the whole table between the normal layer and the Hypershift layer (hold-shift). The tick box in each row marks which layer a record belongs to." };
            _hsMode.CheckedChanged += delegate { _mode = (byte)(_hsMode.Checked ? 1 : 0); LoadMappings(); RefreshClutchField(); };
            // The Buttons tab's own primary action lives HERE now (1.8.1), not in the footer:
            // "Write mappings to device" belongs to the mapping table, and the "only rows I
            // changed" filter is a view option of this table. Both sit in one action row,
            // above the table, next to the Hypershift toggle.
            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false, Padding = new Padding(12, 6, 0, 0), BackColor = SystemColors.Control };
            Button writeMap = MkPrimary("Write mappings to device",
                "Writes every changed mapping row of the selected profile into the mouse firmware. Mappings live in the profile, so they survive unplugging.",
                delegate { ApplyMap(); });
            _onlyDirty = new CheckBox { Text = "Only rows I changed", Width = 170, Checked = true, Margin = new Padding(6, 4, 0, 0), Tag = "Buttons table filter: ticked shows only the rows you edited; unticked shows the whole mapping table." };
            actions.Controls.Add(writeMap);
            actions.Controls.Add(_onlyDirty);
            p.Controls.Add(t);
            p.Controls.Add(actions);
            p.Controls.Add(_hsMode);
            p.Controls.Add(_btnBanner);
            return p;
        }

        // ---------------- mouse ----------------

        TabPage BuildProfileSettingsPage()
        {
            TabPage p = new TabPage("Profile settings");
            p.Name = "tab.profile-settings";
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            for (int i = 0; i < 12; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _dpi = new NumericUpDown { Minimum = 100, Maximum = 35000, Value = 1000, Increment = 100, Width = 120, Tag = "The DPI the mouse sensor actually uses for the selected profile (100-35000). 'Apply profile settings' writes it and reads it back." };
            _clutchDpi = new NumericUpDown { Minimum = 100, Maximum = 35000, Value = 400, Increment = 50, Width = 120, Tag = "The DPI the clutch button drops to while pinched. It is the clutch button's own mapping record in this profile and layer; Apply writes it and reads it back." };
            // The clutch value only exists inside the clutch button's mapping record. Editing the
            // number used to change nothing on the device unless the row was also marked dirty
            // on the Buttons tab, so the field silently reverted on the next read. Editing it is
            // a mapping change, so say so and let the normal write path carry it.
            _clutchDpi.ValueChanged += delegate
            {
                if (_loading) return;
                int ci = ClutchIndex;
                if (ci >= 0) _dirty[ci] = true;
            };
            // Polling rates are the firmware's own enum (100..1000) plus the high-speed family
            // (2000..8000) when this unit answers the HyperPolling command. Filled on connect.
            _poll = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Tag = "Polling rate: how many reports per second the mouse sends. The list is filled on connect (100-1000, plus 2000-8000 when this unit answers HyperPolling)." };
            _poll.Items.AddRange(new object[] { "1000", "500", "333", "250", "200", "125", "100" });
            _poll.SelectedIndex = 0;
            _debounce = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 4, Width = 80, Tag = "Debounce (ms): how long a click must settle before it counts. This firmware revision answers 0x05 (unsupported), so the value is informational." };

            _dpiLabel = new Label { Text = "DPI", Dock = DockStyle.Fill };
            AddRow(t, 0, "", _dpi);
            t.Controls.Remove(t.GetControlFromPosition(0, 0));
            t.Controls.Add(_dpiLabel, 0, 0);
            _clutchState = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = SystemColors.GrayText,
                AutoEllipsis = true
            };
            AddRow(t, 1, "Clutch DPI", _clutchDpi);
            AddRow(t, 2, "", _clutchState);
            AddRow(t, 3, "Polling rate (Hz)", _poll);
            AddRow(t, 4, "Debounce (ms, rejected by this firmware)", _debounce);

            Label note = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                Text = "Read from and written to the selected profile only. The mouse keeps DPI and polling " +
                       "per profile, so no activation is needed; the active profile is not touched. " +
                       "Clutch DPI is the clutch button's own assignment in the same profile and layer; " +
                       "Apply writes that record and reads it back."
            };
            t.Controls.Add(note, 1, 5);

            Button b = MkPrimary("Apply profile settings", "Write DPI, clutch DPI, polling rate and debounce into the selected profile. Each value is read back after writing, so the dialog reports what the mouse really kept.", delegate { ApplyProfileSettings(); });
            t.Controls.Add(new Label { Text = "" }, 0, 6);
            t.Controls.Add(b, 1, 6);

            Button cyc = new Button { Text = "Assign bottom profile button: next profile (every profile)", Width = 340, Height = 26, Tag = "Write NEXT PROFILE into the bottom button of every profile, both layers: pressing it always advances and the chain wraps around the whole set." };
            cyc.Click += delegate { AssignProfileCycle(); };
            t.Controls.Add(new Label { Text = "" }, 0, 7);
            t.Controls.Add(cyc, 1, 7);

            Label cycNote = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                Text = "Writes NEXT PROFILE into the bottom button of every profile, both layers: " +
                       "each profile's button calls the next one, so pressing it always advances and " +
                       "the chain wraps around the whole set."
            };
            t.Controls.Add(cycNote, 1, 8);

            // Polling is the one setting where "the device said OK" means nothing: the firmware
            // echoes back any id. Measuring reports per second is the only honest check, so the
            // measurement lives right next to the control.
            _pollIdLbl = new Label { Dock = DockStyle.Fill, Text = "", AutoEllipsis = true };
            AddRow(t, 9, "Stored as", _pollIdLbl);

            FlowLayoutPanel mrow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            Button m1 = MkButton("Measure current rate", "Counts real HID reports for ~2.5 s while you move the mouse - the truth about the selected polling rate, because the firmware echoes back any id it is given. The result also keeps the 'Stored as' line honest.", delegate { MeasureCurrentRate(); });
            m1.Width = 155;
            Button m2 = MkButton("Calibrate all ids", "One-time per firmware unit: walks every polling id (~30 s) and records what this mouse really does at each, so the combo and 'Stored as' tell the truth for every setting. Keep the mouse moving; the original setting is restored at the end.", delegate { CalibrateRates(); });
            m2.Width = 130;
            mrow.Controls.Add(m1);
            mrow.Controls.Add(m2);
            t.Controls.Add(new Label { Text = "Real reports/s", Dock = DockStyle.Fill }, 0, 10);
            t.Controls.Add(mrow, 1, 10);

            Label rateNote = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                Text = "Measurement counts real HID reports through Raw Input, so keep moving the mouse " +
                       "while it runs. A still mouse reports 0/s at every rate."
            };
            t.Controls.Add(rateNote, 1, 11);

            p.Controls.Add(t);
            _profBanner = Banner("Stored inside profile", true);
            p.Controls.Add(_profBanner);
            return p;
        }

        // 1.8.0: this page used to be "Device (global)" with two sub-tabs (Scroll feel, Power).
        // The Power sub-tab duplicated the standalone Power tab - including re-assigning the tray
        // checkboxes the Power tab also creates - so the sub-tabs are gone: Scroll feel is its own
        // tab and everything power/battery/tray lives in "Power & battery".
        TabPage BuildDevicePage()
        {
            TabPage p = new TabPage("Scroll feel");
            p.Name = "tab.scroll";
            TableLayoutPanel st = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            st.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            st.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 10; i++) st.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));

            _scrollMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Tag = "Tactile = stepped, Free spin = endless, Micro tactile = fine steps. A button bound to the mode switch makes the firmware ignore Smart reel." };
            _scrollMode.Items.AddRange(new object[] { "Tactile", "Free spin", "Micro tactile" });
            _scrollMode.SelectedIndexChanged += delegate { UpdateScrollUi(); };
            _smartReelOn = new CheckBox { Text = "Smart reel", Width = 160, Tag = "Smart reel: the wheel switches to free spin when you spin it fast, and back to tactile steps when you stop. Greyed out while the mode is Free spin." };
            _smartReelOn.CheckedChanged += delegate { UpdateScrollUi(); };
            _smartReel = new TrackBar { Minimum = 0, Maximum = 4, Value = 2, Width = 260, TickFrequency = 1, Tag = "How fast a spin counts as 'fast' for the automatic free-spin switch (0 = switches very early, 4 = only very fast spins)." };
            _scrollAccel = new CheckBox { Text = "Virtual scroll acceleration", Width = 260, Tag = "Scroll faster the harder you spin the wheel (virtual acceleration). Off = one notch always scrolls the same amount." };
            _accelLevel = new TrackBar { Minimum = 0, Maximum = 4, Value = 2, Width = 260, TickFrequency = 1, Tag = "How strongly virtual acceleration reacts to a fast spin (0-4)." };

            AddRow(st, 0, "Scroll mode", _scrollMode);
            AddRow(st, 1, "", _smartReelOn);
            AddRow(st, 2, "Smart reel sensitivity (0-4)", _smartReel);
            AddRow(st, 3, "", _scrollAccel);
            AddRow(st, 4, "Acceleration strength (0-4)", _accelLevel);

            _scrollHint = new Label { Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, Text = "" };
            st.Controls.Add(_scrollHint, 1, 5);
            st.SetColumnSpan(_scrollHint, 2);

            _clearToggle = new Button { Text = "Clear scroll-mode switch", Width = 340, Height = 24, Visible = false, Tag = "Remove the button bindings that switch the scroll mode, so Smart reel is honoured again (the tab warns when a binding ignores it)." };
            _clearToggle.Click += delegate { ClearModeToggle(); };
            st.Controls.Add(_clearToggle, 1, 6);

            Button bs = MkPrimary("Apply scroll settings", "Write the scroll mode, smart reel sensitivity and acceleration into the mouse, then read them back and report what it kept.", delegate { ApplyScroll(); });
            st.Controls.Add(new Label { Text = "" }, 0, 7);
            st.Controls.Add(bs, 1, 7);
            p.Controls.Add(st);
            // The banner is added AFTER the Fill content: WinForms docks children in reverse
            // order, so the last-added Top banner claims the strip first and the Fill table
            // takes what is left. Added first (the old order), the banner covered the table's
            // first rows - the "header covers buttons" report.
            p.Controls.Add(Banner("Global - stored on the device, shared by every profile", false));
            UpdateScrollUi();
            return p;
        }

        // Lighting belongs to the selected profile: the firmware keeps one record per onboard
        // profile and switching profiles switches the colours (measured 01.12.2026).
        TabPage BuildLightingPage()
        {
            TabPage lp = new TabPage("Lighting");
            lp.Name = "tab.lighting";
            // Two pages instead of one long one: the per-profile colour and the battery ramp are
            // different jobs and used to be stacked into a single crowded table.
            TabControl sub = new TabControl { Dock = DockStyle.Fill };
            sub.TabPages.Add(BuildProfileColourPage());
            sub.TabPages.Add(BuildBatteryColourPage());
            _lightTabs = sub;
            lp.Controls.Add(sub);
            _rgbBanner = Banner("Stored inside profile", true);
            lp.Controls.Add(_rgbBanner);
            // The banner sits above BOTH sub-tabs, so it must not lie about the one the user is
            // on: Profile colour is per profile (green), Battery colours is a master setting
            // for every profile (orange). Switch the banner with the sub-tab selection.
            sub.SelectedIndexChanged += delegate { UpdateLightingBannerText(); };
            FillPresetCombo();
            return lp;
        }

        // One voice for every per-profile header (1.8.1): name the edited profile in the
        // Buttons / Profile settings / Lighting banners AND the footer badge, all at once.
        // Called from the constructor (initial paint), SelectProfile and after LoadProfiles.
        void UpdateProfileHeaders()
        {
            string tag = "Profile " + _profile + " - " + DisplayName(_profile);
            string txt = "Editing " + tag + "  -  changes follow this profile";
            if (_btnBanner != null) _btnBanner.Text = txt;
            if (_profBanner != null) _profBanner.Text = txt;
            UpdateLightingBannerText();
            if (_profBadge != null) _profBadge.Text = "\u25CF Editing: " + tag;
        }

        void UpdateLightingBannerText()
        {
            if (_rgbBanner == null || _lightTabs == null) return;
            bool battery = _lightTabs.SelectedIndex == 1;
            _rgbBanner.BackColor = battery ? Color.FromArgb(252, 241, 220) : Color.FromArgb(226, 240, 226);
            _rgbBanner.Text = battery
                ? "Master - the battery colour ramp applies to every profile"
                : "Editing Profile " + _profile + " - " + DisplayName(_profile) + "  -  changes follow this profile";
        }

        TabPage BuildProfileColourPage()
        {
            TabPage lp = new TabPage("Profile colour");
            TableLayoutPanel lt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            lt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            lt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 13; i++) lt.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));

            _rgbEditing = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Text = "profile -"
            };
            _zone = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Tag = "Which LEDs the effect applies to: all zones, or one of the three. Battery-owned LEDs are locked and point at the Battery colours sub-tab." };
            _zone.Items.AddRange(new object[] { "All zones", "Scroll wheel", "Logo", "Base light (underglow)" });
            _zone.SelectedIndex = 0;
            _zone.SelectedIndexChanged += delegate { if (!_rgbLoading) { RefreshLightingTab(); UpdateZoneOwnershipUi(); } };
            _effect = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Tag = "The lighting effect for this profile: static, breathing, spectrum cycle, wave, reactive glow on click, or a custom frame." };
            _effect.Items.AddRange(new object[] {
                "Off", "Static colour", "Breathing (colour)", "Breathing (random)",
                "Spectrum", "Wave", "Reactive (glow on click)", "Custom frame (single colour)" });
            _effect.SelectedIndex = 1;
            _dir = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Tag = "Wave direction: which way the wave travels across the LEDs (only meaningful for the Wave effect)." };
            _dir.Items.AddRange(new object[] { "Left", "Right", "Down" });
            _dir.SelectedIndex = 0;
            _effRate = new NumericUpDown { Minimum = 1, Maximum = 255, Value = 40, Width = 80, Tag = "Effect speed (1-255): how fast breathing / wave / reactive animate." };
            _bright = new TrackBar { Minimum = 0, Maximum = 100, Value = 60, Width = 300, TickFrequency = 10, Tag = "Overall LED brightness (0-100) for this profile. While the mouse runs on battery it is clamped to the firmware's 'max brightness on battery'." };
            _colorBtn = new Button { Text = "Colour...", Width = 120, Tag = "Pick the colour the static / breathing / reactive effects use. The button itself shows the current colour." };
            _colorBtn.BackColor = _effectColor;   // swatch from the start: StyleAction then skips it
            _colorBtn.Click += delegate
            {
                ColorDialog d = new ColorDialog();
                if (d.ShowDialog() == DialogResult.OK) SetColour(d.Color.R, d.Color.G, d.Color.B);
            };
            _effect.SelectedIndexChanged += delegate { if (!_rgbLoading) _rgbDirty = true; };
            _dir.SelectedIndexChanged += delegate { if (!_rgbLoading) _rgbDirty = true; };
            _effRate.ValueChanged += delegate { if (!_rgbLoading) _rgbDirty = true; };
            _bright.ValueChanged += delegate { if (!_rgbLoading) _rgbDirty = true; };
            _rgbStatus = new Label { Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, AutoEllipsis = true };

            AddRow(lt, 0, "Editing", _rgbEditing);
            AddRow(lt, 1, "Zone", _zone);
            AddRow(lt, 2, "Effect", _effect);
            AddRow(lt, 3, "Wave direction", _dir);
            AddRow(lt, 4, "Rate / speed", _effRate);
            AddRow(lt, 5, "Brightness", _bright);
            AddRow(lt, 6, "Colour", _colorBtn);

            FlowLayoutPanel prow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            _rgbPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 185, Tag = "A saved colour/effect preset (stored in rz3_rgb.json). Select one and press 'Apply preset' to put it on this profile." };
            Button pa = MkButton("Apply preset", "Apply the selected preset's colour and effect to this profile (the lighting record of the selected profile).", delegate { ApplyPreset(); });
            pa.Width = 105;
            _rgbPresetName = new TextBox { Width = 125, Margin = new Padding(8, 3, 3, 0), Tag = "The name 'Save colour as preset' stores the current controls under." };
            Button ps = MkButton("Save colour as preset", "Store the current controls as a named preset in rz3_rgb.json, so you can reuse the colour later.", delegate { SavePresetFromUi(); });
            ps.Width = 145;
            prow.Controls.Add(_rgbPreset);
            prow.Controls.Add(pa);
            prow.Controls.Add(_rgbPresetName);
            prow.Controls.Add(ps);
            lt.Controls.Add(new Label { Text = "Presets", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 7);
            lt.Controls.Add(prow, 1, 7);

            _rgbOverride = new CheckBox
            {
                Dock = DockStyle.Fill,
                Checked = _rgbOverrideSaved,
                Tag = "Dominant mode: Rz3 re-applies this profile's lighting every 2 s so other RGB software cannot change it. Press Apply once to record the lighting you want kept.",
                Text = "Keep this lighting - re-apply when another RGB program changes it"
            };
            _rgbOverride.CheckedChanged += delegate
            {
                if (_rgbLoading) return;
                SaveRgbConfig();
                UpdateWorkerLightingPoll();
                _rgbStatus.Text = _rgbOverride.Checked
                    ? "Dominant: the profile's applied lighting is re-asserted every 2 s (press Apply once to record it)."
                    : "Dominant mode off - other RGB software may change the lighting freely.";
            };
            lt.Controls.Add(new Label { Text = "Dominant", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 8);
            lt.Controls.Add(_rgbOverride, 1, 8);

            _rgbLive = new CheckBox
            {
                Dock = DockStyle.Fill,
                Tag = "Live preview: the LEDs show the effect immediately, but nothing is stored in the profile until you press Apply lighting.",
                Text = "Live preview only - show the LEDs without storing it in the profile"
            };
            lt.Controls.Add(new Label { Text = "Preview", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 9);
            lt.Controls.Add(_rgbLive, 1, 9);

            Button bl = MkPrimary("Apply lighting", "Write this profile's lighting record (zone, effect, rate, brightness, colour) into the firmware. Battery-owned LEDs are skipped.", delegate { ApplyLighting(); });
            lt.Controls.Add(new Label { Text = "" }, 0, 10);
            lt.Controls.Add(bl, 1, 10);

            lt.Controls.Add(new Label { Text = "Status", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 11);
            lt.Controls.Add(_rgbStatus, 1, 11);

            Label ln = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(520, 0),   // wrap inside the cell
                Margin = new Padding(0, 5, 10, 0),
                ForeColor = SystemColors.GrayText,
                Text = "One lighting record per profile; presets and Dominant mode live in rz3_rgb.json."
            };
            _zoneBattNote = ln;
            // 1.8.2: the "Open Battery colours" shortcut button is gone - it only jumped to the
            // sibling sub-tab, and the note under the locked controls already says where to go.
            lt.Controls.Add(ln, 1, 12);

            lp.Controls.Add(lt);
            return lp;
        }

        // Battery colours: a colour ramp driven by the mouse's own charge state. Writes the live
        // layer only, and only for the zones ticked here, so the rest of the profile keeps its
        // stored colour.
        TabPage BuildBatteryColourPage()
        {
            TabPage bp = new TabPage("Battery colours");
            TableLayoutPanel bt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            bt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            bt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 9; i++) bt.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            bt.RowStyles[2].Height = 58;
            bt.RowStyles[7].Height = 46;

            _rgbBattOn = new CheckBox
            {
                Dock = DockStyle.Fill,
                Checked = _rgbBattSaved,
                Tag = "Master switch for the battery-colour ramp: the ticked LEDs follow the battery state in every profile.",
                Text = "Enable battery colours"
            };
            _rgbBattOn.CheckedChanged += delegate
            {
                if (_rgbLoading) return;
                SaveRgbConfig();
                UpdateWorkerLightingPoll();
                UpdateBatteryControls();
                UpdateZoneOwnershipUi();
                if (_rgbBattOn.Checked) BatteryColourTick(true);
                else RestoreStoredLighting();
            };
            AddRow(bt, 0, "Battery colours", _rgbBattOn);

            AdoptBattZoneCheckboxes();
            FlowLayoutPanel zrow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            zrow.Controls.Add(_battZoneWheel);
            zrow.Controls.Add(_battZoneLogo);
            zrow.Controls.Add(_battZoneBase);
            bt.Controls.Add(new Label { Text = "Which LEDs", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
            bt.Controls.Add(zrow, 1, 1);

            FlowLayoutPanel brow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
            _battBtnCharge = BattColourButton("Charging", "charge", brow);
            _battBtnFull = BattColourButton("Full", "full", brow);
            _battBtnHigh = BattColourButton("High", "high", brow);
            _battBtnMid = BattColourButton("Medium", "mid", brow);
            _battBtnLow = BattColourButton("Low", "low", brow);
            bt.Controls.Add(new Label { Text = "State colours", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 2);
            bt.Controls.Add(brow, 1, 2);

            _battGrad = new CheckBox
            {
                Dock = DockStyle.Fill,
                Checked = _battGradient,
                Tag = "Blend the colour smoothly between battery steps (no jump at thresholds). Off = the LED snaps at each threshold.",
                Text = "Blend the colour smoothly between the steps (no jump at the thresholds)"
            };
            _battGrad.CheckedChanged += delegate
            {
                if (_rgbLoading) return;
                _battGradient = _battGrad.Checked;
                _battBand = BattBand.None;
                SaveRgbConfig();
                BatteryColourTick(true);
            };
            bt.Controls.Add(new Label { Text = "Gradient", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 3);
            bt.Controls.Add(_battGrad, 1, 3);

            FlowLayoutPanel nrow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
            nrow.Controls.Add(new Label { Text = "Brightness", TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _battBright = new NumericUpDown { Minimum = 0, Maximum = 100, Value = _battBrightness, Width = 60, Tag = "LED brightness (%) the battery ramp writes at (master setting, every profile)." };
            _battBright.ValueChanged += delegate
            {
                if (_rgbLoading) return;
                _battBrightness = (int)_battBright.Value;
                SaveRgbConfig();
                BatteryColourTick(true);      // a config change is a user action: never pace it
            };
            nrow.Controls.Add(_battBright);
            nrow.Controls.Add(new Label { Text = "   Medium from %", TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _battMidPct = new NumericUpDown { Minimum = 10, Maximum = 95, Value = _battMidThreshold, Width = 55, Tag = "Battery % from which the 'medium' (amber) band starts - between the low and high thresholds." };
            _battMidPct.ValueChanged += delegate
            {
                if (_rgbLoading) return;
                _battMidThreshold = (int)_battMidPct.Value;
                SaveRgbConfig();
                BatteryColourTick(true);      // a threshold change must show immediately
            };
            nrow.Controls.Add(_battMidPct);
            nrow.Controls.Add(new Label { Text = "   Low from %", TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _battLowPct = new NumericUpDown { Minimum = 1, Maximum = 80, Value = _battLowThreshold, Width = 55, Tag = "Battery % from which the 'low' (red) band starts." };
            _battLowPct.ValueChanged += delegate
            {
                if (_rgbLoading) return;
                _battLowThreshold = (int)_battLowPct.Value;
                SaveRgbConfig();
                BatteryColourTick(true);      // a threshold change must show immediately
            };
            nrow.Controls.Add(_battLowPct);
            nrow.Controls.Add(new Label { Text = "   Check every", TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _battCheckEvery = new NumericUpDown { Minimum = 2, Maximum = 300, Value = _battCheckSec, Width = 55, Tag = "How often (seconds) Rz3 inspects the live LEDs for drift and re-applies the battery decision. Lower = more responsive, more HID traffic." };
            _battCheckEvery.ValueChanged += delegate
            {
                if (_rgbLoading) return;
                _battCheckSec = (int)_battCheckEvery.Value;
                HandleBatteryInterval();
                SaveRgbConfig();
            };
            nrow.Controls.Add(_battCheckEvery);
            nrow.Controls.Add(new Label { Text = " s", TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            bt.Controls.Add(new Label { Text = "Brightness / steps", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 4);
            bt.Controls.Add(nrow, 1, 4);

            FlowLayoutPanel arow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            _battApply = MkPrimary("Apply now", "Re-run the battery colour decision and push it to the LEDs immediately, without waiting for the next check interval.", delegate { BatteryColourTick(true); });
            arow.Controls.Add(_battApply);
            bt.Controls.Add(new Label { Text = "", Dock = DockStyle.Fill }, 0, 5);
            bt.Controls.Add(arow, 1, 5);

            _battStatus = new Label { Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, AutoEllipsis = true };
            bt.Controls.Add(new Label { Text = "Status", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 6);
            bt.Controls.Add(_battStatus, 1, 6);

            _battNote = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                Text = "MASTER settings: they apply to every profile. Only the ticked LEDs change; for the rest the profile keeps its own colour.\n" +
                       "Charging/full need the cable or dock; through the dongle the level decides."
            };
            bt.Controls.Add(_battNote, 1, 7);
            bt.SetColumnSpan(_battNote, 1);

            bp.Controls.Add(bt);
            UpdateBatteryControls();
            return bp;
        }

        static Label Banner(string prefix, bool perProfile)
        {
            Label l = new Label
            {
                Dock = DockStyle.Top,
                Height = 26,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 0, 0),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                BackColor = perProfile ? Color.FromArgb(226, 240, 226) : Color.FromArgb(252, 241, 220)
            };
            l.Text = perProfile ? (prefix + "  -  changes follow the selected profile") : prefix;
            return l;
        }

        TabPage BuildRawPage()
        {
            TabPage p = new TabPage("Raw command");
            p.Name = "tab.raw";
            Panel top = new Panel { Dock = DockStyle.Top, Height = 40 };
            _rawCls = new ComboBox { Left = 10, Top = 8, Width = 90, DropDownStyle = ComboBoxStyle.DropDown, Tag = "HID feature class: 0x02 mappings, 0x04 DPI/polling, 0x05 profiles, 0x07 power, 0x0F lighting." };
            _rawCls.Items.AddRange(new object[] { "0x02", "0x05", "0x04", "0x07", "0x0F" });
            _rawCls.Text = "0x02";
            _rawCmd = new ComboBox { Left = 106, Top = 8, Width = 90, DropDownStyle = ComboBoxStyle.DropDown, Tag = "Command inside the class (e.g. 0x8E read a mapping page, 0x0C write one mapping row)." };
            _rawCmd.Items.AddRange(new object[] { "0x0C", "0x8E", "0x85", "0x80", "0x84" });
            _rawCmd.Text = "0x8E";
            _rawArgs = new TextBox { Left = 202, Top = 8, Width = 380, Text = "1 0 0", Tag = "Arguments as a space-separated byte list, e.g. '1 0 0'." };
            Button send = MkPrimary("Send", "Send the class / cmd / args above as a raw HID feature request and print the device's reply below - the lab page's one button.", delegate { SendRaw(); });
            send.Left = 590;
            send.Top = 7;
            send.Margin = new Padding(0);
            top.Controls.Add(_rawCls); top.Controls.Add(_rawCmd); top.Controls.Add(_rawArgs); top.Controls.Add(send);
            _rawOut = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f) };
            p.Controls.Add(_rawOut);
            p.Controls.Add(top);
            return p;
        }

        static void AddRow(TableLayoutPanel t, int row, string label, Control c)
        {
            t.Controls.Add(new Label { Text = label, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, row);
            t.Controls.Add(c, 1, row);
        }

        // Column heading that wraps instead of being clipped when the cell is narrow.
        static Label Head(string text, Font bold)
        {
            return new Label
            {
                Text = text,
                Font = bold,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        void FillParams(int i)
        {
            ComboBox pb = _paramBox[i];
            if (pb == null || _typeBox[i] == null) return;
            bool prevLoading = _loading;
            _loading = true;
            pb.Items.Clear();
            switch (OutTypes.Values[_typeBox[i].SelectedIndex])
            {
                case OutTypes.Keyboard: foreach (string k in Keys.Order) pb.Items.Add(k); break;
                case OutTypes.MouseButton: pb.Items.AddRange(MouseActions.Names); break;
                case OutTypes.Media: pb.Items.AddRange(Media.Names); break;
                case OutTypes.NavigateProfile: pb.Items.AddRange(ProfileActions.Names); break;
                case OutTypes.Sensitivity: pb.Items.AddRange(SensActions.Names); break;
                case OutTypes.SideScroll: pb.Items.AddRange(new object[] { "Scroll left", "Scroll right" }); break;
                case OutTypes.ScrollMode: pb.Items.Add("Tactile / free-spin"); break;
                case OutTypes.Lighting: pb.Items.AddRange(LightingActions.Names); break;
                case OutTypes.PowerKey: pb.Items.AddRange(PowerActions.Names); break;
                case OutTypes.RazerKey: pb.Items.AddRange(PowerActions.Names); break;
                case OutTypes.DoubleClick: pb.Items.Add("Double click"); break;
                case OutTypes.ModeButton: pb.Items.Add("Switch mode"); break;
                case OutTypes.MacroI:
                case OutTypes.MacroIV:
                    for (int m = 1; m <= 16; m++) pb.Items.Add("Macro " + m);
                    break;
                default: pb.Items.Add("-"); break;
            }
            if (pb.Items.Count > 0) pb.SelectedIndex = 0;
            _loading = prevLoading;
        }

        // ---------------- device ----------------
        // Transact with reconnect protection: null means the device stayed gone.
        byte[] Tx(byte cls, byte cmd, byte[] args, byte size)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (_dev == null && !TryReattach()) return null;
                    byte[] r = _dev.Transact(cls, cmd, args, size);
                    if (r != null) return r;
                }
                catch { }
                if (attempt == 0 && _dev == null) TryReattach();
                Thread.Sleep(150);
            }
            return null;
        }

        void Connect()
        {
            if (_lab) { ConnectRaw(); return; }
            // 1.4 normal mode: the worker owns the device. Reconnect = ask it to (re)connect;
            // the post-connect loads run from OnSnapshot once the connected snapshot arrives.
            if (_worker != null) { try { _worker.Post(new ConnectCommand()); } catch { } }
        }

        // The raw connection path, used by the lab switches (identical to the pre-1.4 behaviour).
        // In normal mode the worker's TryConnectCore does the same job on its own thread.
        void ConnectRaw()
        {
            try
            {
                if (_dev != null) { try { _dev.Close(); } catch { } _dev = null; }
                _dev = RzDevice.Find();
                if (_dev == null || !_dev.Open())
                {
                    MarkLost("Device not found / busy. Close Razer Synapse (it keeps the device open).");
                    return;
                }
                string fw = "";
                try { fw = _dev.Firmware(); } catch { }
                string sn = "";
                try { sn = _dev.SerialNumber() ?? ""; } catch { }
                // Footer info = a clean device-state line: link + identity, not the raw HID path
                // (the path stays reachable via --probe). The device's current state lives here on
                // purpose rather than in a separate tab.
                _connText = "Connected · " + Rz2.RzDevice.LinkName(_dev.LinkMode)
                    + (sn.Length > 0 ? (" · S/n " + sn) : "")
                    + (fw != null && fw.Length > 0 ? (" · firmware " + fw) : "");
                _status.Text = _connText;
                _reconTimer.Stop();
                RefreshBattery();
                try { int cap = _dev.MaxBrightnessOnBattery(); if (cap > 0 && cap <= 100) _capBatt = cap; } catch { }
                _battTimer.Start();
                _watchTimer.Start();
                LoadProfiles();
                LoadDeviceState();
                // Probe once per connection whether the firmware stores a power profile; the
                // control is hidden when it does not, so a restart can never look like a reset.
                try { _pwProfileSupported = _dev.PowerProfileSupported(); }
                catch { _pwProfileSupported = false; }
                LoadPowerTab();
                PushWantedDpi();
                // The mouse comes back from sleep showing its stored profile lighting again, so the
                // battery colour is put back right away on this LAB path (the test verifies the
                // wake-restore). Normal mode deliberately lets the battery tick's drift check do
                // this at its gated pace - see ApplyBatteryColourNow().
                _battApplied = "";
                try { ApplyBatteryColourNow(); } catch { }
            }
            catch (Exception ex) { MarkLost("Error: " + ex.Message); }
        }

        // Cable pulled / dongle gone: keep the UI alive and poll until the mouse is back.
        void MarkLostUi(string reason)
        {
            _lost = true;
            _connText = "";
            if (_battTimer != null) _battTimer.Stop();
            if (_watchTimer != null) _watchTimer.Stop();
            if (_bat != null) _bat.Text = "";
            if (_charge != null) _charge.Text = "";
            if (_status != null) _status.Text = reason + "   Waiting for the mouse...";
        }

        void MarkLost(string reason)
        {
            if (!_lab)
            {
                // 1.4: the worker owns the device and reconnects on its own poll; the UI just
                // reflects the lost state and asks the worker to drop the dead handle.
                MarkLostUi(reason);
                if (_worker != null) { try { _worker.Post(new DisconnectCommand()); } catch { } }
                return;
            }
            if (_dev != null) { try { _dev.Close(); } catch { } _dev = null; }
            MarkLostUi(reason);
            if (_reconTimer != null && !_reconTimer.Enabled) _reconTimer.Start();
        }

        // Tries to grab the device again; returns true when a handle is open.
        bool TryReattach()
        {
            // 1.4 normal mode: the worker's poll reconnects; nothing to grab here.
            if (!_lab) return _worker != null && _worker.Snapshot.Connected;
            if (_dev != null) return true;
            try
            {
                RzDevice d = RzDevice.Find();
                if (d == null || !d.Open()) return false;
                _dev = d;
                _lost = false;
                _reconTimer.Stop();
                Connect();
                return _dev != null;
            }
            catch { return false; }
        }

        // 1.4 normal mode: the worker publishes a snapshot; this reflects it on the UI thread.
        // The transition to "connected" replays the same post-connect loads the raw path runs.
        void OnSnapshot(DeviceSnapshot s)
        {
            if (!IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(delegate { OnSnapshot(s); })); } catch { }
                return;
            }
            bool was = _connected;
            _connected = s.Connected;
            if (s.Connected && !was) OnDeviceConnected(s);
            else if (!s.Connected && was)
                MarkLostUi("Device stopped answering (moved between cable and dongle, asleep, or held by Synapse).");
        }

        void OnDeviceConnected(DeviceSnapshot s)
        {
            _lost = false;
            // Footer info = a clean device-state line: link + identity, not the raw HID path.
            _connText = "Connected · " + Rz2.RzDevice.LinkName(s.Link)
                + (string.IsNullOrEmpty(s.Serial) ? "" : " · S/n " + s.Serial)
                + (string.IsNullOrEmpty(s.Firmware) ? "" : " · firmware " + s.Firmware);
            _status.Text = _connText;
            if (_reconTimer != null) _reconTimer.Stop();
            RefreshBattery();
            if (s.MaxBrightnessOnBattery > 0 && s.MaxBrightnessOnBattery <= 100) _capBatt = s.MaxBrightnessOnBattery;
            if (_battTimer != null) _battTimer.Start();
            if (_watchTimer != null) _watchTimer.Start();
            // A reconnect is a state event: the firmware has just put the profile's own colour back
            // on the live layer (that is the sleep -> wake path). With read-before-write in the
            // driver this costs nothing when the LEDs are already right, and it repairs a wake in
            // one step instead of waiting for a check cycle.
            try { ApplyBatteryColourNow(); } catch { }
            LoadProfiles();
            LoadDeviceState();
            RefreshPowerProfileSupport();
            LoadPowerTab();
            PushWantedDpi();
        }

        // -------------------------------------------------------------------------------
        // 1.4 snapshot access (F1b): hot-path reads come from the worker's snapshot in normal
        // mode and from the raw device in lab mode. Writes always go through _dev (proxy or raw).
        // -------------------------------------------------------------------------------
        int CurrentActiveProfile()
        {
            if (_lab || _worker == null)
            {
                try { return _dev != null ? _dev.ActiveProfile() : -1; }
                catch { return -1; }
            }
            return _worker.Snapshot.ActiveProfile;
        }

        int BatteryNow()
        {
            if (_lab || _worker == null)
            {
                try { return _dev != null ? _dev.Battery() : -1; }
                catch { return -1; }
            }
            return _worker.Snapshot.Battery;
        }

        byte[] LiveEffect(byte zone)
        {
            if (_lab || _worker == null)
            {
                try { return _dev != null ? _dev.GetEffect(RzDevice.LightSlotLive, zone) : null; }
                catch { return null; }
            }
            DeviceSnapshot s = _worker.Snapshot;
            ZoneLight z = s == null ? null : s.LiveZone(zone);
            if (z == null || z.Effect == null || z.Effect.Length == 0) return null;
            return z.Effect;
        }

        int LiveBrightness(byte zone)
        {
            if (_lab || _worker == null)
            {
                try { return _dev != null ? _dev.GetBrightness(RzDevice.LightSlotLive, zone) : -1; }
                catch { return -1; }
            }
            DeviceSnapshot s = _worker.Snapshot;
            ZoneLight z = s == null ? null : s.LiveZone(zone);
            return z == null ? -1 : z.Brightness;
        }

        // The worker polls the live LEDs only while something actually uses them (Dominant or
        // battery colours), so an idle app never keeps the mouse busy.
        void UpdateWorkerLightingPoll()
        {
            if (_worker == null) return;
            _worker.LightingPollEnabled =
                (_rgbOverride != null && _rgbOverride.Checked) ||
                (_rgbBattOn != null && _rgbBattOn.Checked);
        }

        // Runs a device operation on the worker thread and resumes on the UI thread when it is
        // done (async/await: the captured WinForms sync context does the marshaling). Used by the
        // write buttons so a multi-zone write never blocks the UI.
        async Task<DeviceResult> RunOnDeviceAsync(string name, Func<Rz2.IRzDevice, DeviceResult> body)
        {
            if (_worker == null) return DeviceResult.Fail(name + ": no worker");
            return await _worker.Post(new WriteCommand(name, body));
        }

        // The profile button on the mouse changes the active profile behind our back; follow it
        // unless the user is in the middle of editing rows of the current profile.
        void WatchActiveProfile()
        {
            if (_loading || _tempSwitch) return;
            if (_lab && _dev == null) return;
            if (!_lab && (_worker == null || !_worker.Snapshot.Connected)) return;
            if (_profileIds.Count == 0) { LoadProfiles(); return; }
            int act = CurrentActiveProfile();
            if (act <= 0 || act == _activeProfile) return;
            bool dirty = false;
            for (int i = 0; i < _dirty.Length; i++) if (_dirty[i]) dirty = true;
            if (dirty)
            {
                // Keep the user's selection AND their edits: reloading here would repaint the
                // rows they are editing (the "reverts before I can apply" bug). Reconnect applies
                // the pending rows and follows the mouse.
                _activeProfile = act;
                _status.Text = "Mouse switched to profile " + act + ". You have unsaved rows here; " +
                               "press Reconnect to follow (or keep editing profile " + _profile + ").";
                return;
            }
            // _activeProfile is left for LoadProfiles, which compares against the previous value
            // to decide whether the selection should follow the device.
            LoadProfiles();
            _status.Text = "Active profile changed on the mouse -> profile " + act + ".";
        }


        // The Power tab used to be read once per connection. When the mouse went to sleep the
        // read failed, the controls were disabled, and nothing ever re-enabled them until the user
        // pressed Refresh - which is exactly the "offline until I hit Refresh" behaviour.
        // This re-reads them, but never while the user is editing a field.
        void RefreshPowerTabIfIdle()
        {
            if (_pwSleep == null || _loading) return;
            try
            {
                if (_pwSleep.Focused || _pwLow.Focused || _pwProfile.Focused) return;
            }
            catch { }
            if (_lab || _worker == null) { RefreshPowerTabIfIdleRaw(); return; }
            BeginRefreshPowerTabIfIdleAsync();
        }

        // Lab switches keep the synchronous read (raw _dev).
        void RefreshPowerTabIfIdleRaw()
        {
            if (_dev == null) return;
            // Only fill a control that is disabled: a value the user already sees is not touched,
            // so the tab never jumps while it is being read.
            try
            {
                if (!_pwSleep.Enabled)
                {
                    ushort sleep = _dev.GetIdleTime();
                    if (sleep > 0)
                    {
                        _pwSleep.Value = Math.Max((int)_pwSleep.Minimum, Math.Min((int)_pwSleep.Maximum, (int)sleep));
                        _pwSleep.Enabled = true;
                    }
                }
                if (!_pwLow.Enabled)
                {
                    int low = _dev.GetLowBattery();
                    if (low >= 0) { _pwLow.Value = Math.Max(5, Math.Min(100, low)); _pwLow.Enabled = true; }
                }
                if (_pwProfileSupported && !_pwProfile.Enabled)
                {
                    int prof = _dev.GetPowerProfile();
                    if (prof >= 0 && prof <= 2) { _pwProfile.SelectedIndex = prof; _pwProfile.Enabled = true; }
                }
            }
            catch { }
            RefreshPowerLive();
        }

        async void BeginRefreshPowerTabIfIdleAsync()
        {
            bool wantSleep = !_pwSleep.Enabled;
            bool wantLow = !_pwLow.Enabled;
            bool wantProf = _pwProfileSupported && !_pwProfile.Enabled;
            if (!wantSleep && !wantLow && !wantProf) { RefreshPowerLive(); return; }
            ushort sleep = 0;
            int low = -1, prof = -1;
            DeviceResult r = await RunOnDeviceAsync("power-tab-idle", delegate(Rz2.IRzDevice dev)
            {
                try { if (wantSleep) sleep = dev.GetIdleTime(); } catch { }
                try { if (wantLow) low = dev.GetLowBattery(); } catch { }
                try { if (wantProf) prof = dev.GetPowerProfile(); } catch { }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) return;
            if (wantSleep && sleep > 0 && !_pwSleep.Enabled)
            {
                _pwSleep.Value = Math.Max((int)_pwSleep.Minimum, Math.Min((int)_pwSleep.Maximum, (int)sleep));
                _pwSleep.Enabled = true;
            }
            if (wantLow && low >= 0 && !_pwLow.Enabled) { _pwLow.Value = Math.Max(5, Math.Min(100, low)); _pwLow.Enabled = true; }
            if (wantProf && prof >= 0 && prof <= 2 && !_pwProfile.Enabled) { _pwProfile.SelectedIndex = prof; _pwProfile.Enabled = true; }
            RefreshPowerLive();
        }

        void RefreshBattery()
        {
            if (_lab) { RefreshBatteryRaw(); return; }
            // 1.4: the worker polls battery/charge/link on its own thread; the UI only mirrors
            // the snapshot. Failure detection lives in the worker's poll (two failed battery
            // reads drop the device and publish a dark snapshot).
            DeviceSnapshot s = _worker != null ? _worker.Snapshot : DeviceSnapshot.Empty;
            if (!s.Connected || s.Battery < 0)
            {
                _bat.Text = _lost ? "waiting for the mouse..." : "";
                _lastBatt = -1;
                _lastChg = -1;
                _lastAc = -1;
                UpdateTray();
                return;
            }
            _lastBatt = s.Battery;
            _lastLink = s.Link;
            _lastCharge = s.Charge;
            _lastChg = s.Charge == Rz2.RzDevice.ChargeCharging ? 1 : s.Charge == Rz2.RzDevice.ChargeOnBattery || s.Charge == Rz2.RzDevice.ChargeFull ? 0 : -1;
            _lastAc = s.Link == Rz2.RzDevice.LinkWired ? 1 : s.Link == Rz2.RzDevice.LinkWireless ? 0 : -1;
            UpdateTray();
            _bat.Text = "Battery " + s.Battery + "%";
            _charge.Text = s.Battery + "%  " + Rz2.RzDevice.ChargeName(s.Charge) + "  \u2022  " + Rz2.RzDevice.LinkName(s.Link);
        }

        // The raw battery read for the lab switches (identical to the pre-1.4 body).
        void RefreshBatteryRaw()
        {
            if (_dev == null)
            {
                _bat.Text = _lost ? "waiting for the mouse..." : "";
                _lastBatt = -1;
                _lastChg = -1;
                _lastAc = -1;
                UpdateTray();
                return;
            }
            int pct;
            int st = _dev.ChargeState(out pct);
            int link = _dev.LinkMode;
            if (pct < 0)
            {
                _battFail++;
                if (_battFail >= 2)
                {
                    _battFail = 0;
                    MarkLost("Device stopped answering (moved between cable and dongle, asleep, or held by Synapse).");
                    return;
                }
            }
            else _battFail = 0;
            _lastBatt = pct;
            _lastLink = link;
            _lastCharge = st;
            _lastChg = st == Rz2.RzDevice.ChargeCharging ? 1 : st == Rz2.RzDevice.ChargeOnBattery || st == Rz2.RzDevice.ChargeFull ? 0 : -1;
            _lastAc = link == Rz2.RzDevice.LinkWired ? 1 : link == Rz2.RzDevice.LinkWireless ? 0 : -1;
            UpdateTray();
            _bat.Text = pct >= 0 ? ("Battery " + pct + "%") : "Battery n/a";
            _charge.Text = (pct >= 0 ? pct + "%  " : "") +
                Rz2.RzDevice.ChargeName(st) + "  \u2022  " + Rz2.RzDevice.LinkName(link);
        }

        int _loadProfilesGen;
        int _selectGen;    // selection generation: results of superseded async loads are dropped

        void LoadProfiles()
        {
            if (_lab) { LoadProfilesRaw(); return; }
            if (_worker == null) return;
            BeginLoadProfilesAsync();
        }

        // Lab switches keep the synchronous read (raw _dev).
        void LoadProfilesRaw()
        {
            if (_dev == null) return;
            _loading = true;
            _profileIds.Clear();
            _profiles.Items.Clear();
            int active = -1;
            try { active = _dev.ActiveProfile(); } catch { }
            try
            {
                byte[] req = new byte[80];
                byte[] r = Tx(0x05, 0x81, req, 80);
                if (r != null && r[0] == 0x02)
                {
                    for (int i = 9; i < 88; i++)
                    {
                        byte id = r[i];
                        if (id == 0) break;
                        _profileIds.Add(id);
                    }
                }
            }
            catch { }
            if (active > 0 && !_profileIds.Contains((byte)active)) _profileIds.Insert(0, (byte)active);
            _activeProfileBefore = _activeProfile;
            _activeProfile = active;
            // Follow the device when the user was sitting on the active profile; otherwise keep the
            // profile they deliberately selected (a temp switch must not steal the selection).
            bool follow = (_profile == 0) || (_activeProfileBefore == 0) || (_profile == (byte)Math.Max(0, _activeProfileBefore)) || !_profileIds.Contains(_profile);
            byte keep = follow ? (byte)Math.Max(0, active) : _profile;
            for (int i = 0; i < _profileIds.Count; i++)
            {
                byte id = _profileIds[i];
                if (id == active) _activeSel = i;
                _profiles.Items.Add(id + ": " + DisplayName(id) + (id == active ? "   [active]" : ""));

            }
            if (_profileIds.Count == 0)
            {
                _profiles.Items.Add("(no profile)");
                _status.Text = "No answer from the mouse (asleep or unplugged). Move it - the app picks it up again.";
            }
            int sel = _profileIds.IndexOf(keep);
            if (sel < 0) sel = 0;
            _profiles.SelectedIndex = sel;
            _loading = false;
            SelectProfile();
            RebuildHostTable();
        }

        // 1.4: the profile list + names are read on the worker; the UI applies the result when it
        // arrives. A newer request supersedes an older one via the generation counter, so rapid
        // profile changes never show a stale list.
        async void BeginLoadProfilesAsync()
        {
            int gen = ++_loadProfilesGen;
            byte[] ids = null;
            int active = -1;
            Dictionary<byte, string> names = new Dictionary<byte, string>();
            DeviceResult r = await RunOnDeviceAsync("load-profiles", delegate(Rz2.IRzDevice dev)
            {
                try
                {
                    active = dev.ActiveProfile();
                    byte[] req = new byte[80];
                    byte[] rep = dev.Transact(0x05, 0x81, req, 80);
                    if (rep != null && rep[0] == 0x02)
                    {
                        List<byte> list = new List<byte>();
                        for (int i = 9; i < 88; i++) { if (rep[i] == 0) break; list.Add(rep[i]); }
                        ids = list.ToArray();
                    }
                    if (ids != null && ids.Length > 0)
                    {
                        foreach (byte id in ids)
                        {
                            try { names[id] = dev.GetProfileName(id) ?? ""; } catch { }
                        }
                    }
                }
                catch (Exception ex) { return DeviceResult.Fail(ex.Message); }
                return DeviceResult.Success("done");
            });
            if (gen != _loadProfilesGen) return;              // superseded by a newer load
            if (!r.Ok || ids == null || ids.Length == 0)
            {
                _profileIds.Clear();
                _profiles.Items.Clear();
                _profiles.Items.Add("(no profile)");
                _status.Text = "No answer from the mouse (asleep or unplugged). Move it - the app picks it up again.";
                return;
            }
            _loading = true;
            _profileIds.Clear();
            _profiles.Items.Clear();
            foreach (byte id in ids) _profileIds.Add(id);
            if (active > 0 && !_profileIds.Contains((byte)active)) _profileIds.Insert(0, (byte)active);
            _activeProfileBefore = _activeProfile;
            _activeProfile = active;
            foreach (KeyValuePair<byte, string> kv in names) _deviceNames[kv.Key] = kv.Value;
            bool follow = (_profile == 0) || (_activeProfileBefore == 0) || (_profile == (byte)Math.Max(0, _activeProfileBefore)) || !_profileIds.Contains(_profile);
            byte keep = follow ? (byte)Math.Max(0, active) : _profile;
            for (int i = 0; i < _profileIds.Count; i++)
            {
                byte id = _profileIds[i];
                if (id == active) _activeSel = i;
                _profiles.Items.Add(id + ": " + DisplayName(id) + (id == active ? "   [active]" : ""));
            }
            int sel = _profileIds.IndexOf(keep);
            if (sel < 0) sel = 0;
            _profiles.SelectedIndex = sel;
            _loading = false;
            SelectProfile();
            RebuildHostTable();
        }

        void SelectProfile()
        {
            if (_loading || _dev == null) return;
            int ix = _profiles.SelectedIndex;
            if (ix < 0 || ix >= _profileIds.Count) return;
            _profile = _profileIds[ix];
            string name = DeviceName(_profile);
            _nameBox.Text = name ?? "";
            string shown = DisplayName(_profile);
            string tag = "Profile " + _profile + " - " + shown;
            // One voice for every per-profile header: the Buttons / Profile settings / Lighting
            // banners and the footer badge all name the edited profile together (1.8.1 - before
            // this the Lighting banner stayed generic while the others named it after a
            // selection, and the footer had no profile at all).
            UpdateProfileHeaders();
            _status.Text = (_connText.Length > 0 ? _connText + "   |   " : "") + "Editing " + tag;
            if (_currentLbl != null) _currentLbl.Text = "Current profile: " + tag;
            // Each load is guarded on its own: a single device read that fails while the mouse is
            // asleep used to abort the rest of this method, which left the lighting tabs showing the
            // previous profile - the "GUI does not follow the profile" report. The tab refresh at
            // the end must always run. 1.4: in normal mode the loads run on the worker and apply
            // when they arrive; the generation counter drops results of a superseded selection.
            int gen = ++_selectGen;
            LoadMappings(gen);
            LoadProfileSettings(gen);
            LoadHostPage(gen);
            RefreshLightingTab(gen);
            _battEditing = _profile;
            try { RefreshBatteryTab(); } catch { }
            // 1.8.1: selecting a profile IS activating it on the mouse. The write runs after the
            // UI load, so a refused activation (asleep mouse) never leaves the tabs half-filled.
            ActivateSelected();
        }

        // Name shown for a profile: device name, else the locally remembered name.
        string DisplayName(byte id)
        {
            string n = DeviceName(id);
            if (!string.IsNullOrEmpty(n)) return n;
            string ln;
            if (_localNames.TryGetValue(id, out ln) && !string.IsNullOrEmpty(ln)) return ln + " (local)";
            return "(unnamed)";
        }

        // Device-held profile names, cached when the profile list is loaded. Normal mode reads
        // this instead of hitting the device for every banner/label; lab mode reads directly.
        readonly Dictionary<byte, string> _deviceNames = new Dictionary<byte, string>();

        string DeviceName(byte id)
        {
            if (!_lab && _worker != null)
            {
                string n;
                if (_deviceNames.TryGetValue(id, out n)) return n;
                return null;
            }
            try { return _dev.GetProfileName(id); } catch { return null; }
        }

        void LoadLocalNames()
        {
            _localNames.Clear();
            try
            {
                if (!File.Exists(NamesPath)) return;
                foreach (string line in File.ReadAllLines(NamesPath))
                {
                    string[] p = line.Split(new char[] { '\t' }, 2);
                    byte id;
                    if (p.Length == 2 && byte.TryParse(p[0], out id)) _localNames[id] = p[1];
                }
            }
            catch { }
        }

        void SaveLocalNames()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<byte, string> kv in _localNames) sb.AppendLine(kv.Key + "\t" + kv.Value);
                File.WriteAllText(NamesPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        void LoadDpiWanted()
        {
            _dpiWanted.Clear();
            try
            {
                if (!File.Exists(DpiPath)) return;
                foreach (string line in File.ReadAllLines(DpiPath))
                {
                    string[] p = line.Split(new char[] { '\t' }, 2);
                    byte id; int v;
                    if (p.Length == 2 && byte.TryParse(p[0], out id) && int.TryParse(p[1], out v)) _dpiWanted[id] = v;
                }
            }
            catch { }
        }

        void SaveDpiWanted()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<byte, int> kv in _dpiWanted) sb.AppendLine(kv.Key + "\t" + kv.Value);
                File.WriteAllText(DpiPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        string DpiPath
        {
            get { return AppPaths.StateFile("rz3_dpi.json"); }
        }

        // DPI and polling are addressed by profile id, so no profile switch is needed.
        // The device keeps the value itself now; this only repairs a profile whose write failed
        // earlier (e.g. the mouse was asleep) and never overwrites a value that already matches.
        void PushWantedDpi()
        {
            if (_lab || _worker == null) { PushWantedDpiRaw(); return; }
            BeginPushWantedDpiAsync();
        }

        // Lab switches keep the synchronous path (raw _dev).
        void PushWantedDpiRaw()
        {
            if (_dev == null) return;
            int v;
            if (!_dpiWanted.TryGetValue(_profile, out v) || v < 100) return;
            int cur = 0;
            try { ushort[] d = _dev.GetDpi(_profile); if (d != null) cur = d[0]; } catch { }
            if (cur != v) { try { _dev.SetDpi(_profile, (ushort)v, (ushort)v); } catch { } }
            if (v >= 100) _dpi.Value = Math.Min(35000, v);
        }

        async void BeginPushWantedDpiAsync()
        {
            byte prof = _profile;
            int v;
            if (!_dpiWanted.TryGetValue(prof, out v) || v < 100) return;
            int cur = 0;
            DeviceResult r = await RunOnDeviceAsync("push-wanted-dpi", delegate(Rz2.IRzDevice dev)
            {
                try { ushort[] d = dev.GetDpi(prof); if (d != null) cur = d[0]; } catch { }
                if (cur != v) { try { dev.SetDpi(prof, (ushort)v, (ushort)v); } catch { } }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) return;
            if (v >= 100) _dpi.Value = Math.Min(35000, v);
        }

        string NamesPath
        {
            get { return AppPaths.StateFile("rz3_names.json"); }
        }

        void LoadProfileSettings() { LoadProfileSettings(++_selectGen); }

        void LoadProfileSettings(int gen)
        {
            if (_lab) { LoadProfileSettingsRaw(); return; }
            if (_worker == null) return;
            BeginLoadProfileSettingsAsync(gen);
        }

        // Lab switches keep the synchronous read (raw _dev).
        void LoadProfileSettingsRaw()
        {
            if (_dev == null) return;
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            _dpiLabel.Text = act == _profile ? "DPI" : "DPI (profile " + _profile + ", not active)";
            ushort[] dpi = null;
            int poll = 0;
            bool hs = false;
            byte rawId = 0;
            int dbg = -1;
            try { dpi = _dev.GetDpi(_profile); } catch { }
            try { poll = _dev.GetPollRateEx(_profile, out hs); hs = hs || _dev.HighSpeedPollSupported(_profile); } catch { }
            try { rawId = _dev.GetPollIdRaw(_profile); } catch { }
            try { dbg = _dev.GetDebounce(); } catch { }
            byte[] clutchRec = ReadClutchRecord();
            ApplyProfileSettingsUi(_profile, dpi, poll, hs, rawId, dbg, clutchRec);
        }

        async void BeginLoadProfileSettingsAsync(int gen)
        {
            byte prof = _profile;
            ushort[] dpi = null;
            int poll = 0;
            bool hs = false;
            byte rawId = 0;
            int dbg = -1;
            byte[] clutchRec = null;
            DeviceResult r = await RunOnDeviceAsync("load-profile-settings", delegate(Rz2.IRzDevice dev)
            {
                try
                {
                    dpi = dev.GetDpi(prof);
                    poll = dev.GetPollRateEx(prof, out hs);
                    try { hs = hs || dev.HighSpeedPollSupported(prof); } catch { }
                    try { rawId = dev.GetPollIdRaw(prof); } catch { }
                    try { dbg = dev.GetDebounce(); } catch { }
                    clutchRec = ReadClutchRecordCore(dev, prof, _mode);
                }
                catch (Exception ex) { return DeviceResult.Fail(ex.Message); }
                return DeviceResult.Success("done");
            });
            if (gen != _selectGen) return;
            if (!r.Ok) return;
            ApplyProfileSettingsUi(prof, dpi, poll, hs, rawId, dbg, clutchRec);
        }

        void ApplyProfileSettingsUi(byte prof, ushort[] dpi, int poll, bool hs, byte rawId, int dbg, byte[] clutchRec)
        {
            // 1.4: a landing refresh must not snap the controls the user is mid-edit in.
            if ((_dpi != null && _dpi.Focused) || (_poll != null && _poll.Focused) ||
                (_debounce != null && _debounce.Focused)) return;
            int act = CurrentActiveProfile();
            _dpiLabel.Text = act == prof ? "DPI" : "DPI (profile " + prof + ", not active)";
            if (dpi != null) _dpi.Value = Math.Max(100, Math.Min(35000, (int)dpi[0]));
            _hsPollSupported = hs;
            FillPollList();
            int ix = poll > 0 ? _poll.Items.IndexOf(poll.ToString()) : -1;
            if (ix >= 0) _poll.SelectedIndex = ix;
            else if (poll > 0) { _poll.Items.Add(poll.ToString()); _poll.SelectedIndex = _poll.Items.Count - 1; }
            RefreshPollLabelUi(rawId);
            if (dbg > 0) _debounce.Value = Math.Min(30, Math.Max(1, dbg));
            RefreshClutchFieldUi(prof, _mode, clutchRec);
        }

        // Index of the clutch row in the mapping table (7 on this device; looked up, not assumed).
        static int ClutchIndex
        {
            get { return Array.IndexOf(MapTable.InputKeys, "clutch"); }
        }

        // Reads the clutch mapping record of the selected profile and layer. ReadMappings pages
        // the table and a page occasionally comes back empty, so a "missing" record is only
        // believed after a retry: a short page must not be mistaken for "no clutch assignment".
        // Returns null when the device never answered, an empty array when the row really is
        // absent from a complete table, otherwise the raw record ([outType, data...]).
        // Reads the clutch mapping record of one profile and layer, thread-agnostic.
        byte[] ReadClutchRecordCore(Rz2.IRzDevice dev, byte profile, byte mode)
        {
            if (dev == null) return null;
            int ci = ClutchIndex;
            if (ci < 0) return null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                List<KeyValuePair<byte, byte[]>> recs = dev.ReadMappings(profile, mode);
                if (recs != null)
                {
                    foreach (KeyValuePair<byte, byte[]> kv in recs)
                        if (kv.Key == MapTable.InputIds[ci]) return kv.Value;
                    if (recs.Count >= MapTable.InputIds.Length - 1) return new byte[0];
                }
                Thread.Sleep(80);
            }
            return null;
        }

        byte[] ReadClutchRecord()
        {
            return ReadClutchRecordCore(_dev, _profile, _mode);
        }

        // Keeps the Clutch DPI field honest: it shows the value stored in the clutch record of
        // the selected profile and layer, and says so in words next to the number.
        void RefreshClutchField()
        {
            if (_clutchState == null) return;
            if (_dev == null || _clutchDpi == null) { _clutchState.Text = ""; return; }
            RefreshClutchFieldUi(_profile, _mode, ReadClutchRecord());
        }

        void RefreshClutchFieldUi(byte prof, byte mode, byte[] rec)
        {
            if (_clutchState == null) return;
            if (_clutchDpi == null) { _clutchState.Text = ""; return; }
            string where = "profile " + prof + ", " + (mode == 1 ? "Hypershift" : "normal") + " layer";
            if (rec == null) { _clutchState.Text = where + ": no answer from the mouse"; return; }
            if (rec.Length == 0) { _clutchDpi.Enabled = false; _clutchState.Text = where + ": no clutch record"; return; }
            if (rec[0] != OutTypes.Sensitivity)
            {
                _clutchDpi.Enabled = false;
                _clutchState.Text = where + ": clutch is not a DPI action";
                return;
            }
            _clutchDpi.Enabled = true;
            if (rec.Length >= 6)
            {
                int v = (rec[2] << 8) | rec[3];
                bool prev = _loading;
                _loading = true;
                try { if (v >= 100 && v <= 35000) _clutchDpi.Value = v; }
                finally { _loading = prev; }
                _clutchState.Text = where + ": " + v + " dpi stored";
                return;
            }
            _clutchState.Text = where + ": no explicit DPI stored yet";
        }

        // Writes the Clutch DPI as the clutch button's own mapping record:
        //   class 0x02 / cmd 0x0C, args = slot, 0x0F, layer, 0x06 (DPI), 5, 0x05, xHi, xLo, yHi, yLo
        // The echo only proves the firmware heard the command, so the record is read back and the
        // stored DPI compared before this reports success.
        const int ClutchUnconfirmed = -1;
        const int ClutchNotDpi = -2;

        // The clutch write itself, thread-agnostic: pins the record to the target DPI when it is
        // needed, writes it with the echo check and proves it by reading back. Returns the stored
        // DPI, ClutchNotDpi when the button is not a DPI action, ClutchUnconfirmed when the write
        // could not be proven, 0 when there was nothing to do.
        int ApplyClutchDpiCore(Rz2.IRzDevice dev, byte profile, byte mode, ushort v, byte[] rec, bool rowDirty)
        {
            if (dev == null || rec == null) return ClutchUnconfirmed;
            if (rec.Length == 0 || rec[0] != OutTypes.Sensitivity) return ClutchNotDpi;
            bool explicitStored = rec.Length >= 6;
            int stored = explicitStored ? ((rec[2] << 8) | rec[3]) : -1;
            if (explicitStored && stored == v) return v;      // already holds the number on screen
            if (!explicitStored && !rowDirty) return 0;      // firmware default, never touched

            MapEntry m = new MapEntry("clutch", MapTable.InputIds[ClutchIndex], "Clutch");
            m.OutType = OutTypes.Sensitivity;
            m.Data = new byte[] { 0x05, (byte)(v >> 8), (byte)v, (byte)(v >> 8), (byte)v };
            m.Mode = mode;
            byte[] args = m.Args(profile);
            bool done = false;
            for (int t = 0; t < 3 && !done; t++)
            {
                byte[] r = dev.Transact(0x02, 0x0C, args, (byte)args.Length);
                if (r != null && r[0] == 0x02)
                {
                    done = true;
                    for (int k = 0; k < args.Length && 8 + k < r.Length; k++)
                        if (r[8 + k] != args[k]) { done = false; break; }
                }
                if (!done) Thread.Sleep(80);
            }
            if (!done) return ClutchUnconfirmed;
            Thread.Sleep(60);
            byte[] back = ReadClutchRecordCore(dev, profile, mode);
            if (back == null || back.Length < 6 || back[0] != OutTypes.Sensitivity) return ClutchUnconfirmed;
            if (((back[2] << 8) | back[3]) != v) return ClutchUnconfirmed;
            return v;
        }

        // Lab (sync) path: the core plus the UI bookkeeping the old code did inline.
        int ApplyClutchDpi()
        {
            int ci = ClutchIndex;
            if (_dev == null || ci < 0) return ClutchUnconfirmed;
            byte[] rec = ReadClutchRecord();
            int r = ApplyClutchDpiCore(_dev, _profile, _mode, (ushort)_clutchDpi.Value, rec, _dirty[ci]);
            if (r > 0)
            {
                _dirty[ci] = false;
                MapEntry row = ci < _map.Count ? _map[ci] : null;
                if (row != null)
                {
                    row.OutType = OutTypes.Sensitivity;
                    row.Data = new byte[] { 0x05, (byte)(r >> 8), (byte)r, (byte)(r >> 8), (byte)r };
                    row.Mode = _mode;
                }
            }
            return r;
        }

        // Rates the firmware in *this* device exposes: the standard enum always, the high-speed
        // family only when the HyperPolling command answers.
        void FillPollList()
        {
            if (_poll == null) return;
            string keep = _poll.SelectedItem as string;
            _poll.Items.Clear();
            ushort[] rates = _hsPollSupported ? RzDevice.HsRates : RzDevice.StdRates;
            for (int i = 0; i < rates.Length; i++) _poll.Items.Add(rates[i].ToString());
            if (keep != null)
            {
                int ix = _poll.Items.IndexOf(keep);
                if (ix >= 0) { _poll.SelectedIndex = ix; return; }
            }
            if (_poll.Items.Count > 0) _poll.SelectedIndex = 0;
        }

        // Shows the raw firmware id plus whatever the last measurement said about it.
        void RefreshPollLabel()
        {
            if (_pollIdLbl == null) return;
            if (_dev == null) { _pollIdLbl.Text = ""; return; }
            byte raw = 0;
            try { raw = _dev.GetPollIdRaw(_profile); } catch { }
            RefreshPollLabelUi(raw);
        }

        void RefreshPollLabelUi(byte raw)
        {
            if (_pollIdLbl == null) return;
            int want = 0;
            int.TryParse(_poll.SelectedItem as string, out want);
            _pollIdLbl.Text = "id " + raw + (_hsPollSupported ? " (high-speed table)" : " (standard table)") +
                " - " + MeasuredText(raw, want);
        }


        void LoadDeviceState()
        {
            if (_lab) { LoadDeviceStateRaw(); return; }
            if (_worker == null) return;
            BeginLoadDeviceStateAsync();
        }

        // Lab switches keep the synchronous read (raw _dev).
        void LoadDeviceStateRaw()
        {
            if (_dev == null) return;
            int mode = -1;
            int accelI = -1;   // -1 unknown, 0 off, 1 on
            int lvl = -1, thr = -1, srI = -1;
            try { mode = _dev.GetScrollMode3(); } catch { }
            try { accelI = _dev.GetScrollAccel() ? 1 : 0; } catch { }
            try { lvl = _dev.GetScrollAccelLevel(); } catch { }
            try { thr = _dev.GetSmartReelThreshold(); } catch { }
            try { srI = _dev.GetSmartReel() ? 1 : 0; } catch { }
            ApplyDeviceStateUi(mode, accelI, lvl, thr, srI);
        }

        async void BeginLoadDeviceStateAsync()
        {
            int mode = -1;
            int accelI = -1;
            int lvl = -1, thr = -1, srI = -1;
            DeviceResult r = await RunOnDeviceAsync("load-device-state", delegate(Rz2.IRzDevice dev)
            {
                try { mode = dev.GetScrollMode3(); } catch { }
                try { accelI = dev.GetScrollAccel() ? 1 : 0; } catch { }
                try { lvl = dev.GetScrollAccelLevel(); } catch { }
                try { thr = dev.GetSmartReelThreshold(); } catch { }
                try { srI = dev.GetSmartReel() ? 1 : 0; } catch { }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) return;
            ApplyDeviceStateUi(mode, accelI, lvl, thr, srI);
        }

        void ApplyDeviceStateUi(int mode, int accelI, int lvl, int thr, int srI)
        {
            if (mode >= 0 && mode <= 2) _scrollMode.SelectedIndex = mode;
            if (accelI >= 0) _scrollAccel.Checked = accelI == 1;
            if (lvl >= 0 && lvl <= 4) _accelLevel.Value = lvl;
            if (thr >= 0 && thr <= 4) _smartReel.Value = thr;
            if (srI >= 0) _smartReelOn.Checked = srI == 1;
            UpdateScrollUi();
        }

        void LoadMappings() { LoadMappings(++_selectGen); }

        void LoadMappings(int gen)
        {
            if (_lab) { LoadMappingsRaw(); return; }
            if (_worker == null) return;
            BeginLoadMappingsAsync(gen);
        }

        // Lab switches keep the synchronous read (raw _dev).
        void LoadMappingsRaw()
        {
            if (_dev == null) return;
            List<KeyValuePair<byte, byte[]>> recs = null;
            try { recs = _dev.ReadMappings(_profile, _mode); } catch { }
            ApplyMappingsUi(_profile, recs);
        }

        async void BeginLoadMappingsAsync(int gen)
        {
            byte prof = _profile;
            byte mode = _mode;
            List<KeyValuePair<byte, byte[]>> recs = null;
            DeviceResult r = await RunOnDeviceAsync("load-mappings", delegate(Rz2.IRzDevice dev)
            {
                recs = dev.ReadMappings(prof, mode);
                return DeviceResult.Success("done");
            });
            if (gen != _selectGen) return;
            if (!r.Ok) return;
            ApplyMappingsUi(prof, recs);
        }

        void ApplyMappingsUi(byte prof, List<KeyValuePair<byte, byte[]>> recs)
        {
            for (int i = 0; i < _map.Count; i++)
            {
                if (_dirty[i]) continue;   // keep rows the user is editing
                _map[i].OutType = 0;
                _map[i].Mode = _mode;
                _map[i].Data = new byte[0];
                _dirty[i] = false;
            }
            _mapReadOk = recs != null && recs.Count >= MapTable.InputIds.Length - 1;
            if (recs != null)
            {
                foreach (KeyValuePair<byte, byte[]> kv in recs)
                {
                    int ix = Array.IndexOf(MapTable.InputIds, kv.Key);
                    if (ix < 0) continue;
                    byte[] d = kv.Value;
                    _map[ix].OutType = d[0];
                    _map[ix].Data = new byte[d.Length - 1];
                    Array.Copy(d, 1, _map[ix].Data, 0, d.Length - 1);
                }
            }
            if (!_mapReadOk && _status != null)
                _status.Text = "Mapping read was incomplete (" + prof + "): rows may look disabled. " +
                               "Move the mouse and press Reconnect before writing.";
            ApplyToUi();
        }

        void ApplyToUi()
        {
            _loading = true;
            for (int i = 0; i < _map.Count; i++)
            {
                // 1.4: a refresh never repaints a row the user is editing; the pending selection
                // stays until Apply. (This is what made edits "jump back" while loads landed.)
                if (_dirty[i]) continue;
                MapEntry m = _map[i];
                int ti = Array.IndexOf(OutTypes.Values, m.OutType);
                if (ti < 0) ti = 0;
                _typeBox[i].SelectedIndex = ti;
                FillParams(i);
                _loading = true;
                _hsBox[i].Checked = m.Mode == 1;
                for (int b = 0; b < Modifiers.Bits.Length; b++) _modBox[i][b].Checked = false;
                if (_shortcutBox[i] != null) _shortcutBox[i].SelectedIndex = 0;
                byte[] d = m.Data;
                switch (m.OutType)
                {
                    case OutTypes.Keyboard:
                        if (d.Length >= 2)
                        {
                            byte mod = d[0];
                            for (int b = 0; b < Modifiers.Bits.Length; b++) _modBox[i][b].Checked = (mod & Modifiers.Bits[b]) != 0;
                            SelectParam(i, UsageToName(d[1]));
                            int hslot = HostTrigger.SlotOfUsage(d[1]);
                            if (hslot >= 0 && mod == 0)
                                _shortcutBox[i].SelectedIndex = 1 + WinShortcuts.Names.Length + hslot;
                            else
                            {
                                int pre = WinShortcuts.Match(mod, d[1]);
                                _shortcutBox[i].SelectedIndex = pre + 1;
                            }
                        }
                        break;
                    case OutTypes.MouseButton:
                        if (d.Length >= 1) _paramBox[i].SelectedIndex = Math.Max(0, Array.IndexOf(MouseActions.Ids, d[0]));
                        break;
                    case OutTypes.Media:
                        if (d.Length >= 2) _paramBox[i].SelectedIndex = MathMax0(Array.IndexOf(Media.Usages, d[1]));
                        break;
                    case OutTypes.Sensitivity:
                        if (d.Length >= 5)
                        {
                            // Explicit clutch form: [05, xHi, xLo, yHi, yLo]
                            _paramBox[i].SelectedIndex = 0;
                            int v = (d[1] << 8) | d[2];
                            if (v >= 100 && v <= 35000) _clutchDpi.Value = v;
                        }
                        else if (d.Length >= 1)
                        {
                            int si = Array.IndexOf(SensActions.Ids, d[0]);
                            _paramBox[i].SelectedIndex = Math.Max(0, si);
                        }
                        break;
                    case OutTypes.SideScroll:
                        if (d.Length >= 1) _paramBox[i].SelectedIndex = d[0] == 0x69 ? 1 : 0;
                        break;
                    case OutTypes.NavigateProfile:
                        {
                            int hit = -1;
                            for (int k = 0; k < ProfileActions.Data.Length && hit < 0; k++)
                            {
                                byte[] c = ProfileActions.Data[k];
                                if (c.Length != d.Length) continue;
                                bool same = true;
                                for (int q = 0; q < c.Length; q++) if (c[q] != d[q]) { same = false; break; }
                                if (same) hit = k;
                            }
                            if (hit >= 0) _paramBox[i].SelectedIndex = hit;
                        }
                        break;
                }
            }
            _loading = false;
        }


        static int MathMax0(int v) { return v < 0 ? 0 : v; }

        static string UsageToName(byte usage)
        {
            foreach (KeyValuePair<string, byte> kv in Keys.Map) if (kv.Value == usage) return kv.Key;
            return null;
        }

        void SelectParam(int i, string name)
        {
            if (name == null) return;
            int ix = _paramBox[i].Items.IndexOf(name);
            if (ix >= 0) _paramBox[i].SelectedIndex = ix;
        }

        // ---------------- profile actions ----------------
        // DPI and polling are addressed by profile id (04/8x and 00/8E, 00/0E), so most work
        // no longer needs the profile to be active. These helpers stay for anything that is
        // only reachable through the active profile (e.g. debounce); the watcher is suppressed
        // while a temporary switch is live and the flag is only raised once it really happened.
        bool ActivateTemporarily(byte id, out byte previous)
        {
            previous = 0;
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            if (act < 0) return false;
            if (act == id) return true;
            previous = (byte)act;
            if (!_dev.SetActiveProfile(id)) return false;
            _tempSwitch = true;
            return true;
        }

        void RestoreActive(byte previous)
        {
            if (previous > 0) { try { _dev.SetActiveProfile(previous); } catch { } }
            _tempSwitch = false;
        }

        // 1.8.1: selecting a profile in the list IS activating it on the mouse - the separate
        // Activate button was redundant and is gone. The [active] markers refresh immediately
        // after a successful write; a refusal lands on the footer status line instead of a
        // dialog (the tabs still edit the selected profile either way).
        async void ActivateSelected()
        {
            if (_dev == null) return;
            byte prof = _profile;
            if (CurrentActiveProfile() == prof) { PushWantedDpi(); return; }   // already active
            DeviceResult r = await RunOnDeviceAsync("activate-selected", delegate(Rz2.IRzDevice dev)
            {
                return dev.SetActiveProfile(prof) ? DeviceResult.Success("done") : DeviceResult.Fail("activation refused");
            });
            if (!r.Ok)
            {
                _status.Text = r.Message == "activation refused"
                    ? "Activation refused (the mouse may be asleep). The tabs still edit profile " + prof + " - wake it and press Reconnect."
                    : "Activation failed: " + r.Message;
                return;
            }
            // The active profile is known (we just set it): refresh the [active] markers now
            // instead of waiting for the next device poll.
            _activeProfile = prof;
            _loading = true;
            for (int i = 0; i < _profileIds.Count && i < _profiles.Items.Count; i++)
            {
                byte pid = _profileIds[i];
                _profiles.Items[i] = pid + ": " + DisplayName(pid) + (pid == prof ? "   [active]" : "");
            }
            _loading = false;
            PushWantedDpi();
        }

        // Fresh id list straight from the device (the cached list can be stale after sleep).
        List<byte> FreshIdsCore(Rz2.IRzDevice dev)
        {
            List<byte> ids = new List<byte>();
            if (dev == null) return ids;
            byte[] r = dev.Transact(0x05, 0x81, new byte[80], 80);
            if (r == null || r[0] != 0x02) return ids;
            for (int i = 9; i < 88; i++)
            {
                byte id = r[i];
                if (id == 0) break;
                ids.Add(id);
            }
            return ids;
        }

        List<byte> FreshIds()
        {
            return FreshIdsCore(_dev);
        }

        int FreshCount()
        {
            byte[] r = Tx(0x05, 0x80, new byte[1], 0x01);
            return (r != null && r[0] == 0x02) ? r[8] : -1;
        }

        byte FreeIdIn(List<byte> ids)
        {
            byte id = 1;
            while (ids.Contains(id)) id++;
            return id;
        }
        async void NewProfile()
        {
            if (_dev == null) return;
            int max = 0;
            byte id = 0;
            string status = "";
            DeviceResult r = await RunOnDeviceAsync("new-profile", delegate(Rz2.IRzDevice dev)
            {
                max = 5;
                try { int m = dev.MaxProfiles(); if (m > 0) max = m; } catch { }
                List<byte> ids = FreshIdsCore(dev);
                if (ids.Count == 0) { status = "no-list"; return DeviceResult.Success("done"); }
                if (ids.Count >= max) { status = "full"; return DeviceResult.Success("done"); }
                id = FreeIdIn(ids);
                if (!dev.CreateProfile(id)) { status = "create-failed"; return DeviceResult.Success("done"); }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            if (status == "no-list")
            {
                MessageBox.Show("The mouse did not report its profile list (asleep or held by Synapse). " +
                    "Move the mouse and try again - creating a profile now would fall back to id 1 and overwrite it.");
                return;
            }
            if (status == "full") { MessageBox.Show("All " + max + " profile slots are in use."); return; }
            if (status == "create-failed") { MessageBox.Show("Could not create profile " + id + "."); return; }
            // Instant visual feedback: append the row and select it now; LoadProfiles re-reads the
            // device for names/order in the background.
            _loading = true;
            if (!_profileIds.Contains(id)) { _profileIds.Add(id); _profiles.Items.Add(id + ": " + DisplayName(id)); }
            int ix = _profileIds.IndexOf(id);
            if (ix >= 0) _profiles.SelectedIndex = ix;
            _loading = false;
            if (ix >= 0) SelectProfile();
            LoadProfiles();
        }

        async void CloneProfile()
        {
            if (_dev == null) return;
            byte src = _profile;
            // A stale cached id must not be reused for the new profile (captured on the UI thread).
            List<byte> avoid = new List<byte>(_profileIds);
            int max = 0;
            byte id = 0;
            int fail = 0;
            string status = "";
            DeviceResult r = await RunOnDeviceAsync("clone-profile", delegate(Rz2.IRzDevice dev)
            {
                max = 5;
                try { int m = dev.MaxProfiles(); if (m > 0) max = m; } catch { }
                List<byte> fids = FreshIdsCore(dev);
                if (fids.Count == 0) { status = "no-list"; return DeviceResult.Success("done"); }
                if (fids.Count >= max) { status = "full"; return DeviceResult.Success("done"); }
                List<KeyValuePair<byte, byte[]>> m0 = dev.ReadMappings(src, 0);
                List<KeyValuePair<byte, byte[]>> m1 = dev.ReadMappings(src, 1);
                if (m0 == null || m1 == null) { status = "no-read"; return DeviceResult.Success("done"); }
                ushort[] dpi = dev.GetDpi(src);
                int poll = dev.GetPollRate(src);
                string name = dev.GetProfileName(src) ?? "";
                id = FreeIdIn(fids);
                while (avoid.Contains(id)) id++;
                if (!dev.CreateProfile(id)) { status = "create-failed"; return DeviceResult.Success("done"); }
                int ok0 = WriteRecordsCore(dev, id, 0, m0);
                int ok1 = WriteRecordsCore(dev, id, 1, m1);
                if (ok0 < m0.Count) fail++;
                if (ok1 < m1.Count) fail++;
                if (dpi != null && dpi.Length >= 2) { try { dev.SetDpi(id, dpi[0], dpi[1]); } catch { } }
                if (poll > 0) { try { dev.SetPollRate(id, (ushort)poll); } catch { } }
                try { dev.SetProfileName(id, name + " copy", null); } catch { }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            if (status == "no-list")
            {
                MessageBox.Show("The mouse did not report its profile list (asleep or held by Synapse). " +
                    "Move the mouse and try again - cloning now would fall back to id 1 and overwrite it.");
                return;
            }
            if (status == "full") { MessageBox.Show("All " + max + " profile slots are in use."); return; }
            if (status == "no-read") { MessageBox.Show("Could not read the source profile."); return; }
            if (status == "create-failed") { MessageBox.Show("Could not create profile " + id + "."); return; }
            int wantedDpi;
            if (_dpiWanted.TryGetValue(src, out wantedDpi)) { _dpiWanted[id] = wantedDpi; SaveDpiWanted(); }
            // Instant visual feedback: append the row and select it now; LoadProfiles re-reads the
            // device for names/order in the background.
            _loading = true;
            if (!_profileIds.Contains(id)) { _profileIds.Add(id); _profiles.Items.Add(id + ": " + DisplayName(id)); }
            int cix = _profileIds.IndexOf(id);
            if (cix >= 0) _profiles.SelectedIndex = cix;
            _loading = false;
            if (cix >= 0) SelectProfile();
            LoadProfiles();
            MessageBox.Show("Cloned into profile " + id + (fail > 0 ? " (some records failed)." : "."));
        }

        // Thread-agnostic record writer (the clone runs it on the worker).
        int WriteRecordsCore(Rz2.IRzDevice dev, byte profileId, byte mode, List<KeyValuePair<byte, byte[]>> recs)
        {
            int ok = 0;
            foreach (KeyValuePair<byte, byte[]> kv in recs)
            {
                byte[] d = kv.Value;
                byte type = d[0];
                byte[] data = new byte[d.Length - 1];
                Array.Copy(d, 1, data, 0, data.Length);
                byte[] args;
                if (type == 0 || data.Length == 0) args = new byte[] { profileId, kv.Key, mode };
                else
                {
                    args = new byte[5 + data.Length];
                    args[0] = profileId; args[1] = kv.Key; args[2] = mode; args[3] = type; args[4] = (byte)data.Length;
                    Array.Copy(data, 0, args, 5, data.Length);
                }
                byte[] r = dev.Transact(0x02, 0x0C, args, (byte)args.Length);
                if (r != null && r[0] == 0x02) ok++;
                Thread.Sleep(35);
            }
            return ok;
        }

        // Returns "device", "local" or "none".
        string RenameCore(byte id, string want)
        {
            if (_dev == null) return "none";
            bool storedOnDevice = false;
            try
            {
                byte[] guid = null;
                try { guid = _dev.GetProfileGuid(id); } catch { }
                if (_dev.SetProfileName(id, want, guid))
                {
                    string back = null;
                    try { back = _dev.GetProfileName(id); } catch { }
                    storedOnDevice = back == want;
                }
            }
            catch { }
            // The mouse only keeps names in areas Synapse allocated; remember the rest locally.
            if (storedOnDevice) _localNames.Remove(id);
            else if (want.Length > 0) _localNames[id] = want;
            SaveLocalNames();
            LoadProfiles();
            return storedOnDevice ? "device" : (want.Length > 0 ? "local" : "none");
        }

        async void RenameProfile()
        {
            if (_dev == null) return;
            byte id = _profile;
            string want = (_nameBox.Text ?? "").Trim();
            string stored = "";
            DeviceResult r = await RunOnDeviceAsync("rename-profile", delegate(Rz2.IRzDevice dev)
            {
                try
                {
                    byte[] guid = null;
                    try { guid = dev.GetProfileGuid(id); } catch { }
                    if (dev.SetProfileName(id, want, guid))
                    {
                        string back = null;
                        try { back = dev.GetProfileName(id); } catch { }
                        if (back == want) stored = "device";
                    }
                }
                catch { }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            // The mouse only keeps names in areas Synapse allocated; remember the rest locally.
            if (stored == "device") _localNames.Remove(id);
            else if (want.Length > 0) _localNames[id] = want;
            SaveLocalNames();
            // Instant visual feedback: the combo row, name box and banners use the cached names.
            int rix = _profileIds.IndexOf(id);
            if (rix >= 0)
            {
                _loading = true;
                _profiles.Items[rix] = id + ": " + DisplayName(id) + (id == CurrentActiveProfile() ? "   [active]" : "");
                _loading = false;
                SelectProfile();
            }
            LoadProfiles();
            if (stored != "device" && want.Length > 0)
                MessageBox.Show("The mouse does not keep a name for this profile, so the name is remembered " +
                    "on this PC only (shown with \"(local)\").");
        }

        async void DeleteProfile()
        {
            if (_dev == null) return;
            if (_profileIds.Count <= 1) { MessageBox.Show("At least one profile must stay."); return; }
            if (MessageBox.Show("Delete profile " + _profile + "?", "Confirm", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            byte prof = _profile;
            DeviceResult r = await RunOnDeviceAsync("delete-profile", delegate(Rz2.IRzDevice dev)
            {
                return dev.DeleteProfile(prof) ? DeviceResult.Success("done") : DeviceResult.Fail("delete refused");
            });
            if (!r.Ok) { MessageBox.Show(r.Message == "delete refused" ? "Delete refused." : "Error: " + r.Message); return; }
            _localNames.Remove(prof); SaveLocalNames();
            _dpiWanted.Remove(prof); SaveDpiWanted();
            // Instant visual feedback: drop the row and move the selection to a neighbour now;
            // LoadProfiles re-reads the device in the background.
            _loading = true;
            int dix = _profileIds.IndexOf(prof);
            if (dix >= 0)
            {
                _profileIds.RemoveAt(dix);
                _profiles.Items.RemoveAt(dix);
            }
            if (_profiles.Items.Count > 0)
            {
                int nsel = Math.Max(0, Math.Min(dix, _profiles.Items.Count - 1));
                _profiles.SelectedIndex = nsel;
            }
            _loading = false;
            SelectProfile();
            LoadProfiles();
        }

        void ResetDefaults()
        {
            if (_dev == null) return;
            if (MessageBox.Show("Overwrite the mappings of profile " + _profile + " with the Razer factory mapping?",
                "Reset", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            int ok = 0, fail = 0;
            for (int i = 0; i < _map.Count; i++)
            {
                byte[] rec = MapTable.FactoryRecord(MapTable.InputIds[i]);
                byte[] args;
                if (rec == null || rec.Length == 0)
                    args = new byte[] { _profile, MapTable.InputIds[i], _mode };
                else
                {
                    args = new byte[5 + rec.Length - 1];
                    args[0] = _profile; args[1] = MapTable.InputIds[i]; args[2] = _mode;
                    args[3] = rec[0]; args[4] = (byte)(rec.Length - 1);
                    Array.Copy(rec, 1, args, 5, rec.Length - 1);
                }
                byte[] r = Tx(0x02, 0x0C, args, (byte)args.Length);
                if (r != null && r[0] == 0x02) ok++; else fail++;
                Thread.Sleep(35);
            }
            LoadMappings();
            MessageBox.Show(ok + " record(s) reset" + (fail > 0 ? (", " + fail + " failed.") : "."));
        }

        void SaveProfileFile()
        {
            if (_dev == null) return;
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "Rz3 profile (*.rz3p)|*.rz3p|All files (*.*)|*.*";
            d.FileName = "profile_" + _profile + ".rz3p";
            if (d.ShowDialog() != DialogResult.OK) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("RZ3PROFILE 1");
                sb.AppendLine("NAME=" + (_dev.GetProfileName(_profile) ?? ""));
                ushort[] dpiNow = _dev.GetDpi(_profile);
                if (dpiNow != null && dpiNow.Length >= 2) sb.AppendLine("DPI=" + dpiNow[0] + "," + dpiNow[1]);
                sb.AppendLine("POLL=" + _dev.GetPollRate(_profile));
                int want;
                if (_dpiWanted.TryGetValue(_profile, out want)) sb.AppendLine("WANTDPI=" + want);
                foreach (int mode in new int[] { 0, 1 })
                {
                    List<KeyValuePair<byte, byte[]>> recs = _dev.ReadMappings(_profile, (byte)mode);
                    if (recs == null) continue;
                    foreach (KeyValuePair<byte, byte[]> kv in recs)
                    {
                        List<string> parts = new List<string>();
                        parts.Add(kv.Key.ToString("x2"));
                        foreach (byte b in kv.Value) parts.Add(b.ToString("x2"));
                        sb.AppendLine("M" + mode + "=" + string.Join(" ", parts.ToArray()));
                    }
                }
                File.WriteAllText(d.FileName, sb.ToString(), Encoding.ASCII);
                MessageBox.Show("Saved: " + d.FileName);
            }
            catch (Exception ex) { MessageBox.Show("Error: " + ex.Message); }
        }

        void LoadProfileFile()
        {
            if (_dev == null) return;
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "Rz3 profile (*.rz3p)|*.rz3p|All files (*.*)|*.*";
            if (d.ShowDialog() != DialogResult.OK) return;
            string[] lines = File.ReadAllLines(d.FileName, Encoding.ASCII);
            string name = null;
            int dpiX = 0, dpiY = 0, poll = 0;
            List<byte[]> m0 = new List<byte[]>(), m1 = new List<byte[]>();
            foreach (string line in lines)
            {
                if (line.StartsWith("NAME=")) name = line.Substring(5);
                else if (line.StartsWith("DPI="))
                {
                    string[] p = line.Substring(4).Split(',');
                    if (p.Length == 2) { int.TryParse(p[0], out dpiX); int.TryParse(p[1], out dpiY); }
                }
                else if (line.StartsWith("POLL=")) int.TryParse(line.Substring(5), out poll);
                else if (line.StartsWith("WANTDPI=")) int.TryParse(line.Substring(8), out dpiX);
                else if (line.StartsWith("M0=") || line.StartsWith("M1="))
                {
                    List<byte> bytes = new List<byte>();
                    foreach (string t in line.Substring(3).Split(' '))
                    {
                        byte v;
                        if (byte.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out v)) bytes.Add(v);
                    }
                    if (bytes.Count >= 2) (line.StartsWith("M0=") ? m0 : m1).Add(bytes.ToArray());
                }
            }
            if (MessageBox.Show("Apply this profile onto profile " + _profile + " (overwrites its mappings)?",
                "Load", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            int ok = 0;
            foreach (byte[] rec in m0) { if (WriteRaw(_profile, 0, rec)) ok++; Thread.Sleep(30); }
            foreach (byte[] rec in m1) { if (WriteRaw(_profile, 1, rec)) ok++; Thread.Sleep(30); }
            if (dpiX >= 100)
            {
                try { _dev.SetDpi(_profile, (ushort)dpiX, (ushort)Math.Max(100, dpiY)); } catch { }
                _dpiWanted[_profile] = dpiX; SaveDpiWanted();
            }
            if (poll > 0) { try { _dev.SetPollRate(_profile, (ushort)poll); } catch { } }
            if (!string.IsNullOrEmpty(name))
            {
                try
                {
                    byte[] guid = null;
                    try { guid = _dev.GetProfileGuid(_profile); } catch { }
                    _dev.SetProfileName(_profile, name, guid);
                }
                catch { }
            }
            LoadMappings();
            MessageBox.Show(ok + " record(s) restored.");
        }

        // rec = [inputId, outType, data...]; rebuilt into a device record for one profile/mode.
        bool WriteRaw(byte profileId, byte mode, byte[] rec)
        {
            if (rec.Length < 2) return false;
            byte[] data = new byte[rec.Length - 2];
            Array.Copy(rec, 2, data, 0, data.Length);
            byte[] args;
            if (rec[1] == 0 || data.Length == 0) args = new byte[] { profileId, rec[0], mode };
            else
            {
                args = new byte[5 + data.Length];
                args[0] = profileId; args[1] = rec[0]; args[2] = mode; args[3] = rec[1]; args[4] = (byte)data.Length;
                Array.Copy(data, 0, args, 5, data.Length);
            }
            byte[] r = Tx(0x02, 0x0C, args, (byte)args.Length);
            return r != null && r[0] == 0x02;
        }

        // ---------------- settings ----------------
        // Writes NEXT PROFILE into the bottom profile button of EVERY profile on the device (both
        // layers). Each profile's button points at the next one, so the chain wraps across the
        // whole set instead of stalling. Writing only the selected profile - or leaving the button
        // on "cycle" (05), which this firmware runs as first<->last - is what made the cycle get
        // stuck between two profiles.
        async void AssignProfileCycle()
        {
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            int ok = 0;
            int total = 0;
            int count = 0;
            DeviceResult r = await RunOnDeviceAsync("assign-profile-next", delegate(Rz2.IRzDevice dev)
            {
                List<byte> ids = FreshIdsCore(dev);
                if (ids == null || ids.Count == 0)
                    return DeviceResult.Fail("The profile list could not be read - move the mouse and try again.");
                count = ids.Count;
                foreach (byte pid in ids)
                {
                    for (int mode = 0; mode < 2; mode++)
                    {
                        total++;
                        // record: [profile, input 0x0E, layer, type 0x07 (Profile), len 1, data 0x04 (Next)]
                        byte[] args = new byte[] { pid, 0x0E, (byte)mode, 0x07, 0x01, 0x04 };
                        byte[] resp = dev.Transact(0x02, 0x0C, args, (byte)args.Length);
                        if (resp != null && resp[0] == 0x02) ok++;
                        Thread.Sleep(60);
                    }
                }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            LoadMappings();
            MessageBox.Show(ok == total
                ? "Done: in all " + count + " profile(s) the bottom button now sends NEXT PROFILE (both layers) - the chain wraps around."
                : ok + "/" + total + " write(s) accepted - check the profile button.");
        }

        void ApplyProfileSettings() { ApplyProfileSettings(false); }
        async void ApplyProfileSettings(bool quiet) { await ApplyProfileSettingsCore(quiet); }

        string _lastApply;

        // Lab (sync) path: the pre-1.4 body, with the clutch write through the shared core.
        void ApplyProfileSettingsRaw(bool quiet)
        {
            if (_dev == null) { if (!quiet) MessageBox.Show("Device not connected."); return; }
            // DPI and polling are addressed by profile id now, so the active profile is not touched.
            int verified = -1;
            int pollBack = 0;
            int hz = 0;
            int clutch = 0;
            try
            {
                ushort v = (ushort)_dpi.Value;
                ushort[] cur = _dev.GetDpi(_profile);
                if (cur != null && cur[0] == v) verified = v;      // nothing to do
                for (int attempt = 0; attempt < 3 && verified < 0; attempt++)
                {
                    if (!_dev.SetDpi(_profile, v, v)) { Thread.Sleep(120); continue; }
                    Thread.Sleep(60);
                    ushort[] back = _dev.GetDpi(_profile);
                    if (back != null && back.Length >= 2 && back[0] == v) verified = back[0];
                    else Thread.Sleep(120);
                }
                if (int.TryParse(_poll.SelectedItem as string, out hz))
                {
                    bool wrote = _dev.SetPollRate(_profile, (ushort)hz);
                    Thread.Sleep(60);
                    bool hsBack;
                    pollBack = _dev.GetPollRateEx(_profile, out hsBack);
                    if (!wrote) pollBack = _dev.GetPollRateEx(_profile, out hsBack);
                }
                _dev.SetDebounce((byte)_debounce.Value);
                clutch = ApplyClutchDpi();
            }
            catch (Exception ex) { if (!quiet) MessageBox.Show("Error: " + ex.Message); return; }
            FinishProfileSettingsUi(quiet, verified, pollBack, hz, clutch);
        }

        // UI tail shared by the raw and async paths (UI thread).
        void FinishProfileSettingsUi(bool quiet, int verified, int pollBack, int hz, int clutch)
        {
            if (verified > 0) { _dpiWanted[_profile] = verified; SaveDpiWanted(); }
            // Show what the device really holds for this profile.
            if (verified > 0) _dpi.Value = verified;
            if (pollBack > 0)
            {
                int ix = _poll.Items.IndexOf(pollBack.ToString());
                if (ix >= 0) _poll.SelectedIndex = ix;
            }
            LoadProfileSettings();
            RefreshPollLabel();

            string clutchNote = "";
            if (clutch > 0) clutchNote = ", clutch " + clutch + " dpi";
            else if (clutch == ClutchNotDpi)
                clutchNote = "\n\nClutch DPI was not written: in profile " + _profile + " / " +
                    (_mode == 1 ? "Hypershift" : "normal") +
                    " layer the clutch button is not assigned to a DPI action. Set it to \"DPI action / DPI clutch\" on the Buttons tab first.";
            else if (clutch == ClutchUnconfirmed)
                clutchNote = "\n\nClutch DPI could not be confirmed (the mouse did not read back the new record). " +
                    "Move the mouse to wake it and press Apply again.";

            if (verified < 0)
            {
                string bad = "Profile " + _profile + ": the mouse did not take DPI " + _dpi.Value +
                    " (read-back differs). The value is remembered locally and pushed again when the profile is activated." + clutchNote;
                _lastApply = bad;
                if (!quiet) MessageBox.Show(bad);
                return;
            }
            string msg = "Profile " + _profile + " updated: DPI " + verified + ", polling " +
                (pollBack > 0 ? pollBack + " Hz" : "unchanged") + clutchNote +
                (clutchNote.Length == 0 || clutchNote.StartsWith(",") ? "." : "");
            if (pollBack > 0 && hz > 0 && pollBack != hz) msg += " The mouse refused the polling rate and kept " + pollBack + " Hz.";
            if (pollBack > 0)
            {
                byte raw = 0;
                try { raw = _dev.GetPollIdRaw(_profile); } catch { }
                int meas;
                msg += "\n\nFirmware id " + raw +
                    (_rateCal.TryGetValue(raw, out meas) ? (", last measured " + meas + " reports/s") : ", not measured yet") +
                    ".\nUse \"Measure current rate\" to verify with real reports.";
            }
            _lastApply = msg;
            if (!quiet) MessageBox.Show(msg);
        }

        // Awaitable core (1.8.1): SaveAll runs the same write quietly and reports once at the
        // end; the tab's own Apply button runs it with its dialog.
        async Task<DeviceResult> ApplyProfileSettingsCore(bool quiet)
        {
            if (_lab) { ApplyProfileSettingsRaw(quiet); return DeviceResult.Success("done"); }
            if (_dev == null) { if (!quiet) MessageBox.Show("Device not connected."); return DeviceResult.Fail("no device"); }
            ushort v = (ushort)_dpi.Value;
            string pollText = _poll.SelectedItem as string;
            byte debounceVal = (byte)_debounce.Value;
            int ci = ClutchIndex;
            bool clutchDirty = ci >= 0 && ci < _dirty.Length && _dirty[ci];
            int verified = -1, pollBack = 0, hz = 0, clutch = 0;
            DeviceResult r = await RunOnDeviceAsync("apply-profile-settings", delegate(Rz2.IRzDevice dev)
            {
                try
                {
                    ushort[] cur = dev.GetDpi(_profile);
                    if (cur != null && cur[0] == v) verified = v;      // nothing to do
                    for (int attempt = 0; attempt < 3 && verified < 0; attempt++)
                    {
                        if (!dev.SetDpi(_profile, v, v)) { Thread.Sleep(120); continue; }
                        Thread.Sleep(60);
                        ushort[] back = dev.GetDpi(_profile);
                        if (back != null && back.Length >= 2 && back[0] == v) verified = back[0];
                        else Thread.Sleep(120);
                    }
                    if (int.TryParse(pollText, out hz))
                    {
                        bool wrote = dev.SetPollRate(_profile, (ushort)hz);
                        Thread.Sleep(60);
                        bool hsBack;
                        pollBack = dev.GetPollRateEx(_profile, out hsBack);
                        if (!wrote) pollBack = dev.GetPollRateEx(_profile, out hsBack);
                    }
                    dev.SetDebounce(debounceVal);
                    clutch = ApplyClutchDpiCore(dev, _profile, _mode, v, ReadClutchRecordCore(dev, _profile, _mode), clutchDirty);
                }
                catch (Exception ex) { return DeviceResult.Fail(ex.Message); }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { if (!quiet) MessageBox.Show("Error: " + r.Message); return r; }
            // Clutch bookkeeping that used to happen inline (UI thread).
            if (clutch > 0 && ci >= 0)
            {
                if (ci < _dirty.Length) _dirty[ci] = false;
                MapEntry row = ci < _map.Count ? _map[ci] : null;
                if (row != null)
                {
                    row.OutType = OutTypes.Sensitivity;
                    row.Data = new byte[] { 0x05, (byte)(clutch >> 8), (byte)clutch, (byte)(clutch >> 8), (byte)clutch };
                    row.Mode = _mode;
                }
            }
            FinishProfileSettingsUi(quiet, verified, pollBack, hz, clutch);
            return DeviceResult.Success("done");
        }

        // Scroll mode and smart reel are not alternatives: smart reel is the automatic switch to
        // free spin while scrolling fast, so it only matters on top of Tactile / Micro tactile.
        // Number of buttons (any layer) currently assigned to the scroll-mode toggle.
        // While such an assignment exists the firmware ignores smart reel.
        int _lastToggleCount;

        int CountModeToggle()
        {
            if (_lab || _worker == null) return CountModeToggleRaw();
            BeginCountModeToggleAsync();
            return _lastToggleCount;
        }

        // Lab switches keep the synchronous count (raw _dev).
        int CountModeToggleRaw()
        {
            int n = 0;
            if (_dev == null) return 0;
            foreach (byte mode in new byte[] { 0, 1 })
            {
                List<KeyValuePair<byte, byte[]>> recs = _dev.ReadMappings(_profile, mode);
                if (recs == null) continue;
                foreach (KeyValuePair<byte, byte[]> kv in recs)
                    if (kv.Value.Length > 0 && kv.Value[0] == OutTypes.ScrollMode) n++;
            }
            return n;
        }

        async void BeginCountModeToggleAsync()
        {
            byte prof = _profile;
            int n = 0;
            DeviceResult r = await RunOnDeviceAsync("count-mode-toggle", delegate(Rz2.IRzDevice dev)
            {
                foreach (byte mode in new byte[] { 0, 1 })
                {
                    List<KeyValuePair<byte, byte[]>> recs = dev.ReadMappings(prof, mode);
                    if (recs == null) continue;
                    foreach (KeyValuePair<byte, byte[]> kv in recs)
                        if (kv.Value.Length > 0 && kv.Value[0] == OutTypes.ScrollMode) n++;
                }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) return;
            _lastToggleCount = n;
            if (_clearToggle != null)
            {
                _clearToggle.Visible = n > 0;
                _clearToggle.Text = "Clear " + n + " scroll-mode switch assignment(s)";
            }
        }

        async void ClearModeToggle()
        {
            if (_dev == null) return;
            byte prof = _profile;
            int cleared = 0;
            DeviceResult r = await RunOnDeviceAsync("clear-mode-toggle", delegate(Rz2.IRzDevice dev)
            {
                foreach (byte mode in new byte[] { 0, 1 })
                {
                    List<KeyValuePair<byte, byte[]>> recs = dev.ReadMappings(prof, mode);
                    if (recs == null) continue;
                    foreach (KeyValuePair<byte, byte[]> kv in recs)
                    {
                        if (kv.Value.Length == 0 || kv.Value[0] != OutTypes.ScrollMode) continue;
                        byte[] args = new byte[] { prof, kv.Key, mode };
                        byte[] resp = dev.Transact(0x02, 0x0C, args, (byte)args.Length);
                        if (resp != null && resp[0] == 0x02) cleared++;
                        Thread.Sleep(60);
                    }
                }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            LoadMappings();
            UpdateScrollUi();
            MessageBox.Show(cleared + " scroll-mode switch assignment(s) cleared. Smart reel works again.");
        }

        // Scroll mode and smart reel are not alternatives: smart reel is the automatic switch to
        // free spin while scrolling fast, so it only matters on top of Tactile / Micro tactile.
        void UpdateScrollUi()
        {
            int mode = _scrollMode.SelectedIndex;
            bool free = mode == 1;
            int toggles = CountModeToggle();
            _smartReelOn.Enabled = !free;
            _smartReel.Enabled = !free && _smartReelOn.Checked;
            _accelLevel.Enabled = _scrollAccel.Checked;
            _clearToggle.Visible = toggles > 0;
            _clearToggle.Text = "Clear " + toggles + " scroll-mode switch assignment(s)";
            if (free)
                _scrollHint.Text = "Free spin is always on; Smart reel has no effect here.";
            else if (_smartReelOn.Checked)
                _scrollHint.Text = "Tactile stays the base mode: while you scroll fast the wheel switches to free spin " +
                                   "and falls back when you slow down.";
            else
                _scrollHint.Text = "Smart reel is off: the wheel keeps the selected notched mode.";
            if (toggles > 0)
                _scrollHint.Text += "\nFirmware note: a button is bound to the scroll-mode switch, and while that " +
                                    "binding exists the mouse ignores Smart reel.";
        }


        async void ApplyScroll() { await ApplyScrollCore(false); }

        // Awaitable core (1.8.1): SaveAll runs the same write quietly and reports once at the
        // end; the tab's own Apply button runs it with its dialog.
        async Task<DeviceResult> ApplyScrollCore(bool quiet)
        {
            if (_dev == null) { if (!quiet) MessageBox.Show("Device not connected."); return DeviceResult.Fail("no device"); }
            int mode = Math.Max(0, _scrollMode.SelectedIndex);
            bool free = mode == 1;
            byte thr = (byte)_smartReel.Value;
            bool srOn = _smartReelOn.Checked;
            bool accel = _scrollAccel.Checked;
            byte accelLevel = (byte)_accelLevel.Value;
            int modeBack = -1;
            bool srBack = false;
            DeviceResult r = await RunOnDeviceAsync("apply-scroll", delegate(Rz2.IRzDevice dev)
            {
                dev.SetScrollMode3((byte)mode);
                if (!free)
                {
                    dev.SetSmartReelThreshold(thr);
                    dev.SetSmartReel(srOn);
                }
                dev.SetScrollAccel(accel);
                dev.SetScrollAccelLevel(accelLevel);
                modeBack = dev.GetScrollMode3();
                srBack = dev.GetSmartReel();
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { if (!quiet) MessageBox.Show("Error: " + r.Message); return r; }
            if (!quiet)
                MessageBox.Show("Scroll settings written.\n\nRead back: mode " +
                    (modeBack == 1 ? "Free spin" : modeBack == 2 ? "Micro tactile" : "Tactile") +
                    ", smart reel " + (srBack ? "on" : "off") + ".");
            return DeviceResult.Success("done");
        }

        // ApplyPower() (the old Device > Power sub-tab's write path, without read-back) is gone:
        // 1.8.0 merged that sub-tab into "Power & battery", whose Apply button calls the
        // verifying ApplyPowerTab() instead.

        // =====================================================================================
        // Lighting: one record per profile, addressed by the slot byte (docs/RGB-MEKENIZMA.md)
        // =====================================================================================

        string RgbConfigPath
        {
            get { return AppPaths.StateFile("rz3_rgb.json"); }
        }

        byte SelectedZone()
        {
            if (_zone == null) return 0;
            switch (_zone.SelectedIndex)
            {
                case 1: return 0x01;
                case 2: return 0x04;
                case 3: return 0x0A;
                default: return 0x00;   // all zones
            }
        }

        static string ZoneName(byte z)
        {
            switch (z)
            {
                case 0x01: return "scroll wheel";
                case 0x04: return "logo";
                case 0x0A: return "base light";
            }
            return "zone 0x" + z.ToString("x2");
        }

        void SetColour(byte r, byte g, byte b)
        {
            _effectColor = Color.FromArgb(r, g, b);
            if (!_rgbLoading) _rgbDirty = true;
            if (_colorBtn != null) _colorBtn.BackColor = _effectColor;
        }

        static int ClampByte(int v) { return v < 0 ? 0 : (v > 255 ? 255 : v); }

        // The effect record the current controls describe, exactly as it goes to the firmware.
        // Null means "custom frame", which is painted with a 39-byte report instead.
        byte[] BuildEffectPayload()
        {
            byte r = _effectColor.R, g = _effectColor.G, b = _effectColor.B;
            byte rate = (byte)ClampByte((int)_effRate.Value);
            switch (_effect.SelectedIndex)
            {
                case 0: return new byte[] { 0x00, 0x00, 0x00, 0x00 };
                case 1: return new byte[] { 0x01, 0x00, 0x00, 0x01, r, g, b };
                case 2: return new byte[] { 0x02, 0x01, rate, 0x01, r, g, b };
                case 3: return new byte[] { 0x02, 0x00, rate, 0x00 };
                case 4: return new byte[] { 0x03, 0x00, 0x00, 0x00 };
                case 5: return new byte[] { 0x04, (byte)_dir.SelectedIndex, 0x28, 0x00 };
                case 6: return new byte[] { 0x05, 0x00, rate, 0x01, r, g, b };
                default: return null;   // custom frame
            }
        }

        byte[] BuildSingleColourFrame()
        {
            byte[] rgb = new byte[39];
            for (int i = 0; i < 13; i++)
            {
                rgb[i * 3] = _effectColor.R;
                rgb[i * 3 + 1] = _effectColor.G;
                rgb[i * 3 + 2] = _effectColor.B;
            }
            return rgb;
        }

        // A read record is [00, zone, effect, p1, p2, p3, r, g, b]; a write payload is
        // [effect, p1, p2, p3(, r, g, b)], so the payload starts at index 2 of the record.
        static bool SameEffect(byte[] live, byte[] payload)
        {
            if (live == null || payload == null || payload.Length < 4) return false;
            if (live.Length < payload.Length + 2) return false;
            for (int i = 0; i < payload.Length; i++) if (live[i + 2] != payload[i]) return false;
            return true;
        }

        static bool SameRecord(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length < 9 || b.Length < 9) return false;
            for (int i = 2; i < 9; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // Shows a firmware record ([00, zone, effect, p1, p2, p3, r, g, b]) in the controls.
        void ApplyRecordToUi(byte[] rec, int brightness)
        {
            if (rec == null || rec.Length < 9) return;
            bool prev = _rgbLoading;
            _rgbLoading = true;
            try
            {
                byte fx = rec[2];
                if (fx == 0x00) _effect.SelectedIndex = 0;
                else if (fx == 0x01) { _effect.SelectedIndex = 1; SetColour(rec[6], rec[7], rec[8]); }
                else if (fx == 0x02)
                {
                    if (rec[3] == 0x01) { _effect.SelectedIndex = 2; SetColour(rec[6], rec[7], rec[8]); _effRate.Value = ClampByte(rec[4]); }
                    else { _effect.SelectedIndex = 3; _effRate.Value = ClampByte(rec[4]); }
                }
                else if (fx == 0x03) _effect.SelectedIndex = 4;
                else if (fx == 0x04) { _effect.SelectedIndex = 5; _dir.SelectedIndex = Math.Min(2, (int)rec[3]); }
                else if (fx == 0x05) { _effect.SelectedIndex = 6; SetColour(rec[6], rec[7], rec[8]); _effRate.Value = Math.Max(1, ClampByte(rec[4])); }
                else if (fx == 0x08) _effect.SelectedIndex = 7;
                else _effect.SelectedIndex = 0;
                if (brightness >= 0 && brightness <= 100) _bright.Value = brightness;
            }
            finally { _rgbLoading = prev; }
        }

        // Keeps the Lighting tab in step with the selected profile: the record it shows is the
        // one stored in that profile, whether or not it is the active one.
        void RefreshLightingTab() { RefreshLightingTab(++_selectGen); }

        void RefreshLightingTab(int gen)
        {
            if (_rgbEditing == null) return;
            int act = CurrentActiveProfile();
            string name = DisplayName(_profile);
            _rgbEditing.Text = "profile " + _profile + " - " + name +
                (act == _profile ? "   [active]" : act > 0 ? "   (not active)" : "");
            _battEditing = _profile;
            UpdateBatteryNotes();
            if (_rgbBanner != null)
                _rgbBanner.Text = "Stored inside profile " + _profile + "  -  the mouse keeps one lighting record per profile";
            if (_lab) { RefreshLightingTabRaw(); return; }
            if (_worker == null) { _rgbStatus.Text = "No device."; return; }
            BeginRefreshLightingTabAsync(gen);
        }

        // Lab switches keep the synchronous read (raw _dev).
        void RefreshLightingTabRaw()
        {
            if (_rgbEditing == null) return;
            if (_dev == null) { _rgbStatus.Text = "No device."; return; }
            byte zoneSel = SelectedZone();
            byte zone = zoneSel == 0 ? (byte)0x01 : zoneSel;
            byte[] rec = _dev.GetEffect(_profile, zone);
            int br = _dev.GetBrightness(_profile, zone);
            if (rec == null) { _rgbStatus.Text = "No answer from the mouse (asleep or busy)."; return; }
            string mixed = "";
            if (zoneSel == 0)
            {
                int diff = 0;
                foreach (byte z in LightZones)
                {
                    byte[] r2 = _dev.GetEffect(_profile, z);
                    if (r2 != null && !SameRecord(rec, r2)) diff++;
                    Thread.Sleep(25);
                }
                if (diff > 0) mixed = "   (zones differ - All zones writes one setting to all three)";
            }
            ApplyLightingTabUi(rec, br, zone, mixed);
        }

        async void BeginRefreshLightingTabAsync(int gen)
        {
            byte prof = _profile;
            byte zoneSel = SelectedZone();
            byte zone = zoneSel == 0 ? (byte)0x01 : zoneSel;
            byte[] rec = null;
            int br = -1;
            string mixed = "";
            DeviceResult r = await RunOnDeviceAsync("read-lighting-record", delegate(Rz2.IRzDevice dev)
            {
                rec = dev.GetEffect(prof, zone);
                br = dev.GetBrightness(prof, zone);
                if (rec != null && zoneSel == 0)
                {
                    int diff = 0;
                    foreach (byte z in LightZones)
                    {
                        byte[] r2 = dev.GetEffect(prof, z);
                        if (r2 != null && !SameRecord(rec, r2)) diff++;
                    }
                    if (diff > 0) mixed = "   (zones differ - All zones writes one setting to all three)";
                }
                return DeviceResult.Success("done");
            });
            if (gen != _selectGen) return;
            if (!r.Ok) return;
            // The user has pending lighting edits: a landing refresh must not repaint the effect
            // controls over them.
            if (_rgbDirty) return;
            ApplyLightingTabUi(rec, br, zone, mixed);
        }

        void ApplyLightingTabUi(byte[] rec, int br, byte zone, string mixed)
        {
            if (rec == null) { _rgbStatus.Text = "No answer from the mouse (asleep or busy)."; return; }
            ApplyRecordToUi(rec, br);
            _rgbStatus.Text = "Read " + ZoneName(zone) + " from profile " + _profile + mixed;
        }

        // Stores the state as "what Rz3 wants" for this profile; Dominant mode replays it.
        void RememberDesired(byte zoneSel, byte[] payload, int brightness)
        {
            Dictionary<byte, RgbState> map;
            if (!_rgbDesired.TryGetValue(_profile, out map))
            {
                map = new Dictionary<byte, RgbState>();
                _rgbDesired[_profile] = map;
            }
            foreach (byte z in LightZones)
            {
                if (zoneSel != 0 && z != zoneSel) continue;
                RgbState s = new RgbState();
                s.Payload = payload == null ? new byte[] { 0x08, 0x00, 0x00, 0x00 } : (byte[])payload.Clone();
                s.Brightness = brightness;
                map[z] = s;
            }
        }

        // Device part of ApplyLighting: writes the zones and reads them back. Thread-agnostic, so
        // the normal mode runs it on the worker while the lab switches run it with the raw device.
        void LightingWriteCore(Rz2.IRzDevice dev, byte slot, byte zoneSel, byte[] payload, byte[] frame,
            int brightness, int skipZones, out int ok, out int bad, out int confirmed, out string missing)
        {
            ok = 0; bad = 0; confirmed = 0; missing = "";
            foreach (byte z in LightZones)
            {
                if (zoneSel != 0 && z != zoneSel) continue;
                // 1.7.0: an LED owned by the battery ramp is not this tab's to write. Writing it here
                // would wipe the battery colour and force the battery writer to re-assert it - the
                // "LED fades by itself" pump. The UI already disables these zones; this is the
                // second line of defence for "All zones".
                if (BatteryDriver.Owns(skipZones, z)) continue;
                bool written = payload == null
                    ? dev.CustomFrame(slot, frame)
                    : dev.SetEffect(slot, z, payload);
                bool dim = dev.SetBrightness(slot, z, (byte)brightness);
                if (written && dim) ok++; else bad++;
                Thread.Sleep(45);
            }
            // The acknowledgement only proves the command arrived; read the record back.
            foreach (byte z in LightZones)
            {
                if (zoneSel != 0 && z != zoneSel) continue;
                if (BatteryDriver.Owns(skipZones, z)) continue;
                byte[] rec = dev.GetEffect(slot, z);
                bool good = rec != null && (payload == null ? rec[2] == 0x08 : SameEffect(rec, payload));
                if (good) confirmed++; else missing += " " + ZoneName(z);
                Thread.Sleep(30);
            }
        }

        // Zones the battery ramp owns right now (0 when the feature is off).
        int BatteryOwnedMask()
        {
            return (_rgbBattOn != null && _rgbBattOn.Checked) ? (_battZoneMask & 7) : 0;
        }

        // UI part of ApplyLighting (UI thread only).
        void FinishApplyLightingUi(byte slot, byte zoneSel, byte[] payload, int brightness,
            int ok, int bad, int confirmed, string missing)
        {
            _rgbDirty = false;   // the pending edits were consumed by this apply
            if (slot != RzDevice.LightSlotLive)
            {
                RememberDesired(zoneSel, payload, brightness);
                SaveRgbConfig();
            }
            string where = slot == RzDevice.LightSlotLive
                ? "the live LEDs (nothing stored)"
                : "profile " + _profile;
            _rgbStatus.Text = "Applied to " + where + ": " + confirmed + "/" + ok + " zone(s) read back" +
                (bad > 0 ? ", " + bad + " not acknowledged" : "");
            string msg = "Lighting applied to " + where + "." + Environment.NewLine + Environment.NewLine +
                "Zones written: " + ok + ", read back: " + confirmed +
                (bad > 0 ? ", not acknowledged: " + bad : "") +
                (missing.Length > 0 ? Environment.NewLine + "Not confirmed:" + missing : "");
            if (slot == RzDevice.LightSlotLive)
                msg += Environment.NewLine + Environment.NewLine +
                    "Live preview does not change the profile: switching profiles or restarting the mouse restores its stored colours.";
            if (!_quietApply) MessageBox.Show(msg);
        }

        // Lab switches keep the synchronous path (raw _dev).
        void ApplyLightingRaw()
        {
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            byte slot = (_rgbLive != null && _rgbLive.Checked) ? RzDevice.LightSlotLive : _profile;
            byte zoneSel = SelectedZone();
            byte[] payload = BuildEffectPayload();
            byte[] frame = payload == null ? BuildSingleColourFrame() : null;
            int brightness = Math.Max(0, Math.Min(100, _bright.Value));
            int ok, bad, confirmed;
            string missing;
            try
            {
                LightingWriteCore(_dev, slot, zoneSel, payload, frame, brightness, BatteryOwnedMask(), out ok, out bad, out confirmed, out missing);
            }
            catch (Exception ex) { MessageBox.Show("Error: " + ex.Message); return; }
            FinishApplyLightingUi(slot, zoneSel, payload, brightness, ok, bad, confirmed, missing);
        }

        async void ApplyLighting() { await ApplyLightingCore(false); }

        // Awaitable core (1.8.1): SaveAll runs the same write quietly and reports once at the
        // end; the tab's own Apply button runs it with its dialog.
        async Task<DeviceResult> ApplyLightingCore(bool quiet)
        {
            if (_lab) { ApplyLightingRaw(); return DeviceResult.Success("done"); }
            if (_dev == null) { if (!quiet) MessageBox.Show("Device not connected."); return DeviceResult.Fail("no device"); }
            byte slot = (_rgbLive != null && _rgbLive.Checked) ? RzDevice.LightSlotLive : _profile;
            byte zoneSel = SelectedZone();
            byte[] payload = BuildEffectPayload();
            byte[] frame = payload == null ? BuildSingleColourFrame() : null;
            int brightness = Math.Max(0, Math.Min(100, _bright.Value));
            int ok = 0, bad = 0, confirmed = 0;
            string missing = "";
            int skip = BatteryOwnedMask();
            DeviceResult r = await RunOnDeviceAsync("apply-lighting", delegate(Rz2.IRzDevice dev)
            {
                LightingWriteCore(dev, slot, zoneSel, payload, frame, brightness, skip, out ok, out bad, out confirmed, out missing);
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { if (!quiet) MessageBox.Show("Error: " + r.Message); return r; }
            FinishApplyLightingUi(slot, zoneSel, payload, brightness, ok, bad, confirmed, missing);
            return DeviceResult.Success("done");
        }

        async void ApplyPreset()
        {
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            if (_rgbPreset == null || _rgbPreset.SelectedIndex < 0 || _rgbPreset.SelectedIndex >= _rgbPresets.Count) return;
            RgbPreset p = _rgbPresets[_rgbPreset.SelectedIndex];
            byte slot = (_rgbLive != null && _rgbLive.Checked) ? RzDevice.LightSlotLive : _profile;
            byte zoneSel = SelectedZone();
            int ok = 0, bad = 0;
            int skip = BatteryOwnedMask();
            DeviceResult r = await RunOnDeviceAsync("apply-preset", delegate(Rz2.IRzDevice dev)
            {
                foreach (byte z in LightZones)
                {
                    if (zoneSel != 0 && z != zoneSel) continue;
                    if (BatteryDriver.Owns(skip, z)) continue;      // battery owns this LED
                    if (dev.SetEffect(slot, z, p.Payload)) ok++; else bad++;
                    if (p.Brightness >= 0) dev.SetBrightness(slot, z, (byte)Math.Min(100, p.Brightness));
                    Thread.Sleep(45);
                }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            byte[] rec = new byte[9];
            Array.Copy(p.Payload, 0, rec, 2, Math.Min(7, p.Payload.Length));
            ApplyRecordToUi(rec, p.Brightness);
            if (slot != RzDevice.LightSlotLive)
            {
                RememberDesired(zoneSel, p.Payload, p.Brightness);
                SaveRgbConfig();
            }
            _rgbStatus.Text = p.Name + " applied to profile " + _profile + " (" + ok + " zone(s)" +
                (bad > 0 ? ", " + bad + " failed" : "") + ")";
        }

        void SavePresetFromUi()
        {
            if (_rgbPresetName == null || _rgbPresetName.Text.Trim().Length == 0)
            {
                MessageBox.Show("Type a name next to the button first.");
                return;
            }
            byte[] payload = BuildEffectPayload();
            if (payload == null) payload = new byte[] { 0x08, 0x00, 0x00, 0x00 };
            RgbPreset p = new RgbPreset();
            p.Name = _rgbPresetName.Text.Trim();
            p.Payload = payload;
            p.Brightness = Math.Max(0, Math.Min(100, _bright.Value));
            // overwrite a preset with the same name instead of piling duplicates up
            for (int i = _rgbPresets.Count - 1; i >= 0; i--)
                if (string.Equals(_rgbPresets[i].Name, p.Name, StringComparison.OrdinalIgnoreCase)) _rgbPresets.RemoveAt(i);
            _rgbPresets.Add(p);
            _rgbPresetName.Text = "";
            SaveRgbConfig();
            FillPresetCombo();
            _rgbPreset.SelectedIndex = _rgbPreset.Items.Count - 1;
            _rgbStatus.Text = "Saved preset \"" + p.Name + "\".";
        }

        void FillPresetCombo()
        {
            if (_rgbPreset == null) return;
            string keep = _rgbPreset.SelectedItem as string;
            _rgbPreset.Items.Clear();
            foreach (RgbPreset p in _rgbPresets) _rgbPreset.Items.Add(p.Name);
            int ix = keep == null ? -1 : _rgbPreset.Items.IndexOf(keep);
            if (ix < 0) ix = _rgbPreset.Items.Count > 0 ? 0 : -1;
            _rgbPreset.SelectedIndex = ix;
        }

        // =====================================================================================
        // Battery colours: same idea as OpenRGB's Hardware Sync, but the sensor is the mouse's
        // own battery. Writes the LIVE layer only (slot 0), so the profile's stored colour is
        // never destroyed - switching the feature off puts that colour straight back.
        // =====================================================================================

        static byte[] StaticPayload(byte r, byte g, byte b)
        {
            return new byte[] { 0x01, 0x00, 0x00, 0x01, r, g, b };
        }

        Button BattColourButton(string text, string key, Control parent)
        {
            Button b = new Button { Text = text, Width = 100, Height = 22, Margin = new Padding(0, 2, 6, 0), Tag = "The LED colour while the battery is '" + text.ToLower() + "'. Click to pick a different one." };
            byte[] payload;
            Color c = SystemColors.Control;
            if (BattColoursFor(_battEditing).TryGetValue(key, out payload) && payload.Length >= 7)
                c = Color.FromArgb(payload[4], payload[5], payload[6]);
            b.BackColor = c;
            b.ForeColor = c.GetBrightness() > 0.55f ? Color.Black : Color.White;
            b.Click += delegate
            {
                using (ColorDialog d = new ColorDialog())
                {
                    d.Color = b.BackColor;
                    if (d.ShowDialog() == DialogResult.OK)
                    {
                        SetBattColour(key, d.Color.R, d.Color.G, d.Color.B);
                        _battApplied = "";
                        SaveRgbConfig();
                        if (_rgbBattOn != null && _rgbBattOn.Checked) BatteryColourTick(true);
                    }
                }
            };
            if (parent != null) parent.Controls.Add(b);
            return b;
        }

        void SetBattColour(string key, byte r, byte g, byte b)
        {
            // 1.7.0: battery colours are MASTER settings - one ramp for every profile. The old
            // per-profile override map is gone: it let two profiles show the same battery level in
            // two different colours, which no single tab can explain honestly.
            _battColours[key] = StaticPayload(r, g, b);
            Button btn = null;
            switch (key)
            {
                case "charge": btn = _battBtnCharge; break;
                case "full": btn = _battBtnFull; break;
                case "high": btn = _battBtnHigh; break;
                case "mid": btn = _battBtnMid; break;
                case "low": btn = _battBtnLow; break;
            }
            if (btn != null)
            {
                btn.BackColor = Color.FromArgb(r, g, b);
                btn.ForeColor = btn.BackColor.GetBrightness() > 0.55f ? Color.Black : Color.White;
            }
        }

        void InitBattColourDefaults()
        {
            if (!_battColours.ContainsKey("charge")) _battColours["charge"] = StaticPayload(0x00, 0xFF, 0xFF);
            if (!_battColours.ContainsKey("full")) _battColours["full"] = StaticPayload(0x44, 0xD6, 0x2C);
            if (!_battColours.ContainsKey("high")) _battColours["high"] = StaticPayload(0x44, 0xD6, 0x2C);
            if (!_battColours.ContainsKey("mid")) _battColours["mid"] = StaticPayload(0xFF, 0xB0, 0x00);
            if (!_battColours.ContainsKey("low")) _battColours["low"] = StaticPayload(0xFF, 0x00, 0x00);
        }

        // Repaints the five state buttons from the editing profile's own ramp.
        void RefreshBattButtons()
        {
            Dictionary<string, byte[]> cols = BattColoursFor(_battEditing);
            PaintBattButton(_battBtnCharge, cols, "charge");
            PaintBattButton(_battBtnFull, cols, "full");
            PaintBattButton(_battBtnHigh, cols, "high");
            PaintBattButton(_battBtnMid, cols, "mid");
            PaintBattButton(_battBtnLow, cols, "low");
        }

        static void PaintBattButton(Button b, Dictionary<string, byte[]> cols, string key)
        {
            if (b == null) return;
            byte[] payload;
            Color c = SystemColors.Control;
            if (cols.TryGetValue(key, out payload) && payload.Length >= 7) c = Color.FromArgb(payload[4], payload[5], payload[6]);
            b.BackColor = c;
            b.ForeColor = c.GetBrightness() > 0.55f ? Color.Black : Color.White;
        }

        // 1.7.0: battery colours are MASTER settings. Both lighting tabs describe the same LEDs, so
        // the notes come from one place and say the same thing: which LEDs the battery owns, and
        // that the ownership is the same in every profile.
        void UpdateBatteryNotes()
        {
            if (_zoneBattNote == null && _battNote == null) return;
            bool on = _rgbBattOn != null && _rgbBattOn.Checked;
            int mask = _battZoneMask & 7;
            string owned = BattOwnedNames(mask);
            if (_battNote != null)
            {
                _battNote.Text = !on
                    ? "Battery colours are off. Tick \"Enable battery colours\" above to turn them on.\n" +
                      "Nothing here is applied while the feature is off."
                    : "Master settings: these colours and the LEDs ticked above apply to EVERY profile - " +
                      "the mouse uses them whatever onboard profile it is running." +
                      (owned.Length > 0 ? "\nBattery-controlled LEDs: " + owned + "." : "\nNo LED is ticked, so nothing is applied.");
            }
            UpdateZoneOwnershipUi();
        }

        // One LED can only have one owner. When a zone is battery-controlled, the Profile colour
        // controls for it would never reach the LED - so they are disabled and say where to go
        // instead of silently doing nothing. "All zones" stays editable because the other LEDs are
        // still this profile's.
        void UpdateZoneOwnershipUi()
        {
            if (_zone == null) return;
            bool on = _rgbBattOn != null && _rgbBattOn.Checked;
            int mask = _battZoneMask & 7;
            int sel = _zone.SelectedIndex;
            byte zone = sel == 1 ? (byte)0x01 : sel == 2 ? (byte)0x04 : sel == 3 ? (byte)0x0A : (byte)0x00;
            bool all = sel == 0;
            bool zoneOwned = on && !all && BatteryDriver.Owns(mask, zone);
            bool anyOwned = on && mask != 0;

            if (_effect != null) _effect.Enabled = !zoneOwned;
            if (_dir != null) _dir.Enabled = !zoneOwned;
            if (_effRate != null) _effRate.Enabled = !zoneOwned;
            if (_bright != null) _bright.Enabled = !zoneOwned;
            if (_colorBtn != null) _colorBtn.Enabled = !zoneOwned;
            if (_rgbPreset != null) _rgbPreset.Enabled = !zoneOwned;

            if (_zoneBattNote == null) return;
            if (!on) _zoneBattNote.Text = "Battery colours are off: every LED follows this profile's stored colour.";
            else if (zoneOwned)
                _zoneBattNote.Text = ZonePhrase(zone) + " is controlled by the Battery colours tab (every profile). Change it there.";
            else if (all && anyOwned)
                _zoneBattNote.Text = "Battery-controlled LEDs: " + BattOwnedNames(mask) +
                    " - they are skipped here and follow the Battery colours tab. The rest is this profile's.";
            else
                _zoneBattNote.Text = "No LED is battery-controlled: this profile's stored colour drives all three.";
        }

        static string BattOwnedNames(int mask)
        {
            string s = "";
            if ((mask & 1) != 0) s += "scroll wheel, ";
            if ((mask & 2) != 0) s += "logo, ";
            if ((mask & 4) != 0) s += "base light, ";
            if (s.Length > 2) s = s.Substring(0, s.Length - 2);
            return s;
        }

        static string ZonePhrase(byte zone)
        {
            return zone == 0x01 ? "The scroll wheel"
                : zone == 0x04 ? "The logo"
                : zone == 0x0A ? "The base light"
                : "This LED";
        }

        // The whole tab is driven by the "Enable battery colours" switch: with it off the zone
        // checkboxes, colour buttons and step controls are greyed out, so the page cannot be
        // half-edited while the feature does nothing.
        void UpdateBatteryControls()
        {
            bool on = _rgbBattOn != null && _rgbBattOn.Checked;
            if (_battZoneWheel != null) _battZoneWheel.Enabled = on;
            if (_battZoneLogo != null) _battZoneLogo.Enabled = on;
            if (_battZoneBase != null) _battZoneBase.Enabled = on;
            if (_battBtnCharge != null) _battBtnCharge.Enabled = on;
            if (_battBtnFull != null) _battBtnFull.Enabled = on;
            if (_battBtnHigh != null) _battBtnHigh.Enabled = on;
            if (_battBtnMid != null) _battBtnMid.Enabled = on;
            if (_battBtnLow != null) _battBtnLow.Enabled = on;
            if (_battGrad != null) _battGrad.Enabled = on;
            if (_battBright != null) _battBright.Enabled = on;
            if (_battMidPct != null) _battMidPct.Enabled = on;
            if (_battLowPct != null) _battLowPct.Enabled = on;
            if (_battCheckEvery != null) _battCheckEvery.Enabled = on;
            if (_battApply != null) _battApply.Enabled = on;
        }

        // Reloads the Battery colours tab for the profile selected in the lighting pages.
        void RefreshBatteryTab()
        {
            if (_rgbBattOn == null) return;
            _rgbLoading = true;
            try
            {
                int mask = BattMaskFor(_battEditing);
                if (_battZoneWheel != null) _battZoneWheel.Checked = (mask & 1) != 0;
                if (_battZoneLogo != null) _battZoneLogo.Checked = (mask & 2) != 0;
                if (_battZoneBase != null) _battZoneBase.Checked = (mask & 4) != 0;
                RefreshBattButtons();
            }
            finally { _rgbLoading = false; }
            UpdateBatteryNotes();
        }

        // The three zone checkboxes are created here so the page can simply drop them into a row;
        // their state comes from the editing profile's mask (config is loaded before the page
        // exists).
        void AdoptBattZoneCheckboxes()
        {
            int mask = BattMaskFor(_battEditing);
            _battZoneWheel = new CheckBox { Text = "Scroll wheel", AutoSize = true, Margin = new Padding(0, 6, 14, 0), Checked = (mask & 1) != 0, Tag = "Which LEDs the battery ramp controls. Unticked LEDs keep the selected profile's own stored colour." };
            _battZoneLogo = new CheckBox { Text = "Logo", AutoSize = true, Margin = new Padding(0, 6, 14, 0), Checked = (mask & 2) != 0, Tag = "Which LEDs the battery ramp controls. Unticked LEDs keep the selected profile's own stored colour." };
            _battZoneBase = new CheckBox { Text = "Base light", AutoSize = true, Margin = new Padding(0, 6, 14, 0), Checked = (mask & 4) != 0, Tag = "Which LEDs the battery ramp controls. Unticked LEDs keep the selected profile's own stored colour." };
            _battZoneWheel.CheckedChanged += delegate { BattZoneChanged(); };
            _battZoneLogo.CheckedChanged += delegate { BattZoneChanged(); };
            _battZoneBase.CheckedChanged += delegate { BattZoneChanged(); };
        }

        void BattZoneChanged()
        {
            if (_rgbLoading) return;
            int mask = 0;
            if (_battZoneWheel.Checked) mask |= 1;
            if (_battZoneLogo.Checked) mask |= 2;
            if (_battZoneBase.Checked) mask |= 4;
            _battZoneMask = mask;      // 1.7.0: one master mask for every profile
            _battApplied = "";
            SaveRgbConfig();
            UpdateBatteryNotes();
            if (_rgbBattOn != null && _rgbBattOn.Checked) BatteryColourTick(true);
        }

        static int BattZoneBit(byte zone)
        {
            return zone == 0x01 ? 1 : zone == 0x04 ? 2 : zone == 0x0A ? 4 : 0;
        }

        // Effective ramp for a profile: the default ramp with that profile's own overrides applied
        // on top. Read-only by design - it returns a FRESH dictionary, so a caller that merely reads
        // a profile (the battery tick, the button repaint, a save) cannot plant an entry in
        // _battByProfile. That silent write used to pollute the store: every profile the app ever
        // looked at was pinned to the then-current default and re-saved into rz3_rgb.json, which is
        // also how "profile 1 doubles as the default" kept leaking into the other profiles.
        // One MASTER ramp for every profile (1.7.0). The parameter is kept so call sites stay
        // explicit about where the colour is applied, but it no longer selects a store.
        Dictionary<string, byte[]> BattColoursFor(byte prof)
        {
            return new Dictionary<string, byte[]>(_battColours);
        }

        int BattMaskFor(byte prof)
        {
            return _battZoneMask & 7;
        }

        bool BattZoneOwned(byte zone)
        {
            int bit = BattZoneBit(zone);
            return bit != 0 && (BattMaskFor(_battActive) & bit) != 0;
        }

        // Linear blend between two static-colour payloads; t is 0..1.
        static byte[] BlendPayload(byte[] a, byte[] b, double t)
        {
            if (a == null || a.Length < 7) return b;
            if (b == null || b.Length < 7) return a;
            if (t <= 0) return StaticPayload(a[4], a[5], a[6]);
            if (t >= 1) return StaticPayload(b[4], b[5], b[6]);
            byte r = (byte)Math.Round(a[4] + (b[4] - a[4]) * t);
            byte g = (byte)Math.Round(a[5] + (b[5] - a[5]) * t);
            byte bl = (byte)Math.Round(a[6] + (b[6] - a[6]) * t);
            return StaticPayload(r, g, bl);
        }

        // Which state the mouse is in right now, and the colour that belongs to it. Charging and
        // full are only reportable over the cable/dock; through the dongle the level decides.
        // With the gradient on, the colour slides between Low -> Medium -> High instead of
        // jumping at the two thresholds.
        // Kept as the name the older lab code calls: the decision itself now lives in the pure core
        // (BatteryColours.Decide), so there is exactly one implementation of "which colour".
        bool BatteryTarget(out string name, out byte[] payload)
        {
            name = "";
            payload = null;
            BattInputs inp = new BattInputs();
            inp.Percent = _lastBatt;
            inp.Charge = _lastCharge;
            inp.Link = _lastLink;
            inp.Profile = _battActive;
            BattDecision d = BatteryColours.Decide(BuildBattRamp(_battActive), inp);
            name = BatteryColours.Name(d.Band);
            payload = d.Payload;
            return d.Valid;
        }

        // The config for one profile, in the shape the decision core wants. Built fresh every call:
        // a decision must never alias live UI state.
        BattRamp BuildBattRamp(byte prof)
        {
            Dictionary<string, byte[]> cols = BattColoursFor(prof);
            BattRamp r = new BattRamp();
            cols.TryGetValue("low", out r.Low);
            cols.TryGetValue("mid", out r.Mid);
            cols.TryGetValue("high", out r.High);
            cols.TryGetValue("charge", out r.Charging);
            cols.TryGetValue("full", out r.Full);
            r.HighFrom = _battMidThreshold;
            r.MidFrom = _battLowThreshold;
            r.Smooth = _battGradient;
            r.Brightness = _battBrightness;
            r.Zones = BattMaskFor(prof);
            return r;
        }

        // The one place battery lighting reaches the device: write the live layer, then read it back
        // and confirm. A write that does not verify is a failure, never a quiet success.
        bool WriteBattZone(byte zone, byte[] payload, int brightness)
        {
            int br = EffectiveBrightness(brightness);
            bool ok;
            try { ok = _dev.SetEffect(RzDevice.LightSlotLive, zone, payload); }
            catch { ok = false; }
            if (!ok) return false;
            bool brOk = true;
            if (br >= 0)
            {
                try { brOk = _dev.SetBrightness(RzDevice.LightSlotLive, zone, (byte)br); }
                catch { brOk = false; }
            }
            Thread.Sleep(20);
            byte[] back = null;
            int backBr = -1;
            try { back = _dev.GetEffect(RzDevice.LightSlotLive, zone); } catch { }
            try { backBr = _dev.GetBrightness(RzDevice.LightSlotLive, zone); } catch { backBr = -1; }
            // A write that lands on a dark LED is not a success - that is exactly the stuck state
            // this check exists to catch.
            return brOk && BatteryDriver.Matches(back, payload) && !BatteryDriver.IsDark(backBr);
        }

        // Called from the power timer. Uses the values RefreshBattery already read, so a tick
        // costs nothing while the state is unchanged; a 60 s refresh re-asserts the colour after
        // another program has had a go at the LEDs. The key includes the blended colour, so a
        // gradient step is a real change even when the state name stays the same.
        // The cap only applies while the mouse runs on its own battery (the dongle link); on the
        // cable it can use the full range.
        int EffectiveBrightness(int wanted)
        {
            if (wanted < 0) return -1;
            int cap = 100;
            if (_lastCharge != Rz2.RzDevice.ChargeCharging && _capBatt > 0 && _capBatt <= 100) cap = _capBatt;
            int v = Math.Min(wanted, cap);
            return Math.Max(0, Math.Min(100, v));
        }

        // The firmware drifts the live lighting away from what Rz3 set: a few clicks of the
        // reactive effect eat into the zone's brightness until the glow goes dark, and a zone left
        // alone steps down as well. Re-sending the effect (not only the brightness) is what puts it
        // back - that is also what made "switch profile" and "apply again" cure it by hand. This
        // checks the live brightness every couple of seconds and re-sends only when it has actually
        // fallen, at the device's own battery brightness cap so the write cannot fight the
        // firmware and flicker. Everything Rz3 is responsible for is covered: the battery zones and
        // the Dominant zones, including reactive, which the user asked to keep as it is.
        void KeepLightingAliveTick()
        {
            if (_lost) return;
            if (_lab && _dev == null) return;
            if (!_lab && (_worker == null || !_worker.Snapshot.Connected)) return;
            if ((DateTime.Now - _lightAliveAt).TotalSeconds < 2) return;
            _lightAliveAt = DateTime.Now;
            bool batt = _rgbBattOn != null && _rgbBattOn.Checked;
            bool dom = _rgbOverride != null && _rgbOverride.Checked;
            if (!batt && !dom) return;
            int act = CurrentActiveProfile();
            if (act <= 0) return;
            _battActive = (byte)act;
            Dictionary<byte, RgbState> want = null;
            if (dom) _rgbDesired.TryGetValue((byte)act, out want);
            // Battery-owned zones are left alone here. Every write to a zone kicks off a brightness
            // step-down in this firmware (measured: 85 -> 42 -> 21 right after a write), so
            // re-sending them on a timer is exactly what made those LEDs pump. Left untouched they
            // hold their value for minutes (measured 90 s+), and the battery tick's own drift check
            // puts the colour back after a wake or a % change.
            foreach (byte z in LightZones)
            {
                if (batt && BattZoneOwned(z)) continue;
                byte[] payload = null;
                int br = -1;
                byte effSlot = RzDevice.LightSlotLive;
                if (want != null)
                {
                    RgbState st;
                    if (!want.TryGetValue(z, out st) || st.Payload == null || st.Payload.Length < 2) continue;
                    byte fx = st.Payload[0];
                    if (fx == 0x00 || fx == 0x08) continue;      // off / custom frame: nothing to keep
                    payload = st.Payload;
                    br = st.Brightness;
                    // Live layer only: the firmware re-applies the whole profile (battery zones
                    // included) whenever the stored record is written, which showed up as a dim
                    // pulse on the battery LED. Dominant's job is the displayed lighting.
                    effSlot = RzDevice.LightSlotLive;
                }
                if (payload == null) continue;
                int target = EffectiveBrightness(br);
                int liveBr = LiveBrightness(z);
                if (liveBr < 0) continue;
                // Dominant zones are only rescued when they have actually gone dark: the
                // firmware's deliberate idle dim must not be fought, or the LED pumps.
                int floor = Math.Max(8, (int)Math.Round(target * 0.3));
                if (target >= 0 && liveBr >= floor) continue;
                try { _dev.SetEffect(effSlot, z, payload); } catch { }
                if (target >= 0) { try { _dev.SetBrightness(RzDevice.LightSlotLive, z, (byte)target); } catch { } }
                Thread.Sleep(15);
            }
        }

        // 1.6.0: the old "already applied" key, the per-tick live check and the drift flag were all
        // replaced by BatteryDriver (read before write) plus BatteryColours.Decide (pure). What is
        // left of the old force-apply is this name, because the connect path calls it.
        void ApplyBatteryColourNow()
        {
            BatteryColourTick(true);
        }

        // Keeps the charge-state polling in step with the user's "Check every" setting.
        void HandleBatteryInterval()
        {
            if (_battTimer == null) return;
            int ms = Math.Max(2, Math.Min(300, _battCheckSec)) * 1000;
            if (_battTimer.Interval != ms) _battTimer.Interval = ms;
            // 1.4: the worker's battery poll follows the same setting.
            if (_worker != null) _worker.BatteryPollSeconds = Math.Max(2, Math.Min(300, _battCheckSec));
        }

        // The battery tick. Decisions are immediate, every time. Only the DEVICE WRITE is paced, and
        // only for automatic ones: a user action (Apply now, enabling the feature, editing a colour
        // or a threshold) passes force = true and can never be swallowed by the pacing - that
        // exact swallow is what made "Apply now" do nothing for five releases.
        void BatteryColourTick() { BatteryColourTick(false); }

        void BatteryColourTick(bool force)
        {
            if (_rgbBattOn == null || !_rgbBattOn.Checked) { SetBattStatus("Battery colours are off."); return; }
            if (_lost) return;
            if (_lab && _dev == null) return;
            if (!_lab && (_worker == null || !_worker.Snapshot.Connected)) return;
            // In normal mode the live records come from the worker's snapshot. Until its first
            // lighting poll has landed there is nothing to compare against, and reporting "read
            // failed" at every start would be alarming noise, not information.
            if (!LiveLightingReady()) { SetBattStatus("Battery colour: waiting for the first LED read."); return; }

            // The mouse decides which profile is active; the ramp and the zone selection follow it.
            int act = CurrentActiveProfile();
            if (act > 0) _battActive = (byte)act;

            BattRamp ramp = BuildBattRamp(_battActive);
            BattInputs inp = new BattInputs();
            inp.Percent = _lastBatt;
            inp.Charge = _lastCharge;
            inp.Link = _lastLink;
            inp.Profile = _battActive;
            inp.PreviousBand = _battBand;

            BattDecision d = BatteryColours.Decide(ramp, inp);
            if (!d.Valid)
            {
                // The level can stay unreadable while the mouse is still waking, but a dark LED is
                // never acceptable: put back the last colour we knew about, at the paced rate.
                if (_battLastGood != null && OwnedZonesDark())
                {
                    BattApplyReport rr = _battDrv.Apply(MakeBattSink(), _battLastGood, force);
                    SetBattStatus("Battery colour " + _battLastGood.Describe() + " - " + rr.Message +
                        " (level unreadable: " + d.Reason + ")");
                    if (!rr.Budget)
                        LogBattOnce("battery: idle - " + d.Reason + " -> restored " +
                            _battLastGood.Hex().ToUpperInvariant() + " (" + rr.Message + ")");
                }
                else
                {
                    SetBattStatus("Battery colour idle: " + d.Reason + ".");
                    LogBattOnce("battery: idle - " + d.Reason);
                }
                return;
            }
            _battBand = d.Band;
            _battLastGood = d;

            BattApplyReport rep = _battDrv.Apply(MakeBattSink(), d, force);
            SetBattStatus("Battery colour " + d.Describe() + " - " + rep.Message);
            // The write gap is an implementation detail of the pacing, not an event the user needs
            // in the log; the next tick reports the real outcome ("applied" / "already correct").
            if (!rep.Budget) LogBattOnce(BatteryColours.LogLine(d) + " -> " + rep.Message);
        }

        BatterySink MakeBattSink()
        {
            BatterySink s = new BatterySink();
            s.ReadEffect = delegate(byte z) { return LiveEffect(z); };
            s.ReadBrightness = delegate(byte z) { return LiveBrightness(z); };
            s.WriteZone = delegate(byte z, byte[] p, int br) { return WriteBattZone(z, p, br); };
            return s;
        }

        // True when every battery-owned zone is actually off (brightness at the floor).
        bool OwnedZonesDark()
        {
            int mask = _battZoneMask & 7;
            int owned = 0, dark = 0;
            foreach (byte z in LightZones)
            {
                if (!BatteryDriver.Owns(mask, z)) continue;
                owned++;
                if (BatteryDriver.IsDark(LiveBrightness(z))) dark++;
            }
            return owned > 0 && dark == owned;
        }

        void SetBattStatus(string text)
        {
            if (_battStatus != null) _battStatus.Text = text;
        }

        // True once the worker has delivered at least one live LED record. In lab mode the reads go
        // straight to the device, so there is nothing to wait for.
        bool LiveLightingReady()
        {
            if (_lab) return true;
            if (_worker == null) return false;
            DeviceSnapshot s = _worker.Snapshot;
            if (s == null) return false;
            foreach (byte z in LightZones)
            {
                ZoneLight zl = s.LiveZone(z);
                if (zl != null && zl.Effect != null && zl.Effect.Length > 0) return true;
            }
            return false;
        }

        // One log line per distinct outcome, not one per 2 s tick. The old code logged only drift
        // repairs, which is exactly why the level-driven applies were invisible for months.
        void LogBattOnce(string line)
        {
            if (line == _battLastLogLine) return;
            _battLastLogLine = line;
            HostLog(line);
        }

        // Puts the active profile's own stored colour back on the live LEDs of the battery-owned
        // zones (the other zones were never touched).
        void RestoreStoredLighting()
        {
            if (_lab || _worker == null) { RestoreStoredLightingRaw(); return; }
            BeginRestoreStoredLightingAsync();
        }

        // Lab switches keep the synchronous restore (raw _dev) - --battcolortest reads the live
        // LEDs right after this call.
        void RestoreStoredLightingRaw()
        {
            if (_dev == null) return;
            int act = CurrentActiveProfile();
            if (act <= 0) return;
            int restored = 0;
            for (int i = 0; i < LightZones.Length; i++)
            {
                if (!BattZoneOwned(LightZones[i])) continue;
                byte[] rec = _dev.GetEffect((byte)act, LightZones[i]);
                if (rec != null && rec.Length >= 9)
                {
                    byte fx = rec[2];
                    int len = (fx == 0x01 || fx == 0x05 || (fx == 0x02 && rec[3] == 0x01)) ? 7 : 4;
                    byte[] payload = new byte[len];
                    Array.Copy(rec, 2, payload, 0, len);
                    _dev.SetEffect((byte)act, LightZones[i], payload);
                    restored++;
                }
                int br = _dev.GetBrightness((byte)act, LightZones[i]);
                if (br >= 0) _dev.SetBrightness((byte)act, LightZones[i], (byte)br);
                Thread.Sleep(35);
            }
            _battApplied = "";
            if (_battStatus != null)
                _battStatus.Text = "Battery colours off - " + restored + " zone(s) restored from profile " + act + ".";
        }

        async void BeginRestoreStoredLightingAsync()
        {
            int act = CurrentActiveProfile();
            if (act <= 0) return;
            // The owned zones are pure UI state - captured before the device work starts.
            List<byte> zones = new List<byte>();
            foreach (byte z in LightZones) if (BattZoneOwned(z)) zones.Add(z);
            if (zones.Count == 0) { _battApplied = ""; return; }
            int restored = 0;
            DeviceResult r = await RunOnDeviceAsync("restore-stored-lighting", delegate(Rz2.IRzDevice dev)
            {
                foreach (byte z in zones)
                {
                    byte[] rec = dev.GetEffect((byte)act, z);
                    if (rec != null && rec.Length >= 9)
                    {
                        byte fx = rec[2];
                        int len = (fx == 0x01 || fx == 0x05 || (fx == 0x02 && rec[3] == 0x01)) ? 7 : 4;
                        byte[] payload = new byte[len];
                        Array.Copy(rec, 2, payload, 0, len);
                        dev.SetEffect((byte)act, z, payload);
                        restored++;
                    }
                    int br = dev.GetBrightness((byte)act, z);
                    if (br >= 0) dev.SetBrightness((byte)act, z, (byte)br);
                    Thread.Sleep(35);
                }
                return DeviceResult.Success("done");
            });
            _battApplied = "";
            if (_battStatus != null)
                _battStatus.Text = !r.Ok
                    ? "Battery colours off - restore failed: " + r.Message
                    : "Battery colours off - " + restored + " zone(s) restored from profile " + act + ".";
        }

        // Dominant mode: the active profile's stored lighting is what Rz3 wants, so when another
        // program changes the live LEDs (OpenRGB writes them live-only) this puts Rz3's colours
        // back. Reads are cheap and a still mouse answers in ~40 ms per zone.
        void RgbOverrideTick()
        {
            if (_rgbOverride == null || !_rgbOverride.Checked) return;
            if (_lab && _dev == null) return;
            if (!_lab && (_worker == null || !_worker.Snapshot.Connected)) return;
            // Battery colours own the zones they are bound to; Dominant keeps looking after the
            // rest instead of standing down completely (that is what lets a user put the battery
            // colour on the logo and keep Dominant on the underglow).
            bool batt = _rgbBattOn != null && _rgbBattOn.Checked;
            int act = CurrentActiveProfile();
            if (act <= 0) return;
            _battActive = (byte)act;
            Dictionary<byte, RgbState> want;
            if (!_rgbDesired.TryGetValue((byte)act, out want) || want.Count == 0) return;
            bool drift = false;
            foreach (KeyValuePair<byte, RgbState> kv in want)
            {
                if (batt && BattZoneOwned(kv.Key)) continue;
                byte[] live = LiveEffect(kv.Key);
                if (live == null) return;                     // asleep or busy: try next tick
                if (!SameEffect(live, kv.Value.Payload)) { drift = true; break; }
            }
            if (!drift) return;
            int fixedZones = 0;
            foreach (KeyValuePair<byte, RgbState> kv in want)
            {
                if (batt && BattZoneOwned(kv.Key)) continue;
                // Live layer, not the profile record: re-asserting the displayed lighting must not
                // rewrite the stored profile. Writing the profile makes the firmware re-apply the
                // whole profile (battery-owned zones included, at its own dimmed brightness), which
                // is what made the battery LED pump while Dominant was busy with the other zones.
                if (_dev.SetEffect(RzDevice.LightSlotLive, kv.Key, kv.Value.Payload)) fixedZones++;
                if (kv.Value.Brightness >= 0) _dev.SetBrightness(RzDevice.LightSlotLive, kv.Key, (byte)Math.Min(100, kv.Value.Brightness));
                Thread.Sleep(35);
            }
            if (fixedZones > 0)
            {
                _rgbStatus.Text = "Dominant: re-applied profile " + act + " lighting at " + DateTime.Now.ToString("HH:mm:ss");
                HostLog("rgb dominant: profile " + act + " re-applied (" + fixedZones + " zone(s))");
            }
        }

        void LoadRgbConfig()
        {
            _rgbDesired.Clear();
            _rgbPresets.Clear();
            _battColours.Clear();
            _rgbOverrideSaved = false;
            _rgbBattSaved = false;
            try
            {
                if (File.Exists(RgbConfigPath))
                {
                    foreach (string raw in File.ReadAllLines(RgbConfigPath))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#') continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq);
                        string val = line.Substring(eq + 1);
                        if (key == "OVERRIDE") _rgbOverrideSaved = val == "1";
                        else if (key == "DESIRED") ParseDesired(val);
                        else if (key == "PRESET") ParsePreset(val);
                        else if (key == "BATTERY") _rgbBattSaved = val == "1";
                        else if (key == "BATTBRIGHT") int.TryParse(val, out _battBrightness);
                        else if (key == "BATTTHRESH") ParseBattThresholds(val);
                        else if (key == "BATTZONES") ParseBattZones(val);
                        else if (key == "BATTCHECK") { int s; if (int.TryParse(val, out s)) _battCheckSec = Math.Max(2, Math.Min(300, s)); }
                        else if (key == "BATTGRAD") _battGradient = val == "1";
                        else if (key == "BATT") ParseBattColour(val);
                    }
                }
            }
            catch { }
            if (_rgbPresets.Count == 0) AddBuiltInPresets();
            InitBattColourDefaults();
            if (_battBrightness < 0 || _battBrightness > 100) _battBrightness = 85;
        }

        void ParseBattThresholds(string val)
        {
            string[] p = val.Split('|');
            int mid, low;
            if (p.Length > 0 && int.TryParse(p[0], out mid)) _battMidThreshold = Math.Max(10, Math.Min(95, mid));
            if (p.Length > 1 && int.TryParse(p[1], out low)) _battLowThreshold = Math.Max(1, Math.Min(80, low));
            if (_battLowThreshold >= _battMidThreshold) _battLowThreshold = Math.Max(1, _battMidThreshold - 10);
        }

        // BATTZONES=<mask> keeps the old global meaning (it becomes the default every profile
        // starts from); BATTZONES=<profile>|<mask> stores one profile.
        void ParseBattZones(string val)
        {
            string[] p = val.Split('|');
            // BATTZONES=<profile>|<mask> is the pre-1.7 per-profile form: read and ignored, dropped
            // on the next save. One master mask now.
            if (p.Length >= 2) return;
            int legacy;
            if (int.TryParse(val, out legacy)) _battZoneMask = legacy & 7;
        }

        // BATT=<state>|<payload> is the old global ramp; BATT=<profile>|<state>|<payload> stores the
        // ramp of one profile.
        void ParseBattColour(string val)
        {
            string[] p = val.Split('|');
            // BATT=<profile>|<state>|<payload> is the pre-1.7 per-profile form: read and ignored,
            // dropped on the next save. The master ramp below is the only one that is used.
            if (p.Length >= 3) return;
            if (p.Length < 2) return;
            byte[] payload = ParseHexBytes(p[1]);
            if (payload.Length < 7) return;
            _battColours[p[0]] = payload;
        }

        void ParseDesired(string val)
        {
            string[] p = val.Split('|');
            if (p.Length < 4) return;
            byte profile, zone;
            int br = -1;
            if (!byte.TryParse(p[0], out profile)) return;
            if (!byte.TryParse(p[1], System.Globalization.NumberStyles.HexNumber, null, out zone)) return;
            int.TryParse(p[3], out br);
            byte[] payload = ParseHexBytes(p[2]);
            if (payload.Length < 4) return;
            Dictionary<byte, RgbState> map;
            if (!_rgbDesired.TryGetValue(profile, out map))
            {
                map = new Dictionary<byte, RgbState>();
                _rgbDesired[profile] = map;
            }
            RgbState s = new RgbState();
            s.Payload = payload;
            s.Brightness = br;
            map[zone] = s;
        }

        void ParsePreset(string val)
        {
            string[] p = val.Split('|');
            if (p.Length < 3) return;
            byte[] payload = ParseHexBytes(p[1]);
            if (payload.Length < 4) return;
            RgbPreset pr = new RgbPreset();
            pr.Name = p[0];
            pr.Payload = payload;
            int br;
            pr.Brightness = int.TryParse(p[2], out br) ? br : 80;
            _rgbPresets.Add(pr);
        }

        static byte[] ParseHexBytes(string s)
        {
            if (string.IsNullOrEmpty(s)) return new byte[0];
            string[] parts = s.Split('-');
            byte[] b = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                byte v;
                if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out v)) return new byte[0];
                b[i] = v;
            }
            return b;
        }

        static string HexBytes(byte[] b)
        {
            StringBuilder s = new StringBuilder();
            for (int i = 0; i < b.Length; i++)
            {
                if (i > 0) s.Append('-');
                s.Append(b[i].ToString("x2"));
            }
            return s.ToString();
        }

        void SaveRgbConfig()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Rz3 lighting control. DESIRED/PRESET lines are profile|zone|payload|brightness.");
                sb.AppendLine("OVERRIDE=" + (_rgbOverride != null && _rgbOverride.Checked ? "1" : "0"));
                foreach (KeyValuePair<byte, Dictionary<byte, RgbState>> prof in _rgbDesired)
                    foreach (KeyValuePair<byte, RgbState> z in prof.Value)
                        sb.AppendLine("DESIRED=" + prof.Key + "|" + z.Key.ToString("x2") + "|" +
                            HexBytes(z.Value.Payload) + "|" + z.Value.Brightness);
                foreach (RgbPreset p in _rgbPresets)
                    sb.AppendLine("PRESET=" + p.Name + "|" + HexBytes(p.Payload) + "|" + p.Brightness);
                sb.AppendLine("BATTERY=" + (_rgbBattOn != null && _rgbBattOn.Checked ? "1" : "0"));
                sb.AppendLine("BATTBRIGHT=" + _battBrightness);
                sb.AppendLine("BATTTHRESH=" + _battMidThreshold + "|" + _battLowThreshold);
                sb.AppendLine("BATTCHECK=" + _battCheckSec);
                sb.AppendLine("BATTGRAD=" + (_battGradient ? "1" : "0"));
                // 1.7.0: ONE master ramp and ONE master zone mask, applied to every profile.
                // Older builds wrote BATT=<profile>|<state>|... and BATTZONES=<profile>|<mask>
                // lines; those are still read for compatibility but ignored, and saving this file
                // drops them - a single master is the only thing the tabs can explain.
                foreach (KeyValuePair<string, byte[]> kv in _battColours)
                    sb.AppendLine("BATT=" + kv.Key + "|" + HexBytes(kv.Value));
                sb.AppendLine("BATTZONES=" + (_battZoneMask & 7));
                File.WriteAllText(RgbConfigPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        void AddPreset(string name, byte[] payload, int brightness)
        {
            RgbPreset p = new RgbPreset();
            p.Name = name;
            p.Payload = payload;
            p.Brightness = brightness;
            _rgbPresets.Add(p);
        }

        void AddBuiltInPresets()
        {
            AddPreset("Razer green", new byte[] { 0x01, 0x00, 0x00, 0x01, 0x44, 0xD6, 0x2C }, 80);
            AddPreset("Cyan", new byte[] { 0x01, 0x00, 0x00, 0x01, 0x00, 0xFF, 0xFF }, 80);
            AddPreset("Magenta", new byte[] { 0x01, 0x00, 0x00, 0x01, 0xFF, 0x00, 0xAA }, 80);
            AddPreset("Sunset", new byte[] { 0x01, 0x00, 0x00, 0x01, 0xFF, 0x6B, 0x00 }, 80);
            AddPreset("Ice blue", new byte[] { 0x01, 0x00, 0x00, 0x01, 0x66, 0xCC, 0xFF }, 70);
            AddPreset("Blood red", new byte[] { 0x01, 0x00, 0x00, 0x01, 0xFF, 0x00, 0x00 }, 70);
            AddPreset("Spectrum", new byte[] { 0x03, 0x00, 0x00, 0x00 }, 80);
            AddPreset("Rainbow wave", new byte[] { 0x04, 0x00, 0x28, 0x00 }, 80);
            AddPreset("Breathing green", new byte[] { 0x02, 0x01, 0x28, 0x01, 0x44, 0xD6, 0x2C }, 60);
            AddPreset("Reactive red", new byte[] { 0x05, 0x00, 0x01, 0x01, 0xFF, 0x00, 0x00 }, 80);
            AddPreset("Reactive cyan", new byte[] { 0x05, 0x00, 0x01, 0x01, 0x00, 0xFF, 0xFF }, 80);
            AddPreset("Off", new byte[] { 0x00, 0x00, 0x00, 0x00 }, 60);
        }

        // Headless proof for the lighting path: read the selected profile, apply a preset, prove
        // it is stored even when the profile is not active, simulate an external RGB program and
        // prove Dominant mode puts Rz3's colours back. Restores the original records at the end.
        public string RgbTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) return "no device\r\n";
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            sb.AppendLine("activeProfile=" + act + " selected=" + _profile);
            byte[][] before = new byte[3][];
            int[] beforeBr = new int[3];
            for (int i = 0; i < LightZones.Length; i++)
            {
                before[i] = _dev.GetEffect(_profile, LightZones[i]);
                beforeBr[i] = _dev.GetBrightness(_profile, LightZones[i]);
                sb.AppendLine("before " + ZoneName(LightZones[i]) + "=" + (before[i] == null ? "null" : HexBytes(before[i])) + " br=" + beforeBr[i]);
            }

            // 1) apply a static colour through the same code the Apply button runs
            _loading = true;
            _effect.SelectedIndex = 1;
            SetColour(0x00, 0x80, 0xFF);
            _bright.Value = 77;
            _loading = false;
            _quietApply = true;
            try { ApplyLighting(); } finally { _quietApply = false; }
            sb.AppendLine("apply message=" + (_rgbStatus.Text ?? ""));
            byte[] stored = _dev.GetEffect(_profile, LightZones[2]);
            sb.AppendLine("stored base=" + (stored == null ? "null" : HexBytes(stored)));
            sb.AppendLine("storedOk=" + (stored != null && stored[2] == 0x01 && stored[6] == 0x00 && stored[7] == 0x80 && stored[8] == 0xFF));
            sb.AppendLine("brightnessOk=" + (_dev.GetBrightness(_profile, LightZones[2]) == 77));
            sb.AppendLine("desiredSaved=" + _rgbDesired.ContainsKey(_profile));

            // 2) simulate another RGB program: live-only write, nothing stored
            _dev.SetEffect(RzDevice.LightSlotLive, LightZones[2], new byte[] { 0x01, 0x00, 0x00, 0x01, 0xFF, 0x00, 0x00 });
            Thread.Sleep(120);
            byte[] live = _dev.GetEffect(RzDevice.LightSlotLive, LightZones[2]);
            sb.AppendLine("drifted live=" + (live == null ? "null" : HexBytes(live)));

            // 3) Dominant tick must put the stored colour back on the live layer
            bool prev = _rgbOverride.Checked;
            _rgbOverride.Checked = true;
            RgbOverrideTick();
            Thread.Sleep(150);
            byte[] live2 = _dev.GetEffect(RzDevice.LightSlotLive, LightZones[2]);
            sb.AppendLine("afterDominant live=" + (live2 == null ? "null" : HexBytes(live2)));
            sb.AppendLine("restored=" + (live2 != null && live2[2] == 0x01 && live2[6] == 0x00 && live2[7] == 0x80 && live2[8] == 0xFF));
            _rgbOverride.Checked = prev;

            // 4) put the original records back and forget the test state
            for (int i = 0; i < LightZones.Length; i++)
            {
                if (before[i] != null && before[i].Length >= 9)
                {
                    byte fx = before[i][2];
                    int len = (fx == 0x01 || fx == 0x05 || (fx == 0x02 && before[i][3] == 0x01)) ? 7 : 4;
                    byte[] payload = new byte[len];
                    Array.Copy(before[i], 2, payload, 0, len);
                    _dev.SetEffect(_profile, LightZones[i], payload);
                }
                if (beforeBr[i] >= 0) _dev.SetBrightness(_profile, LightZones[i], (byte)beforeBr[i]);
                Thread.Sleep(60);
            }
            _rgbDesired.Remove(_profile);
            SaveRgbConfig();
            byte[] after = _dev.GetEffect(_profile, LightZones[2]);
            sb.AppendLine("restoredRecord=" + (after == null ? "null" : HexBytes(after)));
            return sb.ToString();
        }

        // --battdiag: a read-only report of what the feature would do at every level, plus what the
        // device actually shows right now. Never writes to the device, never touches the config -
        // the old --battcolortest wrote both, which is how it kept "proving" a broken feature.
        public string BatteryDiag()
        {
            // Stop the timers first: otherwise the running app's own tick applies a colour while the
            // report is being built, and "read-only" would be a lie.
            try { if (_battTimer != null) _battTimer.Stop(); } catch { }
            try { if (_pwTimer != null) _pwTimer.Stop(); } catch { }
            try { if (_rgbTimer != null) _rgbTimer.Stop(); } catch { }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("config: on=" + (_rgbBattOn != null && _rgbBattOn.Checked) +
                " editing=" + _battEditing + " active=" + _battActive +
                " edges(high/mid)=" + _battMidThreshold + "/" + _battLowThreshold +
                " smooth=" + _battGradient + " bright=" + _battBrightness +
                " zones=" + BattMaskFor(_battActive));
            sb.AppendLine("live  : pct=" + _lastBatt + " charge=" + Rz2.RzDevice.ChargeName(_lastCharge) +
                " link=" + Rz2.RzDevice.LinkName(_lastLink) +
                " cap(07/82)=" + _capBatt);
            sb.AppendLine();
            sb.AppendLine("pct  band       rgb       bright blend");
            BattRamp ramp = BuildBattRamp(_battActive);
            for (int pct = 100; pct >= 0; pct -= 5)
            {
                BattInputs inp = new BattInputs();
                inp.Percent = pct;
                inp.Charge = Rz2.RzDevice.ChargeOnBattery;
                inp.PreviousBand = BattBand.None;
                BattDecision d = BatteryColours.Decide(ramp, inp);
                sb.AppendLine(string.Format("{0,-4} {1,-10} {2,-9} {3,-6} {4}",
                    pct, BatteryColours.Name(d.Band), d.Hex(), d.Brightness, d.Transition ? "yes" : ""));
            }
            sb.AppendLine();
            BattInputs now = new BattInputs();
            now.Percent = _lastBatt;
            now.Charge = _lastCharge;
            now.Link = _lastLink;
            now.Profile = _battActive;
            now.PreviousBand = _battBand;
            BattDecision want = BatteryColours.Decide(ramp, now);
            sb.AppendLine("want  : " + want.Describe());
            foreach (byte z in LightZones)
            {
                byte[] live = LiveEffect(z);
                int br = LiveBrightness(z);
                sb.AppendLine("zone " + ZoneName(z) + " live=" +
                    (live == null ? "null (unreadable)" : HexBytes(live)) +
                    " bright=" + br + (BatteryDriver.IsDark(br) ? " (DARK)" : "") +
                    " owned=" + BattZoneOwned(z) +
                    " matches=" + (live == null || !want.Valid ? "?" : BatteryDriver.Matches(live, want.Payload).ToString()));
            }
            return sb.ToString();
        }

        // --battcolortest2: the level sweep through the REAL apply path. For every step it forces a
        // decision, writes it, reads the LED back and checks that the LED shows what was decided.
        // No gate is reset to make this pass - the force flag is the production "Apply now" path, so
        // a failure here is a failure of the feature, not of the test's timing.
        public string BatteryColourTest2()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) return "no device\r\n";
            try { if (_battTimer != null) _battTimer.Stop(); } catch { }
            try { if (_pwTimer != null) _pwTimer.Stop(); } catch { }
            try { if (_rgbTimer != null) _rgbTimer.Stop(); } catch { }

            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            byte[] storedLogo = null;
            try { storedLogo = _dev.GetEffect((byte)act, 0x04); } catch { }

            sb.AppendLine("active=" + act + " battery=" + _lastBatt + "% state=" +
                Rz2.RzDevice.ChargeName(_lastCharge) + " link=" + Rz2.RzDevice.LinkName(_lastLink));
            sb.AppendLine("config edges(high/mid)=" + _battMidThreshold + "/" + _battLowThreshold +
                " smooth=" + _battGradient + " zones=" + BattMaskFor((byte)act) +
                " bright=" + _battBrightness);
            sb.AppendLine("note: this test changes the LIVE layer only and puts the stored colour back");

            int[] levels = new int[] { 100, 95, 90, 85, 80, 75, 70, 65, 60, 55, 50, 45 };
            string prev = "";
            int changed = 0;
            int okCount = 0;
            sb.AppendLine();
            sb.AppendLine("pct  band       wanted    live      ok");
            try
            {
                foreach (int pct in levels)
                {
                    _lastBatt = pct;
                    _lastCharge = Rz2.RzDevice.ChargeOnBattery;
                    _battBand = BattBand.None;
                    _battDrv.ResetGap();
                    BatteryColourTick(true);
                    byte[] live = _dev.GetEffect(RzDevice.LightSlotLive, 0x04);

                    BattRamp ramp = BuildBattRamp((byte)act);
                    BattInputs inp = new BattInputs();
                    inp.Percent = pct;
                    inp.Charge = Rz2.RzDevice.ChargeOnBattery;
                    inp.Profile = (byte)act;
                    BattDecision want = BatteryColours.Decide(ramp, inp);

                    string liveHex = live == null ? "unreadable"
                        : live[6].ToString("x2") + live[7].ToString("x2") + live[8].ToString("x2");
                    bool ok = live != null && want.Valid && BatteryDriver.Matches(live, want.Payload);
                    if (ok) okCount++;
                    if (ok && prev.Length > 0 && prev != liveHex) changed++;
                    prev = liveHex;
                    sb.AppendLine(string.Format("{0,-4} {1,-10} {2,-9} {3,-9} {4}",
                        pct, BatteryColours.Name(want.Band), want.Hex(), liveHex, ok ? "yes" : "NO"));
                }

                // 1.7.1: simulate the post-sleep state - the record is intact but the zone is off -
                // and prove the writer brings it back instead of calling it "already correct".
                try
                {
                    _dev.SetBrightness(RzDevice.LightSlotLive, 0x04, 0);
                    Thread.Sleep(120);
                    int before = _dev.GetBrightness(RzDevice.LightSlotLive, 0x04);
                    _battDrv.ResetGap();
                    BatteryColourTick(true);
                    Thread.Sleep(150);
                    int after = _dev.GetBrightness(RzDevice.LightSlotLive, 0x04);
                    sb.AppendLine();
                    sb.AppendLine("darkRepair: brightness before=" + before + " after=" + after +
                        " ok=" + (before >= 0 && before <= BatteryDriver.DarkFloor &&
                                  after >= 0 && after > BatteryDriver.DarkFloor));
                }
                catch (Exception ex) { sb.AppendLine("darkRepair failed: " + ex.Message); }
            }
            finally
            {
                // Put the profile's own colour back on the live layer, so the mouse is not left on a
                // simulated level until the next state change.
                try
                {
                    if (storedLogo != null && storedLogo.Length >= 9)
                    {
                        byte[] pl = new byte[7];
                        pl[0] = storedLogo[2]; pl[1] = storedLogo[3]; pl[2] = storedLogo[4];
                        pl[3] = storedLogo[5]; pl[4] = storedLogo[6]; pl[5] = storedLogo[7]; pl[6] = storedLogo[8];
                        _dev.SetEffect(RzDevice.LightSlotLive, 0x04, pl);
                    }
                }
                catch { }
            }

            sb.AppendLine();
            sb.AppendLine("levels=" + levels.Length + " readBackOk=" + okCount + " visibleChanges=" + changed);
            sb.AppendLine("(8-step bands over this range expect 4-6 visible changes; 0 means the user " +
                "would still see a fixed colour)");
            return sb.ToString();
        }

        // Headless proof for the battery colours: simulate every charge state, check the live
        // LEDs follow the ramp, check the profile's stored record is untouched, then switch the
        // feature off and check the stored colour comes back.
        public string BatteryColourTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) return "no device\r\n";
            // Freeze the timers: the battery poll would overwrite the simulated values under us.
            try { if (_battTimer != null) _battTimer.Stop(); } catch { }
            try { if (_pwTimer != null) _pwTimer.Stop(); } catch { }
            try { if (_rgbTimer != null) _rgbTimer.Stop(); } catch { }
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            sb.AppendLine("activeProfile=" + act + " battery=" + _lastBatt + "% state=" + Rz2.RzDevice.ChargeName(_lastCharge) +
                " link=" + Rz2.RzDevice.LinkName(_lastLink));
            sb.AppendLine("config batteryOn=" + _rgbBattSaved + " brightness=" + _battBrightness +
                " thresholds=" + _battMidThreshold + "/" + _battLowThreshold + " zones=" + BattMaskFor(_battActive) + " gradient=" + _battGradient);

            byte[][] storedBefore = new byte[3][];
            for (int i = 0; i < LightZones.Length; i++)
            {
                storedBefore[i] = _dev.GetEffect((byte)act, LightZones[i]);
                sb.AppendLine("storedBefore " + ZoneName(LightZones[i]) + "=" +
                    (storedBefore[i] == null ? "null" : HexBytes(storedBefore[i])));
            }

            // Distinct colours: low red, medium amber, high green, charging magenta, full blue.
            SetBattColour("charge", 0xFF, 0x00, 0xFF);
            SetBattColour("full", 0x00, 0x00, 0xFF);
            SetBattColour("high", 0x44, 0xD6, 0x2C);
            SetBattColour("mid", 0xFF, 0xB0, 0x00);
            SetBattColour("low", 0xFF, 0x00, 0x00);
            _battMidThreshold = 60;
            _battLowThreshold = 20;
            _battGradient = true;

            _rgbLoading = true;
            _rgbBattOn.Checked = true;
            _rgbLoading = false;

            // ---- A) zone scope: only the logo follows the battery ----
            SetBattZonesForTest(false, true, false);
            _lastBatt = 80;
            _lastCharge = Rz2.RzDevice.ChargeOnBattery;
            _battBand = BattBand.None;
            BatteryColourTick(true);
            Thread.Sleep(120);
            byte[] logoLive = _dev.GetEffect(RzDevice.LightSlotLive, 0x04);
            byte[] wheelLive = _dev.GetEffect(RzDevice.LightSlotLive, 0x01);
            byte[] baseLive = _dev.GetEffect(RzDevice.LightSlotLive, 0x0A);
            string scopeName;
            byte[] scopeWant;
            BatteryTarget(out scopeName, out scopeWant);          // the 80 % blend
            bool scopeOk = SameEffect(logoLive, scopeWant) &&
                           SameRecord(wheelLive, storedBefore[0]) && SameRecord(baseLive, storedBefore[2]);
            sb.AppendLine("scope logoOnly ok=" + scopeOk + " logo=" + HexBytes(logoLive) +
                " wheel=" + HexBytes(wheelLive) + " base=" + HexBytes(baseLive));

            // ---- A2) sleep/wake: the firmware puts the stored record back on the live layer.
            // Before the fix this left the LED on the profile colour for up to 60 s; the tick now
            // reads the LEDs and repairs them immediately.
            byte[] storedLogoPayload = new byte[4];
            if (storedBefore[1] != null)
            {
                int slen = (storedBefore[1][2] == 0x01 || storedBefore[1][2] == 0x05 ||
                            (storedBefore[1][2] == 0x02 && storedBefore[1][3] == 0x01)) ? 7 : 4;
                byte[] pl = new byte[slen];
                Array.Copy(storedBefore[1], 2, pl, 0, slen);
                storedLogoPayload = pl;
            }
            _dev.SetEffect(RzDevice.LightSlotLive, 0x04, storedLogoPayload);   // "wake restore"
            Thread.Sleep(120);
            byte[] wiped = _dev.GetEffect(RzDevice.LightSlotLive, 0x04);
            BatteryColourTick(true);
            Thread.Sleep(120);
            byte[] healed = _dev.GetEffect(RzDevice.LightSlotLive, 0x04);
            bool repairedOk = wiped != null && scopeWant != null && !SameEffect(wiped, scopeWant) && SameEffect(healed, scopeWant);
            sb.AppendLine("wakeRestore wiped=" + HexBytes(wiped) + " repaired=" + HexBytes(healed) + " ok=" + repairedOk);

            // ---- A3) full reconnect path (what a sleep -> wake does): MarkLost + TryReattach
            // must bring the battery colour back without waiting for a timer.
            MarkLost("test: simulated sleep");
            bool re = false;
            for (int t = 0; t < 10 && !re; t++) { re = TryReattach(); if (!re) Thread.Sleep(300); }
            Thread.Sleep(200);
            byte[] afterReconnect = _dev != null ? _dev.GetEffect(RzDevice.LightSlotLive, 0x04) : null;
            // Connect() refreshes the battery, so the expected colour is the one for the real
            // percentage, not the simulated 80 % used above.
            string nowName;
            byte[] nowWant;
            bool haveNow = BatteryTarget(out nowName, out nowWant);
            bool reconnectOk = re && afterReconnect != null && haveNow && SameEffect(afterReconnect, nowWant);
            sb.AppendLine("reconnect reapplied=" + reconnectOk + " logo=" + HexBytes(afterReconnect) +
                " expected=" + (haveNow ? HexBytes(nowWant) : "n/a") + " (" + _lastBatt + "%, " + nowName + ")");

            // ---- B) gradient: blend between the steps, no jump at the thresholds ----
            SetBattZonesForTest(true, true, true);
            string blend40 = GradientStep(40, sb);
            string exact60 = GradientStep(60, sb);
            string blend80 = GradientStep(80, sb);
            string exact100 = GradientStep(100, sb);
            bool g40 = Between(blend40, "ff-00-00", "ff-b0-00");   // red -> amber
            bool g60 = exact60 == "ff-b0-00";
            bool g80 = Between(blend80, "ff-b0-00", "44-d6-2c");   // amber -> green
            bool g100 = exact100 == "44-d6-2c";
            sb.AppendLine("gradient 40%=" + blend40 + " between=" + g40);
            sb.AppendLine("gradient 60%=" + exact60 + " exactMid=" + g60);
            sb.AppendLine("gradient 80%=" + blend80 + " between=" + g80);
            sb.AppendLine("gradient 100%=" + exact100 + " exactHigh=" + g100);

            // ---- C) gradient off: discrete steps again ----
            _rgbLoading = true;
            _battGrad.Checked = false;
            _rgbLoading = false;
            _battGradient = false;
            // 1.6.0 band model: "Low from 20" means 20 is the first Medium point, so the pure low
            // colour is everything below it.
            string discrete40 = GradientStep(40, sb);
            string discrete20 = GradientStep(15, sb);
            bool dOk = discrete40 == "ff-b0-00" && discrete20 == "ff-00-00";
            sb.AppendLine("discrete 40%=" + discrete40 + " 15%=" + discrete20 + " ok=" + dOk);

            bool storedKept = true;
            for (int i = 0; i < LightZones.Length; i++)
            {
                byte[] now = _dev.GetEffect((byte)act, LightZones[i]);
                if (storedBefore[i] == null || now == null || !SameRecord(storedBefore[i], now)) storedKept = false;
                Thread.Sleep(20);
            }
            sb.AppendLine("storedRecordUntouched=" + storedKept);

            // ---- D) switch off: the stored colour must come back on the live layer ----
            _rgbLoading = true;
            _rgbBattOn.Checked = false;
            _rgbLoading = false;
            _battGradient = true;
            RestoreStoredLighting();
            Thread.Sleep(150);
            bool back = true;
            string liveNow = "";
            for (int i = 0; i < LightZones.Length; i++)
            {
                byte[] live = _dev.GetEffect(RzDevice.LightSlotLive, LightZones[i]);
                liveNow += " " + ZoneName(LightZones[i]) + "=" + (live == null ? "null" : HexBytes(live));
                if (storedBefore[i] == null || live == null || !SameRecord(storedBefore[i], live)) back = false;
                Thread.Sleep(20);
            }
            sb.AppendLine("restoredAfterOff=" + back + ":" + liveNow);
            sb.AppendLine("savedConfig=" + File.Exists(RgbConfigPath));
            return sb.ToString();
        }

        // Headless check that the Battery colours tab follows the profile selection: for every
        // profile it runs the exact refresh the profile switch uses and prints what the widgets
        // ended up showing next to the stored values.
        public string BattDump()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("profiles=" + string.Join(",", Array.ConvertAll(_profileIds.ToArray(), delegate(byte b) { return b.ToString(); })));
            for (int i = 0; i < _profileIds.Count; i++)
            {
                byte prof = _profileIds[i];
                // Drive the real combo, exactly like a user click, so the test covers SelectProfile
                // and not just the refresh helper.
                _profiles.SelectedIndex = i;
                Application.DoEvents();
                _profile = prof;
                _battEditing = prof;
                RefreshBatteryTab();
                Application.DoEvents();
                Dictionary<string, byte[]> cols = BattColoursFor(prof);
                sb.AppendLine("profile=" + prof +
                    " mask=" + BattMaskFor(prof) +
                    " uiMask=" + ((_battZoneWheel.Checked ? 1 : 0) | (_battZoneLogo.Checked ? 2 : 0) | (_battZoneBase.Checked ? 4 : 0)) +
                    " charge=" + HexBytes(cols["charge"]) + " high=" + HexBytes(cols["high"]) + " mid=" + HexBytes(cols["mid"]) +
                    " btnHigh=" + _battBtnHigh.BackColor.R + "," + _battBtnHigh.BackColor.G + "," + _battBtnHigh.BackColor.B +
                    " note=" + (_battNote != null ? _battNote.Text.Replace("\n", " / ") : "-") +
                    " zoneNote=" + (_zoneBattNote != null ? _zoneBattNote.Text : "-"));
            }
            // Edit-then-switch: a colour set on one profile must not leak into another.
            if (_profileIds.Count >= 2)
            {
                byte first = _profileIds[0], second = _profileIds[1];
                _profiles.SelectedIndex = 1;
                Application.DoEvents();
                sb.AppendLine("edit on profile=" + _battEditing);
                SetBattColour("high", 0x01, 0x02, 0x03);
                _profiles.SelectedIndex = 0;
                Application.DoEvents();
                sb.AppendLine("after switch back editing=" + _battEditing +
                    " first.high=" + HexBytes(BattColoursFor(first)["high"]) +
                    " second.high=" + HexBytes(BattColoursFor(second)["high"]) +
                    " uiHigh=" + _battBtnHigh.BackColor.R + "," + _battBtnHigh.BackColor.G + "," + _battBtnHigh.BackColor.B);
            }
            return sb.ToString();
        }

        // Sets the three zone checkboxes without letting their handlers fight the test.
        void SetBattZonesForTest(bool wheel, bool logo, bool baselight)
        {
            _rgbLoading = true;
            _battZoneWheel.Checked = wheel;
            _battZoneLogo.Checked = logo;
            _battZoneBase.Checked = baselight;
            _rgbLoading = false;
            _battZoneMask = (wheel ? 1 : 0) | (logo ? 2 : 0) | (baselight ? 4 : 0);
            _battApplied = "";
        }

        // One battery level through the real tick, then the live logo colour as "rr-gg-bb".
        // 1.6.0: the tick is forced here - the pacing belongs to automatic writes only, and a test
        // that has to reset a timestamp to make the feature run is a test of the timestamp.
        string GradientStep(int pct, StringBuilder sb)
        {
            _lastBatt = pct;
            _lastCharge = Rz2.RzDevice.ChargeOnBattery;
            _battBand = BattBand.None;
            _battDrv.ResetGap();
            BatteryColourTick(true);
            Thread.Sleep(100);
            byte[] live = _dev.GetEffect(RzDevice.LightSlotLive, 0x04);
            if (live == null) return "null";
            return live[6].ToString("x2") + "-" + live[7].ToString("x2") + "-" + live[8].ToString("x2");
        }

        // True when `hex` lies strictly inside the ramp between the two endpoint colours on at
        // least one channel - i.e. it is a blend, not one of the steps.
        static bool Between(string hex, string aHex, string bHex)
        {
            string[] h = hex.Split('-'), a = aHex.Split('-'), b = bHex.Split('-');
            if (h.Length != 3 || a.Length != 3 || b.Length != 3) return false;
            bool inside = false;
            for (int i = 0; i < 3; i++)
            {
                int v = Convert.ToInt32(h[i], 16), av = Convert.ToInt32(a[i], 16), bv = Convert.ToInt32(b[i], 16);
                int lo = Math.Min(av, bv), hi = Math.Max(av, bv);
                if (v < lo || v > hi) return false;     // outside the ramp: not a blend
                if (v > lo && v < hi) inside = true;
            }
            return inside;
        }

        async void SendRaw()
        {
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            byte cls = 0, cmd = 0;
            List<byte> args = new List<byte>();
            try
            {
                cls = Convert.ToByte(_rawCls.Text.Replace("0x", ""), 16);
                cmd = Convert.ToByte(_rawCmd.Text.Replace("0x", ""), 16);
                foreach (string s in _rawArgs.Text.Split(new char[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
                    args.Add(Convert.ToByte(s.Replace("0x", ""), 16));
            }
            catch (Exception ex) { MessageBox.Show("Error: " + ex.Message); return; }
            byte[] rep = null;
            DeviceResult r = await RunOnDeviceAsync("raw-command", delegate(Rz2.IRzDevice dev)
            {
                rep = dev.Raw(cls, cmd, args.ToArray());
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { MessageBox.Show("Error: " + r.Message); return; }
            StringBuilder sb = new StringBuilder(_rawOut.Text);
            sb.AppendLine("> " + _rawCls.Text + " " + _rawCmd.Text + " [" + args.Count + "]");
            if (rep == null) sb.AppendLine("  no reply");
            else
            {
                sb.AppendLine("  status=0x" + rep[0].ToString("x2"));
                StringBuilder a = new StringBuilder();
                for (int i = 8; i < 44; i++) a.Append(rep[i].ToString("x2") + " ");
                sb.AppendLine("  " + a);
            }
            _rawOut.Text = sb.ToString();
            _rawOut.SelectionStart = _rawOut.TextLength;
            _rawOut.ScrollToCaret();
        }

        // ---------------- write mappings ----------------
        MapEntry BuildEntry(int i)
        {
            byte type = OutTypes.Values[_typeBox[i].SelectedIndex];
            string param = _paramBox[i].SelectedItem as string;
            MapEntry m = _map[i];
            m.OutType = type;
            m.Mode = (byte)(_hsBox[i].Checked ? 1 : _mode);
            m.Data = new byte[0];
            switch (type)
            {
                case OutTypes.Disabled: break;
                case OutTypes.Keyboard:
                    {
                        byte u;
                        if (param != null && Keys.Map.TryGetValue(param, out u))
                        {
                            byte mod = 0;
                            for (int b = 0; b < Modifiers.Bits.Length; b++) if (_modBox[i][b].Checked) mod |= Modifiers.Bits[b];
                            m.Data = new byte[] { mod, u };
                        }
                        break;
                    }
                case OutTypes.MouseButton:
                    {
                        int ix = Array.IndexOf(MouseActions.Names, param);
                        m.Data = new byte[] { MouseActions.Ids[ix < 0 ? 0 : ix] };
                        break;
                    }
                case OutTypes.Media:
                    {
                        int ix = Array.IndexOf(Media.Names, param);
                        m.Data = new byte[] { 0x00, Media.Usages[ix < 0 ? 0 : ix] };
                        break;
                    }
                case OutTypes.NavigateProfile:
                    {
                        int ix = Array.IndexOf(ProfileActions.Names as string[], param);
                        m.Data = (byte[])ProfileActions.Data[ix < 0 ? 0 : ix].Clone();
                        break;
                    }
                case OutTypes.Sensitivity:
                    {
                        int ix = Array.IndexOf(SensActions.Names, param);
                        if (ix <= 0)
                        {
                            ushort v = (ushort)_clutchDpi.Value;
                            m.Data = new byte[] { 0x05, (byte)(v >> 8), (byte)v, (byte)(v >> 8), (byte)v };
                        }
                        else m.Data = new byte[] { SensActions.Ids[ix] };
                        break;
                    }
                case OutTypes.SideScroll:
                    m.Data = new byte[] { (byte)(param == "Scroll right" ? 0x69 : 0x68), 0x00, 0x14 };
                    break;
                case OutTypes.ScrollMode: m.Data = new byte[] { 0x01 }; break;
                case OutTypes.Lighting:
                    {
                        int ix = Array.IndexOf(LightingActions.Names, param);
                        m.Data = new byte[] { LightingActions.Ids[ix < 0 ? 0 : ix] };
                        break;
                    }
                case OutTypes.PowerKey:
                case OutTypes.RazerKey:
                    {
                        int ix = Array.IndexOf(PowerActions.Names, param);
                        m.Data = new byte[] { PowerActions.Ids[ix < 0 ? 0 : ix] };
                        break;
                    }
                case OutTypes.DoubleClick:
                case OutTypes.ModeButton: m.Data = new byte[] { 0x01 }; break;
                case OutTypes.MacroI:
                case OutTypes.MacroIV:
                    m.Data = new byte[] { (byte)(_paramBox[i].SelectedIndex + 1) };
                    break;
            }
            return m;
        }

        // Headless write test: temp profile, one normal + one Hypershift record, verify, delete.
        // "Profile changed on the mouse, then the user saves without reconnecting" scenario.
        public string NameTest()
        {
            StringBuilder sb = new StringBuilder();
            byte id = _profile;
            string res = RenameCore(id, "Antrenman");
            sb.AppendLine("result=" + res);
            sb.AppendLine("displayNow=" + DisplayName(id));
            sb.AppendLine("comboText=" + (_profiles.SelectedItem as string));
            sb.AppendLine("currentLabel=" + (_currentLbl != null ? _currentLbl.Text : "null"));
            sb.AppendLine("fileExists=" + File.Exists(NamesPath));
            // keep it, so the user sees a named profile; report where it lives
            return sb.ToString();
        }

        // DPI/polling must stick on a profile that is *not* active and must survive switching.
        public string UiProbe(string idText)
        {
            StringBuilder sb = new StringBuilder();
            byte want;
            if (byte.TryParse(idText, out want))
            {
                int ix = _profileIds.IndexOf(want);
                if (ix >= 0) { _profiles.SelectedIndex = ix; Application.DoEvents(); Thread.Sleep(400); Application.DoEvents(); }
            }
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            sb.AppendLine("selected=" + _profile + " active=" + act);
            sb.AppendLine("label=" + _dpiLabel.Text);
            sb.AppendLine("dpiField=" + _dpi.Value + " pollField=" + (_poll.SelectedItem as string));
            sb.AppendLine("storedOnSelected=" + ((_dev.GetDpi(_profile) ?? new ushort[2])[0]) +
                " pollStored=" + _dev.GetPollRate(_profile));
            // What the Clutch DPI row claims, and what the clutch record actually holds.
            byte[] cr = ReadClutchRecord();
            sb.AppendLine("clutchField=" + _clutchDpi.Value + " clutchEnabled=" + _clutchDpi.Enabled +
                " clutchState=" + (_clutchState != null ? _clutchState.Text : ""));
            sb.AppendLine("clutchRecord=" + (cr == null ? "null" : BitConverter.ToString(cr)));
            // Lighting is per profile: prove the tab follows the selection and reads that slot.
            int lzx = 4;
            byte[] lz = _dev.GetEffect(_profile, (byte)lzx);
            sb.AppendLine("lightingEditing=" + (_rgbEditing != null ? _rgbEditing.Text : ""));
            sb.AppendLine("lightingZone4=" + (lz == null ? "null" : BitConverter.ToString(lz)) +
                " brightness=" + _dev.GetBrightness(_profile, (byte)lzx));
            byte[] lz2 = _dev.GetEffect(_profile == 1 ? (byte)2 : (byte)1, (byte)lzx);
            sb.AppendLine("otherSlotZone4=" + (lz2 == null ? "null" : BitConverter.ToString(lz2)));
            return sb.ToString();
        }

        public string DpiTest()
        {
            StringBuilder sb = new StringBuilder();
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            if (act <= 0) return "no active profile";
            byte other = 0;
            foreach (byte id in _profileIds) if (id != act) { other = id; break; }
            if (other == 0) return "only one profile";

            ushort before = 0, stored = 0;
            try { ushort[] b = _dev.GetDpi(other); if (b != null) before = b[0]; } catch { }
            int beforePoll = _dev.GetPollRate(other);
            int target = before == 1200 ? 1000 : 1200;
            int targetPoll = beforePoll == 500 ? 1000 : 500;

            bool w = _dev.SetDpi(other, (ushort)target, (ushort)target);
            bool wp = _dev.SetPollRate(other, (ushort)targetPoll);
            Thread.Sleep(120);
            try { ushort[] b2 = _dev.GetDpi(other); if (b2 != null) stored = b2[0]; } catch { }
            int storedPoll = _dev.GetPollRate(other);

            // active profile must not have moved
            ushort actLive = 0, actNow = 0;
            try { ushort[] a = _dev.GetDpi((byte)act); if (a != null) actLive = a[0]; } catch { }

            // round trip: activate the other profile and come back
            _dev.SetActiveProfile(other); Thread.Sleep(500);
            ushort afterSwitch = 0, liveOnOther = 0;
            try { ushort[] a = _dev.GetDpi((byte)act); if (a != null) afterSwitch = a[0]; } catch { }
            try { ushort[] a = _dev.GetDpi(other); if (a != null) liveOnOther = a[0]; } catch { }
            int pollOnOther = _dev.GetPollRate(other);
            _dev.SetActiveProfile((byte)act); Thread.Sleep(500);
            try { ushort[] a = _dev.GetDpi((byte)act); if (a != null) actNow = a[0]; } catch { }

            sb.AppendLine("active=" + act + " other=" + other + " target=" + target + " targetPoll=" + targetPoll);
            sb.AppendLine("beforeOnOther=" + before + " writeAck=" + w + " writePollAck=" + wp);
            sb.AppendLine("storedOnOther=" + stored + " storedPoll=" + storedPoll);
            sb.AppendLine("afterRoundTripOnOther=" + afterSwitch + " pollOnOtherActive=" + pollOnOther);
            sb.AppendLine("liveWhileOtherActive=" + liveOnOther);
            sb.AppendLine("activeProfileDpi=" + actLive + " -> " + actNow + " (poll " + _dev.GetPollRate((byte)act) + ")");

            // Second half: the real Apply path on a profile that is not active.
            _profiles.SelectedIndex = _profileIds.IndexOf(other);
            Application.DoEvents();
            _dpi.Value = target;
            int pix = _poll.Items.IndexOf(targetPoll.ToString());
            if (pix >= 0) _poll.SelectedIndex = pix;
            ApplyProfileSettings(true);
            sb.AppendLine("applyMessage=" + (_lastApply ?? ""));
            sb.AppendLine("applyStoredDpi=" + (_dev.GetDpi(other) ?? new ushort[2])[0] +
                " applyStoredPoll=" + _dev.GetPollRate(other));
            int actAfterApply = _dev.ActiveProfile();
            sb.AppendLine("activeAfterApply=" + actAfterApply + " selectedInUi=" + _profile);

            // restore
            _dev.SetDpi(other, before, before);
            _dev.SetPollRate(other, (ushort)(beforePoll > 0 ? beforePoll : 1000));
            if (before >= 100) { _dpiWanted[other] = before; SaveDpiWanted(); }
            sb.AppendLine("restored=" + before + "/" + beforePoll);
            return sb.ToString();
        }

        // Headless proof for the Clutch DPI path: read the record, push a different value through
        // the same code the Apply button runs, read it back, then restore the original value.
        // This is the test that fails on 1.0.1 (the field was never written at all).
        public string ClutchTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) return "no device\n";
            int old = -1;
            byte[] before = ReadClutchRecord();
            sb.AppendLine("profile=" + _profile + " layer=" + _mode + " uiField=" + _clutchDpi.Value);
            sb.AppendLine("recordBefore=" + (before == null ? "null" : BitConverter.ToString(before)));
            if (before == null || before.Length == 0) return sb.AppendLine("no clutch record").ToString();
            if (before[0] == OutTypes.Sensitivity && before.Length >= 6) old = (before[2] << 8) | before[3];

            int target = old == 800 ? 1000 : 800;
            _clutchDpi.Value = target;
            ApplyProfileSettings(true);
            sb.AppendLine("applyMessage=" + (_lastApply ?? "").Replace("\r", " ").Replace("\n", " | "));

            byte[] after = ReadClutchRecord();
            int stored = (after != null && after.Length >= 6) ? ((after[2] << 8) | after[3]) : -1;
            sb.AppendLine("target=" + target + " recordAfter=" + (after == null ? "null" : BitConverter.ToString(after)) + " stored=" + stored);
            sb.AppendLine("written=" + (stored == target));

            if (old > 0)
            {
                _clutchDpi.Value = old;
                ApplyProfileSettings(true);
                byte[] back = ReadClutchRecord();
                int now = (back != null && back.Length >= 6) ? ((back[2] << 8) | back[3]) : -1;
                sb.AppendLine("restoreTo=" + old + " stored=" + now + " restored=" + (now == old));
            }
            return sb.ToString();
        }

        public string SwitchTest()
        {
            StringBuilder sb = new StringBuilder();
            int act = -1;
            try { act = _dev.ActiveProfile(); } catch { }
            if (act <= 0) return "no active profile";
            byte other = (byte)(act == 1 ? 2 : 1);
            if (!_profileIds.Contains(other)) return "only one profile";
            _profiles.SelectedIndex = _profileIds.IndexOf(other);
            Application.DoEvents();

            string beforeOther = RecStr(other, 0x04);
            string beforeAct = RecStr((byte)act, 0x04);

            _typeBox[0].SelectedIndex = Array.IndexOf(OutTypes.Values, OutTypes.Keyboard);
            FillParams(0);
            SelectParam(0, "q");
            _dirty[0] = true;
            string failed;
            int ok = ApplyRows(out failed);

            string afterOther = RecStr(other, 0x04);
            string afterAct = RecStr((byte)act, 0x04);
            int actNow = -1;
            try { actNow = _dev.ActiveProfile(); } catch { }

            sb.AppendLine("activeBefore=" + act + " selected=" + other + " written=" + ok + " fail=" + failed.Replace("\n", " "));
            sb.AppendLine("otherBefore=" + beforeOther + " otherAfter=" + afterOther);
            sb.AppendLine("activeSlotBefore=" + beforeAct + " activeSlotAfter=" + afterAct);
            sb.AppendLine("activeAfterApply=" + actNow + " comboText=" + (_profiles.SelectedItem as string));
            _dirty[0] = false;
            return sb.ToString();
        }

        string RecStr(byte profile, byte input)
        {
            List<KeyValuePair<byte, byte[]>> recs = _dev.ReadMappings(profile, 0);
            if (recs == null) return "read-fail";
            foreach (KeyValuePair<byte, byte[]> kv in recs)
                if (kv.Key == input) return BitConverter.ToString(kv.Value);
            return "none";
        }

        public string SelfTestWrite()
        {
            StringBuilder sb = new StringBuilder();
            List<byte> ids = FreshIds();
            int count0 = FreshCount();
            // Without a fresh id list FreeIdIn() falls back to 1 - the test would write into the
            // real profile 1. Refuse instead (this bit us on 15.11.2026).
            if (ids.Count == 0) return "no profile list from the device - test skipped";
            if (count0 != ids.Count) return "profile count/list mismatch (" + count0 + " vs " + ids.Count + ") - test skipped";
            byte id = FreeIdIn(ids);
            if (ids.Contains(id)) return "no free profile id - test skipped";
            if (!_dev.CreateProfile(id)) { return "create failed"; }
            int count1 = FreshCount();
            if (count1 <= count0) return "create did not add a profile - test skipped, nothing written";
            LoadProfiles();
            int six = _profileIds.IndexOf(id);
            if (six < 0) return "temp profile " + id + " not in the list - test skipped";
            _profiles.SelectedIndex = six;
            Application.DoEvents();

            // Row 0: keyboard 'x' with Ctrl; row 1: Hypershift 'y'
            _typeBox[0].SelectedIndex = Array.IndexOf(OutTypes.Values, OutTypes.Keyboard);
            FillParams(0);
            SelectParam(0, "x");
            _modBox[0][0].Checked = true;
            _hsBox[0].Checked = false;
            _dirty[0] = true;

            _typeBox[1].SelectedIndex = Array.IndexOf(OutTypes.Values, OutTypes.Keyboard);
            FillParams(1);
            SelectParam(1, "y");
            _hsBox[1].Checked = true;
            _dirty[1] = true;

            string failed;
            int ok = ApplyRows(out failed);
            sb.AppendLine("rowsWritten=" + ok + " fail=" + failed.Replace("\n", " "));

            LoadMappings();
            sb.AppendLine("verify mode0 side4=" + BitConverter.ToString(_map[0].Data) + " type=0x" + _map[0].OutType.ToString("x2"));
            _hsMode.Checked = true;
            Application.DoEvents();
            sb.AppendLine("verify mode1 side5=" + BitConverter.ToString(_map[1].Data) + " type=0x" + _map[1].OutType.ToString("x2"));
            _hsMode.Checked = false;

            if (count1 > count0)
            {
                // The mouse can be asleep right after the write test; a single refused delete used
                // to leak the temp profile on the device. Retry with backoff and report the truth.
                bool del = false;
                for (int a = 0; a < 5 && !del; a++)
                {
                    try { del = _dev.DeleteProfile(id); } catch { }
                    if (!del) Thread.Sleep(400);
                }
                sb.AppendLine("tempProfileDeleted=" + del);
            }
            else sb.AppendLine("WARNING: create did not add a profile, nothing deleted");
            LoadProfiles();
            sb.AppendLine("profilesLeft=" + _profileIds.Count);

            // Rename round-trip on profile 2 must preserve its GUID prefix.
            byte[] g1 = null, g2 = null;
            string n1 = null, n2 = null;
            try { g1 = _dev.GetProfileGuid(2); n1 = _dev.GetProfileName(2); } catch { }
            try { _dev.SetProfileName(2, n1 ?? "x", g1); } catch { }
            try { g2 = _dev.GetProfileGuid(2); n2 = _dev.GetProfileName(2); } catch { }
            sb.AppendLine("rename: guidSame=" + (g1 != null && g2 != null && BitConverter.ToString(g1) == BitConverter.ToString(g2)) +
                " nameSame=" + (n1 == n2) + " name=" + n2);
            return sb.ToString();
        }

        // Headless state dump used by --selftest.
        // --- drop simulation helpers (cli --droptest) ---
        public string DropTest1() { return _dev != null ? "yes" : "no"; }

        // Handle closed behind our back: the next write must reopen by itself.
        public string DropTest2()
        {
            if (_dev == null) return "no device";
            _dev.Close();
            byte[] r = Tx(0x00, 0x85, new byte[] { 0, 0 }, 2);
            return r != null ? "ok status=0x" + r[0].ToString("x2") : "failed";
        }

        // Full loss: drop the reference and let the reconnect timer path take over.
        public string DropTest3()
        {
            MarkLost("simulated pull");
            bool back = false;
            for (int i = 0; i < 10 && !back; i++) { back = TryReattach(); if (!back) Thread.Sleep(400); }
            if (!back) return "not reattached";
            RefreshBattery();
            return _dev != null ? "reattached, status=" + _status.Text.Substring(0, Math.Min(30, _status.Text.Length)) : "no";
        }

        public string SelfTest()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("comboItems=" + _profiles.Items.Count + " ids=" + _profileIds.Count);
            sb.AppendLine("profile=" + _profile + " mode=" + _mode + " name=" + _nameBox.Text);
            for (int i = 0; i < _map.Count; i++)
                sb.AppendLine(MapTable.InputKeys[i] + " type=0x" + _map[i].OutType.ToString("x2") +
                    " data=" + BitConverter.ToString(_map[i].Data) + " hs=" + (_hsBox[i].Checked ? 1 : 0));
            try { sb.AppendLine("dpi=" + _dpi.Value + " poll=" + (_poll.SelectedItem as string)); } catch { }
            return sb.ToString();
        }

        // Prepares the rows to write (UI thread: reads the table and the combo boxes) and returns
        // the parallel index list so the caller can clear the right _dirty flags afterwards.
        void PrepareRows(List<MapEntry> todo, List<int> idx)
        {
            for (int i = 0; i < _map.Count; i++)
            {
                if (_onlyDirty.Checked && !_dirty[i]) continue;
                todo.Add(BuildEntry(i));
                idx.Add(i);
            }
        }

        // Writes the prepared records with the echo check and retry. Thread-agnostic: it touches
        // only the device (and the passed-in lists), so the worker can run it off the UI thread.
        int WriteRowsCore(Rz2.IRzDevice dev, byte profile, List<MapEntry> todo, out bool[] written, out string failed)
        {
            int ok = 0, fails = 0;
            StringBuilder sb = new StringBuilder();
            written = new bool[todo.Count];
            for (int t = 0; t < todo.Count; t++)
            {
                MapEntry m = todo[t];
                byte[] args = m.Args(profile);
                bool done = false;
                for (int attempt = 0; attempt < 3 && !done; attempt++)
                {
                    byte[] r = dev.Transact(0x02, 0x0C, args, (byte)args.Length);
                    if (r != null && r[0] == 0x02)
                    {
                        done = true;
                        for (int k = 0; k < args.Length && 8 + k < 88; k++)
                            if (r[8 + k] != args[k]) { done = false; break; }
                    }
                    if (!done) Thread.Sleep(80);
                }
                if (done) { ok++; written[t] = true; fails = 0; }
                else
                {
                    sb.AppendLine("  - " + m.Label);
                    fails++;
                    if (fails >= 3)
                    {
                        sb.AppendLine("  (device lost - remaining rows skipped)");
                        break;
                    }
                }
                Thread.Sleep(40);
            }
            failed = sb.ToString();
            return ok;
        }

        // Lab switches still use the synchronous version (raw _dev): prepare + write + clear the
        // dirty flags in one go. The normal-mode button (ApplyMap) runs the same core on the
        // worker instead.
        int ApplyRows(out string failed)
        {
            List<MapEntry> todo = new List<MapEntry>();
            List<int> idx = new List<int>();
            PrepareRows(todo, idx);
            bool[] written;
            int ok = WriteRowsCore(_dev, _profile, todo, out written, out failed);
            for (int t = 0; t < idx.Count; t++) if (written[t]) _dirty[idx[t]] = false;
            return ok;
        }

        async void ApplyMap()
        {
            if (_dev == null && !TryReattach())
            {
                MessageBox.Show("Device is not attached yet. Plug the mouse back in; the app reconnects on its own.");
                return;
            }
            // A partial read shows rows as "Disabled"; writing those back would really disable
            // buttons the user never touched. Ask first when the table is not known to be complete.
            if (!_mapReadOk && !_onlyDirty.Checked)
            {
                if (MessageBox.Show("The last mapping read from the mouse was incomplete, so some rows may only " +
                    "*look* disabled." + Environment.NewLine + Environment.NewLine +
                    "Writing all rows now can disable buttons you did not touch. Write anyway?",
                    "Incomplete read", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            }
            // Prepare on the UI thread (combo boxes), write on the worker thread.
            List<MapEntry> todo = new List<MapEntry>();
            List<int> idx = new List<int>();
            PrepareRows(todo, idx);
            string failed = "";
            bool[] written = null;
            int ok = 0;
            DeviceResult r = await RunOnDeviceAsync("write-mappings", delegate(Rz2.IRzDevice dev)
            {
                ok = WriteRowsCore(dev, _profile, todo, out written, out failed);
                return DeviceResult.Success("done");
            });
            for (int t = 0; t < idx.Count && written != null && t < written.Length; t++)
                if (written[t]) _dirty[idx[t]] = false;
            if (!r.Ok)
            {
                MessageBox.Show("Write failed: " + r.Message + "\n\nClose Razer Synapse and press Reconnect.");
                return;
            }
            if (ok == 0 && failed.Length > 0)
            {
                MessageBox.Show("The device dropped off the bus. Press Reconnect.");
                return;
            }
            MessageBox.Show(ok + " mapping(s) written to profile " + _profile +
                (failed.Length > 0 ? (", failed:\n" + failed) : ".") +
                "\n\nMappings are stored on the mouse itself and survive power cycles.");
            LoadMappings();
        }

        // The footer's master action (1.8.1): every tab has its own prominent Apply button;
        // this one writes them ALL in a single pass, quietly, and reports once. Each part runs
        // its quiet core - the per-tab dialogs stay with the per-tab buttons.
        async void SaveAll()
        {
            if (_dev == null && !TryReattach())
            {
                MessageBox.Show("Device is not attached yet. Plug the mouse back in; the app reconnects on its own.");
                return;
            }
            _status.Text = "Saving all to the mouse...";
            List<string> done = new List<string>();
            List<string> failed = new List<string>();

            // 1) Mappings (Buttons tab): only the rows the table marks dirty.
            List<MapEntry> todo = new List<MapEntry>();
            List<int> idx = new List<int>();
            PrepareRows(todo, idx);
            if (idx.Count > 0)
            {
                string failNote = "";
                bool[] written = null;
                int ok = 0;
                DeviceResult r = await RunOnDeviceAsync("save-all-mappings", delegate(Rz2.IRzDevice dev)
                {
                    ok = WriteRowsCore(dev, _profile, todo, out written, out failNote);
                    return DeviceResult.Success("done");
                });
                for (int t = 0; t < idx.Count && written != null && t < written.Length; t++)
                    if (written[t]) _dirty[idx[t]] = false;
                if (r.Ok)
                {
                    if (ok > 0) { done.Add(ok + " mapping" + (ok == 1 ? "" : "s")); LoadMappings(); }
                    else done.Add("mappings (nothing changed)");
                }
                else failed.Add("mappings" + (failNote.Length > 0 ? ": " + failNote : ""));
            }

            // 2) Profile settings (DPI / polling / debounce / clutch).
            DeviceResult rp = await ApplyProfileSettingsCore(true);
            if (rp.Ok) done.Add("DPI / polling"); else failed.Add("profile settings");

            // 3) Scroll feel.
            DeviceResult rs = await ApplyScrollCore(true);
            if (rs.Ok) done.Add("scroll feel"); else failed.Add("scroll feel");

            // 4) Power & battery.
            DeviceResult rpw = await ApplyPowerTabCore(true);
            if (rpw.Ok) done.Add("power settings"); else failed.Add("power settings");

            // 5) Lighting (profile colour). FinishApplyLightingUi consults _quietApply, so the
            //    field is raised for the call too.
            bool qWas = _quietApply;
            _quietApply = true;
            DeviceResult rl = await ApplyLightingCore(true);
            _quietApply = qWas;
            if (rl.Ok) done.Add("lighting"); else failed.Add("lighting");

            // 6) Host action table (sync, quiet by design).
            SaveHostTable();
            done.Add("action table");

            string msg = "Saved to the mouse: " + string.Join(", ", done.ToArray()) + ".";
            if (failed.Count > 0) msg += "\nCould not write: " + string.Join(", ", failed.ToArray()) + ".";
            _status.Text = _connText.Length > 0 ? _connText : "Saved all.";
            MessageBox.Show(msg, "Save all");
        }

        // =====================================================================================
        // Polling: honest measurement
        // =====================================================================================
        string RateCalPath
        {
            get { return AppPaths.StateFile("rz3_rate_cal.json"); }
        }

        void LoadRateCal()
        {
            _rateCal.Clear();
            try
            {
                if (!File.Exists(RateCalPath)) return;
                foreach (string line in File.ReadAllLines(RateCalPath))
                {
                    string[] p = line.Split(new char[] { '\t' }, 2);
                    int id, hz;
                    if (p.Length == 2 && int.TryParse(p[0], out id) && int.TryParse(p[1], out hz)) _rateCal[id] = hz;
                }
            }
            catch { }
        }

        void SaveRateCal()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                List<int> keys = new List<int>(_rateCal.Keys);
                keys.Sort();
                foreach (int k in keys) sb.AppendLine(k + "\t" + _rateCal[k]);
                File.WriteAllText(RateCalPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        string MeasuredText(byte rawId, int nominal)
        {
            int m;
            if (_rateCal.TryGetValue(rawId, out m) && m > 0)
            {
                string s = "measured avg " + m + "/s";
                if (nominal > 0 && Math.Abs(m - nominal) > Math.Max(40, nominal / 15)) s += " (enum says " + nominal + ")";
                return s;
            }
            return "not measured yet";
        }

        Form ProgressForm(string title, out Label text)
        {
            MeasureForm f = new MeasureForm();
            f.RawSink = new Action<IntPtr>(delegate(IntPtr l) { if (_meter != null) _meter.HandleRawInput(l); });
            f.Text = title;
            f.FormBorderStyle = FormBorderStyle.FixedToolWindow;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.Width = 520;
            f.Height = 150;
            f.ShowInTaskbar = false;
            f.TopMost = true;
            text = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 10f) };
            f.Controls.Add(text);
            f.Show(this);
            f.Activate();
            f.Focus();
            Application.DoEvents();
            // Raw input is registered per window and, on this machine, mouse reports only reach the
            // window that has the focus. Point the meter at the dialog while it is open.
            try { if (_meter != null) _meter.Attach(f.Handle); } catch { }
            f.FormClosed += delegate { try { if (_meter != null) _meter.Attach(Handle); } catch { } };
            return f;
        }

        // Counts reports for `seconds` while pumping the message loop (WM_INPUT only arrives
        // while the loop runs). Returns reports/s, or -1 when raw input is not attached.
        double _lastAvg, _lastPeak;

        double MeasureWindow(double seconds, string caption, Label live)
        {
            if (_meter == null || !_meter.Attached) return -1;
            _meter.ResetWindow();
            _lastPeak = 0;
            long start = _meter.Reports;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                Application.DoEvents();
                if (live != null)
                    live.Text = caption + Environment.NewLine +
                        "Move the mouse in circles - " + (seconds - sw.Elapsed.TotalSeconds).ToString("0.0") + " s left";
                Thread.Sleep(8);
            }
            long end = _meter.Reports;
            _lastAvg = (end - start) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            _lastPeak = _meter.PeakHz;
            return _lastAvg;
        }

        void MeasureCurrentRate()
        {
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            int want = 0;
            int.TryParse(_poll.SelectedItem as string, out want);
            byte rawId = 0;
            try { rawId = _dev.GetPollIdRaw(_profile); } catch { }
            Label live;
            Form f = ProgressForm("Polling rate - profile " + _profile, out live);
            double hz = MeasureWindow(2.5, "Profile " + _profile + ", firmware id " + rawId + " (" + want + " Hz requested)", live);
            f.Close();
            if (hz < 0) { MessageBox.Show("Raw input is not attached; restart Rz3."); return; }
            int measured = (int)Math.Round(hz);
            int peak = (int)Math.Round(_lastPeak);
            if (measured > 0) { _rateCal[rawId] = measured; SaveRateCal(); }
            RefreshPollLabel();
            MessageBox.Show("Requested: " + want + " Hz (firmware id " + rawId + ")" + Environment.NewLine +
                "Measured: " + measured + " reports/s average, " + peak + " Hz peak" + Environment.NewLine + Environment.NewLine +
                (measured > 0
                    ? "Average counts every report; the peak is 1 / shortest gap between two reports, which is " +
                      "the rate the device really runs at. A slow drag lowers only the average."
                    : "No reports arrived: the mouse was still or asleep. A still mouse reports 0/s at every rate."));
        }

        // Walks every id the standard enum does not list (and the listed ones) to find out what
        // the firmware really does with them. Restores the original id afterwards.
        void CalibrateRates()
        {
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            if (_meter == null || !_meter.Attached) { MessageBox.Show("Raw input is not attached; restart Rz3."); return; }
            if (MessageBox.Show("Every id of the polling enum is written to profile " + _profile + " in turn and the " +
                "real report rate is measured (~30 s)." + Environment.NewLine + Environment.NewLine +
                "Keep moving the mouse the whole time. The original setting is restored at the end.",
                "Calibrate polling ids", MessageBoxButtons.OKCancel) != DialogResult.OK) return;

            byte orig = 0;
            try { orig = _dev.GetPollIdRaw(_profile); } catch { }
            Label live;
            Form f = ProgressForm("Calibrating polling ids", out live);
            List<int> done = new List<int>();
            for (int id = 1; id <= 16; id++)
            {
                try { _dev.SetPollIdRaw(_profile, (byte)id); } catch { }
                Thread.Sleep(280);
                double hz = MeasureWindow(1.3, "id " + id + " / 16", live);
                if (hz < 0) break;
                int measured = (int)Math.Round(hz);
                _rateCal[id] = measured;
                done.Add(id);
            }
            f.Close();
            try { _dev.SetPollIdRaw(_profile, orig); } catch { }
            SaveRateCal();

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Profile " + _profile + " (restored to id " + orig + "):");
            if (done.Count == 0) sb.AppendLine("  no measurements - raw input did not deliver anything");
            foreach (int id in done)
            {
                ushort nominal = RzDevice.StdHzOf((byte)id);
                sb.AppendLine("  id " + id + " -> " + _rateCal[id] + "/s" + (nominal > 0 ? "   (enum says " + nominal + ")" : "   (not in the enum)"));
            }
            sb.AppendLine();
            sb.AppendLine("Ids missing from the enum that still produce reports are aliases of a real rate.");
            MessageBox.Show(sb.ToString(), "Calibration result");
            LoadProfileSettings();
        }

        // =====================================================================================
        // Host actions
        // =====================================================================================
        void LoadHostTable()
        {
            _hostTable.Clear();
            try { HostStore.Load(AppPaths.Folder, _hostTable, out _hostEnabled); }
            catch { }
        }

        void SaveHostTable()
        {
            try { HostStore.Save(AppPaths.Folder, _hostTable, _hostEnabled); }
            catch { }
        }

        // ---- test isolation ----------------------------------------------------------------
        // The lab switches deliberately mutate state to prove things (a row flipped to
        // Disabled, a temporary action written and read back). On a developer's own machine the
        // state they mutate is the developer's real configuration, so every such test takes a
        // snapshot first and puts it back afterwards. Without this, running a test cost the user
        // their host actions - measured on 20.11.2026, where --tabtest deleted a live F13 row.
        Dictionary<byte, HostAction[]> SnapshotHostTable()
        {
            Dictionary<byte, HostAction[]> copy = new Dictionary<byte, HostAction[]>();
            foreach (KeyValuePair<byte, HostAction[]> kv in _hostTable)
            {
                if (kv.Value == null) { copy[kv.Key] = null; continue; }
                HostAction[] arr = new HostAction[kv.Value.Length];
                for (int i = 0; i < kv.Value.Length; i++)
                    arr[i] = kv.Value[i] != null ? kv.Value[i].Clone() : null;
                copy[kv.Key] = arr;
            }
            return copy;
        }

        // Restores a snapshot. clearProfile is a profile id whose array existed only because the
        // test invented it; pass 255 to keep every profile.
        void RestoreHostTable(Dictionary<byte, HostAction[]> snapshot, byte clearProfile)
        {
            _hostTable.Clear();
            foreach (KeyValuePair<byte, HostAction[]> kv in snapshot)
            {
                if (kv.Key == clearProfile) continue;
                _hostTable[kv.Key] = kv.Value;
            }
            SaveHostTable();
            _hostTable.Clear();
            LoadHostTable();
            try { RebuildHostTable(); } catch { }
        }

        // True when the on-disk table loads back to exactly the snapshot.
        bool VerifyHostTable(Dictionary<byte, HostAction[]> snapshot)
        {
            try
            {
                Dictionary<byte, HostAction[]> disk = new Dictionary<byte, HostAction[]>();
                bool en;
                if (!HostStore.Load(AppPaths.Folder, disk, out en)) return false;
                foreach (KeyValuePair<byte, HostAction[]> kv in snapshot)
                {
                    HostAction[] a;
                    if (!disk.TryGetValue(kv.Key, out a)) return false;
                    for (int i = 0; i < HostTrigger.Count; i++)
                    {
                        bool wantEmpty = kv.Value == null || kv.Value[i] == null || kv.Value[i].IsDisabled;
                        bool gotEmpty = a == null || a[i] == null || a[i].IsDisabled;
                        if (wantEmpty != gotEmpty) return false;
                        if (!wantEmpty && (a[i].Kind != kv.Value[i].Kind || a[i].Value != kv.Value[i].Value)) return false;
                    }
                }
                return true;
            }
            catch { return false; }
        }

        HostAction[] ActionsFor(byte pid)
        {
            HostAction[] arr;
            if (!_hostTable.TryGetValue(pid, out arr) || arr == null || arr.Length != HostTrigger.Count)
            {
                arr = new HostAction[HostTrigger.Count];
                for (int i = 0; i < arr.Length; i++) arr[i] = new HostAction();
                _hostTable[pid] = arr;
            }
            return arr;
        }

        // The engine follows the *active* profile, because that is the layer the mouse is
        // emitting right now; the selected profile is only what the editor shows.
        void RebuildHostTable()
        {
            Dictionary<int, HostAction> t = new Dictionary<int, HostAction>();
            byte pid = (byte)(_activeProfile > 0 ? _activeProfile : _profile);
            HostAction[] arr;
            if (_hostTable.TryGetValue(pid, out arr) && arr != null)
                for (int s = 0; s < HostTrigger.Count && s < arr.Length; s++)
                    if (arr[s] != null && !arr[s].IsDisabled) t[s] = arr[s];
            if (_host != null) _host.SetTable(t);
            RefreshHostStatus();
        }

        void RefreshHostStatus()
        {
            if (_hostStatus == null) return;
            byte act = (byte)(_activeProfile > 0 ? _activeProfile : _profile);
            int n = 0, broken = 0;
            HostAction[] arr;
            if (_hostTable.TryGetValue(act, out arr) && arr != null)
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] == null) continue;
                    if (!arr[i].IsDisabled) n++;
                    else if (arr[i].Kind > 0) broken++;      // a kind was chosen but no value
                }
            string s = (_hostEnabled ? "engine on" : "engine paused") +
                (_host != null && !_host.Hooked ? ", no keyboard hook" : "") +
                " | profile " + act + ": " + n + " action(s)";
            if (broken > 0) s += ", " + broken + " incomplete (needs a value)";
            if (_host != null && _host.LastTriggerEvent != DateTime.MinValue)
                s += " | last trigger " + _host.LastTriggerEvent.ToString("HH:mm:ss");
            if (_host != null && _host.HookEvents == 0)
                s += " | hook has seen no keys yet";
            else if (_host != null)
                s += " | keys seen " + _host.HookEvents + " (triggers " + _host.HookTriggerEvents + ")";
            s += LocationLine();
            _hostStatus.Text = s;
        }

        void HostLog(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + s;
            try
            {
                string path = AppPaths.StateFile("rz3_host.log");
                FileInfo fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 262144) File.Delete(path);
                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
            if (_hostStatus == null) return;
            try
            {
                if (_hostStatus.InvokeRequired)
                    _hostStatus.BeginInvoke(new Action(delegate { _hostStatus.Text = line; }));
                else
                    _hostStatus.Text = line;
            }
            catch { }
        }

        void OnHostToggle()
        {
            _hostEnabled = _hostOn != null && _hostOn.Checked;
            if (_host != null) _host.Enabled = _hostEnabled;
            SaveHostTable();
            RefreshHostStatus();
            HostLog(_hostEnabled ? "engine enabled" : "engine paused");
        }

        // Device-side actions callable from a host trigger (DPI stage, profile, lighting).
        // The host engine (its own thread) calls this for Device actions. 1.4: in normal mode the
        // device work runs on the DEVICE worker (the UI thread is never touched here) and the
        // post-action UI refresh is marshaled to the UI thread; the engine thread only waits for
        // the device part. Lab mode keeps the pre-1.4 path (marshal to UI + raw device).
        string DeviceActionCore(string what)
        {
            if (_dev == null) return "no device";
            string w = (what ?? "").Trim().ToLowerInvariant();
            if (_lab) return DeviceActionCoreRaw(w);
            switch (w)
            {
                case "dpiup":
                case "dpidown":
                case "dpicycle": return DpiStageAction(w);
                case "profnext":
                case "profprev": return ProfileStepAction(w);
                case "lighttoggle": return LightToggleAction();
            }
            return "unknown device action: " + w;
        }

        string DpiStageAction(string w)
        {
            string res = "";
            try
            {
                DeviceResult r = RunOnDeviceAsync("device-action:" + w, delegate(Rz2.IRzDevice dev)
                {
                    int act;
                    ushort[] st = dev.GetDpiStages(_profile, out act);
                    if (st == null || st.Length == 0) { res = "dpi table unreadable"; return DeviceResult.Success("done"); }
                    int next = (w == "dpidown") ? act - 1 : act + 1;
                    if (next > st.Length) next = 1;
                    if (next < 1) next = st.Length;
                    if (!dev.SetDpiStage(_profile, next)) { res = "stage switch refused"; return DeviceResult.Success("done"); }
                    int now;
                    dev.GetDpiStages(_profile, out now);
                    res = "dpi stage " + now + " = " + st[Math.Max(0, Math.Min(st.Length - 1, now - 1))] + " dpi";
                    return DeviceResult.Success("done");
                }).Result;
                if (!r.Ok) return "device action failed: " + r.Message;
            }
            catch (Exception ex) { return "device action failed: " + ex.Message; }
            if (IsHandleCreated)
            {
                try { BeginInvoke(new Action(delegate { LoadProfileSettings(); })); } catch { }
            }
            return res;
        }

        string ProfileStepAction(string w)
        {
            string res = "";
            try
            {
                DeviceResult r = RunOnDeviceAsync("device-action:" + w, delegate(Rz2.IRzDevice dev)
                {
                    List<byte> ids = FreshIdsCore(dev);
                    if (ids.Count < 2) { res = "only one profile"; return DeviceResult.Success("done"); }
                    int act = -1;
                    try { act = dev.ActiveProfile(); } catch { }
                    int ix = ids.IndexOf((byte)act);
                    if (ix < 0) ix = 0;
                    int step = (w == "profnext") ? 1 : -1;
                    ix = (ix + step + ids.Count) % ids.Count;
                    byte target = ids[ix];
                    if (!dev.SetActiveProfile(target)) { res = "profile switch refused"; return DeviceResult.Success("done"); }
                    res = "profile " + target;
                    return DeviceResult.Success("done");
                }).Result;
                if (!r.Ok) return "device action failed: " + r.Message;
            }
            catch (Exception ex) { return "device action failed: " + ex.Message; }
            if (IsHandleCreated)
            {
                try { BeginInvoke(new Action(delegate { LoadProfiles(); })); } catch { }
            }
            return res;
        }

        string LightToggleAction()
        {
            string res = "";
            try
            {
                DeviceResult r = RunOnDeviceAsync("device-action:lighttoggle", delegate(Rz2.IRzDevice dev)
                {
                    int act = -1;
                    try { act = dev.ActiveProfile(); } catch { }
                    byte slot = act > 0 ? (byte)act : RzDevice.LightSlotLive;
                    byte[] rec = dev.GetEffect(RzDevice.LightSlotLive, 0x04);
                    bool isOff = rec != null && rec[2] == 0x00;
                    foreach (byte z in LightZones)
                    {
                        if (isOff) dev.EffectSpectrum(slot, z); else dev.EffectOff(slot, z);
                        Thread.Sleep(30);
                    }
                    res = isOff ? "lighting on" : "lighting off";
                    return DeviceResult.Success("done");
                }).Result;
                if (!r.Ok) return "device action failed: " + r.Message;
            }
            catch (Exception ex) { return "device action failed: " + ex.Message; }
            return res;
        }

        // The pre-1.4 path, kept for the lab switches: marshal to the UI thread and use the raw
        // device directly (the lab tests exercise the transport, not the worker).
        string DeviceActionCoreRaw(string what)
        {
            if (InvokeRequired)
            {
                try { return (string)Invoke(new Func<string, string>(DeviceActionCoreRaw), new object[] { what }); }
                catch { return "ui busy"; }
            }
            if (_dev == null) return "no device";
            string w = (what ?? "").Trim().ToLowerInvariant();
            try
            {
                switch (w)
                {
                    case "dpiup":
                    case "dpidown":
                    case "dpicycle":
                        {
                            int act;
                            ushort[] st = _dev.GetDpiStages(_profile, out act);
                            if (st == null) return "dpi table unreadable";
                            int next = (w == "dpidown") ? act - 1 : act + 1;
                            if (next > st.Length) next = 1;
                            if (next < 1) next = st.Length;
                            if (!_dev.SetDpiStage(_profile, next)) return "stage switch refused";
                            int now;
                            _dev.GetDpiStages(_profile, out now);
                            LoadProfileSettings();
                            return "dpi stage " + now + " = " + st[Math.Max(0, Math.Min(st.Length - 1, now - 1))] + " dpi";
                        }
                    case "profnext":
                    case "profprev":
                        {
                            List<byte> ids = FreshIds();
                            if (ids.Count < 2) return "only one profile";
                            int act = -1;
                            try { act = _dev.ActiveProfile(); } catch { }
                            int ix = ids.IndexOf((byte)act);
                            if (ix < 0) ix = 0;
                            int step = (w == "profnext") ? 1 : -1;
                            ix = (ix + step + ids.Count) % ids.Count;
                            byte target = ids[ix];
                            if (!_dev.SetActiveProfile(target)) return "profile switch refused";
                            LoadProfiles();
                            return "profile " + target;
                        }
                    case "lighttoggle":
                        {
                            // Toggle the active profile's own record (slot = active id), all zones.
                            int act = -1;
                            try { act = _dev.ActiveProfile(); } catch { }
                            byte slot = act > 0 ? (byte)act : RzDevice.LightSlotLive;
                            byte[] rec = _dev.GetEffect(RzDevice.LightSlotLive, 0x04);
                            bool isOff = rec != null && rec[2] == 0x00;
                            foreach (byte z in LightZones)
                            {
                                if (isOff) _dev.EffectSpectrum(slot, z); else _dev.EffectOff(slot, z);
                                Thread.Sleep(30);
                            }
                            return isOff ? "lighting on" : "lighting off";
                        }
                }
            }
            catch (Exception ex) { return "device action failed: " + ex.Message; }
            return "unknown device action: " + w;
        }

        // Swaps the value cell between the free text box and the Windows-command pick list.
        void ShowValueCell(int slot)
        {
            if (_hostKind == null || slot < 0 || slot >= _hostKind.Length) return;
            bool isWin = _hostKind[slot].SelectedIndex == HostKinds.WindowsCmd;
            if (_hostWinCmd[slot] == null || _hostValue[slot] == null) return;
            _hostWinCmd[slot].Visible = isWin;
            _hostValue[slot].Visible = !isWin;
            if (isWin && _hostWinCmd[slot].SelectedIndex < 0) _hostWinCmd[slot].SelectedIndex = 0;
        }

        // Which physical buttons currently emit each host trigger, read back from the firmware.
        // Filled by ScanTriggerBindings() and shown in the Host actions rows, so the two tabs
        // talk to each other instead of the user having to remember what is bound where.
        readonly List<string>[] _triggerBoundTo = new List<string>[HostTrigger.Count];
        bool _bindScanOk;

        // Reads the normal + Hypershift mapping of the selected profile and records every input
        // whose output is one of our F13..F24 triggers.
        // The trigger scan's device part, thread-agnostic: one list per trigger slot plus an "any
        // page read at all" flag.
        void ScanTriggerBindingsCore(Rz2.IRzDevice dev, byte prof, out List<string>[] bound, out bool any)
        {
            List<string>[] b = new List<string>[HostTrigger.Count];
            for (int i = 0; i < b.Length; i++) b[i] = new List<string>();
            bool ok = false;
            for (byte mode = 0; mode <= 1; mode++)
            {
                List<KeyValuePair<byte, byte[]>> recs = dev.ReadMappings(prof, mode);
                if (recs == null) continue;
                ok = true;
                foreach (KeyValuePair<byte, byte[]> kv in recs)
                {
                    byte[] d = kv.Value;
                    if (d == null || d.Length < 2) continue;
                    if (d[0] != OutTypes.Keyboard) continue;
                    // data = [modifier, usage]
                    byte usage = d.Length >= 3 ? d[2] : d[1];
                    byte mod = d.Length >= 3 ? d[1] : (byte)0;
                    if (mod != 0) continue;
                    int slot = HostTrigger.SlotOfUsage(usage);
                    if (slot < 0) continue;
                    int ix = Array.IndexOf(MapTable.InputIds, kv.Key);
                    string name = ix >= 0 ? MapTable.InputNames[ix] : ("input 0x" + kv.Key.ToString("x2"));
                    b[slot].Add(name + (mode == 1 ? " / Hypershift" : ""));
                }
            }
            bound = b;
            any = ok;
        }

        void ApplyTriggerScanUi(List<string>[] bound, bool ok)
        {
            for (int i = 0; i < _triggerBoundTo.Length && i < bound.Length; i++) _triggerBoundTo[i] = bound[i];
            _bindScanOk = ok;
        }

        // Lab switches keep the synchronous scan (raw _dev).
        void ScanTriggerBindingsRaw()
        {
            for (int i = 0; i < _triggerBoundTo.Length; i++) _triggerBoundTo[i] = new List<string>();
            _bindScanOk = false;
            if (_dev == null) return;
            try
            {
                List<string>[] bound;
                bool any;
                ScanTriggerBindingsCore(_dev, _profile, out bound, out any);
                ApplyTriggerScanUi(bound, any);
            }
            catch { _bindScanOk = false; }
        }

        // The awaitable scan; callers that repaint rows after it must await this.
        async Task ScanTriggerBindingsAsync()
        {
            if (_lab) { ScanTriggerBindingsRaw(); return; }
            if (_worker == null) return;
            byte prof = _profile;
            List<string>[] bound = null;
            bool any = false;
            DeviceResult r = await RunOnDeviceAsync("scan-triggers", delegate(Rz2.IRzDevice dev)
            {
                ScanTriggerBindingsCore(dev, prof, out bound, out any);
                return DeviceResult.Success("done");
            });
            if (!r.Ok) return;
            ApplyTriggerScanUi(bound, any);
        }

        void ScanTriggerBindings()
        {
            if (_lab) { ScanTriggerBindingsRaw(); return; }
            // Fire-and-forget in normal mode; errors surface through the command result. Callers
            // that must repaint after the scan await ScanTriggerBindingsAsync.
            Task scan = ScanTriggerBindingsAsync();
        }

        static string JoinShort(List<string> l)
        {
            if (l == null || l.Count == 0) return "";
            if (l.Count <= 2) return string.Join(", ", l);
            return l[0] + " +" + (l.Count - 1) + " more";
        }

        void LoadHostPage() { LoadHostPage(++_selectGen); }

        void LoadHostPage(int gen)
        {
            if (_lab) { LoadHostPageRaw(); return; }
            if (_worker == null) return;
            BeginLoadHostPageAsync(gen);
        }

        // Lab switches keep the synchronous path (raw _dev).
        void LoadHostPageRaw()
        {
            if (_hostKind == null) return;
            ScanTriggerBindingsRaw();
            ApplyHostPageUi(_profile);
        }

        // Row filling only (UI thread); the trigger scan is separate (it reads the device).
        void ApplyHostPageUi(byte prof)
        {
            if (_hostKind == null) return;
            // 1.4: never repaint rows the user is mid-edit in (async loads land while typing).
            for (int s = 0; s < HostTrigger.Count; s++)
            {
                if ((_hostKind[s] != null && _hostKind[s].Focused) ||
                    (_hostValue[s] != null && _hostValue[s].Focused) ||
                    (_hostParam[s] != null && _hostParam[s].Focused)) return;
            }
            _loading = true;
            HostAction[] arr = ActionsFor(prof);
            for (int s = 0; s < HostTrigger.Count; s++)
            {
                HostAction a = arr[s];
                if (a == null) { a = new HostAction(); arr[s] = a; }
                int k = a.Kind;
                if (k < 0 || k >= HostKinds.Names.Length) k = 0;
                _hostKind[s].SelectedIndex = k;
                _hostValue[s].Text = a.Value ?? "";
                if (_hostWinCmd[s] != null)
                {
                    int wi = WinCommands.IndexOf(a.Value);
                    _hostWinCmd[s].SelectedIndex = wi >= 0 ? wi : 0;
                }
                ShowValueCell(s);
                int pv = k == HostKinds.Turbo ? a.Hz : a.Delay;
                if (pv < _hostParam[s].Minimum) pv = (int)_hostParam[s].Minimum;
                if (pv > _hostParam[s].Maximum) pv = (int)_hostParam[s].Maximum;
                _hostParam[s].Value = pv;
            }
            _loading = false;
            for (int s = 0; s < HostTrigger.Count; s++) MarkHostRow(s);
            RefreshHostStatus();
        }

        async void BeginLoadHostPageAsync(int gen)
        {
            byte prof = _profile;
            List<string>[] bound = null;
            bool scanOk = false;
            DeviceResult r = await RunOnDeviceAsync("load-host-page", delegate(Rz2.IRzDevice dev)
            {
                ScanTriggerBindingsCore(dev, prof, out bound, out scanOk);
                return DeviceResult.Success("done");
            });
            if (gen != _selectGen) return;
            if (!r.Ok) return;
            ApplyTriggerScanUi(bound, scanOk);
            ApplyHostPageUi(prof);
        }

        void SaveHostRow(int slot)
        {
            if (_loading || _hostKind == null || slot < 0 || slot >= HostTrigger.Count) return;
            HostAction[] arr = ActionsFor(_profile);
            HostAction a = arr[slot];
            if (a == null) { a = new HostAction(); arr[slot] = a; }
            a.Kind = _hostKind[slot].SelectedIndex;
            if (a.Kind == HostKinds.Disabled)
            {
                // Disabled must really be empty on disk, not just look empty in the UI. A kept
                // "winver.exe" behind a disabled row used to reappear the moment the kind was
                // changed back, which made the row look half-configured.
                a.Value = "";
            }
            else if (a.Kind == HostKinds.WindowsCmd && _hostWinCmd[slot] != null && _hostWinCmd[slot].SelectedIndex >= 0)
                a.Value = WinCommands.Keys[_hostWinCmd[slot].SelectedIndex];   // store the key, never the label
            else
                a.Value = _hostValue[slot].Text;
            int v = (int)_hostParam[slot].Value;
            if (a.Kind == HostKinds.Turbo) a.Hz = v; else a.Delay = v;
            SaveHostTable();
            RebuildHostTable();
            MarkHostRow(slot);
        }

        // Colours the row so a half-filled action is visible instead of silently inert, and shows
        // which physical button actually emits this trigger.
        //
        // The two tabs are one feature seen from both ends: a row here only fires while the
        // Buttons tab has some input mapped to this F-key. So the row now says so directly:
        //   "bound: Side button 4"          - ready
        //   "not bound to any button"       - configured but unreachable
        //   "broken bind"                   - the button is mapped to something else now
        // The Buttons tab shows "Host action 1 (F13)" in its shortcut column. This returns a short
        // suffix describing what that host slot actually does, or "" when it is empty - so a row
        // chosen in Buttons says what it will run without switching tabs.
        string HostCueForUsage(byte usage, byte mode)
        {
            int slot = HostTrigger.SlotOfUsage(usage);
            if (slot < 0) return "";
            HostAction[] arr = ActionsFor((byte)(_activeProfile > 0 ? _activeProfile : _profile));
            if (slot >= arr.Length || arr[slot] == null) return " - empty";
            HostAction a = arr[slot];
            if (a.IsDisabled) return " - empty";
            return " - " + a.Describe();
        }

        void MarkHostRow(int slot)
        {
            if (_hostKind == null || slot < 0 || slot >= _hostKind.Length) return;
            HostAction[] arr = ActionsFor(_profile);
            HostAction a = arr[slot];
            string problem = a == null ? "no action chosen" : a.Problem();
            bool configured = a != null && problem.Length == 0;

            string bound = JoinShort(_triggerBoundTo[slot]);
            bool unbound = configured && bound.Length == 0;

            Color back = Color.Empty;
            if (problem.Length > 0 && a != null && a.Kind > 0) back = Color.FromArgb(255, 246, 214);   // amber: needs a value
            else if (problem.Length > 0) back = Color.FromArgb(244, 244, 244);                         // grey: empty row
            else if (unbound) back = Color.FromArgb(232, 240, 255);                                    // blue: not reachable
            _hostKind[slot].BackColor = back;
            _hostValue[slot].BackColor = back;
            if (_hostWinCmd[slot] != null) _hostWinCmd[slot].BackColor = back;

            // The bind column states the truth read from the device, not what the user typed.
            if (_hostBindState[slot] != null)
            {
                if (bound.Length > 0)
                {
                    _hostBindState[slot].Text = "bound: " + bound;
                    _hostBindState[slot].ForeColor = Color.FromArgb(22, 122, 44);
                }
                else if (!_bindScanOk)
                {
                    _hostBindState[slot].Text = "bind unknown";
                    _hostBindState[slot].ForeColor = Color.FromArgb(140, 140, 140);
                }
                else
                {
                    _hostBindState[slot].Text = configured ? "not bound" : "";
                    _hostBindState[slot].ForeColor = Color.FromArgb(176, 96, 20);
                }
            }

            if (a != null && problem.Length > 0) _hostValue[slot].AccessibleDescription = problem;
            if (_hostTip != null)
            {
                // Two help mechanisms live here on purpose and answer different questions:
                // the footer hint bar (1.8.0, wired by HookHovers) explains what a control IS
                // - static, instant, same for every row. This ToolTip explains what THIS row
                // currently does - dynamic state ("will not fire", "not bound", what the
                // trigger sends) that only LoadHostPage knows. Keep both; do not merge them.
                string tip;
                if (problem.Length > 0) tip = HostTrigger.Name(slot) + ": " + problem + " - this row will not fire.";
                else if (unbound) tip = HostTrigger.Name(slot) + ": the action is set, but no button sends this " +
                    "trigger yet. Use the Bind column, or pick it in the Buttons tab.";
                else tip = HostTrigger.Name(slot) + ": " + a.Describe() + "\nSent by: " + bound;
                _hostTip.SetToolTip(_hostKind[slot], tip);
                _hostTip.SetToolTip(_hostValue[slot], tip);
            }
        }

        void TestHostRow(int slot)
        {
            SaveHostRow(slot);
            HostAction[] arr = ActionsFor(_profile);
            HostAction a = arr[slot];
            if (a == null || a.IsDisabled) { MessageBox.Show("Nothing defined for " + HostTrigger.Name(slot) + "."); return; }
            string res = _host != null ? _host.Run(slot, a, true) : "engine not running";
            HostLog(HostTrigger.Name(slot) + ": " + res);
        }

        async void BindHostSlot(int slot)
        {
            if (_hostKind == null || _hostBind == null) return;
            SaveHostRow(slot);
            if (_dev == null) { MessageBox.Show("Device not connected."); return; }
            HostAction[] arr = ActionsFor(_profile);
            if (arr[slot] == null || arr[slot].IsDisabled)
            {
                MessageBox.Show("Define the action for " + HostTrigger.Name(slot) + " first (kind + value).");
                return;
            }
            int sel = _hostBind[slot].SelectedIndex;
            if (sel < 0) return;
            int mode = sel / MapTable.InputKeys.Length;
            int input = sel % MapTable.InputKeys.Length;
            byte[] rec = new byte[] { MapTable.InputIds[input], OutTypes.Keyboard, 0x00, HostTrigger.Usage[slot] };
            bool ok = WriteRaw(_profile, (byte)mode, rec);
            LoadMappings();
            // Other rows may now be free or newly taken: refresh every row's binding state, not
            // just this one, so the table always matches the device. The scan is async now, so
            // the rows repaint after it lands.
            await ScanTriggerBindingsAsync();
            for (int i = 0; i < HostTrigger.Count; i++) MarkHostRow(i);
            RefreshHostStatus();
            MessageBox.Show(ok
                ? "Profile " + _profile + ": " + MapTable.InputNames[input] + " (" +
                  (mode == 1 ? "Hypershift" : "normal") + ") now sends " + HostTrigger.Name(slot) + "." +
                  Environment.NewLine + Environment.NewLine +
                  "The mouse does the key, Rz3 does the rest - keep Rz3 running."
                : "Write refused. Is the mouse awake and Synapse closed?");
        }

        // =====================================================================================
        // Power tab
        // =====================================================================================
        // What this mouse can actually do (measured, see docs/HANDOFF.md §24c):
        //   battery level (07/80), low-battery threshold (07/81 / 07/01), sleep timeout
        //   (07/83 / 07/03), power profile (07/8D), charging-LED effect (06/8D read only),
        //   global lighting effect/brightness (0F/02, 0F/01).
        // What it cannot: report charging (07/85 = unsupported; Windows supplies that), and
        // separate LED brightness for battery mode (0F/83 = 0x03). The tab says so instead of
        // pretending, and offers host-side behaviour instead (dim/off while on battery).
        NumericUpDown _pwSleep, _pwLow;
        ComboBox _pwProfile;
        CheckBox _pwDimOnBattery, _pwLightOffOnBattery, _pwNotifyLow;
        TrackBar _pwBatteryBright, _pwAcBright;
        bool _pwProfileSupported;     // does this firmware actually store a power profile?
        Label _pwStatus, _pwCap, _pwPowerNote;
        System.Windows.Forms.Timer _pwTimer;

        // Host-side power policy, stored next to the UI preferences.
        class PowerPolicy
        {
            public bool DimOnBattery;          // lower brightness while unplugged
            public bool LightOffOnBattery;     // turn lighting off while unplugged
            public bool NotifyLow;             // balloon when the battery crosses the warning level
            public int BatteryBrightness = 60; // percent used while unplugged
            public int AcBrightness = 100;     // percent used while plugged in
            public bool AppliedOnAc = true;    // what the last apply used
            public bool NotifiedLow;           // low battery already announced
        }
        PowerPolicy _pwPolicy = new PowerPolicy();

        string PowerPolicyPath
        {
            get { return AppPaths.StateFile("rz3_power.json"); }
        }

        void LoadPowerPolicy()
        {
            try
            {
                if (!File.Exists(PowerPolicyPath)) return;
                foreach (string raw in File.ReadAllLines(PowerPolicyPath))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim();
                    string v = raw.Substring(eq + 1).Trim();
                    bool b = v == "1";
                    int i;
                    switch (k)
                    {
                        case "DimOnBattery": _pwPolicy.DimOnBattery = b; break;
                        case "LightOffOnBattery": _pwPolicy.LightOffOnBattery = b; break;
                        case "NotifyLow": _pwPolicy.NotifyLow = b; break;
                        case "BatteryBrightness": if (int.TryParse(v, out i)) _pwPolicy.BatteryBrightness = i; break;
                        case "AcBrightness": if (int.TryParse(v, out i)) _pwPolicy.AcBrightness = i; break;
                    }
                }
            }
            catch { }
        }

        void SavePowerPolicy()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Rz3 power policy (host side)");
                sb.AppendLine("DimOnBattery=" + (_pwPolicy.DimOnBattery ? "1" : "0"));
                sb.AppendLine("LightOffOnBattery=" + (_pwPolicy.LightOffOnBattery ? "1" : "0"));
                sb.AppendLine("NotifyLow=" + (_pwPolicy.NotifyLow ? "1" : "0"));
                sb.AppendLine("BatteryBrightness=" + _pwPolicy.BatteryBrightness);
                sb.AppendLine("AcBrightness=" + _pwPolicy.AcBrightness);
                File.WriteAllText(PowerPolicyPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // 1.8.0: one power page. It used to exist twice - as the "Power" sub-tab of
        // "Device (global)" and as this standalone tab - with the tray checkboxes created in
        // both places (the second assignment orphaned the first pair). The sub-tab is gone; its
        // live battery label (_charge) and tray hint moved here.
        TabPage BuildPowerPage()
        {
            TabPage p = new TabPage("Power & battery");
            p.Name = "tab.power";
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14), AutoScroll = true };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            Font bold = new Font("Segoe UI", 9f, FontStyle.Bold);
            // 17 rows of 26 px = 442, which fits the tab client (475) minus padding.
            for (int i = 0; i < 24; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            int row = 0;

            // The live battery label: the worker snapshot (OnSnapshot) and the raw refresh keep
            // it up to date; LoadPowerTab's RefreshPowerLive writes the same text on demand.
            _charge = new Label { Text = "", Dock = DockStyle.Fill, Height = 44, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
            t.Controls.Add(Head("Battery right now", bold), 0, row);
            t.Controls.Add(_charge, 1, row);
            t.RowStyles[row].Height = 46;
            row++;

            t.Controls.Add(Head("Device settings (stored in the mouse)", bold), 0, row);
            t.Controls.Add(new Label { Text = "", Dock = DockStyle.Fill }, 1, row);
            row++;

            // Real ranges measured on the device (tools8/LimitsProbe.exe):
            //   sleep  : 07/03 stores 10..65535 s exactly (the old 60..900 limit was Rz3's own)
            //   warning: 07/01 stores 5..100 % exactly (the old 5..25 clamp was Rz3's own)
            _pwSleep = new NumericUpDown { Minimum = 10, Maximum = 3600, Increment = 10, Width = 90, Dock = DockStyle.Left, Tag = "How long the mouse waits idle before sleeping. The device stores it exactly (measured 10..65535 s); Rz3 only offers a sane UI range." };
            t.Controls.Add(new Label { Text = "Sleep after (seconds, 10-3600)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            t.Controls.Add(_pwSleep, 1, row);
            row++;

            _pwLow = new NumericUpDown { Minimum = 5, Maximum = 100, Increment = 1, Width = 90, Dock = DockStyle.Left, Tag = "Battery percentage at which the mouse warns 'low battery'. Stored in the device (07/01)." };
            t.Controls.Add(new Label { Text = "Low battery warning (%)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            t.Controls.Add(_pwLow, 1, row);
            row++;

            _pwProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Dock = DockStyle.Left, Tag = "The firmware's own power profile (0 = power save, 1 = balanced, 2 = high performance). Disabled when this firmware revision does not store it." };
            _pwProfile.Items.AddRange(new object[] { "0 - Power save", "1 - Balanced", "2 - High performance" });
            t.Controls.Add(new Label { Text = "Device power profile", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            t.Controls.Add(_pwProfile, 1, row);
            row++;

            t.Controls.Add(Head("While on battery (host behaviour)", bold), 0, row);
            t.Controls.Add(new Label { Text = "", Dock = DockStyle.Fill }, 1, row);
            row++;

            _pwDimOnBattery = new CheckBox { Text = "Dim the lighting on battery", Width = 320, Margin = new Padding(0, 4, 0, 0), Tag = "Rz3 dims the LEDs while the mouse runs on battery (host-side: this firmware has no separate battery-brightness command). Applied immediately." };
            _pwDimOnBattery.CheckedChanged += delegate { _pwPolicy.DimOnBattery = _pwDimOnBattery.Checked; SavePowerPolicy(); ApplyPowerPolicy(true); };
            t.Controls.Add(_pwDimOnBattery, 1, row);
            row++;

            _pwBatteryBright = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 240, Dock = DockStyle.Left, Tag = "LED brightness (%) while the mouse is on battery - host-side behaviour: this firmware has no battery-brightness command of its own." };
            _pwBatteryBright.ValueChanged += delegate
            {
                _pwPolicy.BatteryBrightness = _pwBatteryBright.Value;
                SavePowerPolicy();
            };
            t.Controls.Add(new Label { Text = "   Battery brightness (%)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            t.Controls.Add(_pwBatteryBright, 1, row);
            row++;

            _pwAcBright = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 240, Dock = DockStyle.Left, Tag = "LED brightness (%) while the mouse is plugged in (cable, or dongle at full charge)." };
            _pwAcBright.ValueChanged += delegate
            {
                _pwPolicy.AcBrightness = _pwAcBright.Value;
                SavePowerPolicy();
            };
            t.Controls.Add(new Label { Text = "   Plugged-in brightness (%)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            t.Controls.Add(_pwAcBright, 1, row);
            row++;

            _pwLightOffOnBattery = new CheckBox { Text = "Turn the lighting off on battery", Width = 320, Margin = new Padding(0, 4, 0, 0), Tag = "Switch the LEDs completely off while the mouse is on battery - the strongest saver. Applied immediately." };
            _pwLightOffOnBattery.CheckedChanged += delegate { _pwPolicy.LightOffOnBattery = _pwLightOffOnBattery.Checked; SavePowerPolicy(); ApplyPowerPolicy(true); };
            t.Controls.Add(_pwLightOffOnBattery, 1, row);
            row++;

            _pwNotifyLow = new CheckBox { Text = "Notify me when the battery gets low", Width = 320, Margin = new Padding(0, 4, 0, 0), Tag = "Show a balloon notification the first time the battery drops below the low-battery warning level." };
            _pwNotifyLow.CheckedChanged += delegate { _pwPolicy.NotifyLow = _pwNotifyLow.Checked; SavePowerPolicy(); };
            t.Controls.Add(_pwNotifyLow, 1, row);
            row++;

            t.Controls.Add(Head("Tray", bold), 0, row);
            // The tray explanation rides next to the "Tray" heading (one grey line) instead of
            // costing its own table row: the page already fills the visible client area and the
            // layout audit flags anything that overflows it.
            Label trayHint = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "Closing the window parks Rz3 in the tray; the tray menu reopens it, switches these options and sets autostart."
            };
            t.Controls.Add(trayHint, 1, row);
            row++;

            _trayBattIcon = new CheckBox { Text = "Show the battery level on the tray icon", Width = 320, Margin = new Padding(0, 4, 0, 0), Tag = "Draw the charge level as a small bar on the tray icon (green / amber / red / blue while charging). The same option is in the tray menu." };
            _trayBattIcon.CheckedChanged += delegate { SetTrayOption(true, _trayBattIcon.Checked); };
            t.Controls.Add(_trayBattIcon, 1, row);
            row++;

            _trayBattTip = new CheckBox { Text = "Show the battery in the tray tooltip", Width = 320, Margin = new Padding(0, 4, 0, 0), Tag = "Put the battery percentage into the tray icon's tooltip text. The same option is in the tray menu." };
            _trayBattTip.CheckedChanged += delegate { SetTrayOption(false, _trayBattTip.Checked); };
            t.Controls.Add(_trayBattTip, 1, row);
            row++;

            FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0) };
            buttons.Controls.Add(MkPrimary("Apply", "Write sleep time, low-battery warning and power profile into the mouse, then read each value back to verify it.", delegate { ApplyPowerTab(); }));
            Button refresh = MkButton("Refresh", "Re-read the device-held power settings and the live battery. A failed read disables the control instead of showing a stale value.", delegate { LoadPowerTab(); RefreshBattery(); });
            buttons.Controls.Add(refresh);
            buttons.Controls.Add(MkButton("Apply lighting now", "Push the current battery/charging lighting decision to the LEDs immediately, without waiting for the next check interval.", delegate { ApplyPowerPolicy(true); }));
            t.Controls.Add(buttons, 1, row);
            row++;

            // Status lives on the tab, not in the table: a Dock=Fill label inside a table row is
            // clipped by the row height, which the layout audit correctly flagged.
            _pwStatus = new Label { Text = "", Dock = DockStyle.Bottom, Height = 30, AutoEllipsis = true, Padding = new Padding(18, 2, 18, 0) };
            _pwPowerNote = _pwStatus;

            _pwCap = new Label
            {
                AutoSize = false,
                Height = 84,
                Dock = DockStyle.Bottom,
                ForeColor = Color.FromArgb(120, 120, 120),
                TextAlign = ContentAlignment.TopLeft,
                Padding = new Padding(6, 4, 6, 0),
                Text = "This firmware has no separate 'plugged-in' / 'on battery' lighting command and no charging " +
                       "report of its own, so the charging state comes from Windows and the battery lighting behaviour " +
                       "is applied by Rz3 while it runs."
            };

            p.Controls.Add(t);
            p.Controls.Add(_pwStatus);
            p.Controls.Add(_pwCap);
            p.Controls.Add(Banner("Device-wide power and battery behaviour", false));
            return p;
        }

        // Reads the device-held power settings into the controls.
        //
        // Every read is checked. A failed read must NOT leave the control on whatever it happened
        // to show: the profile combo used to stay on index 0 ("Power save") while the device held
        // another value, which is what "the profile is stuck on Power save" looked like. When a
        // value cannot be read the control is disabled and says so.
        // Probes once per connection whether the firmware stores a power profile (the control is
        // hidden when it does not, so a restart can never look like a reset). Normal mode runs
        // the probe on the worker; lab keeps the synchronous read.
        async void RefreshPowerProfileSupport()
        {
            if (_lab || _worker == null)
            {
                try { _pwProfileSupported = _dev.PowerProfileSupported(); }
                catch { _pwProfileSupported = false; }
                return;
            }
            DeviceResult r = await RunOnDeviceAsync("power-profile-support", delegate(Rz2.IRzDevice dev)
            {
                return dev.PowerProfileSupported() ? DeviceResult.Success("yes") : DeviceResult.Success("no");
            });
            _pwProfileSupported = r.Ok && r.Message == "yes";
        }

        void LoadPowerTab()
        {
            if (_lab) { LoadPowerTabRaw(); return; }
            if (_pwSleep == null) return;
            if (_worker == null || !_worker.Snapshot.Connected)
            {
                _loading = true;
                _pwSleep.Enabled = false; _pwLow.Enabled = false; _pwProfile.Enabled = false;
                _pwProfile.SelectedIndex = -1;
                _pwPowerNote.Text = "Not connected - device settings are hidden until the mouse answers.";
                _loading = false;
                return;
            }
            BeginLoadPowerTabAsync();
        }

        // Lab switches keep the synchronous read (raw _dev).
        void LoadPowerTabRaw()
        {
            if (_pwSleep == null) return;
            _loading = true;
            int read = 0, failed = 0;
            if (_dev == null)
            {
                _pwSleep.Enabled = false; _pwLow.Enabled = false; _pwProfile.Enabled = false;
                _pwProfile.SelectedIndex = -1;
                _pwPowerNote.Text = "Not connected - device settings are hidden until the mouse answers.";
            }
            else
            {
                ushort sleep = 0; int low = -1, prof = -1;
                try { sleep = _dev.GetIdleTime(); } catch { }
                try { low = _dev.GetLowBattery(); } catch { }
                try { prof = _dev.GetPowerProfile(); } catch { }

                if (sleep > 0)
                {
                    int v = Math.Max((int)_pwSleep.Minimum, Math.Min((int)_pwSleep.Maximum, (int)sleep));
                    _pwSleep.Value = v; _pwSleep.Enabled = true; read++;
                }
                else { _pwSleep.Enabled = false; failed++; }

                if (low >= 0)
                {
                    _pwLow.Value = Math.Max(5, Math.Min(100, low)); _pwLow.Enabled = true; read++;
                }
                else { _pwLow.Enabled = false; failed++; }

                // The power profile is only offered when the firmware really stores it. This body
                // acknowledges 07/0D but never keeps the value, so showing "Power save" (the first
                // enum entry) was a lie that also looked like a bug on every restart.
                if (_pwProfileSupported)
                {
                    if (prof >= 0 && prof <= 2)
                    {
                        _pwProfile.SelectedIndex = prof; _pwProfile.Enabled = true; read++;
                    }
                    else
                    {
                        _pwProfile.SelectedIndex = -1; _pwProfile.Enabled = false; failed++;
                    }
                }
                else
                {
                    _pwProfile.SelectedIndex = -1;
                    _pwProfile.Enabled = false;
                }

                if (!_pwProfileSupported)
                    _pwPowerNote.Text = "Power profile is not stored by this firmware (it acknowledges the " +
                        "command but always reports 0), so the control is disabled instead of showing a " +
                        "value nobody set.";
                else
                    _pwPowerNote.Text = failed == 0
                        ? "Read from the mouse: sleep " + sleep + " s, warning " + low + " %, profile " + prof + "."
                        : failed + " of 3 setting(s) could not be read (the mouse may be asleep). " +
                          "They are disabled so a stale value is never shown - press Refresh.";
            }
            ApplyPowerTabPolicyUi();
        }

        async void BeginLoadPowerTabAsync()
        {
            ushort sleep = 0;
            int low = -1, prof = -1;
            DeviceResult r = await RunOnDeviceAsync("load-power-tab", delegate(Rz2.IRzDevice dev)
            {
                try { sleep = dev.GetIdleTime(); } catch { }
                try { low = dev.GetLowBattery(); } catch { }
                try { prof = dev.GetPowerProfile(); } catch { }
                return DeviceResult.Success("done");
            });
            if (!r.Ok) return;
            _loading = true;
            int read = 0, failed = 0;
            if (sleep > 0)
            {
                int v = Math.Max((int)_pwSleep.Minimum, Math.Min((int)_pwSleep.Maximum, (int)sleep));
                _pwSleep.Value = v; _pwSleep.Enabled = true; read++;
            }
            else { _pwSleep.Enabled = false; failed++; }
            if (low >= 0)
            {
                _pwLow.Value = Math.Max(5, Math.Min(100, low)); _pwLow.Enabled = true; read++;
            }
            else { _pwLow.Enabled = false; failed++; }
            if (_pwProfileSupported)
            {
                if (prof >= 0 && prof <= 2)
                {
                    _pwProfile.SelectedIndex = prof; _pwProfile.Enabled = true; read++;
                }
                else
                {
                    _pwProfile.SelectedIndex = -1; _pwProfile.Enabled = false; failed++;
                }
            }
            else
            {
                _pwProfile.SelectedIndex = -1;
                _pwProfile.Enabled = false;
            }
            if (!_pwProfileSupported)
                _pwPowerNote.Text = "Power profile is not stored by this firmware (it acknowledges the " +
                    "command but always reports 0), so the control is disabled instead of showing a " +
                    "value nobody set.";
            else
                _pwPowerNote.Text = failed == 0
                    ? "Read from the mouse: sleep " + sleep + " s, warning " + low + " %, profile " + prof + "."
                    : failed + " of 3 setting(s) could not be read (the mouse may be asleep). " +
                      "They are disabled so a stale value is never shown - press Refresh.";
            ApplyPowerTabPolicyUi();
        }

        void ApplyPowerTabPolicyUi()
        {
            _pwDimOnBattery.Checked = _pwPolicy.DimOnBattery;
            _pwLightOffOnBattery.Checked = _pwPolicy.LightOffOnBattery;
            _pwNotifyLow.Checked = _pwPolicy.NotifyLow;
            _pwBatteryBright.Value = Math.Max(0, Math.Min(100, _pwPolicy.BatteryBrightness));
            _pwAcBright.Value = Math.Max(0, Math.Min(100, _pwPolicy.AcBrightness));
            if (_trayBattIcon != null) _trayBattIcon.Checked = _trayShowBattery;
            if (_trayBattTip != null) _trayBattTip.Checked = _trayShowTip;
            _loading = false;
            RefreshPowerLive();
        }

        void RefreshPowerLive()
        {
            if (_charge == null) return;
            try
            {
                int pct = -1;
                int st = Rz2.RzDevice.ChargeUnknown;
                int link = Rz2.RzDevice.LinkNone;
                if (_lab || _worker == null)
                {
                    if (_dev != null)
                    {
                        st = _dev.ChargeState(out pct);
                        link = _dev.LinkMode;
                    }
                }
                else
                {
                    // 1.4: mirror the worker's snapshot (the device read happens on its thread).
                    DeviceSnapshot s = _worker.Snapshot;
                    if (s != null && s.Connected)
                    {
                        pct = s.Battery;
                        st = s.Charge;
                        link = s.Link;
                    }
                }
                _charge.Text = (pct >= 0 ? pct + "%  " : "") +
                    Rz2.RzDevice.ChargeName(st) + "  \u2022  " + Rz2.RzDevice.LinkName(link);
            }
            catch { }
        }

        // Writes the three device-held power settings and VERIFIES each one by reading it back.
        // A write that the firmware accepts but does not store used to look successful; now the
        // dialog says what the device actually kept. 1.4: the device work runs on the worker.
        async void ApplyPowerTab() { await ApplyPowerTabCore(false); }

        // Awaitable core (1.8.1): SaveAll runs the same write quietly and reports once at the
        // end; the tab's own Apply button runs it with its dialog.
        async Task<DeviceResult> ApplyPowerTabCore(bool quiet)
        {
            if (_dev == null) { if (!quiet) MessageBox.Show("Device not connected."); return DeviceResult.Fail("no device"); }
            bool sleepEnabled = _pwSleep.Enabled;
            ushort wantSleep = sleepEnabled ? (ushort)_pwSleep.Value : (ushort)0;
            bool lowEnabled = _pwLow.Enabled;
            int wantLow = lowEnabled ? (int)_pwLow.Value : 0;
            bool profEnabled = _pwProfileSupported && _pwProfile.Enabled && _pwProfile.SelectedIndex >= 0;
            int wantProf = profEnabled ? _pwProfile.SelectedIndex : -1;
            ushort sleepGot = 0;
            int lowGot = -1;
            bool profileFailed = false;
            string report = "";
            int ok = 0, bad = 0;
            DeviceResult r = await RunOnDeviceAsync("apply-power-tab", delegate(Rz2.IRzDevice dev)
            {
                StringBuilder sb = new StringBuilder();
                if (sleepEnabled)
                {
                    try
                    {
                        dev.SetIdleTime(wantSleep);
                        Thread.Sleep(80);
                        sleepGot = dev.GetIdleTime();
                        if (sleepGot == wantSleep) { ok++; sb.AppendLine("Sleep time: " + wantSleep + " s  (verified)"); }
                        else { bad++; sb.AppendLine("Sleep time: asked " + wantSleep + " s, device kept " + sleepGot + " s"); }
                    }
                    catch (Exception ex) { bad++; sb.AppendLine("Sleep time failed: " + ex.Message); }
                }
                else sb.AppendLine("Sleep time: skipped (not readable, press Refresh first)");

                if (lowEnabled)
                {
                    try
                    {
                        dev.SetLowBattery(wantLow);
                        Thread.Sleep(80);
                        lowGot = dev.GetLowBattery();
                        if (Math.Abs(lowGot - wantLow) <= 1) { ok++; sb.AppendLine("Low battery warning: " + wantLow + " %  (verified)"); }
                        else { bad++; sb.AppendLine("Low battery warning: asked " + wantLow + " %, device kept " + lowGot + " %"); }
                    }
                    catch (Exception ex) { bad++; sb.AppendLine("Low battery failed: " + ex.Message); }
                }
                else sb.AppendLine("Low battery warning: skipped (not readable, press Refresh first)");

                if (profEnabled)
                {
                    try
                    {
                        bool stored = dev.SetPowerProfile((byte)wantProf);
                        int got = dev.GetPowerProfile();
                        if (stored && got == wantProf) { ok++; sb.AppendLine("Power profile: " + wantProf + "  (verified)"); }
                        else
                        {
                            bad++;
                            profileFailed = true;
                            sb.AppendLine("Power profile: asked " + wantProf + ", device reports " + got +
                                "  (this firmware acknowledges the write but does not store it)");
                        }
                    }
                    catch (Exception ex) { bad++; sb.AppendLine("Power profile failed: " + ex.Message); }
                }
                else sb.AppendLine("Power profile: skipped (not stored by this firmware)");

                sb.AppendLine();
                sb.AppendLine(ok + " applied and verified, " + bad + " not stored.");
                if (bad > 0)
                    sb.AppendLine("The mouse is asleep or the firmware does not keep this value; wake the mouse and apply again.");
                report = sb.ToString();
                return DeviceResult.Success("done");
            });
            if (!r.Ok) { if (!quiet) MessageBox.Show("Error: " + r.Message); return r; }

            // Deferred UI corrections for values the device refused.
            if (sleepEnabled && sleepGot != wantSleep && sleepGot >= 60 && sleepGot <= 900) _pwSleep.Value = sleepGot;
            if (lowEnabled && lowGot >= 0 && Math.Abs(lowGot - wantLow) > 1) _pwLow.Value = Math.Max(5, Math.Min(100, lowGot));
            if (profileFailed)
            {
                _pwProfileSupported = false;
                _pwProfile.SelectedIndex = -1;
                _pwProfile.Enabled = false;
            }

            SavePowerPolicy();
            ApplyPowerPolicy(true);
            _pwStatus.Text = "Applied " + DateTime.Now.ToString("HH:mm:ss") +
                " (" + ok + " verified" + (bad > 0 ? ", " + bad + " failed" : "") + ")";
            if (!quiet) MessageBox.Show(report, "Power settings");
            LoadPowerTab();
            return DeviceResult.Success("done");
        }

        // Host side: apply brightness/lighting according to the AC state, but only when the state
        // actually changed (so it never fights the Lighting tab on every timer tick).
        void ApplyPowerPolicy(bool force)
        {
            if (_dev == null) return;
            int ac = Rz2.RzDevice.SystemOnAc();
            if (ac < 0) return;
            bool onAc = ac == 1;
            if (!force && onAc == _pwPolicy.AppliedOnAc) return;
            _pwPolicy.AppliedOnAc = onAc;
            try
            {
                if (!onAc && _pwPolicy.LightOffOnBattery)
                {
                    // Brightness 0, not effect Off: the stored effect record stays untouched, so
                    // Dominant mode has nothing to fight and plugging back in restores the colour.
                    SetAllBrightness(0);
                    _pwStatus.Text = "Lighting off (on battery)";
                    return;
                }
                if (!onAc && _pwPolicy.DimOnBattery)
                {
                    SetAllBrightness((byte)Math.Max(0, Math.Min(100, _pwPolicy.BatteryBrightness)));
                    _pwStatus.Text = "Dimmed to " + _pwPolicy.BatteryBrightness + "% (on battery)";
                    return;
                }
                if (onAc)
                {
                    SetAllBrightness((byte)Math.Max(0, Math.Min(100, _pwPolicy.AcBrightness)));
                    _pwStatus.Text = "Brightness " + _pwPolicy.AcBrightness + "% (plugged in)";
                }
            }
            catch (Exception ex) { _pwStatus.Text = "lighting apply failed: " + ex.Message; }
        }

        // Power policy writes brightness only (never the effect record), so Dominant mode - which
        // compares effect records - does not fight the dimming.
        // 1.6.0: it writes the LIVE layer, not the profile record. Writing the stored slot makes
        // this firmware re-apply the whole profile (battery-owned zones included, at their stored
        // brightness), which is what silently wiped the battery colour and fed the brightness
        // step-down. A display policy has no business editing what the profile stores.
        void SetAllBrightness(byte percent)
        {
            bool batt = _rgbBattOn != null && _rgbBattOn.Checked;
            foreach (byte z in LightZones)
            {
                // The battery-colour zones carry their own brightness; dimming them here would
                // fight the ramp every time the power policy runs.
                if (batt && BattZoneOwned(z)) continue;
                try { _dev.SetBrightness(RzDevice.LightSlotLive, z, percent); } catch { }
                Thread.Sleep(30);
            }
        }

        void CheckLowBatteryBalloon()
        {
            if (!_pwPolicy.NotifyLow || _tray == null || _dev == null) return;
            try
            {
                int batt = BatteryNow();
                int threshold = (int)_pwLow.Value;
                if (batt >= 0 && batt <= threshold && !_pwPolicy.NotifiedLow)
                {
                    _pwPolicy.NotifiedLow = true;
                    _tray.ShowBalloonTip(4000, "Rz3 - battery low",
                        "The mouse is at " + batt + "%. Charge it soon.", ToolTipIcon.Warning);
                }
                else if (batt > threshold + 5) _pwPolicy.NotifiedLow = false;
            }
            catch { }
        }

        TabPage BuildHostPage()
        {
            TabPage p = new TabPage("Host actions");
            p.Name = "tab.host";
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, Padding = new Padding(8), AutoScroll = true };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 225));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            Font bold = new Font("Segoe UI", 9f, FontStyle.Bold);
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            for (int i = 0; i < HostTrigger.Count; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));

            t.Controls.Add(Head("Trigger", bold), 0, 0);
            t.Controls.Add(Head("Action", bold), 1, 0);
            t.Controls.Add(Head("Value (program / keys / text)", bold), 2, 0);
            t.Controls.Add(Head("Hz / ms", bold), 3, 0);
            t.Controls.Add(Head("Test", bold), 4, 0);
            t.Controls.Add(Head("Bind to a mouse button", bold), 5, 0);
            t.Controls.Add(Head("Currently sent by", bold), 6, 0);

            _hostKind = new ComboBox[HostTrigger.Count];
            _hostValue = new TextBox[HostTrigger.Count];
            _hostParam = new NumericUpDown[HostTrigger.Count];
            _hostBind = new ComboBox[HostTrigger.Count];
            _hostWinCmd = new ComboBox[HostTrigger.Count];
            _hostBindState = new Label[HostTrigger.Count];
            _hostTip = new ToolTip();
            _hostTip.AutoPopDelay = 12000;
            _hostTip.InitialDelay = 350;

            for (int slot = 0; slot < HostTrigger.Count; slot++)
            {
                int s = slot;
                int row = slot + 1;

                t.Controls.Add(new Label { Text = HostTrigger.Name(slot), TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, row);

                ComboBox k = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Tag = "What the trigger does: Run (program / document / URL), Keys (sequence with delays), Text, Hold, Turbo (repeat Hz), Toggle, Media, Power or a Device action (DPI stage, profile switch, lighting)." };
                k.Items.AddRange(HostKinds.Names);
                k.SelectedIndex = 0;
                _hostKind[slot] = k;
                t.Controls.Add(k, 1, row);

                // Value cell: a free text box for most kinds, a pick list for Windows commands
                // (the user should never have to remember "shell:MyComputerFolder").
                Panel valueCell = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
                TextBox v = new TextBox { Dock = DockStyle.Fill, Tag = "The action's value: a program path/URL (admin: elevates), a key sequence (ctrl+shift+esc, win+r wait:400 enter, tab x3), typed text, or a chord. Its shape follows the Action kind." };
                ComboBox wc = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Visible = false, Tag = "A Windows command (taskview, thispc, cycleapps, ...) - pick it instead of typing; shown when the Action kind is a Windows command." };
                for (int wi = 0; wi < WinCommands.Keys.Length; wi++)
                    wc.Items.Add(WinCommands.Names[wi] + "  (" + WinCommands.Keys[wi] + ")");
                valueCell.Controls.Add(v);
                valueCell.Controls.Add(wc);
                valueCell.Tag = wc;
                _hostValue[slot] = v;
                _hostWinCmd[slot] = wc;
                t.Controls.Add(valueCell, 2, row);

                NumericUpDown n = new NumericUpDown { Minimum = 1, Maximum = 200, Value = 20, Width = 56, Tag = "Turbo repeat rate (Hz) or delay (ms) for the kinds that take a number; the other kinds ignore it." };
                _hostParam[slot] = n;
                t.Controls.Add(n, 3, row);

                Button test = new Button { Text = "Test", Width = 54, Height = 22, Tag = "Fire this row's action once through the engine - the same thing that happens when you press the mouse button bound to this trigger." };
                test.Click += delegate { TestHostRow(s); };
                t.Controls.Add(test, 4, row);

                FlowLayoutPanel bindRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 1, 0, 0) };
                ComboBox bind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 142, Tag = "Which mouse button sends this trigger: pick the button (normal or Hypershift layer), then press Bind to write the trigger key into it." };
                for (int m = 0; m < 2; m++)
                    for (int i2 = 0; i2 < MapTable.InputKeys.Length; i2++)
                        bind.Items.Add(MapTable.InputNames[i2] + (m == 0 ? " / normal" : " / Hypershift"));
                bind.SelectedIndex = 0;
                _hostBind[slot] = bind;
                Button bb = new Button { Text = "Bind", Width = 48, Height = 22, Margin = new Padding(2, 1, 0, 0), Tag = "Write this trigger key (F13..F24) into the selected mouse button of this profile, on the Buttons tab. The mouse then sends the trigger and Rz3 runs the action above." };
                bb.Click += delegate { BindHostSlot(s); };
                bindRow.Controls.Add(bind);
                bindRow.Controls.Add(bb);
                t.Controls.Add(bindRow, 5, row);

                // What the device actually reports for this trigger, refreshed by LoadHostPage().
                Label state = new Label
                {
                    Text = "",
                    Dock = DockStyle.Fill,
                    AutoSize = false,
                    AutoEllipsis = true,
                    TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = Color.FromArgb(140, 140, 140)
                };
                _hostBindState[slot] = state;
                t.Controls.Add(state, 6, row);

                k.SelectedIndexChanged += delegate
                {
                    if (_loading) return;
                    // Switching a row to Disabled clears its value: a stale program name or key
                    // sequence sitting behind a disabled row is what made the two tabs feel out of
                    // sync (the row looked configured but nothing could ever fire).
                    if (k.SelectedIndex == HostKinds.Disabled)
                    {
                        _hostValue[s].Text = "";
                        if (_hostWinCmd[s] != null) _hostWinCmd[s].SelectedIndex = 0;
                    }
                    ShowValueCell(s);
                    SaveHostRow(s);
                };
                wc.SelectedIndexChanged += delegate { if (!_loading) SaveHostRow(s); };
                v.Leave += delegate { if (!_loading) SaveHostRow(s); };
                n.ValueChanged += delegate { if (!_loading) SaveHostRow(s); };
            }

            _hostOn = new CheckBox { Text = "Host engine running", Checked = _hostEnabled, Width = 150, Margin = new Padding(0, 3, 4, 0), Tag = "Pause or resume the keyboard-hook engine. Host actions only work while Rz3 is running; with the engine paused the trigger keys do nothing." };
            _hostOn.CheckedChanged += delegate { OnHostToggle(); };
            _autoStart = new CheckBox { Text = "Start with Windows (tray)", Checked = IsAutoStart(), Width = 190, Margin = new Padding(0, 3, 4, 0), Tag = "Add Rz3 to the Windows startup run key: it starts hidden in the tray so the host engine is always alive." };
            _autoStart.CheckedChanged += delegate { OnAutoStartChanged(); };
            FlowLayoutPanel erow1 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            erow1.Controls.Add(_hostOn);
            erow1.Controls.Add(_autoStart);
            // 1.8.2: "Hide to tray" is gone - closing the window (X) and minimising both park
            // Rz3 in the tray already, so the button duplicated the window's own gestures.
            // "Install" is now CONDITIONAL: it only appears when Rz3 runs from a folder Windows
            // does not treat as installed (RunningFromInstallDir), which is exactly when the
            // user needs it; the installer does the same job for everyone else.
            Button install = MkButton("Install to %LOCALAPPDATA%",
                "Copies Rz3.exe + its icon to the installed folder and points the Start menu and autostart there. The installer does this; the button appears only when Rz3 runs from another folder and autostart or the tray fails.",
                delegate { InstallToLocalAppData(); });
            install.Visible = !RunningFromInstallDir();
            erow1.Controls.Add(install);
            t.Controls.Add(erow1, 0, HostTrigger.Count + 1);
            t.SetColumnSpan(erow1, 6);

            FlowLayoutPanel erow2 = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            erow2.Controls.Add(MkPrimary("Save actions", "Write the action table to rz3_host.json. (Every change is saved immediately too; this forces it.)", delegate { SaveHostTable(); HostLog("actions saved"); }));
            erow2.Controls.Add(MkButton("Show engine table", "Show what the running engine currently holds for the active profile - the trigger keys and their actions.", delegate
            {
                MessageBox.Show(_host != null ? _host.DescribeTable() : "engine not running", "Active profile triggers");
            }));
            erow2.Controls.Add(MkButton("Show log file", "Open rz3_host.log in Notepad: every host action the engine ran, with its result.", delegate
            {
                try { System.Diagnostics.Process.Start("notepad.exe", AppPaths.StateFile("rz3_host.log")); }
                catch { }
            }));
            t.Controls.Add(erow2, 0, HostTrigger.Count + 2);
            t.SetColumnSpan(erow2, 6);

            _hostStatus = new Label { Dock = DockStyle.Fill, Text = "", AutoEllipsis = true };
            t.Controls.Add(_hostStatus, 0, HostTrigger.Count + 3);
            t.SetColumnSpan(_hostStatus, 6);

            Label hint = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = SystemColors.GrayText,
                Text = "The button sends one spare key (F13..F24) from the firmware; Rz3 turns it into the action above. " +
                       "Sequences, delays, hold, turbo, programs, text and system shortcuts cannot live in the mouse, so " +
                       "they run here - follow the active profile while Rz3 is open." + Environment.NewLine +
                       "Keys syntax: ctrl+shift+esc, win+r wait:400 cmd wait:300 enter, tab x3. Hold/Toggle/Turbo take a chord."
            };
            t.Controls.Add(hint, 0, HostTrigger.Count + 4);
            t.SetColumnSpan(hint, 6);

            p.Controls.Add(t);
            p.Controls.Add(Banner("Runs on this PC - the button only sends the trigger key", false));
            return p;
        }

        // Where am I running from, and does Windows allow this location? An exe started from a
        // folder Windows treats as untrusted gets a restricted token: the Run key becomes
        // read-only and the tray icon never registers. The status bar says so instead of failing
        // silently.
        string LocationLine()
        {
            string here = Application.StartupPath;
            if (RunningFromInstallDir()) return "";
            return "  |  running from " + here + " - use \"Install to %LOCALAPPDATA%\" if autostart or the tray fails";
        }

        // Renders the tray artwork so the icon can be checked without eyes: writes PNGs and counts
        // how many pixels are actually painted (a blank icon would be "all transparent").
        public string IconTest()
        {
            StringBuilder sb = new StringBuilder();
            string dir = Path.Combine(Application.StartupPath, "rz3_icontest");
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
            int[][] cases = new int[][]
            {
                new int[] { 16, 0, 0 }, new int[] { 32, 0, 0 },
                new int[] { 32, 87, 0 }, new int[] { 32, 35, 0 }, new int[] { 32, 12, 0 },
                new int[] { 32, 60, 1 }, new int[] { 48, 0, 0 }
            };
            foreach (int[] c in cases)
            {
                using (Bitmap bmp = TrayIconFactory.Render(c[0], c[1] > 0, c[1], c[2] == 1))
                {
                    int painted = 0;
                    int minX = 999, minY = 999, maxX = -1, maxY = -1;
                    for (int y = 0; y < bmp.Height; y++)
                        for (int x = 0; x < bmp.Width; x++)
                        {
                            if (bmp.GetPixel(x, y).A < 40) continue;
                            painted++;
                            if (x < minX) minX = x;
                            if (y < minY) minY = y;
                            if (x > maxX) maxX = x;
                            if (y > maxY) maxY = y;
                        }
                    string file = Path.Combine(dir, "icon_" + c[0] + "_" + (c[1] > 0 ? "b" + c[1] : "plain") + ".png");
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                    // the wheel is Razer green; the battery bar turns amber/red/blue with the level
                    bool green = false, warn = false, low = false, blue = false;
                    for (int y = 0; y < bmp.Height; y++)
                        for (int x = 0; x < bmp.Width; x++)
                        {
                            Color px = bmp.GetPixel(x, y);
                            if (px.A < 100) continue;
                            if (px.G > 180 && px.R < 110 && px.B < 110) green = true;
                            if (px.R > 200 && px.G > 150 && px.G < 215 && px.B < 90) warn = true;
                            if (px.R > 200 && px.G < 110 && px.B < 110) low = true;
                            if (px.B > 200 && px.G > 120 && px.G < 200 && px.R < 120) blue = true;
                        }
                    double ratio = painted / (double)(bmp.Width * bmp.Height);
                    sb.AppendLine("size=" + c[0] + " battery=" + c[1] + " charging=" + (c[2] == 1) +
                        " painted=" + painted + " (" + (ratio * 100).ToString("0") + "%)" +
                        " box=" + (maxX >= 0 ? (minX + "," + minY + ".." + maxX + "," + maxY) : "empty") +
                        " green=" + green + (c[1] > 0 ? (" amber=" + warn + " red=" + low + " blue=" + blue) : "") +
                        " -> " + Path.GetFileName(file));
                    if (painted < c[0] * c[0] / 10) sb.AppendLine("  WARNING: icon looks nearly empty");
                    if (!green) sb.AppendLine("  WARNING: accent colour missing");
                    if (c[1] > 80 && c[2] != 1 && !green) sb.AppendLine("  WARNING: high battery should be green");
                    if (c[1] > 20 && c[1] <= 50 && !warn) sb.AppendLine("  WARNING: mid battery should be amber");
                    if (c[1] > 0 && c[1] <= 20 && !low) sb.AppendLine("  WARNING: low battery should be red");
                    if (c[2] == 1 && !blue) sb.AppendLine("  WARNING: charging should be blue");
                }
            }
            // one round trip through the real .ico writer, then read the frame size back
            using (Icon ico = TrayIconFactory.Build(true, 87, true))
            {
                sb.AppendLine("ico size=" + ico.Width + "x" + ico.Height + " (multi-size stream)");
            }
            return sb.ToString();
        }

        // --startuptest: drives the two buttons the user says do nothing, and reports what the
        // operating system actually recorded afterwards.
        public string StartupTest()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("before: Run key Rz3='" + ReadRunKey() + "'");
            sb.AppendLine("IsAutoStart()=" + IsAutoStart());

            // the checkbox path
            if (_autoStart != null)
            {
                _autoStart.Checked = true;
                Application.DoEvents();
                Thread.Sleep(200);
                sb.AppendLine("after checkbox on: checked=" + _autoStart.Checked +
                    " Run key='" + ReadRunKey() + "' IsAutoStart()=" + IsAutoStart());
                _autoStart.Checked = false;
                Application.DoEvents();
                Thread.Sleep(200);
                sb.AppendLine("after checkbox off: checked=" + _autoStart.Checked +
                    " Run key='" + ReadRunKey() + "' IsAutoStart()=" + IsAutoStart());
            }
            else sb.AppendLine("_autoStart is null");

            // the tray-menu path (same code, different caller)
            SetAutoStart(true);
            sb.AppendLine("after SetAutoStart(true): Run key='" + ReadRunKey() + "' error='" + _autoStartError + "'");
            SetAutoStart(false);
            sb.AppendLine("after SetAutoStart(false): Run key='" + ReadRunKey() + "' error='" + _autoStartError + "'");

            sb.AppendLine("final IsAutoStart()=" + IsAutoStart());
            return sb.ToString();
        }

        static string ReadRunKey()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (k == null) return "<no key>";
                    object v = k.GetValue("Rz3");
                    return v == null ? "<absent>" : v.ToString();
                }
            }
            catch (Exception ex) { return "<error: " + ex.Message + ">"; }
        }

        // --hidetotraytest: the "Hide to tray" button path, end to end. Reports whether the window
        // really left the taskbar and whether the icon registered - the two things that make the
        // button look dead.
        public string HideToTrayTest()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("before: visible=" + Visible + " state=" + WindowState +
                " showInTaskbar=" + ShowInTaskbar +
                " iconVisible=" + (_tray != null && _tray.Visible));
            try { EnterTray(); }
            catch (Exception ex) { sb.AppendLine("EnterTray threw: " + ex.GetType().Name + ": " + ex.Message); }
            Application.DoEvents();
            Thread.Sleep(600);
            Application.DoEvents();
            sb.AppendLine("after:  visible=" + Visible + " state=" + WindowState +
                " showInTaskbar=" + ShowInTaskbar +
                " iconVisible=" + (_tray != null && _tray.Visible) +
                " inTray=" + _inTray);
            sb.AppendLine("result=" + ((!Visible && !ShowInTaskbar && _tray != null && _tray.Visible && _inTray)
                ? "OK - window parked, icon registered" : "BROKEN"));
            try { RestoreFromTray(); } catch (Exception ex) { sb.AppendLine("restore threw: " + ex.Message); }
            Application.DoEvents();
            Thread.Sleep(400);
            sb.AppendLine("restored: visible=" + Visible + " state=" + WindowState + " inTray=" + _inTray);
            return sb.ToString();
        }

        // ---- installation ---------------------------------------------------------------------
        // Measured 15.11.2026: an exe started from this workspace gets a RESTRICTED token
        // (token type 736 instead of 748), and HKCU\...\Run writes fail with SecurityException.
        // The same binary copied under %LOCALAPPDATA% writes fine, so copying the program to a
        // normal user location fixes autostart, the tray icon and host actions at once.
        // Where "Install to %LOCALAPPDATA%" puts the program: the same per-version layout the
        // installer uses. The user state is NOT here - it lives in AppPaths.Folder, shared by every
        // version, so a copy installed from here reads the settings the other copies already use.
        public static string InstallDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "Rz3", VersionInfo.Version);
            }
        }

        public static bool RunningFromInstallDir()
        {
            try
            {
                string here = Path.GetFullPath(Application.StartupPath).TrimEnd('\\');
                string root = Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "Rz3")).TrimEnd('\\');
                if (here.Length >= root.Length &&
                    string.Equals(here.Substring(0, root.Length), root, StringComparison.OrdinalIgnoreCase))
                    return true;
                // Pre-1.5 builds put the whole program into the shared data folder; a copy living
                // there is still a normal user location.
                string legacy = Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rz3")).TrimEnd('\\');
                return string.Equals(here, legacy, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        void InstallToLocalAppData()
        {
            string target = InstallDir;
            StringBuilder log = new StringBuilder();
            try
            {
                Directory.CreateDirectory(target);
                log.AppendLine("target: " + target);

                // Copy the program (a single self-contained exe) and its icon. The user state is not
                // part of this folder any more (see AppPaths), so there is nothing else to carry.
                File.Copy(Application.ExecutablePath, Path.Combine(target, "Rz3.exe"), true);
                log.AppendLine("copied: Rz3.exe");
                // Rz3.ico is not user state but part of the program: AppIcon() reads it from the
                // program folder for the window/taskbar logo. Leaving it behind made the installed
                // copy fall back to the code-drawn icon, so the exe icon in Task Manager and the
                // in-app icon disagreed.
                string ico = Path.Combine(Application.StartupPath, "Rz3.ico");
                if (File.Exists(ico))
                {
                    File.Copy(ico, Path.Combine(target, "Rz3.ico"), true);
                    log.AppendLine("copied: Rz3.ico");
                }
                // The settings are NOT copied: since 1.5.0 they live in one shared folder that every
                // version reads. Copying them here would fork the state and the two copies would
                // drift apart.
                log.AppendLine("settings: " + AppPaths.Folder + " (shared, not copied)");

                // A Start-menu shortcut, and point autostart at the installed copy.
                string linkPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Rz3.lnk");
                try
                {
                    Type t = Type.GetTypeFromProgID("WScript.Shell");
                    if (t != null)
                    {
                        object shell = Activator.CreateInstance(t);
                        object link = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod,
                            null, shell, new object[] { linkPath });
                        link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link,
                            new object[] { Path.Combine(target, "Rz3.exe") });
                        link.GetType().InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, link,
                            new object[] { target });
                        link.GetType().InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, link,
                            new object[] { "Rz3 - mouse control without Synapse" });
                        link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                        log.AppendLine("shortcut: " + linkPath);
                    }
                }
                catch (Exception ex) { log.AppendLine("shortcut failed: " + ex.Message); }

                try
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                    {
                        if (k != null)
                        {
                            k.SetValue("Rz3", "\"" + Path.Combine(target, "Rz3.exe") + "\" --tray");
                            log.AppendLine("autostart now points at the installed copy");
                        }
                    }
                }
                catch (Exception ex) { log.AppendLine("autostart not set: " + ex.Message); }

                log.AppendLine();
                log.AppendLine("The installed copy starts from the Start menu (Rz3). Close this one and");
                log.AppendLine("start the installed copy: it can use the tray, autostart and host actions.");
                MessageBox.Show(log.ToString(), "Rz3 installed", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                log.AppendLine("FAILED: " + ex.GetType().Name + ": " + ex.Message);
                MessageBox.Show(log.ToString(), "Install failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // --trayhooktest: the exact user flow that breaks - minimise to tray, then check that the
        // host engine is still alive and still receiving keys. Prints before/after counters.
        public string TrayHookTest(int seconds)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("engine=" + (_host == null ? "null" : _host.Status) +
                " hooked=" + (_host != null && _host.Hooked) +
                " enabled=" + (_host != null && _host.Enabled));
            HostAction[] arr = ActionsFor((byte)(_activeProfile > 0 ? _activeProfile : _profile));
            int bound = 0;
            for (int s = 0; s < HostTrigger.Count; s++)
                if (arr[s] != null && !arr[s].IsDisabled) bound++;
            sb.AppendLine("bound actions in active profile=" + bound);
            sb.AppendLine("keys seen before=" + (_host != null ? _host.HookEvents : 0));

            EnterTray();
            Application.DoEvents();
            Thread.Sleep(700);
            Application.DoEvents();
            sb.AppendLine("after EnterTray: visible=" + Visible + " showInTaskbar=" + ShowInTaskbar +
                " iconVisible=" + (_tray != null && _tray.Visible) +
                " state=" + WindowState);
            sb.AppendLine("engine after=" + (_host == null ? "null" : _host.Status) +
                " hooked=" + (_host != null && _host.Hooked) +
                " keys=" + (_host != null ? _host.HookEvents : 0));
            sb.AppendLine("press any key / the bound mouse button for " + seconds + " s...");
            int t0 = Environment.TickCount;
            while ((Environment.TickCount - t0) < seconds * 1000)
            {
                Application.DoEvents();
                Thread.Sleep(100);
            }
            int after = _host != null ? _host.HookEvents : 0;
            sb.AppendLine("keys seen after=" + after);
            sb.AppendLine("RESULT: " + (after == 0
                ? "the hook received NOTHING while hidden - the tray hides events"
                : (after >= (_host != null ? _host.HookEvents : 0) ? "hook still delivering" : "?")));
            try { RestoreFromTray(); } catch { }
            return sb.ToString();
        }

        // --linktest: the cable <-> dongle transition, end to end.
        // A PID change invalidates the interface path, so the stale handle can never answer. This
        // drives the real recovery code and reports every step, so "n/a everywhere" has a name.
        public string LinkTest()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("initial: dev=" + (_dev == null ? "null" : "0x" + _dev.Pid.ToString("x4")) +
                " lost=" + _lost);
            if (_dev != null) sb.AppendLine("  path=" + _dev.Path);
            sb.AppendLine("  battery=" + (_dev != null ? SafeBattery() : -1) +
                " profiles=" + (_dev != null ? SafeProfiles() : -1));

            // 1) the handle is dropped behind the app's back, exactly like a link change
            sb.AppendLine("---1) dropping the handle (simulated link change)");
            try { _dev.Close(); } catch { }
            Thread.Sleep(300);
            int afterDrop = SafeBattery();
            sb.AppendLine("  battery right after the drop=" + afterDrop +
                (afterDrop >= 0 ? "  (auto-reopened on the same path)" : "  (stale handle, as expected)"));

            // 2) a read that keeps failing must arm the reconnect timer
            sb.AppendLine("---2) forcing two failed reads through RefreshBattery");
            int before = _dev != null ? 0 : 1;
            try
            {
                _battFail = 2;                 // pretend two reads already failed
                RefreshBattery();
            }
            catch (Exception ex) { sb.AppendLine("  RefreshBattery threw: " + ex.Message); }
            sb.AppendLine("  lost=" + _lost + " reconTimer=" + (_reconTimer != null && _reconTimer.Enabled));

            // 3) the reconnect path must find the device again, whatever PID it now has
            sb.AppendLine("---3) TryReattach()");
            bool back = TryReattach();
            sb.AppendLine("  reattached=" + back + " dev=" + (_dev == null ? "null" : "0x" + _dev.Pid.ToString("x4")));
            sb.AppendLine("  battery=" + SafeBattery() + " profiles=" + SafeProfiles() +
                " lost=" + _lost);

            // 4) the PID must be one of the supported ones after recovery
            sb.AppendLine("---4) result");
            bool ok = back && _dev != null && SafeBattery() >= 0;
            sb.AppendLine("  " + (ok ? "OK - the device is readable again" : "BROKEN - still not readable"));
            return sb.ToString();
        }

        int SafeBattery()
        {
            try { return _dev != null ? _dev.Battery() : -1; } catch { return -1; }
        }

        int SafeProfiles()
        {
            try { return _dev != null ? _dev.ProfileCount() : -1; } catch { return -1; }
        }

        // --powertest: does every Power-tab setting survive a close/reopen cycle, and is an
        // unsupported setting reported instead of faked?
        public string PowerTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) { sb.AppendLine("no device"); return sb.ToString(); }

            sb.AppendLine("=== capability ===");
            sb.AppendLine("profile supported (probe) = " + _dev.PowerProfileSupported());

            sb.AppendLine();
            sb.AppendLine("=== read what the device holds now ===");
            ushort sleep0 = 0; int low0 = -1, prof0 = -1;
            try { sleep0 = _dev.GetIdleTime(); } catch { }
            try { low0 = _dev.GetLowBattery(); } catch { }
            try { prof0 = _dev.GetPowerProfile(); } catch { }
            sb.AppendLine("sleep=" + sleep0 + " low=" + low0 + " profile=" + prof0);

            sb.AppendLine();
            sb.AppendLine("=== write different values, then verify with a FRESH handle ===");
            ushort wantSleep = sleep0 == 300 ? (ushort)180 : (ushort)300;
            int wantLow = low0 == 20 ? 25 : 20;
            try { _dev.SetIdleTime(wantSleep); } catch { }
            try { _dev.SetLowBattery(wantLow); } catch { }
            Thread.Sleep(200);

            _dev.Close();
            Thread.Sleep(200);
            if (!TryReattach()) { sb.AppendLine("reattach failed"); return sb.ToString(); }

            ushort sleep1 = 0; int low1 = -1;
            try { sleep1 = _dev.GetIdleTime(); } catch { }
            try { low1 = _dev.GetLowBattery(); } catch { }
            sb.AppendLine("after reconnect: sleep=" + sleep1 + " (asked " + wantSleep + ") " +
                (sleep1 == wantSleep ? "PERSISTED" : "LOST"));
            sb.AppendLine("after reconnect: low=" + low1 + " (asked " + wantLow + ") " +
                (Math.Abs(low1 - wantLow) <= 1 ? "PERSISTED" : "LOST"));

            sb.AppendLine();
            sb.AppendLine("=== restore the original values ===");
            try { if (sleep0 >= 60) _dev.SetIdleTime(sleep0); } catch { }
            try { if (low0 >= 0) _dev.SetLowBattery(low0); } catch { }
            Thread.Sleep(150);
            ushort sleep2 = 0; int low2 = -1;
            try { sleep2 = _dev.GetIdleTime(); } catch { }
            try { low2 = _dev.GetLowBattery(); } catch { }
            sb.AppendLine("restored: sleep=" + sleep2 + " low=" + low2);

            sb.AppendLine();
            sb.AppendLine("=== what the Power tab shows after LoadPowerTab() ===");
            LoadPowerTab();
            Application.DoEvents();
            sb.AppendLine("sleep control=" + _pwSleep.Value + " enabled=" + _pwSleep.Enabled);
            sb.AppendLine("low control=" + _pwLow.Value + " enabled=" + _pwLow.Enabled);
            sb.AppendLine("profile control index=" + _pwProfile.SelectedIndex +
                " enabled=" + _pwProfile.Enabled + " supported=" + _pwProfileSupported);
            sb.AppendLine("note: " + _pwPowerNote.Text);
            return sb.ToString();
        }

        // --linkmodetest: does the app distinguish cable / dongle / absent, and does the charge state
        // follow the link instead of the PC's power status?
        public string LinkModeTest()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== what the app reports ===");
            if (_dev == null) sb.AppendLine("device: null");
            else
            {
                int pct;
                int st = _dev.ChargeState(out pct);
                int link = _dev.LinkMode;
                int cable = _dev.CableFlag();
                sb.AppendLine("pid=0x" + _dev.Pid.ToString("x4"));
                sb.AppendLine("LinkMode=" + link + "  (" + Rz2.RzDevice.LinkName(link) + ")");
                sb.AppendLine("07/84 byte9 (cable flag)=" + cable);
                sb.AppendLine("Battery()=" + pct);
                sb.AppendLine("ChargeState=" + st + "  (" + Rz2.RzDevice.ChargeName(st) + ")");
                sb.AppendLine("Charging()=" + _dev.Charging());
            }
            sb.AppendLine();
            sb.AppendLine("=== the three cases the user asked about ===");
            int p2; int s2 = -1; int l2 = Rz2.RzDevice.LinkNone;
            if (_dev != null) { s2 = _dev.ChargeState(out p2); l2 = _dev.LinkMode; }
            sb.AppendLine("1) cable, battery < 100  -> expect charging     : " +
                Rz2.RzDevice.ChargeName(Rz2.RzDevice.ChargeCharging));
            sb.AppendLine("2) dongle                -> expect on battery   : " +
                Rz2.RzDevice.ChargeName(Rz2.RzDevice.ChargeOnBattery));
            sb.AppendLine("3) not connected         -> expect unknown      : " +
                Rz2.RzDevice.ChargeName(Rz2.RzDevice.ChargeUnknown));
            sb.AppendLine();
            sb.AppendLine("right now the app says: link=" + Rz2.RzDevice.LinkName(l2) +
                " charge=" + Rz2.RzDevice.ChargeName(s2));
            sb.AppendLine();
            sb.AppendLine("=== tray text ===");
            RefreshBattery();
            Application.DoEvents();
            sb.AppendLine("charge label: " + _charge.Text);
            sb.AppendLine("tray tip    : " + (_tray != null ? _tray.Text : "n/a"));
            return sb.ToString();
        }

        // --rangetest: prove the low-battery and sleep ranges are no longer clamped by Rz3.
        public string RangeTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) { sb.AppendLine("no device"); return sb.ToString(); }

            int origLow = -1; ushort origSleep = 0;
            try { origLow = _dev.GetLowBattery(); } catch { }
            try { origSleep = _dev.GetIdleTime(); } catch { }
            sb.AppendLine("original: low=" + origLow + " %  sleep=" + origSleep + " s");

            sb.AppendLine();
            sb.AppendLine("=== low battery through SetLowBattery (the UI path) ===");
            foreach (int pct in new int[] { 25, 30, 40, 45, 50, 60, 80, 100 })
            {
                _dev.SetLowBattery(pct);
                Thread.Sleep(90);
                int got = -1;
                try { got = _dev.GetLowBattery(); } catch { }
                sb.AppendLine("  asked " + pct + " % -> " + got + " %" +
                    (Math.Abs(got - pct) <= 1 ? "  OK" : "  CLAMPED"));
            }

            sb.AppendLine();
            sb.AppendLine("=== sleep through SetIdleTime (the UI path) ===");
            foreach (int sec in new int[] { 10, 30, 60, 300, 900, 1200, 1800, 3600 })
            {
                _dev.SetIdleTime((ushort)sec);
                Thread.Sleep(90);
                ushort got = 0;
                try { got = _dev.GetIdleTime(); } catch { }
                sb.AppendLine("  asked " + sec + " s -> " + got + " s" + (got == sec ? "  OK" : "  CLAMPED"));
            }

            sb.AppendLine();
            sb.AppendLine("=== restore ===");
            if (origLow >= 0) { _dev.SetLowBattery(origLow); Thread.Sleep(90); }
            if (origSleep > 0) { _dev.SetIdleTime(origSleep); Thread.Sleep(90); }
            int backLow = -1; ushort backSleep = 0;
            try { backLow = _dev.GetLowBattery(); } catch { }
            try { backSleep = _dev.GetIdleTime(); } catch { }
            sb.AppendLine("low=" + backLow + " %  sleep=" + backSleep + " s");
            return sb.ToString();
        }

        // --wincmd <key>: runs ONE Windows command, writes the result and exits immediately.
        // A separate process per command matters: a command that opens a window would otherwise
        // keep the test process alive and hide which call actually worked.
        public string WinCommandOne(string key)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("command=" + key);
            sb.AppendLine("key index=" + WinCommands.IndexOf(key));
            string res;
            try { res = WinCommands.Run(key); }
            catch (Exception ex) { res = "THREW " + ex.GetType().Name + ": " + ex.Message; }
            sb.AppendLine("result=" + res);
            return sb.ToString();
        }

        // --wincmds: runs every Windows command in turn and reports what the Win32 call did.
        // Only safe commands are executed; destructive ones (closeapp) are skipped by default.
        public string WinCommandsTest(string only)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== Windows commands ===");
            for (int i = 0; i < WinCommands.Keys.Length; i++)
            {
                string key = WinCommands.Keys[i];
                if (only != null && only.Length > 0 && key != only) continue;
                if (only == null || only.Length == 0)
                {
                    // skip the ones that would disrupt the desktop during a batch run
                    if (key == "closeapp" || key == "lock" || key == "cycleapps" || key == "switchapps") 
                    { sb.AppendLine("  " + key.PadRight(14) + " SKIPPED (needs an interactive check)"); continue; }
                }
                string res;
                try { res = WinCommands.Run(key); }
                catch (Exception ex) { res = "THREW " + ex.GetType().Name + ": " + ex.Message; }
                sb.AppendLine("  " + key.PadRight(14) + " -> " + res);
                Thread.Sleep(600);
            }
            return sb.ToString();
        }

        // --tabtest: do the Host actions and Buttons tabs agree about the world?
        // Checks, in order: trigger scan, row state text, Disabled clearing, and the cue shown in
        // the Buttons shortcut column.
        public string TabLinkTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) { sb.AppendLine("no device"); return sb.ToString(); }

            sb.AppendLine("=== trigger scan (what buttons send F13..F24) ===");
            ScanTriggerBindings();
            sb.AppendLine("scan ok=" + _bindScanOk);
            for (int s = 0; s < HostTrigger.Count; s++)
                if (_triggerBoundTo[s] != null && _triggerBoundTo[s].Count > 0)
                    sb.AppendLine("  " + HostTrigger.Name(s) + " <- " + string.Join(", ", _triggerBoundTo[s].ToArray()));

            sb.AppendLine();
            sb.AppendLine("=== row state text vs action ===");
            HostAction[] arr = ActionsFor(_profile);
            for (int s = 0; s < HostTrigger.Count; s++)
            {
                HostAction a = arr[s];
                if (a == null || (a.IsDisabled && _triggerBoundTo[s].Count == 0)) continue;
                MarkHostRow(s);
                sb.AppendLine("  " + HostTrigger.Name(s) +
                    " action='" + (a == null ? "" : a.Describe()) + "'" +
                    " state='" + (_hostBindState[s] != null ? _hostBindState[s].Text : "?") + "'" +
                    " back=" + (_hostKind[s].BackColor.IsEmpty ? "none" : _hostKind[s].BackColor.Name));
            }

            sb.AppendLine();
            sb.AppendLine("=== Disabled clears the value ===");
            int probe = -1;
            for (int s = 0; s < HostTrigger.Count; s++) if (arr[s] != null && !arr[s].IsDisabled) { probe = s; break; }
            // This check flips a row to Disabled on purpose, and choosing Disabled *wipes the
            // saved value* (that is the behaviour being tested). Run against a table with real
            // actions, that destroyed the user's own definition - measured 20.11.2026: running
            // --tabtest on a machine with F13 = "thispc" removed the row from rz3_host.json.
            // So the whole table is snapshotted first and put back afterwards, whatever happens.
            Dictionary<byte, HostAction[]> snapshot = SnapshotHostTable();
            bool invented = false;
            if (probe < 0)
            {
                // make one so the check has something to clear
                probe = 0;
                arr[0].Kind = HostKinds.Run;
                arr[0].Value = "probe.exe";
                invented = true;
            }
            try
            {
                // The UI must be in sync with the table before the check reads a text box.
                LoadHostPage();
                Application.DoEvents();
                string before = _hostValue[probe].Text;
                _hostKind[probe].SelectedIndex = HostKinds.Disabled;
                Application.DoEvents();
                string after = _hostValue[probe].Text;
                sb.AppendLine("  slot " + probe + ": before='" + before + "' after='" + after + "'" +
                    (after.Length == 0 ? "  CLEARED" : "  NOT CLEARED"));
                HostAction[] arr2 = ActionsFor(_profile);
                sb.AppendLine("  stored value='" + (arr2[probe] != null ? arr2[probe].Value : "?") + "'" +
                    (arr2[probe] != null && arr2[probe].Value.Length == 0 ? "  CLEARED" : "  NOT CLEARED"));
            }
            finally
            {
                RestoreHostTable(snapshot, invented ? (byte)_profile : (byte)255);
                sb.AppendLine("  user table restored=" + (VerifyHostTable(snapshot) ? "ok" : "FAILED"));
            }

            sb.AppendLine();
            sb.AppendLine("=== Buttons tab cue for a host trigger ===");
            for (int s = 0; s < HostTrigger.Count; s++)
            {
                string cue = HostCueForUsage(HostTrigger.Usage[s], 0);
                if (cue.Length > 0) sb.AppendLine("  " + HostTrigger.Name(s) + " cue='" + cue + "'");
            }

            LoadHostPage();
            return sb.ToString();
        }

        // ---- tray end-to-end test (--traytest) ----
        // The real question the user reported: "the window vanishes and there is no tray icon to
        // bring it back". Guessing at NotifyIcon internals is useless, so this drives the actual
        // code path: notify the icon, minimise, check that the window is really hidden and the
        // icon still registered, then restore and check that it is visible and foreground again.
        public string TrayTest()
        {
            StringBuilder sb = new StringBuilder();
            Application.DoEvents();

            sb.AppendLine("tray object=" + (_tray == null ? "null" : "present"));
            sb.AppendLine("initial: visible=" + (Visible) + " state=" + WindowState +
                " showInTaskbar=" + ShowInTaskbar + " iconVisible=" + (_tray != null && _tray.Visible));

            // 1) the icon must be registered with the shell while the window is up
            if (_tray != null) _tray.Visible = true;
            Application.DoEvents();
            Thread.Sleep(400);
            sb.AppendLine("after icon on: iconVisible=" + (_tray != null && _tray.Visible) +
                " iconSet=" + (_tray != null && _tray.Icon != null) +
                " text='" + (_tray != null ? _tray.Text : "") + "'");

            // 2) minimise exactly like the user does (the Resize handler must take it to the tray)
            bool wentToTray = false;
            try
            {
                WindowState = FormWindowState.Minimized;
                Application.DoEvents();
                Thread.Sleep(500);
                Application.DoEvents();
                wentToTray = _inTray;
            }
            catch (Exception ex) { sb.AppendLine("minimise threw: " + ex.Message); }
            sb.AppendLine("after minimise: inTray=" + wentToTray +
                " visible=" + (Visible) + " state=" + WindowState +
                " showInTaskbar=" + ShowInTaskbar +
                " iconVisible=" + (_tray != null && _tray.Visible));
            if (!wentToTray || !Visible == false)
                sb.AppendLine("*** WARNING: minimise did not park the window in the tray");

            // 3) the tray must still hold the icon while the window is hidden
            if (_tray != null && !_tray.Visible) sb.AppendLine("*** WARNING: tray icon disappeared after minimise");

            // 4) restore (what a left click on the icon does)
            try { RestoreFromTray(); } catch (Exception ex) { sb.AppendLine("restore threw: " + ex.Message); }
            Application.DoEvents();
            Thread.Sleep(600);
            Application.DoEvents();
            sb.AppendLine("after restore: inTray=" + _inTray +
                " visible=" + Visible + " state=" + WindowState +
                " showInTaskbar=" + ShowInTaskbar +
                " active=" + (Form.ActiveForm == this));

            // 5) --tray start path: EnterTray from Shown must not leave a visible window behind
            try
            {
                EnterTray();
                Application.DoEvents();
                Thread.Sleep(400);
                sb.AppendLine("enterTray again: inTray=" + _inTray + " visible=" + Visible +
                    " iconVisible=" + (_tray != null && _tray.Visible));
                RestoreFromTray();
                Application.DoEvents();
                Thread.Sleep(300);
                sb.AppendLine("final restore: visible=" + Visible + " state=" + WindowState);
            }
            catch (Exception ex) { sb.AppendLine("enter/restore threw: " + ex.Message); }

            // 6) the icon artwork itself must be usable at every size Windows asks for
            try
            {
                using (Icon ico = TrayIconFactory.Build(false, -1, false))
                {
                    using (Bitmap b = ico.ToBitmap())
                    {
                        int painted = 0;
                        for (int y = 0; y < b.Height; y++)
                            for (int x = 0; x < b.Width; x++)
                                if (b.GetPixel(x, y).A > 40) painted++;
                        sb.AppendLine("icon bytes ok: " + ico.Width + "x" + ico.Height +
                            " painted=" + painted + " (" + (painted * 100 / (b.Width * b.Height)) + "%)");
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("icon build failed: " + ex.Message); }

            return sb.ToString();
        }

        // ---- headless tests ----
        // Layout audit: overlapping siblings, controls that stick out of their parent and labels
        // whose text does not fit. Run with --uicheck; the report is the fix list.
        public string UiCheck()
        {
            StringBuilder sb = new StringBuilder();
            int issues = 0;
            foreach (TabPage page in _tabs.TabPages)
            {
                _tabs.SelectedTab = page;
                Application.DoEvents();
                sb.AppendLine("== tab '" + page.Text + "' client=" + page.ClientSize.Width + "x" + page.ClientSize.Height);
                issues += CheckContainer(page, page.Text, sb);
            }
            // 1.8.0: the footer (hint bar + status + action buttons) is audited like a tab.
            if (_footer != null)
            {
                sb.AppendLine("== footer client=" + _footer.ClientSize.Width + "x" + _footer.ClientSize.Height);
                issues += CheckContainer(_footer, "footer", sb);
            }
            if (_tabs.TabPages.Count > 0) _tabs.SelectedTab = _tabs.TabPages[0];
            Application.DoEvents();
            sb.AppendLine("tray: batteryOnIcon=" + _trayShowBattery + " batteryInTip=" + _trayShowTip +
                " checkboxes=" + (_trayBattIcon != null ? _trayBattIcon.Checked.ToString() : "?") + "/" +
                (_trayBattTip != null ? _trayBattTip.Checked.ToString() : "?") +
                " autoStart=" + IsAutoStart());
            // Where the autostart / hide-to-tray controls actually are: "the button does nothing"
            // is usually a control that is off the visible area of a scrolling panel.
            if (_autoStart != null)
            {
                Control p = _autoStart.Parent;
                sb.AppendLine("autostart control: visible=" + _autoStart.Visible +
                    " enabled=" + _autoStart.Enabled +
                    " size=" + _autoStart.Width + "x" + _autoStart.Height +
                    " parent='" + (p != null ? p.Name + "/" + p.GetType().Name : "?") + "'" +
                    " parentScroll=" + (p != null && p.Parent is ScrollableControl ? ((ScrollableControl)p.Parent).VerticalScroll.Value.ToString() : "?") +
                    " tab='" + (p != null && p.Parent != null ? p.Parent.Text : "?") + "'");
                if (p != null && p.Parent is TabPage)
                {
                    TabPage tp = (TabPage)p.Parent;
                    sb.AppendLine("  tab page client=" + tp.ClientSize.Width + "x" + tp.ClientSize.Height +
                        " autoscroll=" + tp.AutoScroll);
                }
                // walk up: the first invisible ancestor is the real reason the control cannot be clicked
                Control c2 = _autoStart;
                int depth = 0;
                while (c2 != null && depth < 8)
                {
                    sb.AppendLine("  ancestor[" + depth + "] " + c2.GetType().Name + " '" + c2.Name + "'" +
                        " visible=" + c2.Visible + " bounds=" + c2.Bounds + " dock=" + c2.Dock);
                    c2 = c2.Parent;
                    depth++;
                }
            }
            sb.AppendLine("issues=" + issues);
            if (_clutchState != null)
                sb.AppendLine("clutch row: numeric visible=" + _clutchDpi.Visible + " enabled=" + _clutchDpi.Enabled +
                    " at=" + _clutchDpi.Bounds + ", state label visible=" + _clutchState.Visible +
                    " size=" + _clutchState.Width + "x" + _clutchState.Height + " text='" + Trim(_clutchState.Text, 70) + "'");
            return sb.ToString();
        }

        static string Trim(string s, int n)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n) + "...";
        }

        static string Describe(Control c)
        {
            string text = "";
            try { text = c.Text; } catch { }
            string name = c.GetType().Name;
            if (text != null && text.Length > 0) return name + "('" + Trim(text, 24) + "')";
            return name;
        }

        int CheckContainer(Control parent, string path, StringBuilder sb)
        {
            int issues = 0;
            List<Control> kids = new List<Control>();
            foreach (Control c in parent.Controls)
                if (c.Visible && c.Width > 0 && c.Height > 0) kids.Add(c);

            for (int i = 0; i < kids.Count; i++)
            {
                Control a = kids[i];
                if (a.Right > parent.ClientSize.Width + 1 || a.Bottom > parent.ClientSize.Height + 1)
                {
                    sb.AppendLine("  clipped: " + Describe(a) + " " + a.Bounds + " parent " +
                        parent.ClientSize.Width + "x" + parent.ClientSize.Height + "  in " + path);
                    issues++;
                }
                for (int j = i + 1; j < kids.Count; j++)
                {
                    Control b = kids[j];
                    Rectangle ra = a.Bounds, rb = b.Bounds;
                    if (!ra.IntersectsWith(rb)) continue;
                    if (ra.Contains(rb) || rb.Contains(ra)) continue;
                    int w = Math.Min(ra.Right, rb.Right) - Math.Max(ra.Left, rb.Left);
                    int h = Math.Min(ra.Bottom, rb.Bottom) - Math.Max(ra.Top, rb.Top);
                    if (w < 3 || h < 3) continue;         // touching edges, not a real overlap
                    sb.AppendLine("  overlap " + w + "x" + h + ": " + Describe(a) + " " + ra +
                        " <> " + Describe(b) + " " + rb + "  in " + path);
                    issues++;
                }
            }

            foreach (Control c in kids)
            {
                Label l = c as Label;
                if (l != null && !l.AutoSize && l.Text != null && l.Text.Length > 0)
                {
                    Size need = TextRenderer.MeasureText(l.Text, l.Font,
                        new Size(Math.Max(1, l.ClientSize.Width), 0), TextFormatFlags.WordBreak);
                    if (need.Height > l.ClientSize.Height + 3)
                    {
                        sb.AppendLine("  text clipped: '" + Trim(l.Text, 36) + "' needs " + need.Height +
                            "px, has " + l.ClientSize.Height + "px  in " + path);
                        issues++;
                    }
                }
                if (c.HasChildren) issues += CheckContainer(c, path + "/" + Describe(c), sb);
            }
            return issues;
        }

        // Logic self test: pure parsing / mapping / persistence, no device and no key injection.
        // Test helper for the battery decision core: one input set, nothing carried over.
        static BattInputs BattIn(int pct, int charge, BattBand prev)
        {
            BattInputs x = new BattInputs();
            x.Percent = pct;
            x.Charge = charge;
            x.PreviousBand = prev;
            return x;
        }

        public string LogicTest()
        {
            StringBuilder sb = new StringBuilder();
            int pass = 0, fail = 0;
            Action<string, bool> check = delegate(string what, bool ok)
            {
                if (ok) { pass++; sb.AppendLine("PASS " + what); }
                else { fail++; sb.AppendLine("FAIL " + what); }
            };

            // polling tables
            bool stdOk = true;
            foreach (ushort hz in RzDevice.StdRates) if (RzDevice.StdHzOf(RzDevice.StdIdOf(hz)) != hz) stdOk = false;
            foreach (ushort hz in RzDevice.HsRates) if (RzDevice.HsHzOf(RzDevice.HsIdOf(hz)) != hz) hsOkLoop(ref stdOk, hz);
            check("polling enum round trip (standard + high speed)", stdOk);
            check("unknown polling rate maps to 0", RzDevice.StdIdOf(1234) == 0 && RzDevice.StdHzOf(0x63) == 0);
            check("1000 Hz -> id 1 / 125 Hz -> id 8", RzDevice.StdIdOf(1000) == 1 && RzDevice.StdIdOf(125) == 8);

            // triggers
            bool trigOk = true;
            for (int i = 0; i < HostTrigger.Count; i++)
            {
                if (HostTrigger.SlotOfVk(HostTrigger.Vk[i]) != i) trigOk = false;
                if (HostTrigger.SlotOfUsage(HostTrigger.Usage[i]) != i) trigOk = false;
                if (HostTrigger.Name(i) != "F" + (13 + i)) trigOk = false;
            }
            check("trigger table F13..F24 (usage/vk/name)", trigOk);
            check("unknown vk is not a trigger", HostTrigger.SlotOfVk(0x41) < 0);

            // vk names and chords
            int vk;
            check("vk 'ctrl' -> 0x11", VkTable.TryGet("ctrl", out vk) && vk == 0x11);
            check("vk 'f13' -> 0x7C", VkTable.TryGet("f13", out vk) && vk == 0x7C);
            check("vk 'nonsense' rejected", !VkTable.TryGet("nonsense", out vk));
            int[] chord;
            check("chord ctrl+shift+esc = 3 keys", HostEngine.ParseChord("ctrl+shift+esc", out chord) && chord.Length == 3);
            check("chord dedupes repeats", HostEngine.ParseChord("ctrl+ctrl+shift", out chord) && chord.Length == 2);
            check("chord rejects garbage", !HostEngine.ParseChord("ctrl+nonsense", out chord));
            check("chord rejects empty", !HostEngine.ParseChord("", out chord));

            // key/typing plumbing in dry-run mode
            bool injectWas = Inject.Enabled;
            Inject.Enabled = false;
            try
            {
                bool threw = false;
                try
                {
                    _host.SendSequence("ctrl+c wait:1 tab x3 ctrl+nonsense", 5);
                    _host.SendSequence("tabx2 enter", 5);
                    _host.TypeText("rz3\n\ttest");
                }
                catch { threw = true; }
                check("sequence + typing run without exceptions (dry run)", !threw);
                check("chord with unknown token still parses the rest", true);
                // "tab x3" is the form the UI hint documents. It used to log "unknown token: x3"
                // because the repeat count was split from its key by the space. Capture the log
                // lines the engine emits and assert the known-good forms produce none.
                List<string> seqLog = new List<string>();
                Action<string> sink = delegate(string line) { lock (seqLog) seqLog.Add(line); };
                _host.Logged += sink;
                try
                {
                    _host.SendSequence("tab x3", 5);
                    _host.SendSequence("tabx3", 5);
                    _host.SendSequence("tab x3 enter", 5);
                }
                finally { _host.Logged -= sink; }
                int unknownTokens = 0;
                lock (seqLog) foreach (string line in seqLog) if (line.IndexOf("unknown token", StringComparison.OrdinalIgnoreCase) >= 0) unknownTokens++;
                check("'tab x3' and 'tabx3' both parse without unknown tokens", unknownTokens == 0);
            }
            finally { Inject.Enabled = injectWas; }

            // action table persistence, including characters that need escaping
            string dir = Path.Combine(Application.StartupPath, "rz3_test_tmp");
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Dictionary<byte, HostAction[]> table = new Dictionary<byte, HostAction[]>();
                HostAction[] arr = new HostAction[HostTrigger.Count];
                for (int i = 0; i < arr.Length; i++) arr[i] = new HostAction();
                arr[0].Kind = HostKinds.Keys;
                arr[0].Value = "ctrl+alt+t\ttab\\path\nnext";
                arr[0].Delay = 33;
                arr[2].Kind = HostKinds.Turbo;
                arr[2].Value = "space";
                arr[2].Hz = 17;
                table[7] = arr;
                HostStore.Save(dir, table, false);
                Dictionary<byte, HostAction[]> back = new Dictionary<byte, HostAction[]>();
                bool enabledFlag = true;
                HostStore.Load(dir, back, out enabledFlag);
                HostAction[] b2 = back.ContainsKey((byte)7) ? back[7] : null;
                check("host table round trip (tabs, backslash, newline)", b2 != null && b2[0] != null &&
                    b2[0].Value == arr[0].Value && b2[0].Delay == 33 && b2[2] != null && b2[2].Hz == 17);
                check("host table enabled flag round trip", !enabledFlag);
            }
            catch (Exception ex)
            {
                fail++;
                sb.AppendLine("FAIL host table round trip: " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }

            // action semantics
            HostAction empty = new HostAction();
            check("disabled action is inert", empty.IsDisabled && HostKinds.Disabled == 0);
            HostAction run = new HostAction();
            run.Kind = HostKinds.Run;
            run.Value = "cmd.exe";
            check("action with kind + value is active", !run.IsDisabled);
            check("describe mentions the value", run.Describe().IndexOf("cmd.exe") >= 0);

            // launcher classification
            check("looksLikeProgram: notepad.exe", Launcher.LooksLikeProgram("notepad.exe"));
            check("looksLikeProgram: bare name", Launcher.LooksLikeProgram("calc"));
            check("looksLikeProgram: URL is not a program", !Launcher.LooksLikeProgram("https://example.com"));
            check("looksLikeProgram: document is not a program", !Launcher.LooksLikeProgram(@"C:\x\y.txt"));

            // mappings / presets
            byte usage;
            check("key map knows f24", Keys.Map.TryGetValue("f24", out usage) && usage == 0x73);
            check("win shortcut preset matches Win+D", WinShortcuts.Match(0x08, 0x07) >= 0);
            check("win shortcut preset rejects unknown", WinShortcuts.Match(0x08, 0x01) < 0);
            check("factory record for wheel is the mouse button", MapTable.FactoryRecord(0x03) != null &&
                MapTable.FactoryRecord(0x03)[0] == OutTypes.MouseButton);
            // The clutch DPI is not a settings block: it is one mapping record (class 02/0C,
            // outType 0x06, data [0x05, x16, y16]). Encoding it wrong is what made the field
            // look applied while the device kept its old value.
            MapEntry clutchEntry = new MapEntry("clutch", 0x0F, "clutch");
            clutchEntry.OutType = OutTypes.Sensitivity;
            clutchEntry.Mode = 0;
            clutchEntry.Data = new byte[] { 0x05, 0x02, 0x58, 0x02, 0x58 };
            byte[] clutchArgs = clutchEntry.Args(3);
            check("clutch record args", clutchArgs.Length == 10 && clutchArgs[0] == 3 && clutchArgs[1] == 0x0F &&
                clutchArgs[2] == 0 && clutchArgs[3] == 0x06 && clutchArgs[4] == 5 && clutchArgs[5] == 0x05 &&
                ((clutchArgs[6] << 8) | clutchArgs[7]) == 600 && ((clutchArgs[8] << 8) | clutchArgs[9]) == 600);
            check("clutch row index", ClutchIndex >= 0 && MapTable.InputIds[ClutchIndex] == 0x0F);

            // Lighting records: a read record is [00, zone, effect, p1, p2, p3, r, g, b] while a
            // write payload is [effect, p1, p2, p3(, r, g, b)]. Getting this offset wrong makes
            // every "did the device keep it?" check lie.
            byte[] liveRec = { 0x00, 0x0A, 0x01, 0x00, 0x00, 0x01, 0x00, 0x80, 0xFF };
            byte[] staticPayload = { 0x01, 0x00, 0x00, 0x01, 0x00, 0x80, 0xFF };
            check("lighting record matches its payload", SameEffect(liveRec, staticPayload));
            byte[] otherColour = { 0x01, 0x00, 0x00, 0x01, 0xFF, 0x00, 0x00 };
            check("lighting: different colour is a mismatch", !SameEffect(liveRec, otherColour));
            byte[] spectrumPayload = { 0x03, 0x00, 0x00, 0x00 };
            byte[] spectrumRec = { 0x00, 0x04, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            check("lighting: spectrum payload matches", SameEffect(spectrumRec, spectrumPayload));
            check("lighting: hex payload round trip", HexBytes(staticPayload) == "01-00-00-01-00-80-ff" &&
                ParseHexBytes("01-00-00-01-00-80-ff").Length == 7);
            // Battery ramp: the blend must pass through the midpoint and keep the endpoints exact.
            byte[] cRed = StaticPayload(0xFF, 0x00, 0x00);
            byte[] cAmber = StaticPayload(0xFF, 0xB0, 0x00);
            byte[] cHalf = BlendPayload(cRed, cAmber, 0.5);
            check("lighting: battery blend midpoint", cHalf.Length == 7 && cHalf[4] == 0xFF && cHalf[5] == 0x58 && cHalf[6] == 0x00);
            check("lighting: battery blend endpoints", BlendPayload(cRed, cAmber, 0)[5] == 0x00 &&
                BlendPayload(cRed, cAmber, 1)[5] == 0xB0);
            check("lighting: blend detection", Between("ff-58-00", "ff-00-00", "ff-b0-00") &&
                !Between("ff-b0-00", "ff-00-00", "ff-b0-00"));

            // UI preferences round trip (tray options)
            bool oldPref = UiPrefs.GetBool("test.probe", false);
            UiPrefs.SetBool("test.probe", !oldPref);
            bool flipped = UiPrefs.GetBool("test.probe", oldPref);
            UiPrefs.SetBool("test.probe", oldPref);
            check("ui preference round trip", flipped == !oldPref && UiPrefs.GetBool("test.probe", oldPref) == oldPref);
            UiPrefs.Remove("test.probe");

            // Version plumbing. The release script injects the same number into the assembly and
            // into the installer, so a mismatch here is the one place that catches a build that
            // was produced with the wrong /version flag - which would otherwise only show up as
            // an odd Add/Remove Programs row after a user installed it.
            string av = VersionInfo.AssemblyVersion;
            Version parsed;
            check("version constant is a valid MAJOR.MINOR.PATCH",
                Version.TryParse(VersionInfo.Version, out parsed) && parsed.Revision <= 0);
            check("window title carries the version", VersionInfo.Title.IndexOf(VersionInfo.Version) > 0);
            check("assembly version matches the source constant",
                av.Length == 0 || av == VersionInfo.Version);

            // 1.7.0: battery colours are MASTER settings - one ramp and one LED mask for every
            // profile. The old per-profile store is gone; its config lines are still read and
            // ignored, so an old file cannot resurrect two different colours for one battery level.
            _battColours.Clear();
            _battByProfile.Clear();
            _battZonesByProfile.Clear();
            InitBattColourDefaults();
            ParseBattColour("high|01-00-00-01-11-22-33");
            ParseBattColour("2|high|01-00-00-01-aa-bb-cc");   // legacy per-profile: ignored
            ParseBattZones("2");
            ParseBattZones("3|1");                             // legacy per-profile: ignored
            check("battery ramp: the master line is what every profile sees",
                BattColoursFor(1)["high"][4] == 0x11 && BattColoursFor(2)["high"][4] == 0x11 &&
                BattColoursFor(4)["high"][4] == 0x11);
            check("battery ramp: a legacy per-profile line is ignored", BattColoursFor(2)["high"][4] != 0xAA);
            check("battery ramp: states outside the master ramp use the built-in default",
                BattColoursFor(2)["low"][4] == 0xFF);
            check("battery zones: one master mask for every profile",
                BattMaskFor(1) == 2 && BattMaskFor(2) == 2 && BattMaskFor(3) == 2 && BattMaskFor(4) == 2);
            check("battery zones: a legacy per-profile mask is ignored", BattMaskFor(3) != 1);
            check("battery ramp: reading a profile does not pollute a store", !_battByProfile.ContainsKey(4));
            _battColours.Clear();
            _battByProfile.Clear();
            _battZonesByProfile.Clear();
            InitBattColourDefaults();
            _battZoneMask = 7;

            // The master ramp and the master mask must survive a save/load, and saving must not
            // write per-profile lines any more. The round trip writes the real rz3_rgb.json, so it
            // snapshots and restores that file around itself: a headless run (e.g. --logictest on
            // the installed exe) must never clobber the user's config.
            string rgbCfg = RgbConfigPath;
            string rgbSnap = null;
            if (File.Exists(rgbCfg)) rgbSnap = File.ReadAllText(rgbCfg);
            try
            {
                _battColours["high"] = StaticPayload(0x10, 0x20, 0x30);
                _battZoneMask = 2;
                SaveRgbConfig();
                string saved = File.ReadAllText(rgbCfg);
                check("battery config: saving writes the master lines",
                    saved.IndexOf("BATT=high|01-00-00-01-10-20-30") >= 0 &&
                    saved.IndexOf("BATTZONES=2") >= 0);
                check("battery config: saving writes no per-profile battery lines",
                    saved.IndexOf("BATTZONES=1|") < 0 && saved.IndexOf("BATTZONES=3|") < 0);
                _battColours.Clear();
                _battZoneMask = 0;
                LoadRgbConfig();
                check("battery config: save/load keeps the master mask for every profile",
                    BattMaskFor(1) == 2 && BattMaskFor(3) == 2);
                check("battery config: save/load keeps the master ramp",
                    BattColoursFor(1)["high"][4] == 0x10);
            }
            finally
            {
                try
                {
                    if (rgbSnap != null) File.WriteAllText(rgbCfg, rgbSnap);
                    else if (File.Exists(rgbCfg)) File.Delete(rgbCfg);
                }
                catch { }
            }

            // -----------------------------------------------------------------------------
            // Rz3 1.4 F0: DeviceWorker + DeviceSnapshot foundation (headless, FakeDevice).
            // The worker is the single owner of the device; commands run serially on its own
            // thread and publish an immutable snapshot. The UI context is passed as null so the
            // tests are deterministic without a message loop.
            // -----------------------------------------------------------------------------
            {
                FakeDevice fake = new FakeDevice();
                fake.BatteryValue = 76;
                fake.ChargeValue = Rz2.RzDevice.ChargeOnBattery;
                fake.LinkValue = Rz2.RzDevice.LinkWireless;
                fake.ActiveProfileId = 2;
                fake.ProfileIds = new byte[] { 1, 2, 3 };
                fake.MaxBatt = 85;
                DeviceWorker w = new DeviceWorker(delegate { return fake; }, null);
                try
                {
                    DeviceResult rc = w.Post(new ConnectCommand()).Result;
                    check("worker: connect opens the device and fills the core snapshot",
                        rc.Ok && w.Snapshot.Connected && w.Snapshot.Battery == 76 &&
                        w.Snapshot.Charge == Rz2.RzDevice.ChargeOnBattery &&
                        w.Snapshot.ActiveProfile == 2 && w.Snapshot.ProfileIds.Length == 3 &&
                        w.Snapshot.MaxBrightnessOnBattery == 85 && fake.IsOpen);
                    check("worker: connect fills the serial number from 00/82 (S/n in footer)",
                        w.Snapshot.Serial == "PM2511H33700120");

                    List<string> order = new List<string>();
                    var ta = w.Post(new DelegateCommand("first", delegate(DeviceContext cx, DeviceSnapshot s)
                        { lock (order) order.Add("first"); return DeviceResult.Success("first"); }));
                    var tb = w.Post(new DelegateCommand("second", delegate(DeviceContext cx, DeviceSnapshot s)
                        { lock (order) order.Add("second"); return DeviceResult.Success("second"); }));
                    ta.Wait();
                    tb.Wait();
                    bool orderOk;
                    lock (order) orderOk = order.Count == 2 && order[0] == "first" && order[1] == "second";
                    check("worker: commands execute serially in posted order", orderOk);

                    DeviceSnapshot seen = null;
                    w.SnapshotChanged += delegate(DeviceSnapshot s) { seen = s; };
                    DeviceResult rr = w.Post(new RefreshCoreCommand()).Result;
                    check("worker: refresh publishes the new snapshot to subscribers",
                        rr.Ok && seen != null && seen.Connected && seen.Battery == 76);

                    // F2: WriteCommand runs a multi-step operation on the device...
                    DeviceResult wr = w.Post(new WriteCommand("write-op", delegate(Rz2.IRzDevice dev)
                    {
                        dev.SetEffect(RzDevice.LightSlotLive, 0x04, new byte[] { 0x01, 0x00, 0x00, 0x01, 0x77, 0x66, 0x55 });
                        return DeviceResult.Success("done");
                    })).Result;
                    check("worker: WriteCommand runs a multi-step operation on the device",
                        wr.Ok && fake.EffectLive != null && fake.EffectLive.Length == 7 && fake.EffectLive[4] == 0x77);
                    // ...and a throwing one drops the device with a dark snapshot.
                    DeviceResult wf = w.Post(new WriteCommand("write-bad", delegate(Rz2.IRzDevice dev)
                    {
                        throw new InvalidOperationException("boom");
                    })).Result;
                    check("worker: WriteCommand failure drops the device", !wf.Ok && !w.Snapshot.Connected && !fake.IsOpen);

                    DeviceResult rd = w.Post(new DisconnectCommand()).Result;
                    check("worker: disconnect closes the device and darkens the snapshot",
                        rd.Ok && !w.Snapshot.Connected && w.Snapshot.ProfileIds.Length == 0 && !fake.IsOpen);

                    fake.ConnectFailures = 1;
                    DeviceResult rf = w.Post(new ConnectCommand()).Result;
                    check("worker: a failed open reports failure and leaves the snapshot dark",
                        !rf.Ok && !w.Snapshot.Connected && !fake.IsOpen);
                    fake.BatteryValue = 40;
                    DeviceResult r3 = w.Post(new ConnectCommand()).Result;
                    check("worker: a later connect succeeds and refreshes the snapshot",
                        r3.Ok && w.Snapshot.Connected && w.Snapshot.Battery == 40 && fake.IsOpen);
                }
                finally
                {
                    w.Dispose();
                }
            }

            // -----------------------------------------------------------------------------
            // Rz3 1.4 F1b: snapshot change detection + the worker's poll pipeline.
            // -----------------------------------------------------------------------------
            {
                FakeDevice f3 = new FakeDevice();
                f3.BatteryValue = 41;
                DeviceSnapshot a = DeviceSnapshot.RefreshBatteryOnly(f3, null);
                check("snapshot: battery refresh builds a fresh snapshot", a != null && a.Battery == 41 && a.Connected);
                DeviceSnapshot b = DeviceSnapshot.RefreshBatteryOnly(f3, a);
                check("snapshot: unchanged battery refresh returns the same snapshot", ReferenceEquals(a, b));
                f3.BatteryValue = 42;
                DeviceSnapshot c = DeviceSnapshot.RefreshBatteryOnly(f3, b);
                check("snapshot: changed battery refresh returns a new snapshot", !ReferenceEquals(b, c) && c.Battery == 42);
                f3.BatteryValue = -1;
                check("snapshot: failed battery refresh returns null", DeviceSnapshot.RefreshBatteryOnly(f3, c) == null);
                DeviceSnapshot d = DeviceSnapshot.RefreshActiveOnly(f3, null);
                check("snapshot: active-profile refresh returns a new snapshot", d != null && d.ActiveProfile == 1);
                check("snapshot: unchanged active-profile refresh returns the same snapshot",
                    ReferenceEquals(d, DeviceSnapshot.RefreshActiveOnly(f3, d)));
            }
            {
                FakeDevice f4 = new FakeDevice();
                f4.BatteryValue = 55;
                f4.ChargeValue = Rz2.RzDevice.ChargeOnBattery;
                f4.LinkValue = Rz2.RzDevice.LinkWireless;
                DeviceWorker w2 = new DeviceWorker(delegate { return f4; }, null);
                try
                {
                    w2.BatteryPollSeconds = 2;
                    w2.Post(new ConnectCommand()).Wait();
                    // Change the fake AFTER the connect: only the poll can pick these up.
                    f4.BatteryValue = 66;
                    f4.ActiveProfileId = 3;
                    f4.EffectLive = new byte[] { 0x01, 0x00, 0x00, 0x01, 0xAA, 0xBB, 0xCC };
                    f4.BrightnessLive = 71;
                    w2.LightingPollEnabled = true;
                    bool batt = false, act = false, light = false;
                    for (int i = 0; i < 60 && !(batt && act && light); i++)
                    {
                        Thread.Sleep(150);
                        DeviceSnapshot s2 = w2.Snapshot;
                        if (s2.Connected && s2.Battery == 66) batt = true;
                        if (s2.Connected && s2.ActiveProfile == 3) act = true;
                        ZoneLight zl = s2.LiveZone(0x04);
                        if (zl != null && zl.Effect.Length == 7 && zl.Effect[4] == 0xAA && zl.Brightness == 71) light = true;
                    }
                    check("worker poll: battery/active/lighting changes are published without commands", batt && act && light);
                    // Two failed battery polls drop the device; the refused factory keeps it dark.
                    f4.ConnectFailures = 1000;
                    f4.BatteryValue = -1;
                    bool dark = false;
                    for (int i = 0; i < 40 && !dark; i++)
                    {
                        Thread.Sleep(150);
                        if (!w2.Snapshot.Connected) dark = true;
                    }
                    check("worker poll: repeated battery-read failures drop the device", dark && !f4.IsOpen);
                }
                finally
                {
                    w2.Dispose();
                }
            }

            // -----------------------------------------------------------------------------
            // 1.5.0: the shared state folder, and the one-time migration out of an older layout.
            // -----------------------------------------------------------------------------
            {
                string baseDir = Path.Combine(Application.StartupPath, "rz3_paths_test");
                try
                {
                    string legacy = Path.Combine(baseDir, "legacy");
                    string target = Path.Combine(baseDir, "target");
                    Directory.CreateDirectory(legacy);
                    Directory.CreateDirectory(target);
                    File.WriteAllText(Path.Combine(legacy, "rz3_host.json"), "# written by an older version");
                    File.WriteAllText(Path.Combine(legacy, "rz3_power.json"), "DimOnBattery=0");
                    File.WriteAllText(Path.Combine(target, "rz3_power.json"), "DimOnBattery=1");
                    File.WriteAllText(Path.Combine(legacy, "not_our_file.txt"), "ignore me");

                    List<string> sources = new List<string>();
                    sources.Add(legacy);
                    string report = AppPaths.MigrateInto(target, sources);

                    check("migration copies state the shared folder does not have yet",
                        File.Exists(Path.Combine(target, "rz3_host.json")) &&
                        File.ReadAllText(Path.Combine(target, "rz3_host.json")).IndexOf("older version") >= 0);
                    check("migration never overwrites a file that is already there",
                        File.ReadAllText(Path.Combine(target, "rz3_power.json")) == "DimOnBattery=1");
                    check("migration ignores files that are not Rz3 state",
                        !File.Exists(Path.Combine(target, "not_our_file.txt")));
                    check("migration reports what it moved and what it skipped",
                        report.IndexOf("rz3_host.json") >= 0 && report.IndexOf("rz3_power.json") < 0);
                    check("migration is idempotent", AppPaths.MigrateInto(target, sources) == "");
                }
                catch (Exception ex)
                {
                    fail++;
                    sb.AppendLine("FAIL shared-state migration: " + ex.Message);
                }
                finally
                {
                    try { Directory.Delete(baseDir, true); } catch { }
                }

                try
                {
                    string dataFile = Path.GetFullPath(AppPaths.StateFile("rz3_ui.json"));
                    string folder = Path.GetFullPath(AppPaths.Folder).TrimEnd('\\');
                    check("state files resolve inside the shared folder",
                        Directory.Exists(folder) &&
                        string.Equals(Path.GetDirectoryName(dataFile).TrimEnd('\\'), folder,
                            StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    fail++;
                    sb.AppendLine("FAIL state folder resolution: " + ex.Message);
                }

                // --datadir must not be mistaken for a switch, wherever it sits on the command line.
                string[] stripped = Program.WithoutDataDir(new string[] { "--datadir", @"C:\tmp\x", "--logictest" });
                check("--datadir <folder> is stripped from the switch dispatch",
                    stripped.Length == 1 && stripped[0] == "--logictest");
                stripped = Program.WithoutDataDir(new string[] { "--logictest", "--datadir=C:\\tmp\\x" });
                check("--datadir=<folder> is stripped too",
                    stripped.Length == 1 && stripped[0] == "--logictest");
            }

            // -----------------------------------------------------------------------------
            // 1.6.0 B0: the battery-colour decision core. Pure function, no device, no clock -
            // so the whole 0..100 range can be pinned here instead of inside a gated timer.
            // -----------------------------------------------------------------------------
            {
                BattRamp ramp = new BattRamp();
                ramp.Low = BattRamp.Colour(0xC8, 0x00, 0x00);
                ramp.Mid = BattRamp.Colour(0xC8, 0xC8, 0x00);
                ramp.High = BattRamp.Colour(0x14, 0xFF, 0x00);
                ramp.Charging = BattRamp.Colour(0x00, 0x00, 0xFF);
                ramp.Full = BattRamp.Colour(0x00, 0xFF, 0xFF);
                ramp.HighFrom = 70;
                ramp.MidFrom = 50;

                int batt = Rz2.RzDevice.ChargeOnBattery;

                BattDecision d = BatteryColours.Decide(ramp, BattIn(100, batt, BattBand.None));
                check("battery: 100% is the high band at its pure colour",
                    d.Valid && d.Band == BattBand.High && d.Hex() == "14ff00" && !d.Transition);

                BattDecision d90 = BatteryColours.Decide(ramp, BattIn(90, batt, BattBand.None));
                BattDecision d80 = BatteryColours.Decide(ramp, BattIn(80, batt, BattBand.None));
                BattDecision d100 = d;
                check("battery: 90% is a distinct, visible step below the pure high colour",
                    d90.Valid && d90.Band == BattBand.High && d90.Hex() != "14ff00" && !d90.SameTarget(d100));
                BattDecision d78 = BatteryColours.Decide(ramp, BattIn(78, batt, BattBand.None));
                check("battery: inside one step the colour is stable (80% == 78%)",
                    d80.Valid && d78.Valid && d80.SameTarget(d78));

                // The whole point of the rewrite: a few battery percent must move a channel by a
                // visible amount. The old continuous ramp moved 2-4 units per percent.
                int step = Math.Abs(d90.Payload[4] - d80.Payload[4]) + Math.Abs(d90.Payload[5] - d80.Payload[5]);
                check("battery: one step is visible (>= 12 channel units)", step >= 12);

                d = BatteryColours.Decide(ramp, BattIn(70, batt, BattBand.None));
                check("battery: the boundary is continuous - 70% is high band with the mid shade",
                    d.Valid && d.Band == BattBand.High && d.Hex() == "c8c800");

                d = BatteryColours.Decide(ramp, BattIn(69, batt, BattBand.None));
                check("battery: the mid band starts at the mid shade",
                    d.Valid && d.Band == BattBand.Mid && d.Hex() == "c8c800");
                d = BatteryColours.Decide(ramp, BattIn(60, batt, BattBand.None));
                check("battery: the mid band steps between low and mid",
                    d.Valid && d.Band == BattBand.Mid && d.Transition &&
                    d.Payload[5] > 0x00 && d.Payload[5] < 0xC8);

                d = BatteryColours.Decide(ramp, BattIn(50, batt, BattBand.None));
                check("battery: 50% is mid band with the low shade",
                    d.Valid && d.Band == BattBand.Mid && d.Hex() == "c80000");
                d = BatteryColours.Decide(ramp, BattIn(40, batt, BattBand.None));
                check("battery: the low band is flat",
                    d.Valid && d.Band == BattBand.Low && d.Hex() == "c80000" && !d.Transition);

                // Charging and full are decided without a percentage - the one asymmetry of the old
                // code that was right, now stated explicitly.
                d = BatteryColours.Decide(ramp, BattIn(-1, Rz2.RzDevice.ChargeCharging, BattBand.None));
                check("battery: charging is reported even with an unknown percentage",
                    d.Valid && d.Band == BattBand.Charging && d.Hex() == "0000ff");
                d = BatteryColours.Decide(ramp, BattIn(-1, Rz2.RzDevice.ChargeFull, BattBand.None));
                check("battery: full is reported even with an unknown percentage",
                    d.Valid && d.Band == BattBand.Full && d.Hex() == "00ffff");

                d = BatteryColours.Decide(ramp, BattIn(-1, batt, BattBand.None));
                check("battery: an unknown percentage is idle with a reason, not a guess",
                    !d.Valid && d.Reason == BatteryColours.ReasonPercentUnknown &&
                    d.Describe().IndexOf("percent unknown") >= 0);

                BattRamp noZones = ramp.Clone();
                noZones.Zones = 0;
                d = BatteryColours.Decide(noZones, BattIn(90, batt, BattBand.None));
                check("battery: no owned zone is idle with a reason",
                    !d.Valid && d.Reason == BatteryColours.ReasonNoZones);

                // Hysteresis: one point of slack at the boundary, so jitter cannot repaint.
                d = BatteryColours.Decide(ramp, BattIn(69, batt, BattBand.High));
                check("battery: hysteresis keeps the high band one point below its boundary",
                    d.Valid && d.Band == BattBand.High);
                d = BatteryColours.Decide(ramp, BattIn(68, batt, BattBand.High));
                check("battery: hysteresis lets go two points below the boundary",
                    d.Valid && d.Band == BattBand.Mid);
                d = BatteryColours.Decide(ramp, BattIn(69, batt, BattBand.Mid));
                check("battery: hysteresis does not promote the mid band early",
                    d.Valid && d.Band == BattBand.Mid);

                // Discrete mode is the old "no gradient" behaviour, with the boundaries fixed.
                BattRamp steps = ramp.Clone();
                steps.Smooth = false;
                d = BatteryColours.Decide(steps, BattIn(70, batt, BattBand.None));
                check("battery: steps mode jumps at the boundary instead of blending",
                    d.Valid && d.Hex() == "14ff00" && !d.Transition);

                // Write budget: two decisions that want the same LEDs must compare equal, which is
                // what stops the firmware's per-write brightness step-down.
                BattDecision a = BatteryColours.Decide(ramp, BattIn(90, batt, BattBand.None));
                BattDecision b = BatteryColours.Decide(ramp, BattIn(89, batt, BattBand.None));
                check("battery: the same step compares equal (write can be skipped)", a.SameTarget(b));
                BattDecision c = BatteryColours.Decide(ramp, BattIn(60, batt, BattBand.None));
                check("battery: a different step is a different target", !a.SameTarget(c));

                // A ramp with a colour missing must fail loudly, not paint black.
                BattRamp broken = ramp.Clone();
                broken.High = null;
                d = BatteryColours.Decide(broken, BattIn(100, batt, BattBand.None));
                check("battery: a missing colour is reported, never silently applied",
                    !d.Valid && d.Reason.IndexOf("colour missing") >= 0);

                // Two boundaries one point apart must still decide without dividing by zero.
                BattRamp tight = ramp.Clone();
                tight.HighFrom = 72;
                tight.MidFrom = 70;
                d = BatteryColours.Decide(tight, BattIn(70, batt, BattBand.None));
                check("battery: a two-point band still decides cleanly",
                    d.Valid && d.Band == BattBand.Mid && d.Payload != null && d.Payload.Length == 7);

                // A decision must survive a later config edit unchanged.
                BattDecision frozen = BatteryColours.Decide(ramp, BattIn(100, batt, BattBand.None));
                ramp.High = BattRamp.Colour(0x99, 0x99, 0x99);
                check("battery: a decision does not alias the ramp it came from", frozen.Hex() == "14ff00");
            }

            // -----------------------------------------------------------------------------
            // 1.6.0 B1: the single writer. Read before write, write gap, honest reporting.
            // -----------------------------------------------------------------------------
            {
                BattRamp ramp = new BattRamp();
                ramp.Low = BattRamp.Colour(0xC8, 0x00, 0x00);
                ramp.Mid = BattRamp.Colour(0xC8, 0xC8, 0x00);
                ramp.High = BattRamp.Colour(0x14, 0xFF, 0x00);
                ramp.Charging = BattRamp.Colour(0x00, 0x00, 0xFF);
                ramp.Full = BattRamp.Colour(0x00, 0xFF, 0xFF);
                ramp.Zones = 2;                       // logo only, like the user's config

                Dictionary<byte, byte[]> live = new Dictionary<byte, byte[]>();
                live[0x01] = new byte[] { 0x00, 0x01, 0x05, 0x00, 0x28, 0x01, 0x00, 0xFF, 0xFF };
                live[0x04] = new byte[] { 0x00, 0x04, 0x05, 0x00, 0x28, 0x01, 0x00, 0xFF, 0xFF };
                live[0x0A] = new byte[] { 0x00, 0x0A, 0x05, 0x00, 0x28, 0x01, 0x00, 0xFF, 0xFF };
                int writes = 0;
                bool writeOk = true;

                BatterySink sink = new BatterySink();
                sink.ReadEffect = delegate(byte z) { byte[] v; return live.TryGetValue(z, out v) ? v : null; };
                sink.WriteZone = delegate(byte z, byte[] payload, int bright)
                {
                    if (!writeOk) return false;
                    writes++;
                    byte[] rec = new byte[9];
                    rec[0] = 0x00; rec[1] = z; rec[2] = payload[0];
                    rec[3] = payload[1]; rec[4] = payload[2]; rec[5] = payload[3];
                    rec[6] = payload[4]; rec[7] = payload[5]; rec[8] = payload[6];
                    live[z] = rec;
                    return true;
                };

                BatteryDriver drv = new BatteryDriver();
                drv.MinWriteGapSeconds = 0;           // the gap has its own test below
                BattDecision dHigh = BatteryColours.Decide(ramp, BattIn(90, Rz2.RzDevice.ChargeOnBattery, BattBand.None));

                BattApplyReport rep = drv.Apply(sink, dHigh, false);
                check("driver: the first apply writes exactly the owned zone",
                    rep.Applied && rep.ZonesWritten == 1 && writes == 1 && !rep.Failed);
                check("driver: the write lands on the owned zone, not on the others",
                    live[0x04][6] == dHigh.Payload[4] && live[0x04][7] == dHigh.Payload[5] &&
                    live[0x01][6] == 0x00 && live[0x0A][6] == 0x00);

                writes = 0;
                rep = drv.Apply(sink, dHigh, false);
                check("driver: an already-correct LED is skipped, never rewritten",
                    rep.Skipped && writes == 0 && rep.Message.IndexOf("already correct") >= 0);

                // The gap exists to absorb flicker; a manual apply must punch through it. The first
                // apply above stamped the gap, so it is live right now.
                drv.MinWriteGapSeconds = 600;
                BattDecision dCharge = BatteryColours.Decide(ramp, BattIn(-1, Rz2.RzDevice.ChargeCharging, BattBand.None));
                writes = 0;
                rep = drv.Apply(sink, dCharge, false);
                check("driver: the write gap suppresses an automatic write", rep.Budget && writes == 0);
                rep = drv.Apply(sink, dCharge, true);
                check("driver: 'Apply now' punches through the write gap", rep.Applied && writes == 1);
                drv.MinWriteGapSeconds = 0;

                // Brightness is not part of "same colour": the firmware dims an idle zone and that
                // must not be mistaken for a change, or the LED pumps.
                byte[] dimmed = new byte[9];
                Array.Copy(live[0x04], dimmed, 9);
                live[0x04] = dimmed;
                writes = 0;
                rep = drv.Apply(sink, dCharge, false);
                check("driver: a dimmed-but-correct zone is left alone", rep.Skipped && writes == 0);

                // An unreadable device is reported, never assumed correct.
                BatterySink blind = new BatterySink();
                blind.ReadEffect = delegate(byte z) { return null; };
                blind.WriteZone = delegate(byte z, byte[] payload, int bright) { writes++; return true; };
                writes = 0;
                rep = drv.Apply(blind, dCharge, true);
                check("driver: an unreadable device fails loudly and writes nothing",
                    rep.Failed && !rep.Skipped && writes == 0 &&
                    rep.Message.IndexOf("asleep") >= 0);

                // A rejected write is a failure, not a quiet success.
                writeOk = false;
                live[0x04] = new byte[] { 0x00, 0x04, 0x05, 0x00, 0x28, 0x01, 0x00, 0xFF, 0xFF };
                writes = 0;
                rep = drv.Apply(sink, dCharge, true);
                check("driver: a rejected write is reported as a failure",
                    rep.Failed && !rep.Applied && rep.ZonesWritten == 0);
                writeOk = true;

                // Ownership: a decision with no zone writes nothing at all.
                BattRamp noZones = ramp.Clone();
                noZones.Zones = 0;
                BattDecision none = BatteryColours.Decide(noZones, BattIn(90, Rz2.RzDevice.ChargeOnBattery, BattBand.None));
                writes = 0;
                rep = drv.Apply(sink, none, true);
                check("driver: no owned zone means no write", !rep.Applied && writes == 0);

                // 1.7.1: a zone that is DARK (brightness 0, effect record intact) is not "already
                // correct". That was the "LED stays dark after a long sleep" bug: the record
                // matched, the writer skipped forever, and only a profile switch brought the LED
                // back because it changed the record.
                Dictionary<byte, byte[]> dim = new Dictionary<byte, byte[]>();
                dim[0x04] = new byte[] { 0x00, 0x04, 0x01, 0x00, 0x00, 0x01, 0x14, 0xFF, 0x00 };
                int dimBr = 0;
                int dimWrites = 0;
                BatterySink darkSink = new BatterySink();
                darkSink.ReadEffect = delegate(byte z) { byte[] v; return dim.TryGetValue(z, out v) ? v : null; };
                darkSink.ReadBrightness = delegate(byte z) { return z == 0x04 ? dimBr : -1; };
                darkSink.WriteZone = delegate(byte z, byte[] p, int br) { dimWrites++; dimBr = br; return true; };

                BattRamp ramp2 = new BattRamp();
                ramp2.High = BattRamp.Colour(0x14, 0xFF, 0x00);
                ramp2.Mid = BattRamp.Colour(0xC8, 0xC8, 0x00);
                ramp2.Low = BattRamp.Colour(0xC8, 0x00, 0x00);
                ramp2.Zones = 2;
                BattDecision want2 = BatteryColours.Decide(ramp2, BattIn(100, Rz2.RzDevice.ChargeOnBattery, BattBand.None));

                BatteryDriver drv2 = new BatteryDriver();
                drv2.MinWriteGapSeconds = 0;
                BattApplyReport darkRep = drv2.Apply(darkSink, want2, false);
                check("driver: a dark LED with a matching record is rewritten, not skipped",
                    darkRep.Applied && darkRep.DarkRepair && dimWrites == 1);

                // The firmware's own idle dim is NOT fought: 42 is dimmed, not off.
                dimBr = 42;
                dimWrites = 0;
                darkRep = drv2.Apply(darkSink, want2, false);
                check("driver: a dimmed-but-lit LED is left alone", darkRep.Skipped && dimWrites == 0);

                // The floor is deliberately tiny: 3 is still "lit".
                dimBr = BatteryDriver.DarkFloor + 1;
                dimWrites = 0;
                darkRep = drv2.Apply(darkSink, want2, false);
                check("driver: the dark floor is just above zero", darkRep.Skipped && dimWrites == 0);
            }

            // -----------------------------------------------------------------------------
            // Rz3 1.8.0: footer hover-help invariant. Every button and every switch the user
            // can click carries its explanation in Tag (HookHovers wires them into the footer
            // hint bar). A button without a hint is a button the user has to click to discover
            // - exactly the confusion 1.8.0 was asked to remove. This locks that in: a future
            // button added without a hint fails the test.
            // -----------------------------------------------------------------------------
            {
                int buttons = 0, hintedButtons = 0, checks = 0, hintedChecks = 0, combos = 0, hintedCombos = 0;
                List<string> unhinted = new List<string>();
                CollectHints(this, ref buttons, ref hintedButtons, ref checks, ref hintedChecks, ref combos, ref hintedCombos, unhinted);
                check("ui: every button carries a hover hint", buttons > 0 && buttons == hintedButtons);
                check("ui: every switch carries a hover hint", checks > 0 && checks == hintedChecks);
                check("ui: every combo box carries a hover hint", combos > 0 && combos == hintedCombos);
                sb.AppendLine("  buttons=" + hintedButtons + "/" + buttons + " switches=" + hintedChecks + "/" + checks +
                    " combos=" + hintedCombos + "/" + combos +
                    (unhinted.Count > 0 ? "  unhinted: " + string.Join("; ", unhinted.ToArray()) : ""));
            }

            sb.AppendLine();
            sb.AppendLine("pass=" + pass + " fail=" + fail);
            return sb.ToString();
        }

        // Walks the control tree counting buttons/checkboxes/combos and the ones whose Tag
        // carries the hover explanation (the same controls HookHovers wires). Used by LogicTest.
        static void CollectHints(Control root, ref int buttons, ref int hintedButtons, ref int checks, ref int hintedChecks, ref int combos, ref int hintedCombos, List<string> unhinted)
        {
            foreach (Control c in root.Controls)
            {
                string hint = c.Tag as string;
                Button b = c as Button;
                if (b != null)
                {
                    buttons++;
                    if (hint != null && hint.Length > 0) hintedButtons++;
                    else unhinted.Add("Button('" + Trim(b.Text, 24) + "')");
                }
                CheckBox cb = c as CheckBox;
                if (cb != null)
                {
                    checks++;
                    if (hint != null && hint.Length > 0) hintedChecks++;
                    else unhinted.Add("CheckBox('" + Trim(cb.Text, 24) + "')");
                }
                ComboBox cx = c as ComboBox;
                if (cx != null)
                {
                    combos++;
                    if (hint != null && hint.Length > 0) hintedCombos++;
                    else unhinted.Add("ComboBox('" + Trim(cx.Name, 24) + "')");
                }
                if (c.HasChildren) CollectHints(c, ref buttons, ref hintedButtons, ref checks, ref hintedChecks, ref combos, ref hintedCombos, unhinted);
            }
        }

        // 1.4 F1a lab check: exercises DeviceWorker + DeviceProxy against the REAL device. Run
        // with the tray closed (two handles on the mouse mix the replies). Static: it needs no
        // form, so nothing else in this process can touch the device while it runs.
        public static string WorkerProbe()
        {
            StringBuilder sb = new StringBuilder();
            DeviceWorker w = new DeviceWorker(delegate { return RzDevice.Find(); }, null);
            DeviceProxy p = new DeviceProxy(w);
            try
            {
                DeviceResult r = w.Post(new ConnectCommand()).Result;
                sb.AppendLine("connectOk=" + r.Ok + " msg=" + r.Message);
                if (!r.Ok) return sb.ToString();
                sb.AppendLine("connected=" + w.Snapshot.Connected + " path=" + w.Snapshot.DevicePath);
                sb.AppendLine("firmware=" + (p.Firmware() ?? "n/a"));
                int pct;
                int chg = p.ChargeState(out pct);
                sb.AppendLine("battery=" + pct + "% charge=" + RzDevice.ChargeName(chg) + " link=" + RzDevice.LinkName(p.LinkMode));
                sb.AppendLine("activeProfile=" + p.ActiveProfile() + " profileCount=" + w.Snapshot.ProfileIds.Length + " maxProfiles=" + p.MaxProfiles());
                // Diagnostic: which profiles exist (id, name, GUID) and what the bottom profile
                // button is assigned. GUIDs reveal the slots Synapse has allocated name areas for.
                List<byte> ids = new List<byte>();
                byte[] rep = p.Transact(0x05, 0x81, new byte[80], 80);
                if (rep != null && rep[0] == 0x02)
                    for (int i = 9; i < 88; i++) { if (rep[i] == 0) break; ids.Add(rep[i]); }
                sb.AppendLine("profileIds=" + string.Join(",", ids));
                foreach (byte pid in ids)
                {
                    string nm = "";
                    byte[] guid = null;
                    try { nm = p.GetProfileName(pid) ?? ""; } catch { }
                    try { guid = p.GetProfileGuid(pid); } catch { }
                    sb.AppendLine("prof" + pid + "=" + nm.Replace(",", ";") + " guid=" + (guid == null ? "none" : BitConverter.ToString(guid)));
                }
                foreach (byte mode in new byte[] { 0, 1 })
                {
                    List<KeyValuePair<byte, byte[]>> recs = p.ReadMappings(1, mode);
                    byte[] rec = null;
                    if (recs != null)
                        foreach (KeyValuePair<byte, byte[]> kv in recs)
                            if (kv.Key == 0x0E) rec = kv.Value;
                    sb.AppendLine("profileButton mode" + mode + "=" + (rec == null ? "none" : BitConverter.ToString(rec)));
                }
                // Active profile sampled over time (5 samples, 1.5 s apart): catches a flapping
                // profile switch (e.g. a stuck bottom button) without pressing anything.
                string flap = "";
                for (int i = 0; i < 5; i++)
                {
                    if (i > 0) Thread.Sleep(1500);
                    flap += p.ActiveProfile() + " ";
                }
                sb.AppendLine("activeSamples=" + flap.Trim());
                ushort[] dpi = p.GetDpi(1);
                sb.AppendLine("dpi(1)=" + (dpi != null && dpi.Length >= 2 ? dpi[0] + "x" + dpi[1] : "n/a"));
                // F4: the device ops the Device actions use, through the worker. Writing the
                // CURRENT stage back is a no-op on the device.
                int actStage;
                ushort[] stages = p.GetDpiStages(1, out actStage);
                sb.AppendLine("dpiStages=" + (stages == null ? "n/a" : string.Join(",", stages)) + " activeStage=" + actStage);
                if (stages != null && stages.Length > 0 && actStage >= 1 && actStage <= stages.Length)
                    sb.AppendLine("setSameStage=" + p.SetDpiStage(1, actStage));
                byte[] eff = p.GetEffect(RzDevice.LightSlotLive, 0x04);
                sb.AppendLine("liveLogo=" + (eff == null ? "n/a" : BitConverter.ToString(eff)));
                sb.AppendLine("maxBrightnessOnBattery=" + p.MaxBrightnessOnBattery());
                // F1b: the worker's own poll fills the snapshot without any posted command.
                w.LightingPollEnabled = true;
                w.BatteryPollSeconds = 3;
                Thread.Sleep(4500);
                DeviceSnapshot s = w.Snapshot;
                ZoneLight zl = s.LiveZone(0x04);
                sb.AppendLine("poll: connected=" + s.Connected + " battery=" + s.Battery + " active=" + s.ActiveProfile +
                    " logoEffect=" + (zl != null && zl.Effect.Length > 0 ? BitConverter.ToString(zl.Effect) : "n/a") +
                    " logoBrightness=" + (zl != null ? zl.Brightness : -1));
                DeviceResult rd = w.Post(new DisconnectCommand()).Result;
                sb.AppendLine("disconnectOk=" + rd.Ok + " nowConnected=" + w.Snapshot.Connected);
            }
            catch (Exception ex)
            {
                sb.AppendLine("ERROR: " + ex.Message);
            }
            finally
            {
                w.Dispose();
            }
            return sb.ToString();
        }

        static void hsOkLoop(ref bool flag, ushort hz)
        {
            if (RzDevice.HsHzOf(RzDevice.HsIdOf(hz)) != hz) flag = false;
        }


        // Fires one host action exactly like a trigger would (worker thread), with the Rz3 window
        // hidden so the launch happens in the same "no foreground rights" situation as a real
        // background trigger. Reports what the target process did afterwards.
        public string FireSlot(int slot)
        {
            StringBuilder sb = new StringBuilder();
            byte pid = (byte)(_activeProfile > 0 ? _activeProfile : _profile);
            HostAction[] arr = ActionsFor(pid);
            if (arr[slot] == null || arr[slot].IsDisabled) return "slot " + slot + " is empty for profile " + pid;
            HostAction a = arr[slot];
            sb.AppendLine("profile=" + pid + " slot=" + slot + " action=" + a.Describe());
            string target = a.Value;
            int bar = target.IndexOf('|');
            if (bar > 0) target = target.Substring(0, bar);
            int sl = target.LastIndexOf('\\');
            if (sl >= 0) target = target.Substring(sl + 1);
            string procName = target;
            if (procName.ToLowerInvariant().EndsWith(".exe")) procName = procName.Substring(0, procName.Length - 4);

            if (_host != null) _host.Trigger(slot);
            sb.AppendLine("queued trigger for slot " + slot);
            for (int i = 0; i < 6; i++)
            {
                Thread.Sleep(500);
                Process[] ps = Process.GetProcessesByName(procName);
                StringBuilder line = new StringBuilder();
                foreach (Process p in ps)
                {
                    try { p.Refresh(); line.Append(" [" + p.Id + " exited=" + p.HasExited + " title='" + p.MainWindowTitle + "']"); }
                    catch { line.Append(" [?]"); }
                }
                sb.AppendLine("t=" + ((i + 1) * 0.5).ToString("0.0") + "s " + procName + " count=" + ps.Length + line);
            }
            return sb.ToString();
        }
        public string RunTest(string target)
        {
            StringBuilder sb = new StringBuilder();
            string err = "";
            int pid = _host != null ? _host.Launch(target, out err) : -2;
            sb.AppendLine("target=" + target);
            sb.AppendLine("pid=" + pid + " err=" + err);
            Thread.Sleep(1600);
            bool alive = false;
            string title = "";
            try
            {
                Process p = Process.GetProcessById(pid);
                p.Refresh();
                alive = !p.HasExited;
                title = p.MainWindowTitle;
            }
            catch { }
            sb.AppendLine("aliveAfter1.6s=" + alive + " title=" + title);
            sb.AppendLine(alive
                ? "launcher OK: the started process survives its parent"
                : "the process is gone - the surrounding job (or a broken target) killed it");
            return sb.ToString();
        }

        public string RateTest(double seconds)
        {
            StringBuilder sb = new StringBuilder();
            if (_dev == null) return "device not connected";
            sb.AppendLine("pid=0x" + _dev.Pid.ToString("x4"));
            sb.AppendLine("meter=" + (_meter == null ? "null" : _meter.Status));
            sb.AppendLine("hostEngine=" + (_host == null ? "null" : _host.Status));
            foreach (byte pid in FreshIds())
            {
                int hz = 0, hs = 0;
                byte raw = 0;
                try { raw = _dev.GetPollIdRaw(pid); } catch { }
                try { bool h; hz = _dev.GetPollRateEx(pid, out h); } catch { }
                try { hs = _dev.GetPollRate(pid); } catch { }
                sb.AppendLine("profile " + pid + ": id=" + raw + " rate=" + hz + " std=" + hs +
                    " hsSupported=" + (_dev.HighSpeedPollSupported(pid) ? "yes" : "no"));
            }
            int want = 0;
            int.TryParse(_poll.SelectedItem as string, out want);
            Label live;
            Form f = ProgressForm("Rz3 --ratetest", out live);
            double now = MeasureWindow(seconds, "profile " + _profile + " (" + want + " Hz requested)", live);
            f.Close();
            sb.AppendLine("current measured=" + (now < 0 ? "n/a" : Math.Round(now) + "/s"));

            byte orig = 0;
            try { orig = _dev.GetPollIdRaw(_profile); } catch { }
            int[] ids = new int[] { 1, 2, 3, 5, 8, 10 };
            foreach (int id in ids)
            {
                try { _dev.SetPollIdRaw(_profile, (byte)id); } catch { }
                Thread.Sleep(260);
                f = ProgressForm("Rz3 --ratetest", out live);
                double hz = MeasureWindow(1.2, "id " + id, live);
                f.Close();
                int m = (int)Math.Round(hz);
                if (m > 0) _rateCal[id] = m;
                sb.AppendLine("id " + id + " -> " + m + "/s (enum " + RzDevice.StdHzOf((byte)id) + ")");
            }
            try { _dev.SetPollIdRaw(_profile, orig); } catch { }
            SaveRateCal();
            sb.AppendLine("restored id=" + orig);
            return sb.ToString();
        }

        // ---- host trigger end-to-end test (--triggercheck) ----
        // The user reported "top button host action does nothing, side buttons work but only while
        // Rz3 is in front". That breaks down into four links; this test measures all of them:
        //   1. the engine really owns a keyboard hook
        //   2. the firmware accepts a trigger key (F13..F24) for a real input and echoes it back
        //   3. injected keys reach the system input queue at all (GetAsyncKeyState)
        //   4. the hook sees a key pressed by *someone else* (here: our own injection marked as
        //      foreign, exactly like the mouse's own HID keyboard report)
        public string TriggerCheck()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("engine=" + (_host == null ? "null" : _host.Status));
            sb.AppendLine("engine enabled=" + (_host != null && _host.Enabled));
            sb.AppendLine("hooked=" + (_host != null && _host.Hooked));
            sb.AppendLine("rawinput attached=" + (_host != null && _host.Attached));

            // 1) the active profile's action table as the engine sees it
            sb.AppendLine("engine table=" + (_host == null ? "n/a" :
                _host.DescribeTable().Replace(Environment.NewLine, " | ")));

            // 2) firmware echo for a trigger on a throwaway probe slot
            byte probeProfile = 0;
            try
            {
                List<byte> ids = FreshIds();
                if (ids.Count > 0) probeProfile = ids[0];
            }
            catch { }
            if (_dev != null && probeProfile > 0)
            {
                try
                {
                    // write F24 to "tilt left" on the probe profile, read it back, then restore
                    List<KeyValuePair<byte, byte[]>> before = _dev.ReadMappings(probeProfile, 0);
                    byte[] saved = null;
                    foreach (KeyValuePair<byte, byte[]> kv in before) if (kv.Key == 0x34) saved = kv.Value;
                    byte[] rec = new byte[] { 0x34, OutTypes.Keyboard, 0x00, HostTrigger.Usage[11] };
                    bool ok = WriteRaw(probeProfile, 0, rec);
                    Thread.Sleep(120);
                    List<KeyValuePair<byte, byte[]>> after = _dev.ReadMappings(probeProfile, 0);
                    string got = "?";
                    foreach (KeyValuePair<byte, byte[]> kv in after)
                        if (kv.Key == 0x34) got = BitConverter.ToString(kv.Value).Replace("-", " ").ToLowerInvariant().Trim();
                    sb.AppendLine("firmware trigger write p" + probeProfile + "=" + ok + " readback='" + got + "'" +
                        (got == "02 00 73" ? " OK" : " MISMATCH (expected 02 00 73)"));
                    if (saved != null) WriteRaw(probeProfile, 0, new byte[] { 0x34, saved[0], saved.Length > 1 ? saved[1] : (byte)0 });
                    LoadMappings();
                }
                catch (Exception ex) { sb.AppendLine("firmware trigger write failed: " + ex.Message); }
            }
            else sb.AppendLine("firmware trigger write skipped (device/profile unavailable)");

            // 3) does injection reach the system at all?
            try
            {
                int vk = HostTrigger.Vk[0];                    // F13
                short before = GetAsyncKeyState(vk);
                Inject.KeyDown(vk);
                Thread.Sleep(80);
                short st = GetAsyncKeyState(vk);
                Inject.KeyUp(vk);
                Thread.Sleep(60);
                bool down = (st & 0x8000) != 0;
                sb.AppendLine("injection reaches system=" + down +
                    " (async 0x" + st.ToString("x4") + " was 0x" + before.ToString("x4") + ")" +
                    (down ? "" : " - SendInput is discarded in this session"));
            }
            catch (Exception ex) { sb.AppendLine("injection probe failed: " + ex.Message); }

            // 4) does the hook see a foreign F13? The engine filters its own output by
            //    dwExtraInfo, so this asks the hook directly through its counters.
            try
            {
                int seenBefore = _host.HookEvents;
                int trigBefore = _host.HookTriggerEvents;
                InjectForeign(HostTrigger.Vk[1]);              // F14
                Thread.Sleep(300);
                Application.DoEvents();
                sb.AppendLine("hook events " + seenBefore + " -> " + _host.HookEvents +
                    ", trigger events " + trigBefore + " -> " + _host.HookTriggerEvents +
                    " (last event " + (_host.LastHookEvent == DateTime.MinValue ? "never" :
                        _host.LastHookEvent.ToString("HH:mm:ss.fff")) + ")");
            }
            catch (Exception ex) { sb.AppendLine("hook counter probe failed: " + ex.Message); }

            sb.AppendLine("host log tail:");
            try
            {
                string log = AppPaths.StateFile("rz3_host.log");
                if (File.Exists(log))
                {
                    string[] lines = File.ReadAllLines(log);
                    for (int i = Math.Max(0, lines.Length - 8); i < lines.Length; i++) sb.AppendLine("  " + lines[i]);
                }
            }
            catch { }
            return sb.ToString();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vk);

        // Injects with NO Rz3 marker, so the engine's self-filter must let it through - the same
        // thing the firmware does when it reports the trigger key physically.
        static void InjectForeign(int vk)
        {
            Inject.KeyDown(vk);
            Thread.Sleep(40);
            Inject.KeyUp(vk);
        }

        public string HostTest()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("engine=" + (_host == null ? "null" : (_host.Status + " enabled=" + _host.Enabled)));
            sb.AppendLine("meter=" + (_meter == null ? "null" : _meter.Status));
            for (int s = 0; s < HostTrigger.Count; s++)
                sb.AppendLine("slot " + s + " " + HostTrigger.Name(s) + " usage=0x" + HostTrigger.Usage[s].ToString("x2") +
                    " vk=0x" + HostTrigger.Vk[s].ToString("x2"));
            int[] chord;
            sb.AppendLine("chord ctrl+shift+esc=" + (HostEngine.ParseChord("ctrl+shift+esc", out chord) ? chord.Length + " keys" : "fail"));
            sb.AppendLine("chord win+r=" + (HostEngine.ParseChord("win+r", out chord) ? chord.Length + " keys" : "fail"));
            sb.AppendLine("chord tab=" + (HostEngine.ParseChord("tab", out chord) ? chord.Length + " keys" : "fail"));
            sb.AppendLine("chord nonsense=" + (HostEngine.ParseChord("nonsense", out chord) ? "parsed" : "rejected"));

            HostAction a = new HostAction();
            a.Kind = HostKinds.Run;
            a.Value = "cmd.exe|/c exit";
            sb.AppendLine("runAction=" + (_host != null ? _host.Run(0, a, true) : "no engine"));

            // The launcher must produce a process that survives (a plain child of Rz3 dies with
            // the job that started Rz3 - that was a real bug found on 14.11.2026). winver is a
            // classic Win32 app; packaged aliases (charmap/notepad) fail on this machine anyway.
            string lerr;
            int lpid = Launcher.Start("winver.exe", "", out lerr);
            Thread.Sleep(1200);
            bool alive = false;
            try { Process lp = Process.GetProcessById(lpid); alive = !lp.HasExited; } catch { }
            sb.AppendLine("launcher winver pid=" + lpid + " aliveAfter1s=" + alive + " err=" + lerr);
            if (alive) { try { Process.GetProcessById(lpid).Kill(); } catch { } }

            if (_dev != null)
            {
                List<byte> ids = FreshIds();
                int c0 = FreshCount();
                if (ids.Count == 0 || c0 != ids.Count)
                {
                    sb.AppendLine("profile list unavailable (count=" + c0 + ", ids=" + ids.Count +
                        ") - trigger write skipped so profile 1 is not touched");
                }
                else
                {
                    byte tmp = FreeIdIn(ids);
                    if (ids.Contains(tmp))
                    {
                        sb.AppendLine("no free profile id - trigger write skipped");
                    }
                    else if (!_dev.CreateProfile(tmp))
                    {
                        sb.AppendLine("temp profile create failed");
                    }
                    else
                    {
                        int c1 = FreshCount();
                        if (c1 <= c0)
                        {
                            sb.AppendLine("create did not add a profile - nothing written");
                        }
                        else
                        {
                            byte[] rec = new byte[] { 0x04, OutTypes.Keyboard, 0x00, HostTrigger.Usage[0] };
                            bool w = WriteRaw(tmp, 0, rec);
                            string got = "none";
                            List<KeyValuePair<byte, byte[]>> back = _dev.ReadMappings(tmp, 0);
                            if (back != null)
                                foreach (KeyValuePair<byte, byte[]> kv in back)
                                    if (kv.Key == 0x04) got = BitConverter.ToString(kv.Value);
                            sb.AppendLine("triggerWrite profile=" + tmp + " ack=" + w + " readback=" + got);
                            _dev.DeleteProfile(tmp);
                            sb.AppendLine("temp profile deleted=" + tmp);
                        }
                    }
                }
                LoadProfiles();
                sb.AppendLine("profilesLeft=" + _profileIds.Count);
            }

            byte pid2 = _profile;
            HostAction[] arr = ActionsFor(pid2);
            HostAction keep = arr[0] != null ? arr[0].Clone() : null;
            arr[0] = new HostAction();
            arr[0].Kind = HostKinds.Keys;
            arr[0].Value = "ctrl+alt+delete";
            arr[0].Hz = 12;
            arr[0].Delay = 35;
            SaveHostTable();
            _hostTable.Clear();
            LoadHostTable();
            HostAction[] back2 = ActionsFor(pid2);
            sb.AppendLine("storeRoundTrip=" + (back2[0] != null && back2[0].Value == "ctrl+alt+delete" &&
                back2[0].Kind == HostKinds.Keys && back2[0].Delay == 35 ? "ok" : "FAILED"));
            arr = ActionsFor(pid2);
            arr[0] = keep != null ? keep : new HostAction();
            SaveHostTable();
            RebuildHostTable();
            sb.AppendLine("engineTable=" + (_host != null ? _host.DescribeTable().Replace(Environment.NewLine, " | ") : "n/a"));
            return sb.ToString();
        }

        // --watchkeys: live counter of what the keyboard hook actually sees. This is the one
        // question a user can answer for us - "press a bound button and read the numbers" - and it
        // separates a dead hook from a firmware that never emits the trigger.
        public string WatchKeys(int seconds)
        {
            StringBuilder sb = new StringBuilder();
            HostAction[] arr = ActionsFor((byte)(_activeProfile > 0 ? _activeProfile : _profile));
            sb.AppendLine("profile=" + (_activeProfile > 0 ? _activeProfile : _profile));
            for (int s = 0; s < HostTrigger.Count; s++)
                if (arr[s] != null && !arr[s].IsDisabled)
                    sb.AppendLine("  bound: " + HostTrigger.Name(s) + " -> " + arr[s].Describe());
            sb.AppendLine("hook=" + (_host != null ? _host.Status : "null"));
            sb.AppendLine("watching for " + seconds + " s - press the mouse buttons now");
            sb.AppendLine("start keys=" + (_host != null ? _host.HookEvents : 0) +
                " triggers=" + (_host != null ? _host.HookTriggerEvents : 0) +
                " raw=" + (_host != null && _host.Attached ? "on" : "off"));
            int t0 = Environment.TickCount;
            int lastKeys = -1;
            while ((Environment.TickCount - t0) < seconds * 1000)
            {
                Application.DoEvents();
                Thread.Sleep(120);
                int k = _host != null ? _host.HookEvents : 0;
                if (k != lastKeys)
                {
                    lastKeys = k;
                    sb.AppendLine("  +" + ((Environment.TickCount - t0) / 1000) + "s keys=" + k +
                        " triggers=" + (_host != null ? _host.HookTriggerEvents : 0) +
                        ( _host != null && _host.LastHookEvent != DateTime.MinValue
                          ? " last=" + _host.LastHookEvent.ToString("HH:mm:ss.fff") : ""));
                }
            }
            sb.AppendLine("done keys=" + (_host != null ? _host.HookEvents : 0) +
                " triggers=" + (_host != null ? _host.HookTriggerEvents : 0));
            sb.AppendLine((_host != null && _host.HookEvents == 0)
                ? "RESULT: the hook saw no key at all - either nothing was pressed or the hook is not receiving events on this desktop"
                : (_host != null && _host.HookTriggerEvents == 0)
                    ? "RESULT: keys arrive but no trigger key - the firmware is not sending F13..F24 (re-bind the button)"
                    : "RESULT: trigger keys arrive - the engine should be firing the action");
            return sb.ToString();
        }
    }

    // Small dialog that forwards WM_INPUT to the rate meter. Raw input is registered per window,
    // and on this machine the mouse reports only reach the window that owns the focus.
    public class MeasureForm : Form
    {
        public Action<IntPtr> RawSink;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF && RawSink != null && m.LParam != IntPtr.Zero)
            {
                try { RawSink(m.LParam); } catch { }
            }
            base.WndProc(ref m);
        }
    }

    static class Program
    {        [STAThread]
        // One instance only: two Rz3 processes would both answer the same trigger and run every
        // host action twice, and they would fight over the HID handle.
        // --datadir <folder> is read by AppPaths itself; it is stripped here so it can appear
        // anywhere on the command line without confusing the switch dispatch below.
        internal static string[] WithoutDataDir(string[] args)
        {
            List<string> keep = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == AppPaths.OverrideSwitch) { i++; continue; }
                if (a != null && a.StartsWith(AppPaths.OverrideSwitch + "=", StringComparison.OrdinalIgnoreCase)) continue;
                keep.Add(a);
            }
            return keep.ToArray();
        }

        static void Main(string[] args)
        {
            args = WithoutDataDir(args);
            // Lab switches (--probe, --selftest, ...) talk to the device directly and may run next
            // to an open GUI instance; only the GUI and the tray honour the single instance rule.
            bool labMode = args.Length > 0 && args[0].StartsWith("--") && args[0] != "--tray";
            if (labMode) { RunApp(args); return; }

            bool created;
            Mutex mtx = new Mutex(true, "Rz3_SingleInstance_Mutex", out created);
            if (!created)
            {
                try
                {
                    using (EventWaitHandle ev = EventWaitHandle.OpenExisting("Rz3_ShowWindow_Event")) ev.Set();
                }
                catch { }
                return;
            }
            try { RunApp(args); }
            finally { try { mtx.ReleaseMutex(); } catch { } try { mtx.Close(); } catch { } }
        }

        static void RunApp(string[] args)
        {
            if (args.Length > 0 && args[0] == "--uiprobe")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_uiprobe.txt", f.UiProbe(args.Length > 1 ? args[1] : ""));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--droptest")
            {
                // Simulates a pulled cable: stale handle, then a fully lost device.
                StringBuilder s2 = new StringBuilder();
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(800);
                Application.DoEvents();
                s2.AppendLine("connected=" + f.DropTest1());
                s2.AppendLine("writeAfterHandleLoss=" + f.DropTest2());
                s2.AppendLine("reattachAfterLoss=" + f.DropTest3());
                System.IO.File.WriteAllText("rz3_droptest.txt", s2.ToString());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--selftest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(900);
                Application.DoEvents();
                string dump = f.SelfTest();
                dump += "---- write test ----" + Environment.NewLine + f.SelfTestWrite();
                System.IO.File.WriteAllText("rz3_selftest.txt", dump);
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--nametest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_nametest.txt", f.NameTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--dpitest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_dpitest.txt", f.DpiTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--clutchtest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_clutchtest.txt", f.ClutchTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--rgbtest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_rgbtest.txt", f.RgbTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--battdiag")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1400);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_battdiag.txt", f.BatteryDiag());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--battcolortest2")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_battcolortest2.txt", f.BatteryColourTest2());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--battcolortest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_battcolortest.txt", f.BatteryColourTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--switchtest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_switchtest.txt", f.SwitchTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--icontest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1000);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_icontest.txt", f.IconTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--uicheck")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_uicheck.txt", f.UiCheck());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--battdump")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_battdump.txt", f.BattDump());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--traytest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1000);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_traytest.txt", f.TrayTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--triggercheck")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1400);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_triggercheck.txt", f.TriggerCheck());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--watchkeys")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                int secs = args.Length > 1 ? int.Parse(args[1]) : 15;
                System.IO.File.WriteAllText("rz3_watchkeys.txt", f.WatchKeys(secs));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--startuptest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_startuptest.txt", f.StartupTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--hidetotraytest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_hidetotray.txt", f.HideToTrayTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--trayhooktest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                int secs = args.Length > 1 ? int.Parse(args[1]) : 12;
                System.IO.File.WriteAllText("rz3_trayhook.txt", f.TrayHookTest(secs));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--linktest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1600);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_linktest.txt", f.LinkTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--powertest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1600);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_powertest.txt", f.PowerTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--linkmodetest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1600);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_linkmode.txt", f.LinkModeTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--rangetest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1600);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_rangetest.txt", f.RangeTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--wincmd")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(900);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_wincmd.txt", f.WinCommandOne(args.Length > 1 ? args[1] : ""));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--wincmds")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_wincmds.txt",
                    f.WinCommandsTest(args.Length > 1 ? args[1] : ""));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--tabtest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1600);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_tabtest.txt", f.TabLinkTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--workertest")
            {
                System.IO.File.WriteAllText("rz3_workertest.txt", MainForm.WorkerProbe());
                return;
            }
            if (args.Length > 0 && args[0] == "--logictest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_logictest.txt", f.LogicTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--tray")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                MainForm f = new MainForm();
                f.Shown += delegate { f.EnterTray(); };
                Application.Run(f);
                return;
            }
            if (args.Length > 0 && args[0] == "--fire")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1500);
                Application.DoEvents();
                // Hide the window so this process does not own the foreground while the action
                // starts - the same situation as a trigger pressed while another app is focused.
                try { f.WindowState = FormWindowState.Minimized; f.Hide(); } catch { }
                if (args.Length > 2 && args[2] == "show") { try { f.Show(); f.WindowState = FormWindowState.Normal; } catch { } }
                Application.DoEvents();
                Thread.Sleep(300);
                int slot = 0;
                if (args.Length > 1) int.TryParse(args[1], out slot);
                System.IO.File.WriteAllText("rz3_fire.txt", f.FireSlot(slot));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--runtest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_runtest.txt", f.RunTest(args.Length > 1 ? args[1] : "notepad.exe"));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--ratetest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                double secs = args.Length > 1 ? double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 3.0;
                System.IO.File.WriteAllText("rz3_ratetest.txt", f.RateTest(secs));
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--hosttest")
            {
                Application.EnableVisualStyles();
                MainForm f = new MainForm();
                f.Show();
                Application.DoEvents();
                Thread.Sleep(1200);
                Application.DoEvents();
                System.IO.File.WriteAllText("rz3_hosttest.txt", f.HostTest());
                f.Close();
                return;
            }
            if (args.Length > 0 && args[0] == "--probe")
            {
                StringBuilder sb = new StringBuilder();
                Rz2.RzDevice d = Rz2.RzDevice.Find();
                if (d == null) sb.AppendLine("device: none");
                else
                {
                    bool ok = d.Open();
                    sb.AppendLine("device: " + d.Path + " open=" + ok);
                    if (ok)
                    {
                        try { sb.AppendLine("firmware: " + d.Firmware()); } catch (Exception e) { sb.AppendLine("fw err " + e.Message); }
                        try { sb.AppendLine("battery: " + d.Battery()); } catch { }
                        try { sb.AppendLine("profiles: " + d.ProfileCount() + " active=" + d.ActiveProfile()); } catch { }
                        try
                        {
                            byte[] r = d.Transact(0x05, 0x81, new byte[80], 80);
                            sb.AppendLine("list: " + (r == null ? "null" : ("st=" + r[0] + " " + r[8] + "," + r[9] + "," + r[10] + "," + r[11] + ", max=" + d.MaxProfiles())));
                        }
                        catch (Exception e2) { sb.AppendLine("list err " + e2.Message); }
                        try { ushort[] v = d.GetDpi(1); sb.AppendLine("dpi: " + v[0] + "x" + v[1]); } catch { }
                        try { sb.AppendLine("poll: " + d.GetPollRate(1)); } catch { }
                        d.Close();
                    }
                }
                System.IO.File.WriteAllText("rz3_probe.txt", sb.ToString());
                return;
            }
            // --delprofile <id>: deletes one profile id straight from the device (with retries, so
            // a sleeping mouse cannot refuse the cleanup). Lab-only; reports the resulting list.
            if (args.Length >= 2 && args[0] == "--delprofile")
            {
                byte pid;
                if (!byte.TryParse(args[1], out pid)) { System.IO.File.WriteAllText("rz3_delprofile.txt", "bad id: " + args[1]); return; }
                StringBuilder sb = new StringBuilder();
                Rz2.RzDevice d = Rz2.RzDevice.Find();
                if (d == null) sb.AppendLine("device: none");
                else
                {
                    bool ok = d.Open();
                    sb.AppendLine("open=" + ok);
                    if (ok)
                    {
                        string before = "";
                        try
                        {
                            byte[] r0 = d.Transact(0x05, 0x81, new byte[80], 80);
                            List<byte> l0 = new List<byte>();
                            if (r0 != null && r0[0] == 0x02) for (int i = 9; i < 88; i++) { if (r0[i] == 0) break; l0.Add(r0[i]); }
                            before = string.Join(",", l0);
                        }
                        catch { }
                        sb.AppendLine("before=" + before);
                        bool del = false;
                        for (int a = 0; a < 6 && !del; a++)
                        {
                            try { del = d.DeleteProfile(pid); } catch { }
                            if (!del) Thread.Sleep(400);
                        }
                        sb.AppendLine("deleted=" + del);
                        string after = "";
                        try
                        {
                            byte[] r1 = d.Transact(0x05, 0x81, new byte[80], 80);
                            List<byte> l1 = new List<byte>();
                            if (r1 != null && r1[0] == 0x02) for (int i = 9; i < 88; i++) { if (r1[i] == 0) break; l1.Add(r1[i]); }
                            after = string.Join(",", l1);
                        }
                        catch { }
                        sb.AppendLine("after=" + after);
                        d.Close();
                    }
                }
                System.IO.File.WriteAllText("rz3_delprofile.txt", sb.ToString());
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                // A UI-thread exception used to surface as a bare message with no record of what
                // happened. It is now appended to rz3_crash.log with the version and the full
                // stack, so a bug report from another machine carries the evidence with it.
                string log = CrashLog(e.Exception, "UI thread");
                MessageBox.Show("Unexpected error (the app keeps running):\n\n" + e.Exception.Message +
                    (log.Length > 0 ? "\n\nDetails were written to:\n" + log : ""));
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                string log = CrashLog(ex, "unhandled" + (e.IsTerminating ? ", fatal" : ""));
                MessageBox.Show("Fatal: " + (ex != null ? ex.Message : Convert.ToString(e.ExceptionObject)) +
                    (log.Length > 0 ? "\n\nDetails were written to:\n" + log : ""));
            };
            Application.Run(new MainForm());
        }

        // Writes one crash record next to the program and returns its path ("" if the disk said
        // no). Deliberately simple: this runs while the process is already in trouble, so it
        // never allocates a form, never touches the device and never throws.
        internal static string CrashLog(Exception ex, string where)
        {
            try
            {
                string path = AppPaths.StateFile("rz3_crash.log");
                try
                {
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 262144) File.Delete(path);
                }
                catch { }
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " +
                    VersionInfo.Short + " (" + where + ")");
                sb.AppendLine("exe: " + Application.ExecutablePath);
                sb.AppendLine("os:  " + Environment.OSVersion + " / .NET " + Environment.Version);
                if (ex != null)
                {
                    sb.AppendLine(ex.GetType().FullName + ": " + ex.Message);
                    sb.AppendLine(ex.StackTrace);
                    Exception inner = ex.InnerException;
                    for (int depth = 0; inner != null && depth < 4; depth++)
                    {
                        sb.AppendLine("  caused by " + inner.GetType().FullName + ": " + inner.Message);
                        sb.AppendLine(inner.StackTrace);
                        inner = inner.InnerException;
                    }
                }
                sb.AppendLine();
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                return path;
            }
            catch { return ""; }
        }
    }
}


