using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Tab = (string Name, string Tooltip, System.Func<int> Alerts, System.Func<bool> Shown, System.Func<bool> IsOpen, System.Action Open, System.Action Close);

namespace ColonyWindow;

/// <summary>
/// One window for Job Manager, Loadout Manager, Health Overview, Stock Overview and Trade Post: a tab for each page of those installed, and one
/// button for all. Each mod keeps its own panel; they look like one as they have the same size, place and tabs. This file is the same in all five,
/// each of which works alone, so a change to it goes into every copy. The mods are loaded apart and share the game's and .NET's types only.
/// </summary>
sealed class Colony(ModContext context)
{
    /// <summary>
    /// The size of the window at scale 1.
    /// </summary>
    const float Width = 1240, Height = 720;

    /// <summary>
    /// The names under which the mods share the tabs by their order, the tab last shown, the window's place, and whether the button is there.
    /// </summary>
    const string TabsKey = "ColonyWindow.Tabs", LastKey = "ColonyWindow.Last", PlaceKey = "ColonyWindow.Place", ButtonKey = "ColonyWindow.Button";

    /// <summary>
    /// Keeps the ids of the tabs apart from the game's widgets.
    /// </summary>
    const uint Scope = 0x434F_0000u;

    /// <summary>
    /// The game's host of the mods' panels and its canvas, taken as it draws them: the mods' own canvas has no lists, text boxes or item pictures.
    /// </summary>
    static ModHudHost? s_host;
    static KitCanvas? s_canvas;

    /// <summary>
    /// What to do each frame, whether the window is open or not.
    /// </summary>
    static Action? s_everyFrame;

    static SortedDictionary<int, Tab> Tabs => Shared(TabsKey, () => new SortedDictionary<int, Tab>());

    static T Shared<T>(string key, Func<T> make) where T : class
    {
        if (AppDomain.CurrentDomain.GetData(key) is T there) return there;

        var made = make();
        AppDomain.CurrentDomain.SetData(key, made);
        return made;
    }

    #region Setting up

    /// <summary>
    /// Watches the game draw the mods' panels, and calls <paramref name="everyFrame"/> each time.
    /// </summary>
    public void Start(Action? everyFrame = null)
    {
        s_everyFrame = everyFrame;
        var draw = AccessTools.Method(typeof(ModHudHost), nameof(ModHudHost.DrawOpenPanels))
            ?? throw new MissingMethodException(nameof(ModHudHost), nameof(ModHudHost.DrawOpenPanels));
        context.Harmony.Patch(draw, new HarmonyMethod(typeof(Colony), nameof(BeforePanels)));
    }

    static void BeforePanels(ModHudHost __instance, KitCanvas canvas)
    {
        (s_host, s_canvas) = (__instance, canvas);
        s_everyFrame?.Invoke();
    }

    /// <summary>
    /// Adds a panel of the window's size; <paramref name="draw"/> gets the room under the tabs.
    /// </summary>
    public void AddPanel(string id, Action<KitCanvas, PlayerInterface, MeitouHudContext, UiRect> draw) =>
        context.MeitouUi.AddPanel(id, new("BASE", Width, Height), (hud, _, r) =>
        {
            if (s_canvas is not { } canvas || Player() is not { } player) return;
            if (DrawTabs(canvas, id, r) is { } body) draw(canvas, player, hud, body);
        });

    /// <summary>
    /// Adds a tab at its place among all mods' tabs: a page of the panel <paramref name="panel"/>. <paramref name="alerts"/> is the number its name
    /// shows; <paramref name="chosen"/> and <paramref name="choose"/> tell and set the page for a panel with several tabs.
    /// </summary>
    public void AddTab(int order, string name, string tooltip, string panel, Func<int>? alerts = null, Func<bool>? shown = null, Func<bool>? chosen = null, Action? choose = null)
    {
        Tabs[order] = (name, tooltip, alerts ?? (() => 0), shown ?? (() => true), () => context.Interface.IsWindowOpen(panel) && chosen?.Invoke() != false, () =>
        {
            choose?.Invoke();
            context.Interface.OpenWindow(panel);
            if (PanelOf(panel) is { } opened && AppDomain.CurrentDomain.GetData(PlaceKey) is Vector2 place) opened.DragOffset = place;
        }, () => context.Interface.CloseWindow(panel));
        AddButton();
    }

    /// <summary>
    /// The first mod adds the button that opens and closes the window.
    /// </summary>
    void AddButton()
    {
        if (AppDomain.CurrentDomain.GetData(ButtonKey) is not null) return;

        AppDomain.CurrentDomain.SetData(ButtonKey, true);
        context.MeitouUi.AddNavButton("base", "Base", _ => Current() is not null, _ =>
        {
            int last = AppDomain.CurrentDomain.GetData(LastKey) is int order && Tabs.ContainsKey(order) ? order : Tabs.Keys.First();
            if (Current() is { } open) Tabs[open].Close();
            else Go(Tabs[last].Shown() ? last : Tabs.Keys.First());
        }, "Characters, production, gear, health, stock and trade, as far as their mods are installed");
    }

    #endregion

