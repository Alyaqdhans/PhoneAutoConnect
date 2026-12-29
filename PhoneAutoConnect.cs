// PhoneAutoConnect: plays your phone's audio through this PC over Bluetooth (A2DP) and
// reconnects it automatically. Works with any phone paired with this PC, several at once.
// A single exe: icons are embedded, settings are kept in HKCU\Software\PhoneAutoConnect.
//
//  - Every paired phone can connect from the phone (this PC accepts its audio).
//  - Auto-connect (per phone, on by default) connects it:
//      * when the phone turns Bluetooth on (for phones that announce themselves, e.g. Samsung),
//      * when this app starts and when the PC wakes from sleep,
//      * optionally, when it comes back in range ("Reconnect when in range", checks every 15 s).
//  - Disconnecting (from the phone or from the menu) is respected until the phone turns
//    Bluetooth off and on, connects from its side, or you connect it from the menu.
//  - Tray icon: green = a phone is connected, gray = none. The menu follows the Windows theme.
//
// Build: build.cmd (uses the C# compiler included with Windows; no SDK needed).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Media.Audio;
using Windows.Media.Devices;

[assembly: AssemblyTitle("PhoneAutoConnect")]
[assembly: AssemblyDescription("Plays your phone's audio through this PC over Bluetooth and reconnects it automatically")]
[assembly: AssemblyProduct("PhoneAutoConnect")]
[assembly: AssemblyCompany("Alyaqdhans")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Alyaqdhans. MIT License. https://github.com/Alyaqdhans/PhoneAutoConnect")]
[assembly: AssemblyVersion("2.1.3.0")]
[assembly: AssemblyFileVersion("2.1.3.0")]

// A paired phone: a Bluetooth audio source this PC can receive from.
class Phone
{
    public string Id;                  // Windows id of the phone's audio endpoint
    public string Name;
    public string Key;                 // Bluetooth address in hex; used in settings
    public ulong Address;
    public AudioPlaybackConnection Conn;
    public int Busy;                   // 1 while an action runs for this phone
    public volatile bool IsOpen;
    public volatile bool Connecting;
    public volatile bool Held;         // disconnected on purpose: no auto-connect for now
    public bool OpenedByApp;           // the current connection was started by this app
    public int QuickRetries;
    public DateTime OpenedAt = DateTime.MinValue;
    public DateTime ClosedAt = DateTime.MinValue;
    public DateTime LostAt = DateTime.MinValue;    // closed by Windows or the phone, not by this app
    public DateTime LastReopen = DateTime.MinValue;
    public DateTime LastAttempt = DateTime.MinValue;
    public DateTime LastAdvert = DateTime.MinValue;
}

static class App
{
    const string AppName = "PhoneAutoConnect";
    const string SettingsKey = @"Software\PhoneAutoConnect";
    const int CheckSeconds = 15;

    static readonly List<Phone> phones = new List<Phone>();
    static readonly object phonesLock = new object();
    static readonly object settingsLock = new object();
    static readonly HashSet<string> autoOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static volatile bool reconnectInRange;
    static int startWithWindows = -1;     // -1 = never chosen (no startup entry), 0 = disabled, 1 = enabled
    static BluetoothLEAdvertisementWatcher watcher;

    static NotifyIcon tray;
    static ContextMenu menu;
    static Control ui;
    static Icon iconOn, iconOff;

    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        var mutex = new Mutex(true, @"Local\" + AppName, out first);
        if (!first)
        {
            // Already running: let the running copy tell the user where it is.
            try { EventWaitHandle.OpenExisting(@"Local\" + AppName + ".Show").Set(); } catch { }
            return;
        }

        bool firstRun = LoadSettings();
        SyncStartupEntry(false);          // puts back the startup entry that Exit removed, with the exe's current path

        Application.EnableVisualStyles();
        ApplyMenuTheme();
        SetupTray();

        SystemEvents.UserPreferenceChanged += (s, e) => ApplyMenuTheme();
        SystemEvents.PowerModeChanged += (s, e) =>
        {
            if (e.Mode != PowerModes.Resume) return;
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(5000); ConnectAuto(false); });
        };
        try
        {
            MediaDevice.DefaultAudioRenderDeviceChanged += (s, e) =>
            {
                if (e.Role == AudioDeviceRole.Default) OnOutputChanged();
            };
        }
        catch { }

        var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + AppName + ".Show");
        StartThread(() => { while (true) { show.WaitOne(); Notify("Already running. Right-click this icon for options."); } });
        StartThread(Worker);

        if (firstRun)
            Notify("Running in the notification area. Right-click the icon to choose phones and to start it with Windows.");
        if (Array.IndexOf(args, "--show-menu") >= 0) ShowMenuSoon();

        Application.Run();

        tray.Visible = false;
        foreach (var p in Snapshot()) Drop(p);
        try { if (watcher != null) watcher.Stop(); } catch { }
        GC.KeepAlive(mutex);
    }

    static void StartThread(ThreadStart body)
    {
        var t = new Thread(body);
        t.IsBackground = true;
        t.Start();
    }

    static void Worker()
    {
        RefreshPhones();
        ConnectAuto(false);
        DateTime lastRefresh = DateTime.Now, lastCheck = DateTime.Now;
        while (true)
        {
            try
            {
                EnsureWatcher();          // (re)starts listening, e.g. after sleep or Bluetooth off/on
                Thread.Sleep(5000);
                if ((DateTime.Now - lastRefresh).TotalSeconds >= 30)
                {
                    RefreshPhones();      // picks up newly paired / removed phones
                    lastRefresh = DateTime.Now;
                }
                if (reconnectInRange && (DateTime.Now - lastCheck).TotalSeconds >= CheckSeconds)
                {
                    ConnectAuto(false);
                    lastCheck = DateTime.Now;
                }
            }
            catch { }
        }
    }

    // ---------- phones ----------

    static readonly Regex AddressRx = new Regex(@"([0-9A-F]{12})_C[0-9A-F]+", RegexOptions.IgnoreCase);

    static Phone[] Snapshot()
    {
        lock (phonesLock) return phones.ToArray();
    }

    static void RefreshPhones()
    {
        DeviceInformationCollection found;
        try { found = Wait(DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector())); }
        catch { return; }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in found)
        {
            ids.Add(d.Id);
            Phone p;
            lock (phonesLock) p = phones.Find(x => string.Equals(x.Id, d.Id, StringComparison.OrdinalIgnoreCase));
            if (p == null)
            {
                p = new Phone { Id = d.Id, Name = d.Name };
                var m = AddressRx.Match(d.Id);
                if (m.Success) { p.Key = m.Groups[1].Value.ToUpperInvariant(); p.Address = Convert.ToUInt64(p.Key, 16); }
                else p.Key = d.Id;
                lock (phonesLock) phones.Add(p);
            }
            else p.Name = d.Name;

            var ph = p;
            if (ph.Conn == null) Run(ph, () => Allow(ph));
        }

        List<Phone> gone;
        lock (phonesLock)
        {
            gone = phones.FindAll(x => !ids.Contains(x.Id));
            phones.RemoveAll(x => !ids.Contains(x.Id));
        }
        foreach (var p in gone) Drop(p);
    }

    // Tells Windows to accept audio from the phone. Lasts while this app keeps the object.
    static bool Allow(Phone p)
    {
        var c = AudioPlaybackConnection.TryCreateFromId(p.Id);
        if (c == null) return false;
        c.StateChanged += (s, e) => OnStateChanged(p, s);
        Wait(c.StartAsync());
        p.Conn = c;
        return true;
    }

    static void Drop(Phone p)
    {
        var c = p.Conn;
        p.Conn = null;
        p.IsOpen = false;
        if (c != null) { try { c.Dispose(); } catch { } }
    }

    // Runs one action at a time per phone.
    static void Run(Phone p, Action action)
    {
        if (Interlocked.Exchange(ref p.Busy, 1) == 1) return;
        try { action(); }
        catch { Drop(p); }
        finally { Interlocked.Exchange(ref p.Busy, 0); }
    }

    static void Connect(Phone p, bool force)
    {
        Run(p, () =>
        {
            if (p.IsOpen) return;
            if (!force && (DateTime.Now - p.LastAttempt).TotalSeconds < 10) return;
            p.LastAttempt = DateTime.Now;
            if (p.Conn == null && !Allow(p)) return;

            p.Connecting = true;
            try
            {
                var r = Wait(p.Conn.OpenAsync());
                if (r.Status == AudioPlaybackConnectionOpenResultStatus.Success)
                {
                    p.Held = false;
                    p.OpenedByApp = true;
                    if (!p.IsOpen) { p.IsOpen = true; p.OpenedAt = DateTime.Now; }
                    return;
                }
                if (r.Status != AudioPlaybackConnectionOpenResultStatus.RequestTimedOut) { Drop(p); Allow(p); }
            }
            finally { p.Connecting = false; }
        });
    }

    static void Disconnect(Phone p)
    {
        ThreadPool.QueueUserWorkItem(_ => Run(p, () =>
        {
            p.Held = true;
            p.ClosedAt = DateTime.Now;
            Drop(p);
            Allow(p);                     // the phone can still connect from its side
        }));
    }

    static void ConnectAuto(bool userAction)
    {
        foreach (var p in Snapshot())
        {
            if (p.IsOpen || !IsAuto(p) || (p.Held && !userAction)) continue;
            if (userAction) p.Held = false;
            var ph = p;
            ThreadPool.QueueUserWorkItem(_ => Connect(ph, true));
        }
    }

    static void OnStateChanged(Phone p, AudioPlaybackConnection c)
    {
        if (!ReferenceEquals(c, p.Conn)) return;       // an old, dropped connection
        bool open;
        try { open = c.State == AudioPlaybackConnectionState.Opened; } catch { return; }
        if (open == p.IsOpen) return;
        p.IsOpen = open;
        if (open)
        {
            p.OpenedAt = DateTime.Now;
            p.OpenedByApp = p.Connecting;
            p.Held = false;
        }
        else OnClosed(p);
    }

    // Right after its Bluetooth turns on, a phone may drop a connection this app just made
    // (seen within ~3 s). Retry in that case only; any other disconnect is left alone.
    static void OnClosed(Phone p)
    {
        var now = DateTime.Now;
        p.ClosedAt = now;
        p.LostAt = now;
        if ((now - lastOutputChange).TotalSeconds < 5) { ReconnectAfterOutputChange(p); return; }
        bool droppedNewConnection = p.OpenedByApp && !p.Held && (now - p.OpenedAt).TotalSeconds <= 6;
        if (!droppedNewConnection || ++p.QuickRetries > 2) { p.QuickRetries = 0; return; }
        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(3000); Connect(p, true); });
    }

    // When the default output changes, Windows sometimes closes a phone's audio connection instead of
    // moving it (seen when wired headphones were plugged in; unplugging them moved the audio). A phone
    // whose connection closes within 5 s of an output change, in either order, gets a new connection,
    // the same as Disconnect + Connect in the menu. Connections that stay open are left alone.
    static DateTime lastOutputChange = DateTime.MinValue;

    static void OnOutputChanged()
    {
        var now = DateTime.Now;
        lastOutputChange = now;
        foreach (var p in Snapshot())
            if (!p.IsOpen && (now - p.LostAt).TotalSeconds < 5) ReconnectAfterOutputChange(p);
    }

    static void ReconnectAfterOutputChange(Phone p)
    {
        var now = DateTime.Now;
        if ((now - p.LastReopen).TotalSeconds < 5) return;
        p.LastReopen = now;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(1500);                      // let Windows finish switching outputs
            if (p.IsOpen || !LinkUp(p)) return;      // back already, or the phone left / was disconnected on the phone
            Run(p, () => Drop(p));
            Connect(p, true);
        });
    }

    // Whether the phone's Bluetooth link is up. The calls (hands-free) link keeps it up when only the
    // audio was closed; a disconnect on the phone or Bluetooth turned off takes it down.
    static bool LinkUp(Phone p)
    {
        if (p.Address == 0) return true;
        try
        {
            using (var d = Wait(BluetoothDevice.FromBluetoothAddressAsync(p.Address)))
                return d != null && d.ConnectionStatus == BluetoothConnectionStatus.Connected;
        }
        catch { return true; }
    }

    // ---------- listening for phones turning Bluetooth on ----------

    static void EnsureWatcher()
    {
        var w = watcher;
        if (w != null && w.Status == BluetoothLEAdvertisementWatcherStatus.Started) return;
        try
        {
            if (w != null) { try { w.Stop(); } catch { } }
            w = new BluetoothLEAdvertisementWatcher();
            w.ScanningMode = BluetoothLEScanningMode.Passive;
            w.Received += (s, e) =>
            {
                ulong a = e.BluetoothAddress;
                foreach (var p in Snapshot())
                    if (p.Address == a) OnAdvert(p);
            };
            w.Start();
            watcher = w;
        }
        catch { }
    }

    // Some phones (e.g. Samsung) broadcast for ~12 s when their Bluetooth turns on, and also
    // right after they are disconnected from the phone. Only the first means "connect".
    static void OnAdvert(Phone p)
    {
        var now = DateTime.Now;
        bool burstStart = (now - p.LastAdvert).TotalSeconds > 5;
        p.LastAdvert = now;
        if (p.IsOpen || !IsAuto(p)) return;
        if (burstStart)
        {
            if ((now - p.ClosedAt).TotalSeconds < 3) { p.Held = true; return; }   // disconnected from the phone
            p.Held = false;
        }
        if (p.Held || p.Connecting || (now - p.LastAttempt).TotalSeconds < 10) return;
        ThreadPool.QueueUserWorkItem(_ => Connect(p, false));
    }

    // ---------- tray ----------

    static void SetupTray()
    {
        ui = new Control();
        IntPtr unused = ui.Handle;           // creates the window used to run code on this thread
        iconOn = LoadIcon("PhoneAutoConnect.ico");
        iconOff = LoadIcon("PhoneAutoConnect-off.ico");

        menu = new ContextMenu();
        menu.Popup += (s, e) => BuildMenu();
        tray = new NotifyIcon();
        tray.Icon = iconOff;
        tray.Text = AppName;
        tray.ContextMenu = menu;
        tray.Visible = true;
        tray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) ConnectAuto(true); };

        string shown = null;
        var timer = new System.Windows.Forms.Timer();
        timer.Interval = 1000;
        timer.Tick += (s, e) =>
        {
            var names = new List<string>();
            foreach (var p in Snapshot()) if (p.IsOpen) names.Add(p.Name);
            string text = AppName + "\n" + (names.Count == 0 ? "No phone connected" : string.Join(", ", names) + " connected");
            if (text.Length > 63) text = text.Substring(0, 60) + "...";
            string key = (names.Count > 0 ? "1" : "0") + text;
            if (key == shown) return;
            shown = key;
            tray.Icon = names.Count > 0 ? iconOn : iconOff;
            tray.Text = text;
        };
        timer.Start();
    }

    static void BuildMenu()
    {
        menu.MenuItems.Clear();
        var list = Snapshot();
        Array.Sort(list, (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        if (list.Length == 0)
            menu.MenuItems.Add(new MenuItem("No paired phones") { Enabled = false });

        foreach (var p in list)
        {
            var ph = p;
            var item = new MenuItem(ph.Name.Replace("&", "&&") + (ph.Connecting ? " (connecting)" : ""));
            item.Checked = ph.IsOpen;     // check mark = connected

            var action = ph.IsOpen
                ? new MenuItem("Disconnect", (s, e) => Disconnect(ph))
                : new MenuItem("Connect", (s, e) =>
                  {
                      ph.Held = false;
                      ThreadPool.QueueUserWorkItem(_ => Connect(ph, true));
                  });
            action.Enabled = !ph.Connecting;
            item.MenuItems.Add(action);
            item.MenuItems.Add(new MenuItem("Auto-connect", (s, e) => ToggleAuto(ph)) { Checked = IsAuto(ph) });
            menu.MenuItems.Add(item);
        }

        menu.MenuItems.Add("-");
        menu.MenuItems.Add(new MenuItem("Reconnect when in range", (s, e) =>
        {
            reconnectInRange = !reconnectInRange;
            SaveSettings();
        }) { Checked = reconnectInRange });
        menu.MenuItems.Add(new MenuItem("Start with Windows", (s, e) => SetStartWithWindows(!StartsWithWindows())) { Checked = StartsWithWindows() });
        menu.MenuItems.Add("-");
        menu.MenuItems.Add(new MenuItem("Bluetooth settings", (s, e) => Open("ms-settings:bluetooth")));
        menu.MenuItems.Add("-");
        menu.MenuItems.Add(new MenuItem("Exit", (s, e) =>
        {
            SyncStartupEntry(true);        // only here, not on sign-out or shutdown
            Application.Exit();
        }));
    }

    static void ToggleAuto(Phone p)
    {
        bool on;
        lock (settingsLock)
        {
            on = autoOff.Contains(p.Key);
            if (on) autoOff.Remove(p.Key); else autoOff.Add(p.Key);
        }
        SaveSettings();
        if (on)
        {
            p.Held = false;
            ThreadPool.QueueUserWorkItem(_ => Connect(p, true));
        }
    }

    static void Notify(string text)
    {
        if (ui == null) return;
        ui.BeginInvoke((MethodInvoker)delegate { tray.ShowBalloonTip(5000, AppName, text, ToolTipIcon.None); });
    }

    static void Open(string target)
    {
        try { Process.Start(target); } catch { }
    }

    // For checking the menu's look: opens it a moment after start.
    static void ShowMenuSoon()
    {
        var t = new System.Windows.Forms.Timer();
        t.Interval = 1500;
        t.Tick += (s, e) =>
        {
            t.Stop();
            var m = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
            if (m != null) m.Invoke(tray, null);
        };
        t.Start();
    }

    static Icon LoadIcon(string name)
    {
        using (var s = typeof(App).Assembly.GetManifestResourceStream(name))
            return s != null ? new Icon(s, SystemInformation.SmallIconSize) : SystemIcons.Application;
    }

    // Native menus follow light/dark mode only when the app opts in (Windows 10 1903+).
    [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();

    static void ApplyMenuTheme()
    {
        if (Environment.OSVersion.Version.Build < 18362) return;
        bool light = true;
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
        {
            object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
            if (v is int) light = (int)v != 0;
        }
        try { SetPreferredAppMode(light ? 3 : 2); FlushMenuThemes(); } catch { }   // 2 = dark, 3 = light
    }

    // ---------- start with Windows ----------
    // While the app runs, its Run entry exists (with the exe's current path) and is enabled or disabled the
    // way Task Manager's Startup tab does it, with a StartupApproved mark, so it shows there as Enabled or
    // Disabled. Only Exit removes the entry; the choice stays in the settings and the next start puts the
    // entry back, so moving or deleting the exe leaves nothing stale. The entry is first created when the
    // user ticks the option, so a first run touches no startup keys.

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    static string RunValue()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k == null ? null : k.GetValue(AppName) as string;
    }

    // No mark means enabled; Task Manager marks a disabled entry with an odd first byte.
    static bool MarkedDisabled()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
        {
            var b = k == null ? null : k.GetValue(AppName) as byte[];
            return b != null && b.Length > 0 && (b[0] & 1) == 1;
        }
    }

    static bool StartsWithWindows()
    {
        return RunValue() != null && !MarkedDisabled();     // read live, so Task Manager changes show
    }

    // Menu: enables or disables the entry; it stays listed in Task Manager.
    static void SetStartWithWindows(bool on)
    {
        startWithWindows = on ? 1 : 0;
        SaveSettings();
        WriteEntry(true, on);
    }

    // At start (exiting = false) and on Exit (exiting = true).
    static void SyncStartupEntry(bool exiting)
    {
        if (RunValue() != null) startWithWindows = MarkedDisabled() ? 0 : 1;   // the entry, if any, is current
        SaveSettings();
        if (startWithWindows >= 0) WriteEntry(!exiting, startWithWindows == 1);
    }

    // Writes only what differs, so an unchanged entry is never opened for writing.
    static void WriteEntry(bool exists, bool enabled)
    {
        try
        {
            string want = exists ? "\"" + Application.ExecutablePath + "\"" : null;
            if (!string.Equals(want, RunValue(), StringComparison.OrdinalIgnoreCase))
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (exists) k.SetValue(AppName, want);
                    else k.DeleteValue(AppName, false);
                }

            bool hasMark;
            using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                hasMark = k != null && k.GetValue(AppName) != null;
            bool disabled = MarkedDisabled();
            bool change = exists ? enabled == disabled : hasMark;
            if (!change) return;

            using (var k = Registry.CurrentUser.CreateSubKey(ApprovedKey))
            {
                if (exists && !enabled)
                {
                    var b = new byte[12];                       // 03 00 00 00 + when, as Task Manager writes it
                    b[0] = 3;
                    BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);
                    k.SetValue(AppName, b, RegistryValueKind.Binary);
                }
                else k.DeleteValue(AppName, false);
            }
        }
        catch { }
    }

    // ---------- settings (registry) ----------

    static bool IsAuto(Phone p)
    {
        lock (settingsLock) return !autoOff.Contains(p.Key);
    }

    // Returns true on the first run (no settings yet).
    static bool LoadSettings()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey))
        {
            object sw = k == null ? null : k.GetValue("StartWithWindows");
            startWithWindows = sw is int ? (int)sw : -1;
            if (k == null) return true;
            reconnectInRange = (k.GetValue("ReconnectInRange") as int? ?? 0) == 1;
            string off = k.GetValue("AutoConnectOff") as string ?? "";
            foreach (var x in off.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) autoOff.Add(x.Trim());
        }
        return false;
    }

    static void SaveSettings()
    {
        lock (settingsLock)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                {
                    k.SetValue("ReconnectInRange", reconnectInRange ? 1 : 0, RegistryValueKind.DWord);
                    if (startWithWindows >= 0) k.SetValue("StartWithWindows", startWithWindows, RegistryValueKind.DWord);
                    k.SetValue("AutoConnectOff", string.Join(",", autoOff), RegistryValueKind.String);
                }
            }
            catch { }
        }
    }

    // ---------- helpers ----------

    // Blocks until a WinRT async call finishes (AsTask needs the Windows SDK).
    static T Wait<T>(IAsyncOperation<T> op)
    {
        var done = new ManualResetEvent(false);
        op.Completed = (o, s) => done.Set();
        done.WaitOne();
        if (op.Status == AsyncStatus.Error) throw op.ErrorCode;
        return op.GetResults();
    }

    static void Wait(IAsyncAction op)
    {
        var done = new ManualResetEvent(false);
        op.Completed = (o, s) => done.Set();
        done.WaitOne();
        if (op.Status == AsyncStatus.Error) throw op.ErrorCode;
    }
}
