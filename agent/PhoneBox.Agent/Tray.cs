using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PhoneBox.Agent;

/// <summary>System tray icon: status, settings, logs, start with Windows, quit.</summary>
public sealed class Tray : IHostedService
{
    private readonly string SettingsUrl;

    private readonly IHostApplicationLifetime _life;
    private readonly AdbReverse _adb;
    private readonly ConfigStore _config;
    private static readonly ResourceManager Strings = new("PhoneBox.Agent.TrayStrings", typeof(Tray).Assembly);
    private Thread? _thread;
    private ApplicationContext? _ctx;
    private Control? _invoker;
    private NotifyIcon? _icon;
    private readonly PcMouse _pcMouse;
    private readonly SecondaryDisplay _secondaryDisplay;
    private readonly PhoneBrightness _phoneBrightness;

    public Tray(IHostApplicationLifetime life, AdbReverse adb, AgentEndpoint endpoint, ConfigStore config, PcMouse pcMouse, SecondaryDisplay secondaryDisplay, PhoneBrightness phoneBrightness)
    {
        _pcMouse = pcMouse;
        _secondaryDisplay = secondaryDisplay;
        _phoneBrightness = phoneBrightness;
        SettingsUrl = endpoint.SettingsUrl;
        _life = life;
        _adb = adb;
        _config = config;
    }

