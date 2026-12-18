using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace MouseTray.Daemon;

/// <summary>
/// The tray icon, spoken directly over D-Bus: a StatusNotifierItem with a com.canonical.dbusmenu menu.
/// The icon is a name from the desktop's icon theme (battery-level-80-symbolic and so on) and the percentage
/// is a text label next to it, so nothing is ever drawn by this program.
/// </summary>
public sealed class Tray
{
    private const string ItemPath = "/StatusNotifierItem", MenuPath = "/MenuBar";
    private const string ItemInterface = "org.kde.StatusNotifierItem", MenuInterface = "com.canonical.dbusmenu";
    private const string Properties = "org.freedesktop.DBus.Properties", Watcher = "org.kde.StatusNotifierWatcher";
    private const string MenuItemSignature = "(ia{sv}av)";

    private static readonly string[] ItemProperties =
    {
        "Category", "Id", "Title", "Status", "WindowId", "IconThemePath", "IconName", "IconPixmap", "OverlayIconName",
        "OverlayIconPixmap", "AttentionIconName", "AttentionIconPixmap", "AttentionMovieName", "ToolTip", "ItemIsMenu", "Menu",
        "XAyatanaLabel", "XAyatanaLabelGuide", "XAyatanaOrderingIndex",
    };

    /// <summary>The panel picks the picture nearest to what it needs: normal, large, and for screens with scaling.</summary>
    private static readonly int[] PictureSizes = { 22, 32, 48, 64 };

    private static readonly string[] MenuProperties = { "Version", "TextDirection", "Status", "IconThemePath" };

    private readonly Connection _bus;
    /// <summary>What the desktop gave for the latest click, for the program that click starts. Used once.</summary>
    public static string? ActivationToken { get; set; }

    private readonly Action _openWindow, _quit, _showPill;
    private readonly Action<string, int> _setDpiIndex;
    private readonly object _lock = new();

    private string _icon = "input-mouse-symbolic", _label = "", _tipTitle = "MouseTray", _tipBody = "Looking for devices";
    private (int Percent, uint Colour, bool Charging)? _art;
    private MenuNode _menu;
    private uint _revision = 1;

    private sealed class MenuNode
    {
        public int Id;
        public Dictionary<string, VariantValue> Props = new();
        public List<MenuNode> Children = new();
        public Action? Click;
    }

    public Tray(Connection bus, Action openWindow, Action quit, Action<string, int> setDpiIndex, Action showPill)
    {
        _showPill = showPill;
        _bus = bus;
        _openWindow = openWindow;
        _quit = quit;
        _setDpiIndex = setDpiIndex;
        _menu = BuildMenu(Array.Empty<DeviceStatus>());
    }