    #region Tabs

    /// <summary>
    /// The order of the tab that shows; null while the window is closed.
    /// </summary>
    static int? Current()
    {
        foreach (var (order, tab) in Tabs)
            if (tab.IsOpen()) return order;

        return null;
    }

    /// <summary>
    /// Shows a tab in place of the one that shows.
    /// </summary>
    public static void Go(int order)
    {
        foreach (var tab in Tabs.Values)
            if (tab.IsOpen()) tab.Close();

        AppDomain.CurrentDomain.SetData(LastKey, order);
        Tabs[order].Open();
    }

    /// <summary>
    /// Shows a tab, or closes the window when it shows already.
    /// </summary>
    public static void Toggle(int order)
    {
        if (Current() == order) Tabs[order].Close();
        else Go(order);
    }

    /// <summary>
    /// Draws the tabs; answers the room under them, or null when another tab was picked.
    /// </summary>
    UiRect? DrawTabs(KitCanvas canvas, string panel, UiRect r)
    {
        if (PanelOf(panel) is { } drawn) AppDomain.CurrentDomain.SetData(PlaceKey, drawn.DragOffset);

        var shown = Tabs.Where(t => t.Value.Shown()).ToList();
        if (shown.Count < 2) return r;

        float s = canvas.Scale, pad = 10f * s, gap = 4f * s, height = 28f * s, width = MathF.Min(150f * s, (r.Width - pad * 2 + gap) / shown.Count - gap);
        int? current = Current();
        for (int i = 0; i < shown.Count; i++)
        {
            var (order, tab) = (shown[i].Key, shown[i].Value);
            int alerts = tab.Alerts();
            var at = new UiRect(r.X + pad + i * (width + gap), r.Y + pad, width, height);
            if (!canvas.ForgedButton(KitMotion.Id(Scope, order.ToString()), at, alerts > 0 ? $"{tab.Name} ({alerts})" : tab.Name, selected: order == current, fontSize: 12.5f,
                uppercase: false, tooltip: tab.Tooltip) || order == current) continue;

            canvas.Input.CancelEdit();
            Go(order);
            return null;
        }

        float taken = height + pad;
        return new(r.X, r.Y + taken, r.Width, r.Height - taken);
    }

    /// <summary>
    /// Closes one of the mod's panels.
    /// </summary>
    public void Close(string panel) => context.Interface.CloseWindow(panel);

    ModHudHost.ModPanel? PanelOf(string id) => s_host?._panels.Find(p => p.ModId == context.Manifest.Id && p.Id == id);

    #endregion

    /// <summary>
    /// The game's interface behind the mods' one.
    /// </summary>
    public PlayerInterface? Player()
    {
        object? host = context.Interface._hub._host;
        s_interface ??= host is null ? null : AccessTools.GetDeclaredFields(host.GetType()).Find(f => f.FieldType == typeof(PlayerInterface));

        return s_interface?.GetValue(host) as PlayerInterface;
    }

    static System.Reflection.FieldInfo? s_interface;
}

/// <summary>
/// The warnings of a mod: a message on the screen when one is new, and their number on the mod's tab. This file is the same in all five mods.
/// </summary>
sealed class Alerts(Colony colony, Func<PlayerInterface, IEnumerable<(string Key, string Text)>> find)
{
    /// <summary>
    /// The milliseconds between two looks, and those a warning must have been gone before it is said again.
    /// </summary>
    const long Every = 1000, Quiet = 180_000;

    /// <summary>
    /// When each warning was last there.
    /// </summary>
    readonly Dictionary<string, long> _seen = [];
    long _next;

    /// <summary>
    /// The player's settings of the warnings, on the game's Mods page.
    /// </summary>
    sealed class Settings
    {
        [Setting("Warnings on screen", Hint = "Says it on the screen when something new needs your attention")]
        public bool Say { get; set; } = true;
    }

    readonly Settings _settings = new();

    /// <summary>
    /// The warnings now, the most pressing first.
    /// </summary>
    public IReadOnlyList<(string Key, string Text)> Now { get; private set; } = [];

    public int Count => Now.Count;

    public void Register(ModContext context)
    {
        _context = context;
        context.AddSettings(_settings);
    }

    ModContext? _context;

    /// <summary>
    /// Looks for warnings, once in a while; called each frame.
    /// </summary>
    public void Look()
    {
        long now = Environment.TickCount64;
        if (now < _next || colony.Player() is not { } player) return;

        _next = now + Every;
        try
        {
            Now = [.. find(player)];
        }
        catch (Exception e)
        {
            // It is called while the game draws, which an error must not end.
            (Now, _next) = ([], long.MaxValue);
            _context?.LogError($"warnings turned off: {e}");
        }

        var fresh = Now.Where(a => !_seen.TryGetValue(a.Key, out long last) || now - last > Quiet).ToList();
        foreach (var (key, _) in Now) _seen[key] = now;
        if (fresh.Count == 0 || !_settings.Say) return;

        player.Notice(fresh.Count == 1 ? fresh[0].Text : $"{fresh[0].Text} (and {fresh.Count - 1} more)", error: true);
    }
}