    public Task StartAsync(CancellationToken ct)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        try { _invoker?.BeginInvoke(() => { if (_icon != null) _icon.Visible = false; _ctx?.ExitThread(); }); } catch { }
        return Task.CompletedTask;
    }

    private CultureInfo UiCulture() => Culture(_config);

    private static CultureInfo Culture(ConfigStore config) => config.Get().Display.Language switch
    {
        "auto" => CultureInfo.CurrentUICulture,
        "zh" => CultureInfo.GetCultureInfo("zh-Hans"),
        var language => CultureInfo.GetCultureInfo(language),
    };

    /// <summary>Says why the agent stops before it starts (#710): its port is taken, by <paramref name="program"/> when known, or reserved.</summary>
    public static void ShowPortProblem(ConfigStore config, int port, string? program, bool reserved)
    {
        var culture = Culture(config);
        var text = program is not null ? string.Format(culture, Text("portTaken", culture), port, program)
            : string.Format(culture, Text(reserved ? "portReserved" : "portTakenUnknown", culture), port);
        var options = culture.TextInfo.IsRightToLeft ? MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading : 0;
        Application.EnableVisualStyles();
        MessageBox.Show(text, "PhoneBox", MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, options);
    }

    private static string Text(string key, CultureInfo culture) =>
        Strings.GetString(key, culture) ?? throw new MissingManifestResourceException(key);

    private string Tooltip(CultureInfo culture) =>
        Text(_adb.Connected ? "tooltipConnected" : "tooltipWaiting", culture);

    private void Run()
    {
        Application.EnableVisualStyles();
        // Invisible control used to marshal calls onto this UI thread (its handle is created here).
        var host = new Control();
        _ = host.Handle;
        _invoker = host;
        _ctx = new ApplicationContext();
        using var pcMouse = new PcMouseWindows(_pcMouse, _config);
        using var displayHotkey = new SecondaryDisplayHotkey(_secondaryDisplay);

        using var iconStream = AppPaths.Resource("phonebox.ico");
        var status = new ToolStripMenuItem { Enabled = false };
        var autostart = new ToolStripMenuItem();
        autostart.Click += (_, _) => { ToggleAutostart(UiCulture()); autostart.Checked = File.Exists(AppPaths.StartupShortcut); };

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem($"PhoneBox {AppPaths.Version}") { Enabled = false });
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        var settings = new ToolStripMenuItem("", null, (_, _) => OpenUrl(SettingsUrl)) { Font = new Font(menu.Font, FontStyle.Bold) };
        menu.Items.Add(settings);
        // cancelled while Windows is ending the session (no adb is started then, for at most a minute): nothing to show
        var openPanel = menu.Items.Add("", null, async (_, _) => { try { await _adb.OpenPanelAsync(); } catch (OperationCanceledException) { } });
        menu.Items.Add(new ToolStripSeparator());
        var editConfig = menu.Items.Add("", null, (_, _) => Open("notepad.exe", AppPaths.ConfigPath));
        var openLog = menu.Items.Add("", null, (_, _) => Open("notepad.exe", AppPaths.LogPath));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(autostart);
        var mouseEdge = new ToolStripMenuItem();
        var mouseModes = new (PcMouseEdge Edge, string Key, ToolStripMenuItem Item)[]
        {
            (PcMouseEdge.Off, "pcMouseOff", new ToolStripMenuItem()),
            (PcMouseEdge.ShortcutOnly, "pcMouseShortcutOnly", new ToolStripMenuItem()),
            (PcMouseEdge.Left, "pcMouseLeft", new ToolStripMenuItem()),
            (PcMouseEdge.Right, "pcMouseRight", new ToolStripMenuItem()),
            (PcMouseEdge.Top, "pcMouseTop", new ToolStripMenuItem()),
            (PcMouseEdge.Bottom, "pcMouseBottom", new ToolStripMenuItem()),
            (PcMouseEdge.TopLeft, "pcMouseTopLeft", new ToolStripMenuItem()),
            (PcMouseEdge.TopRight, "pcMouseTopRight", new ToolStripMenuItem()),
            (PcMouseEdge.BottomLeft, "pcMouseBottomLeft", new ToolStripMenuItem()),
            (PcMouseEdge.BottomRight, "pcMouseBottomRight", new ToolStripMenuItem()),
        };
        for (var i = 0; i < mouseModes.Length; i++)
        {
            if (i is 2 or 6) mouseEdge.DropDownItems.Add(new ToolStripSeparator());
            var (edge, _, item) = mouseModes[i];
            item.Click += (_, _) =>
            {
                pcMouse.SetEdge(edge);
                foreach (var mode in mouseModes) mode.Item.Checked = mode.Edge == pcMouse.Edge;
            };
            mouseEdge.DropDownItems.Add(item);
        }
        mouseEdge.DropDownItems.Add(new ToolStripSeparator());
        var mouseSettings = new ToolStripMenuItem("", null, (_, _) => OpenUrl(SettingsUrl + "#s/device/pcMouse"));
        mouseEdge.DropDownItems.Add(mouseSettings);
        menu.Items.Add(mouseEdge);
        var mouseAction = new ToolStripMenuItem("", null, (_, _) => pcMouse.ToggleCapture());
        menu.Items.Add(mouseAction);
        menu.Items.Add(new ToolStripSeparator());
        var displayAction = new ToolStripMenuItem("", null, (_, _) => _ = Task.Run(() => _secondaryDisplay.ToggleAsync()));
        menu.Items.Add(displayAction);
        var displayMenu = new ToolStripMenuItem();
        var displayExtend = new ToolStripMenuItem("", null, (_, _) =>
        {
            _config.UpdateSecondaryDisplay(d => d.Mode = "extend");
            if (_secondaryDisplay.Active) _ = Task.Run(() => _secondaryDisplay.StartAsync("extend"));
        });
        var displayMirror = new ToolStripMenuItem("", null, (_, _) =>
        {
            _config.UpdateSecondaryDisplay(d => d.Mode = "mirror");
            if (_secondaryDisplay.Active) _ = Task.Run(() => _secondaryDisplay.StartAsync("mirror"));
        });
        var displaySettings = new ToolStripMenuItem("", null, (_, _) => OpenUrl(SettingsUrl + "#s/device/secondaryDisplay"));
        displayMenu.DropDownItems.Add(displayExtend);
        displayMenu.DropDownItems.Add(displayMirror);
        displayMenu.DropDownItems.Add(new ToolStripSeparator());
        displayMenu.DropDownItems.Add(displaySettings);
        menu.Items.Add(displayMenu);
        var brightnessMenu = new ToolStripMenuItem();
        var brightnessUp = new ToolStripMenuItem("", null, (_, _) => _phoneBrightness.Step(10));
        var brightnessDown = new ToolStripMenuItem("", null, (_, _) => _phoneBrightness.Step(-10));
        brightnessMenu.DropDownItems.Add(brightnessUp);
        brightnessMenu.DropDownItems.Add(brightnessDown);
        brightnessMenu.DropDownItems.Add(new ToolStripSeparator());
        var brightnessPresets = new (int Level, ToolStripMenuItem Item)[]
        {
            (10, new ToolStripMenuItem("10%")),
            (25, new ToolStripMenuItem("25%")),
            (50, new ToolStripMenuItem("50%")),
            (75, new ToolStripMenuItem("75%")),
            (100, new ToolStripMenuItem("100%")),
        };
        foreach (var (lvl, item) in brightnessPresets)
        {
            var target = lvl;
            item.Click += (_, _) => _phoneBrightness.Set(target);
            brightnessMenu.DropDownItems.Add(item);
        }
        brightnessMenu.DropDownItems.Add(new ToolStripSeparator());
        var brightnessSystem = new ToolStripMenuItem("", null, (_, _) => _phoneBrightness.Set(null));
        brightnessMenu.DropDownItems.Add(brightnessSystem);
        menu.Items.Add(brightnessMenu);
        menu.Items.Add(new ToolStripSeparator());
        var quit = menu.Items.Add("", null, (_, _) => _life.StopApplication());
        menu.Opening += (_, _) =>
        {
            pcMouse.ReloadSettings();
            var culture = UiCulture();
            var rtl = culture.TextInfo.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
            menu.RightToLeft = rtl;
            mouseEdge.DropDown.RightToLeft = rtl;
            displayMenu.DropDown.RightToLeft = rtl;
            brightnessMenu.DropDown.RightToLeft = rtl;
            settings.Text = Text("settings", culture);
            openPanel.Text = Text("openPanel", culture);
            editConfig.Text = Text("editConfig", culture);
            openLog.Text = Text("openLog", culture);
            autostart.Text = Text("autostart", culture);
            mouseEdge.Text = Text("pcMousePosition", culture);
            foreach (var (edge, key, item) in mouseModes)
            {
                item.Text = Text(key, culture);
                item.Checked = pcMouse.Edge == edge;
            }
            mouseSettings.Text = Text("pcMouseSettings", culture);
            if (pcMouse.Edge == PcMouseEdge.Off)
            {
                mouseAction.Text = Text("pcMouseActionOff", culture);
                mouseAction.Enabled = false;
            }
            else if (!pcMouse.Available)
            {
                mouseAction.Text = Text("pcMouseActionUnavailable", culture);
                mouseAction.Enabled = false;
            }
            else if (_pcMouse.Active)
            {
                mouseAction.Text = Text(pcMouse.HotkeyAvailable ? "pcMouseActionReturn" : "pcMouseActionReturnNoHotkey", culture);
                mouseAction.Enabled = true;
            }
            else
            {
                mouseAction.Text = Text(pcMouse.HotkeyAvailable ? "pcMouseActionMove" : "pcMouseActionMoveNoHotkey", culture);
                mouseAction.Enabled = _pcMouse.Connected && !_pcMouse.Suspended;
            }
            var sdCfg = SecondaryDisplayLogic.NormalizeConfig(_config.Get().SecondaryDisplay);
            displayMenu.Text = Text("secondaryDisplayMenu", culture);
            displayExtend.Text = Text("secondaryDisplayExtend", culture);
            displayExtend.Checked = sdCfg.Mode == "extend";
            displayMirror.Text = Text("secondaryDisplayMirror", culture);
            displayMirror.Checked = sdCfg.Mode == "mirror";
            displaySettings.Text = Text("secondaryDisplaySettings", culture);
            displayAction.Checked = _secondaryDisplay.Active;
            displayAction.Text = _secondaryDisplay.Active
                ? Text(displayHotkey.Available ? "secondaryDisplayStop" : "secondaryDisplayStopNoHotkey", culture)
                : Text(displayHotkey.Available ? "secondaryDisplayStart" : "secondaryDisplayStartNoHotkey", culture);
            displayAction.Enabled = _secondaryDisplay.Active || _adb.Connected;
            var bLvl = _phoneBrightness.Level;
            brightnessMenu.Text = bLvl is { } bv ? $"{Text("phoneBrightnessMenu", culture)} ({bv}%)" : Text("phoneBrightnessMenu", culture);
            brightnessUp.Text = Text("phoneBrightnessUp", culture);
            brightnessDown.Text = Text("phoneBrightnessDown", culture);
            brightnessSystem.Text = Text("phoneBrightnessSystem", culture);
            brightnessSystem.Checked = bLvl is null;
            foreach (var (lvl, item) in brightnessPresets)
                item.Checked = bLvl == lvl;
            quit.Text = Text("quit", culture);
            status.Text = _adb.Connected
                ? string.Format(culture, Text("connected", culture), _adb.Devices)
                : Text("disconnected", culture);
            _icon!.Text = Tooltip(culture);
            autostart.Checked = File.Exists(AppPaths.StartupShortcut);
        };

        _icon = new NotifyIcon
        {
            Icon = iconStream is null ? SystemIcons.Application : new Icon(iconStream, 32, 32),
            Text = Tooltip(UiCulture()),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenUrl(SettingsUrl);
        _adb.StateChanged += () =>
        {
            try { host.BeginInvoke(() => _icon.Text = Tooltip(UiCulture())); } catch { }
        };

        Application.Run(_ctx);
        _icon.Visible = false;
        _icon.Dispose();
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private static void Open(string app, string path)
    {
        try { Process.Start(new ProcessStartInfo(app, $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }

    /// <summary>Adds/removes a Startup-folder shortcut (only when the user clicks the menu item).</summary>
    private static void ToggleAutostart(CultureInfo culture)
    {
        try
        {
            if (File.Exists(AppPaths.StartupShortcut)) { File.Delete(AppPaths.StartupShortcut); return; }
            var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic lnk = shell.CreateShortcut(AppPaths.StartupShortcut);
            lnk.TargetPath = Environment.ProcessPath;
            lnk.WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath);
            lnk.Description = "PhoneBox agent";
            lnk.Save();
        }
        catch (Exception ex)
        {
            var options = culture.TextInfo.IsRightToLeft ? MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading : 0;
            MessageBox.Show(string.Format(culture, Text("autostartError", culture), ex.Message), "PhoneBox",
                MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, options);
        }
    }
}

/// <summary>Registers Ctrl+Alt+F10 on the tray UI thread to toggle Secondary Display anytime.</summary>
internal sealed class SecondaryDisplayHotkey : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x5043;
    private const uint ModAltCtrlNoRepeat = 0x4003;
    private const uint VkF10 = 0x79;
    private readonly SecondaryDisplay _display;
    private bool _registered;
    private bool _disposed;
    public bool Available => _registered;

    public SecondaryDisplayHotkey(SecondaryDisplay display)
    {
        _display = display;
        CreateHandle(new CreateParams());
        _registered = RegisterHotKey(Handle, HotkeyId, ModAltCtrlNoRepeat, VkF10);
        _display.SetHotkeyAvailable(_registered);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312 && m.WParam.ToInt32() == HotkeyId)
            _ = Task.Run(() => _display.ToggleAsync());
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered)
        {
            UnregisterHotKey(Handle, HotkeyId);
            _registered = false;
            _display.SetHotkeyAvailable(false);
        }
        if (Handle != IntPtr.Zero) DestroyHandle();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}

/// <summary>Windows has the tray icon above; the macOS menu bar icon lives in Unix/Tray.cs and Unix/MacMenuBar.cs.</summary>
public static class MenuBarHost
{
    public static bool TryRun(WebApplication app, string[] args, AgentEndpoint endpoint, string configDir) => false;
}