    public async Task StartAsync()
    {
        _bus.AddMethodHandler(new Handler(ItemPath, HandleItem));
        _bus.AddMethodHandler(new Handler(MenuPath, HandleMenu));
        // The desktop's tray may start after us at login, or be restarted: register whenever it appears.
        await _bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = Watcher },
            static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                r.ReadString();
                r.ReadString();
                return r.ReadString();
            },
            (Exception? ex, string owner, object? _, object? _) =>
            {
                if (ex == null && owner.Length > 0) _ = RegisterAsync();
            },
            ObserverFlags.None);
        await RegisterAsync();
    }

    private async Task RegisterAsync()
    {
        try
        {
            var writer = _bus.GetMessageWriter();
            writer.WriteMethodCallHeader(Watcher, "/StatusNotifierWatcher", Watcher, "RegisterStatusNotifierItem", "s");
            writer.WriteString(_bus.UniqueName ?? "");
            await _bus.CallMethodAsync(writer.CreateMessage());
        }
        catch (DBusException ex)
        {
            Console.Error.WriteLine("no tray on this desktop yet: " + ex.ErrorName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    // ---- what is shown ----

    /// <summary>Shows a new state. Safe from any thread.</summary>
    public void Update(IReadOnlyList<DeviceStatus> devices, Settings settings)
    {
        var view = TrayView.From(devices);
        var visible = view.Visible;
        var main = view.Main;

        string icon = "input-mouse-symbolic", label = "", title = view.Title, body = view.Body;
        (int Percent, uint Colour, bool Charging)? art = null;
        if (main != null)
        {
            if (main.Battery is { } b)
            {
                if (settings.TrayIcon == "battery") icon = IconFor(b);
                else if (settings.TrayIcon == "mouse")
                {
                    // Drawn here, so it can show the level; an empty name tells the panel to use the pictures.
                    icon = "";
                    art = (b.Percent, TrayArt.LevelColor(b, settings), b.OnPower);
                }
            }
            label = LabelFor(main, settings);
        }
        _settings = settings;
        _shown = devices;
        var menu = BuildMenu(visible);

        bool iconChanged, labelChanged, tipChanged;
        lock (_lock)
        {
            iconChanged = icon != _icon || art != _art;
            _art = art;
            labelChanged = label != _label;
            tipChanged = title != _tipTitle || body != _tipBody;
            _icon = icon;
            _label = label;
            _tipTitle = title;
            _tipBody = body;
            _menu = menu;
            _revision++;
        }
        if (iconChanged) Signal(ItemPath, ItemInterface, "NewIcon");
        if (tipChanged) Signal(ItemPath, ItemInterface, "NewToolTip");
        if (labelChanged)
        {
            var w = _bus.GetMessageWriter();
            w.WriteSignalHeader(null, ItemPath, ItemInterface, "XAyatanaNewLabel", "ss");
            w.WriteString(label);
            w.WriteString(LabelGuide);
            _bus.TrySendMessage(w.CreateMessage());
        }
        var layout = _bus.GetMessageWriter();
        layout.WriteSignalHeader(null, MenuPath, MenuInterface, "LayoutUpdated", "ui");
        layout.WriteUInt32(_revision);
        layout.WriteInt32(0);
        _bus.TrySendMessage(layout.CreateMessage());
    }

    /// <summary>The text next to the icon: the percentage, the DPI, both ("82% · 1600") or nothing.</summary>
    internal static string LabelFor(DeviceStatus device, Settings settings)
    {
        string percent = settings.ShowPercent && device.Battery is { } b ? b.Percent.ToString(CultureInfo.InvariantCulture) + "%" : "";
        string dpi = settings.ShowDpi && device.Dpi is { } d ? d.ToString(CultureInfo.InvariantCulture) : "";
        if (percent.Length > 0 && dpi.Length > 0) return percent + " · " + dpi;
        return dpi.Length > 0 ? dpi + " DPI" : percent;
    }

    /// <summary>The widest label there can be, which lets the panel keep the icon from shifting about.</summary>
    private const string LabelGuide = "100% · 25600";

    /// <summary>The theme's battery icon for a level: they come in steps of ten.</summary>
    internal static string IconFor(BatteryState b)
    {
        int level = Math.Clamp((int)Math.Round(b.Percent / 10.0) * 10, 0, 100);
        if (b.Charge == ChargeState.Full || (b.Charge == ChargeState.Charging && level == 100)) return "battery-level-100-charged-symbolic";
        string suffix = b.Charge == ChargeState.Charging ? "-charging" : "";
        return string.Create(CultureInfo.InvariantCulture, $"battery-level-{level}{suffix}-symbolic");
    }

    private const int MenuIcon = 32; // drawn large; the menu scales it down to its own size

    private Settings _settings = new();
    private IReadOnlyList<DeviceStatus> _shown = Array.Empty<DeviceStatus>();
    private UpdateInfo? _update;

    /// <summary>Adds a line to the menu that leads to a newer release.</summary>
    public void SetUpdate(UpdateInfo? update)
    {
        _update = update;
        Update(_shown, _settings);
    }

    private MenuNode BuildMenu(IReadOnlyList<DeviceStatus> devices)
    {
        int next = 1;
        var root = new MenuNode { Id = 0 };
        root.Props["children-display"] = VariantValue.String("submenu");

        MenuNode Add(MenuNode parent, string label, Action? click = null, bool enabled = true)
        {
            var node = new MenuNode { Id = next++, Click = click };
            node.Props["label"] = VariantValue.String(label);
            if (!enabled) node.Props["enabled"] = VariantValue.Bool(false);
            parent.Children.Add(node);
            return node;
        }

        void Separator()
        {
            var node = new MenuNode { Id = next++ };
            node.Props["type"] = VariantValue.String("separator");
            root.Children.Add(node);
        }

        if (devices.Count == 0) Add(root, "No Logitech device found", enabled: false);
        foreach (var d in devices)
        {
            // The device with the mouse picture in its battery colour, then the level with a dot of the same colour.
            var name = Add(root, d.Name, _openWindow);
            if (d.Battery is { } battery)
            {
                uint colour = d.Online ? TrayArt.LevelColor(battery, _settings) : TrayArt.MenuInk;
                name.Props["icon-data"] = VariantValue.Array(TrayArt.Png(TrayArt.Mouse(MenuIcon, battery.Percent, colour, battery.OnPower && d.Online, TrayArt.MenuInk), MenuIcon));
                Add(root, TrayView.BatteryLine(d), _openWindow).Props["icon-data"] = VariantValue.Array(TrayArt.Png(TrayArt.Dot(MenuIcon, colour), MenuIcon));
            }
            else
            {
                name.Props["icon-data"] = VariantValue.Array(TrayArt.Png(TrayArt.Mouse(MenuIcon, 0, 0, false, TrayArt.MenuInk), MenuIcon));
                Add(root, d.BatteryText(), enabled: false);
            }
            if (d.Dpi is not { } dpi) continue;
            string dpiLabel = "DPI: " + dpi.ToString(CultureInfo.InvariantCulture);
            if (d.DpiSteps.Count < 2 || !d.Online)
            {
                Add(root, dpiLabel, enabled: false);
                continue;
            }
            var sub = Add(root, dpiLabel);
            sub.Props["children-display"] = VariantValue.String("submenu");
            for (int i = 0; i < d.DpiSteps.Count; i++)
            {
                int index = i;
                string key = d.Key;
                var step = Add(sub, d.DpiSteps[i].ToString(CultureInfo.InvariantCulture), () => _setDpiIndex(key, index));
                step.Props["toggle-type"] = VariantValue.String("radio");
                step.Props["toggle-state"] = VariantValue.Int32(i == d.DpiIndex ? 1 : 0);
            }
        }
        Separator();
        if (_update is { } update) Add(root, "Get version " + update.Version + "…", () => Updates.Open(update.Url));
        Add(root, "Open MouseTray…", _openWindow);
        Add(root, "Quit", _quit);
        return root;
    }

    private static MenuNode? Find(MenuNode node, int id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
        {
            if (Find(child, id) is { } hit) return hit;
        }
        return null;
    }

    private void Signal(string path, string iface, string member)
    {
        var w = _bus.GetMessageWriter();
        w.WriteSignalHeader(null, path, iface, member);
        _bus.TrySendMessage(w.CreateMessage());
    }

    // ---- org.kde.StatusNotifierItem ----

    private void HandleItem(MethodContext context)
    {
        var request = context.Request;
        string member = request.MemberAsString ?? "";
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new ReadOnlyMemory<byte>[] { ItemXml });
            return;
        }
        if (request.InterfaceAsString == Properties)
        {
            ReplyProperty(context, member, ItemProperties, WriteItemProperty);
            return;
        }
        if (request.InterfaceAsString != ItemInterface)
        {
            context.ReplyError("org.freedesktop.DBus.Error.UnknownInterface", "unknown interface");
            return;
        }
        // A plain click opens the menu (the panel does that itself). Middle click and the wheel show the pill.
        // The panel hands over a token for the click before it calls Activate. The window needs it to be
        // allowed in front of the others (see Front in the window program).
        if (member == "ProvideXdgActivationToken" && request.SignatureAsString == "s") ActivationToken = request.GetBodyReader().ReadString();
        else if (member == "Activate") _openWindow();
        else if (member is "SecondaryActivate" or "XAyatanaSecondaryActivate" or "Scroll") _showPill();
        ReplyEmpty(context);
    }

    private bool WriteItemProperty(ref MessageWriter w, string name)
    {
        lock (_lock)
        {
            switch (name)
            {
                case "Category": w.WriteVariantString("Hardware"); return true;
                case "Id": w.WriteVariantString("mousetray"); return true;
                case "Title": w.WriteVariantString("MouseTray"); return true;
                case "Status": w.WriteVariantString("Active"); return true;
                case "WindowId": w.WriteVariantInt32(0); return true;
                case "IconName": w.WriteVariantString(_icon); return true;
                case "IconThemePath" or "OverlayIconName" or "AttentionIconName" or "AttentionMovieName": w.WriteVariantString(""); return true;
                case "IconPixmap" when _art is { } art:
                    w.WriteSignature("a(iiay)");
                    var pictures = w.WriteArrayStart(DBusType.Struct);
                    foreach (int size in PictureSizes)
                    {
                        w.WriteStructureStart();
                        w.WriteInt32(size);
                        w.WriteInt32(size);
                        byte[] pixels = TrayArt.Mouse(size, art.Percent, art.Colour, art.Charging);
                        var bytes = w.WriteArrayStart(DBusType.Byte);
                        foreach (byte value in pixels) w.WriteByte(value);
                        w.WriteArrayEnd(bytes);
                    }
                    w.WriteArrayEnd(pictures);
                    return true;
                case "IconPixmap" or "OverlayIconPixmap" or "AttentionIconPixmap":
                    w.WriteSignature("a(iiay)");
                    w.WriteArrayEnd(w.WriteArrayStart(DBusType.Struct));
                    return true;
                case "ToolTip":
                    w.WriteSignature("(sa(iiay)ss)");
                    w.WriteStructureStart();
                    w.WriteString("");
                    w.WriteArrayEnd(w.WriteArrayStart(DBusType.Struct));
                    w.WriteString(_tipTitle);
                    w.WriteString(_tipBody);
                    return true;
                case "ItemIsMenu": w.WriteVariantBool(false); return true;
                case "Menu": w.WriteVariantObjectPath(MenuPath); return true;
                case "XAyatanaLabel": w.WriteVariantString(_label); return true;
                case "XAyatanaLabelGuide": w.WriteVariantString(LabelGuide); return true;
                case "XAyatanaOrderingIndex": w.WriteVariantUInt32(0); return true;
                default: return false;
            }
        }
    }

    // ---- com.canonical.dbusmenu ----

    private void HandleMenu(MethodContext context)
    {
        var request = context.Request;
        string member = request.MemberAsString ?? "";
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new ReadOnlyMemory<byte>[] { MenuXml });
            return;
        }
        if (request.InterfaceAsString == Properties)
        {
            ReplyProperty(context, member, MenuProperties, WriteMenuProperty);
            return;
        }
        if (request.InterfaceAsString != MenuInterface)
        {
            context.ReplyError("org.freedesktop.DBus.Error.UnknownInterface", "unknown interface");
            return;
        }

        var reader = request.GetBodyReader();
        MenuNode menu;
        uint revision;
        lock (_lock)
        {
            menu = _menu;
            revision = _revision;
        }
        switch (member)
        {
            case "GetLayout":
            {
                int parent = reader.ReadInt32();
                int depth = reader.ReadInt32();
                var w = context.CreateReplyWriter("u" + MenuItemSignature);
                w.WriteUInt32(revision);
                WriteNode(ref w, Find(menu, parent) ?? menu, depth);
                context.Reply(w.CreateMessage());
                w.Dispose();
                return;
            }
            case "GetGroupProperties":
            {
                var ids = new List<int>();
                var end = reader.ReadArrayStart(DBusType.Int32);
                while (reader.HasNext(end)) ids.Add(reader.ReadInt32());
                var w = context.CreateReplyWriter("a(ia{sv})");
                var array = w.WriteArrayStart(DBusType.Struct);
                foreach (int id in ids)
                {
                    if (Find(menu, id) is not { } node) continue;
                    w.WriteStructureStart();
                    w.WriteInt32(id);
                    w.WriteDictionary(node.Props);
                }
                w.WriteArrayEnd(array);
                context.Reply(w.CreateMessage());
                w.Dispose();
                return;
            }
            case "GetProperty":
            {
                int id = reader.ReadInt32();
                string name = reader.ReadString();
                if (Find(menu, id) is { } node && node.Props.TryGetValue(name, out var value))
                {
                    var w = context.CreateReplyWriter("v");
                    w.WriteVariant(value);
                    context.Reply(w.CreateMessage());
                    w.Dispose();
                }
                else context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "no such property");
                return;
            }
            case "Event":
            {
                int id = reader.ReadInt32();
                string kind = reader.ReadString();
                reader.ReadVariantValue();
                uint time = reader.ReadUInt32();
                ReplyEmpty(context);
                if (kind == "clicked")
                {
                    if (time != 0) ActivationToken = "mousetray_TIME" + time; // the time of the click, in the form a token carries it
                    Find(menu, id)?.Click?.Invoke();
                }
                return;
            }
            case "EventGroup":
            {
                var clicked = new List<int>();
                var end = reader.ReadArrayStart(DBusType.Struct);
                while (reader.HasNext(end))
                {
                    reader.AlignStruct();
                    int id = reader.ReadInt32();
                    string kind = reader.ReadString();
                    reader.ReadVariantValue();
                    reader.ReadUInt32();
                    if (kind == "clicked") clicked.Add(id);
                }
                var w = context.CreateReplyWriter("ai");
                w.WriteArrayEnd(w.WriteArrayStart(DBusType.Int32));
                context.Reply(w.CreateMessage());
                w.Dispose();
                foreach (int id in clicked) Find(menu, id)?.Click?.Invoke();
                return;
            }
            case "AboutToShow":
            {
                var w = context.CreateReplyWriter("b");
                w.WriteBool(false);
                context.Reply(w.CreateMessage());
                w.Dispose();
                return;
            }
            case "AboutToShowGroup":
            {
                var w = context.CreateReplyWriter("aiai");
                w.WriteArrayEnd(w.WriteArrayStart(DBusType.Int32));
                w.WriteArrayEnd(w.WriteArrayStart(DBusType.Int32));
                context.Reply(w.CreateMessage());
                w.Dispose();
                return;
            }
            default:
                context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", member);
                return;
        }
    }

    private static void WriteNode(ref MessageWriter w, MenuNode node, int depth)
    {
        w.WriteStructureStart();
        w.WriteInt32(node.Id);
        w.WriteDictionary(node.Props);
        var children = w.WriteArrayStart(DBusType.Variant);
        if (depth != 0)
        {
            foreach (var child in node.Children)
            {
                w.WriteSignature(MenuItemSignature);
                WriteNode(ref w, child, depth - 1);
            }
        }
        w.WriteArrayEnd(children);
    }

    private static bool WriteMenuProperty(ref MessageWriter w, string name)
    {
        switch (name)
        {
            case "Version": w.WriteVariantUInt32(3); return true;
            case "TextDirection": w.WriteVariantString("ltr"); return true;
            case "Status": w.WriteVariantString("normal"); return true;
            case "IconThemePath":
                w.WriteSignature("as");
                w.WriteArrayEnd(w.WriteArrayStart(DBusType.String));
                return true;
            default: return false;
        }
    }

    // ---- shared plumbing ----

    private delegate bool PropertyWriter(ref MessageWriter writer, string name);

    /// <summary>Answers org.freedesktop.DBus.Properties Get and GetAll.</summary>
    private static void ReplyProperty(MethodContext context, string member, string[] names, PropertyWriter write)
    {
        var reader = context.Request.GetBodyReader();
        if (member == "GetAll")
        {
            var w = context.CreateReplyWriter("a{sv}");
            var dict = w.WriteDictionaryStart();
            foreach (string name in names)
            {
                w.WriteDictionaryEntryStart();
                w.WriteString(name);
                write(ref w, name);
            }
            w.WriteDictionaryEnd(dict);
            context.Reply(w.CreateMessage());
            w.Dispose();
        }
        else if (member == "Get")
        {
            reader.ReadString();
            string name = reader.ReadString();
            if (Array.IndexOf(names, name) < 0)
            {
                context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "no such property: " + name);
                return;
            }
            var w = context.CreateReplyWriter("v");
            write(ref w, name);
            context.Reply(w.CreateMessage());
            w.Dispose();
        }
        else context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "properties are read-only");
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        var w = context.CreateReplyWriter(null!);
        context.Reply(w.CreateMessage());
        w.Dispose();
    }

    private sealed class Handler : IMethodHandler
    {
        private readonly Action<MethodContext> _handle;

        public Handler(string path, Action<MethodContext> handle)
        {
            Path = path;
            _handle = handle;
        }

        public string Path { get; }

        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            try
            {
                _handle(context);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("tray request failed: " + ex.Message);
                if (!context.ReplySent && !context.NoReplyExpected) context.ReplyError("org.freedesktop.DBus.Error.Failed", ex.Message);
            }
            return default;
        }
    }

    private static readonly ReadOnlyMemory<byte> ItemXml = Encoding.UTF8.GetBytes(
        """
        <interface name="org.kde.StatusNotifierItem">
          <property name="Category" type="s" access="read"/>
          <property name="Id" type="s" access="read"/>
          <property name="Title" type="s" access="read"/>
          <property name="Status" type="s" access="read"/>
          <property name="WindowId" type="i" access="read"/>
          <property name="IconThemePath" type="s" access="read"/>
          <property name="IconName" type="s" access="read"/>
          <property name="IconPixmap" type="a(iiay)" access="read"/>
          <property name="OverlayIconName" type="s" access="read"/>
          <property name="OverlayIconPixmap" type="a(iiay)" access="read"/>
          <property name="AttentionIconName" type="s" access="read"/>
          <property name="AttentionIconPixmap" type="a(iiay)" access="read"/>
          <property name="AttentionMovieName" type="s" access="read"/>
          <property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
          <property name="ItemIsMenu" type="b" access="read"/>
          <property name="Menu" type="o" access="read"/>
          <property name="XAyatanaLabel" type="s" access="read"/>
          <property name="XAyatanaLabelGuide" type="s" access="read"/>
          <property name="XAyatanaOrderingIndex" type="u" access="read"/>
          <method name="ContextMenu"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="ProvideXdgActivationToken"><arg name="token" type="s" direction="in"/></method>
          <method name="Activate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="SecondaryActivate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="XAyatanaSecondaryActivate"><arg name="timestamp" type="u" direction="in"/></method>
          <method name="Scroll"><arg name="delta" type="i" direction="in"/><arg name="orientation" type="s" direction="in"/></method>
          <signal name="NewTitle"/>
          <signal name="NewIcon"/>
          <signal name="NewAttentionIcon"/>
          <signal name="NewOverlayIcon"/>
          <signal name="NewToolTip"/>
          <signal name="NewStatus"><arg name="status" type="s"/></signal>
          <signal name="XAyatanaNewLabel"><arg name="label" type="s"/><arg name="guide" type="s"/></signal>
        </interface>
        """);

    private static readonly ReadOnlyMemory<byte> MenuXml = Encoding.UTF8.GetBytes(
        """
        <interface name="com.canonical.dbusmenu">
          <property name="Version" type="u" access="read"/>
          <property name="TextDirection" type="s" access="read"/>
          <property name="Status" type="s" access="read"/>
          <property name="IconThemePath" type="as" access="read"/>
          <method name="GetLayout"><arg name="parentId" type="i" direction="in"/><arg name="recursionDepth" type="i" direction="in"/><arg name="propertyNames" type="as" direction="in"/><arg name="revision" type="u" direction="out"/><arg name="layout" type="(ia{sv}av)" direction="out"/></method>
          <method name="GetGroupProperties"><arg name="ids" type="ai" direction="in"/><arg name="propertyNames" type="as" direction="in"/><arg name="properties" type="a(ia{sv})" direction="out"/></method>
          <method name="GetProperty"><arg name="id" type="i" direction="in"/><arg name="name" type="s" direction="in"/><arg name="value" type="v" direction="out"/></method>
          <method name="Event"><arg name="id" type="i" direction="in"/><arg name="eventId" type="s" direction="in"/><arg name="data" type="v" direction="in"/><arg name="timestamp" type="u" direction="in"/></method>
          <method name="EventGroup"><arg name="events" type="a(isvu)" direction="in"/><arg name="idErrors" type="ai" direction="out"/></method>
          <method name="AboutToShow"><arg name="id" type="i" direction="in"/><arg name="needUpdate" type="b" direction="out"/></method>
          <method name="AboutToShowGroup"><arg name="ids" type="ai" direction="in"/><arg name="updatesNeeded" type="ai" direction="out"/><arg name="idErrors" type="ai" direction="out"/></method>
          <signal name="ItemsPropertiesUpdated"><arg name="updatedProps" type="a(ia{sv})"/><arg name="removedProps" type="a(ias)"/></signal>
          <signal name="LayoutUpdated"><arg name="revision" type="u"/><arg name="parent" type="i"/></signal>
          <signal name="ItemActivationRequested"><arg name="id" type="i"/><arg name="timestamp" type="u"/></signal>
        </interface>
        """);
}
