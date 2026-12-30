using System.Numerics;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Trading;

namespace LoadoutManager;

/// <summary>
/// The loadouts window of the Meitou interface: one page to make loadouts, one to give them to the characters.
/// </summary>
sealed class LoadoutWindow(ModContext context)
{
    /// <summary>
    /// The window's id.
    /// </summary>
    const string WindowId = "loadouts";

    /// <summary>
    /// Keeps the ids of this window's widgets apart from the game's.
    /// </summary>
    const uint Scope = 0x4C4D_0000u;

    static readonly ulong NameId = KitMotion.Id(Scope + 1);
    static readonly ulong ItemSearchId = KitMotion.Id(Scope + 2);
    static readonly ulong LoadoutScrollId = KitMotion.Id(Scope + 3);
    static readonly ulong AllowedScrollId = KitMotion.Id(Scope + 4);
    static readonly ulong ItemScrollId = KitMotion.Id(Scope + 5);
    static readonly ulong PeopleScrollId = KitMotion.Id(Scope + 6);

    static readonly string[] Pages = ["Loadouts", "Characters"];
    static readonly string[] Purposes = ["Protection", "Unarmed"];
    static readonly string[] Modes = ["Leave as is", "Best allowed", "Empty"];
    static readonly string[] WeaponGrades = ["Rusted", "Refitted", "Catun", "Mk", "Edge", "Meitou"];
    static readonly string[] Grades = ["Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"];

    /// <summary>
    /// The game's canvas the panels are drawn on, taken as it draws them: the mods' own has no lists, text boxes or item pictures.
    /// </summary>
    static KitCanvas? s_canvas;

    PlayerInterface? _player;
    int _page;
    int _slot;
    string _itemSearch = "";

    /// <summary>
    /// The loadout whose Delete was clicked once; the second click deletes it.
    /// </summary>
    int _deleting;

    /// <summary>
    /// The loadout chosen, and the highest id seen: a new one is chosen as it appears.
    /// </summary>
    int _chosen;
    int _newest;

    /// <summary>
    /// The items that go in each slot, found when first shown.
    /// </summary>
    ILookup<int, Wearable>? _wearables;

    /// <summary>
    /// An item that can be worn, by the attach slot it goes to.
    /// </summary>
    sealed record Wearable(string Record, string Name, FcsRecordType Type, int Slot, int Width, int Height);

    MeitouHudContext _hud = null!;
    Action<SimCommand> Send => command => _hud.Enqueue(command with { Tick = _player!.Session.CommandTick });

    #region Opening

    /// <summary>
    /// Registers the window and what opens it: Ctrl+L and a button in the command dock.
    /// </summary>
    public void Register()
    {
        var draw = AccessTools.Method(typeof(ModHudHost), nameof(ModHudHost.DrawOpenPanels))
            ?? throw new MissingMethodException(nameof(ModHudHost), nameof(ModHudHost.DrawOpenPanels));
        context.Harmony.Patch(draw, new HarmonyMethod(typeof(LoadoutWindow), nameof(TakeCanvas)));

        context.MeitouUi.AddPanel(WindowId, new(Text.Of("LOADOUTS"), 1080, 660), (hud, _, r) => Draw(hud, r));
        context.MeitouUi.AddFieldAction(WindowId, Text.Of("Gear"), _ => context.Interface.IsWindowOpen(WindowId), _ => Toggle(),
            Text.Of("What each character wears"));
        context.AddKeyAction("toggle", "Loadout Manager", _ => Toggle(), Binding.Of(Key.L).With(KeyModifiers.Ctrl));
    }

    static void TakeCanvas(KitCanvas canvas) => s_canvas = canvas;

    void Toggle()
    {
        if (context.Interface.IsWindowOpen(WindowId)) context.Interface.CloseWindow(WindowId);
        else context.Interface.OpenWindow(WindowId);
    }

    /// <summary>
    /// The game's interface behind the mods' one.
    /// </summary>
    PlayerInterface? Player()
    {
        object? host = context.Interface._hub._host;
        var field = host is null ? null : AccessTools.GetDeclaredFields(host.GetType()).Find(f => f.FieldType == typeof(PlayerInterface));

        return field?.GetValue(host) as PlayerInterface;
    }

    #endregion

    #region Pages

    void Draw(MeitouHudContext hud, UiRect r)
    {
        _player = Player();
        if (s_canvas is not { } canvas || _player is null) return;

        _hud = hud;
        float s = canvas.Scale, pad = 10f * s;
        var view = hud.Snapshot.Extra<LoadoutsView>();
        var loadouts = view?.Factions.FirstOrDefault(f => f.Faction == _player.Viewer.Faction)?.Loadouts ?? [];
        int newest = loadouts.Count == 0 ? 0 : loadouts.Max(l => l.Id);
        if (newest > _newest && _newest > 0 || loadouts.All(l => l.Id != _chosen)) Choose(canvas, newest > _newest ? newest : loadouts.FirstOrDefault()?.Id ?? 0);
        _newest = Math.Max(newest, 1);

        int page = canvas.SegmentedSwitch(KitMotion.Id(Scope + 7), new(r.X + pad, r.Y + pad, 260f * s, 26f * s), Pages, _page);
        if (page != _page) canvas.Input.CancelEdit();
        _page = page;

        var body = new UiRect(r.X + pad, r.Y + pad + 36f * s, r.Width - pad * 2, r.Height - pad * 2 - 36f * s);
        if (_page == 0) DrawLoadouts(canvas, loadouts, body, s);
        else DrawPeople(canvas, loadouts, view, body, s);
    }

    void Choose(KitCanvas canvas, int loadout)
    {
        if (canvas.Input.EditingId == NameId) canvas.Input.CancelEdit();
        _deleting = 0;
        _chosen = loadout;
    }

    #endregion

    #region Loadouts

    void DrawLoadouts(KitCanvas canvas, IReadOnlyList<Loadout> loadouts, UiRect r, float s)
    {
        float gap = 10f * s, first = 220f * s, second = 290f * s;
        DrawNames(canvas, loadouts, new(r.X, r.Y, first, r.Height), s);
        if (loadouts.FirstOrDefault(l => l.Id == _chosen) is not { } loadout) return;

        DrawSlots(canvas, loadout, new(r.X + first + gap, r.Y, second, r.Height), s);
        float x = r.X + first + second + gap * 2;
        DrawRule(canvas, loadout, new(x, r.Y, r.X + r.Width - x, r.Height), s);
    }

    void DrawNames(KitCanvas canvas, IReadOnlyList<Loadout> loadouts, UiRect r, float s)
    {
        float h = 26f * s, gap = 5f * s;
        var well = Well(canvas, Text.Of("Loadouts"), new(r.X, r.Y, r.Width, r.Height - (h + gap) * 2), s);
        if (loadouts.Count == 0) canvas.DrawCenteredText(Text.Of("No loadouts yet"), well, 12f * s, canvas.Tokens.GreyedBright);
        DrawList(canvas, LoadoutScrollId, well, loadouts.Count, 28f * s, 4f * s, s, (i, row) =>
        {
            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 8, loadouts[i].Id.ToString()), row, selected: loadouts[i].Id == _chosen);
            DrawText(canvas, loadouts[i].Name, face, 8f * s, 12f * s, ink);
            if (clicked) Choose(canvas, loadouts[i].Id);
        });

        float y = r.Y + r.Height - h * 2 - gap;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 9), new(r.X, y, r.Width, h), Text.Of("New"), fontSize: 11f, uppercase: false))
            Send(new EditLoadout(0, LoadoutChange.Add));
        var lead = _hud.Lead;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 10), new(r.X, y + h + gap, r.Width, h), lead is null ? Text.Of("New from a character's gear")
            : Text.Of("New from {1}'s gear", lead.Name), disabled: lead is null, fontSize: 11f, uppercase: false, tooltip: Text.Of("What the selected character wears now")))
            Send(new EditLoadout(0, LoadoutChange.Add) { Character = lead!.Id, Text = lead.Name });
    }

    void DrawSlots(KitCanvas canvas, Loadout loadout, UiRect r, float s)
    {
        float h = 26f * s, gap = 5f * s;
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, NameId, NameId ^ 1, new(r.X, r.Y, r.Width, 29f * s), loadout.Name, Text.Of("Name"), s, false);
        if (typed.Length == 0 && canvas.Input.EditingId != NameId) canvas.Input.BeginEdit(NameId, "");
        if (typed != loadout.Name && typed.Trim().Length > 0) Send(new EditLoadout(loadout.Id, LoadoutChange.Rename, Text: typed));

        float y = r.Y + 38f * s, height = 46f * s;
        for (int slot = 0; slot < Slots.Count; slot++, y += height + gap)
        {
            var rule = loadout.RuleOf(slot);
            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 11, Slots.Sections[slot]), new(r.X, y, r.Width, height), selected: slot == _slot);
            DrawText(canvas, Slots.Names[slot], new(face.X, face.Y + 3f * s, face.Width, face.Height * 0.5f), 8f * s, 12f * s, ink);
            string says = rule.Mode switch
            {
                SlotMode.Any => Text.Of("Left as it is"),
                SlotMode.Empty => Text.Of("Empty"),
                _ when rule.Items.Count == 0 => Text.Of("Nothing allowed yet"),
                _ => string.Join(", ", rule.Items.Select(a => NameOf(a.Record))),
            };
            DrawText(canvas, says, new(face.X, face.Y + face.Height * 0.5f - 2f * s, face.Width - 8f * s, face.Height * 0.5f), 8f * s, 10.5f * s,
                rule.Mode == SlotMode.Any ? canvas.Tokens.GreyedBright : canvas.Tokens.BrassLight);
            if (!clicked) continue;

            _slot = slot;
            canvas.Input.SetScroll(ItemScrollId, 0);
            canvas.Input.SetScroll(AllowedScrollId, 0);
        }

        y = r.Y + r.Height - h * 2 - gap * 2;
        DrawText(canvas, Text.Of("Best for"), new(r.X, y, 62f * s, h), 2f * s, 12f * s, canvas.Tokens.PaperLight);
        int purpose = canvas.SegmentedSwitch(KitMotion.Id(Scope + 24), new(r.X + 62f * s, y, r.Width - 62f * s, h), Purposes, (int)loadout.For);
        if (purpose != (int)loadout.For) Send(new EditLoadout(loadout.Id, LoadoutChange.For, Value: purpose));

        y = r.Y + r.Height - h;
        float third = (r.Width - gap * 2) / 3;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 12), new(r.X, y, third, h), Text.Of("Automatic"), selected: loadout.Auto, fontSize: 11f, uppercase: false,
            tooltip: Text.Of("Idle characters look for missing or better gear by themselves")))
            Send(new EditLoadout(loadout.Id, LoadoutChange.Auto));
        if (canvas.ForgedButton(KitMotion.Id(Scope + 13), new(r.X + third + gap, y, third, h), Text.Of("Duplicate"), fontSize: 11f, uppercase: false))
            Send(new EditLoadout(loadout.Id, LoadoutChange.Copy));
        bool sure = _deleting == loadout.Id;
        if (!canvas.ForgedButton(KitMotion.Id(Scope + 14), new(r.X + (third + gap) * 2, y, third, h), sure ? Text.Of("Really delete?") : Text.Of("Delete"),
            danger: true, fontSize: 11f, uppercase: false)) return;

        if (sure) Send(new EditLoadout(loadout.Id, LoadoutChange.Remove));
        _deleting = sure ? 0 : loadout.Id;
    }

    void DrawRule(KitCanvas canvas, Loadout loadout, UiRect r, float s)
    {
        var rule = loadout.RuleOf(_slot);
        MeitouPanelHelpers.DrawSectionHeader(canvas, Slots.Names[_slot], new(r.X, r.Y, r.Width, 18f * s), s);
        if (loadout.For == Purpose.Unarmed && Slots.IsWeapon(_slot))
        {
            var none = new UiRect(r.X, r.Y + 23f * s, r.Width, r.Height - 23f * s);
            MeitouPanelHelpers.DrawWarmWell(canvas, none, 4f);
            canvas.DrawCenteredText(Text.Of("A loadout for unarmed fighting has no weapons"), none, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        int mode = canvas.SegmentedSwitch(KitMotion.Id(Scope + 15), new(r.X, r.Y + 23f * s, r.Width, 26f * s), Modes, (int)rule.Mode);
        if (mode != (int)rule.Mode) Send(new EditLoadout(loadout.Id, LoadoutChange.Mode, _slot, Value: mode));

        float top = 56f * s, half = MathF.Round((r.Height - top) * 0.48f);
        var well = new UiRect(r.X, r.Y + top, r.Width, half);
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        if (rule.Items.Count == 0) canvas.DrawCenteredText(Text.Of("Pick the allowed items below. The best one found is worn"), well, 12f * s, canvas.Tokens.GreyedBright);
        DrawList(canvas, AllowedScrollId, well, rule.Items.Count, 32f * s, 4f * s, s, (i, row) => DrawAllowed(canvas, loadout, rule.Items[i], row, s));

        DrawItems(canvas, loadout, rule, new(r.X, r.Y + top + half + 10f * s, r.Width, r.Height - top - half - 10f * s), s);
    }

    void DrawAllowed(KitCanvas canvas, Loadout loadout, Allowed item, UiRect row, float s)
    {
        canvas.Renderer.Rect(row, UiTokens.Rgba(38, 32, 26, 0.9f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
        float right = row.X + row.Width - 5f * s, y = row.Y + 4f * s, h = row.Height - 8f * s;
        void Change(LoadoutChange change, int by) => Send(new EditLoadout(loadout.Id, change, _slot, item.Record, by));

        right -= 24f * s;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 16, item.Record), new(right, y, 24f * s, h), "x", danger: true, fontSize: 11f, uppercase: false, tooltip: Text.Of("Remove")))
            Change(LoadoutChange.Forbid, 0);
        if (Wearables[SlotType].FirstOrDefault(w => w.Record == item.Record) is { Type: var type } && ShopQuality.HasQuality(type))
        {
            var names = type == FcsRecordType.Weapon ? WeaponGrades : Grades;
            right -= 137f * s;
            int max = canvas.StepperPill(KitMotion.Id(Scope + 17, item.Record), new(right, y, 132f * s, h), names[item.Max], item.Max > item.Min, item.Max < Allowed.Best,
                Text.Of("Highest quality"), false);
            if (max != 0) Change(LoadoutChange.MaxGrade, max);
            right -= 18f * s;
            DrawText(canvas, Text.Of("to"), new(right, row.Y, 18f * s, row.Height), 1f * s, 11f * s, canvas.Tokens.GreyedBright);
            right -= 135f * s;
            int min = canvas.StepperPill(KitMotion.Id(Scope + 18, item.Record), new(right, y, 132f * s, h), names[item.Min], item.Min > 0, item.Min < item.Max,
                Text.Of("Lowest quality"), false);
            if (min != 0) Change(LoadoutChange.MinGrade, min);
        }

        float x = DrawIcon(canvas, item.Record, row, s);
        DrawText(canvas, NameOf(item.Record), new(x, row.Y, right - 6f * s - x, row.Height), 0, 12f * s, canvas.Tokens.PaperLight);
    }

    void DrawItems(KitCanvas canvas, Loadout loadout, SlotRule rule, UiRect r, float s)
    {
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, ItemSearchId, ItemSearchId ^ 1, new(r.X, r.Y, r.Width, 29f * s), _itemSearch, Text.Of("Search an item to allow"), s);
        if (typed != _itemSearch) canvas.Input.SetScroll(ItemScrollId, 0);
        _itemSearch = typed;

        var well = new UiRect(r.X, r.Y + 35f * s, r.Width, r.Height - 35f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        var (width, height) = InventoryCommands.SectionSize(Slots.Sections[_slot]);
        bool cells = InventoryCommands.LiesInCells(Slots.Sections[_slot]);
        var rows = Wearables[SlotType].Where(w => (!cells || w.Width <= width && w.Height <= height)
            && rule.Items.All(a => a.Record != w.Record) && w.Name.Contains(_itemSearch.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (rows.Count == 0) canvas.DrawCenteredText(Text.Of("No matches"), well, 12f * s, canvas.Tokens.GreyedBright);
        DrawList(canvas, ItemScrollId, well, rows.Count, 28f * s, 4f * s, s, (i, row) =>
        {
            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 19, rows[i].Record), row);
            float x = DrawIcon(canvas, rows[i].Record, face, s);
            DrawText(canvas, rows[i].Name, new(x, face.Y, face.X + face.Width - x, face.Height), 0, 12f * s, ink);
            if (clicked) Send(new EditLoadout(loadout.Id, LoadoutChange.Allow, _slot, rows[i].Record));
        });
    }

    #endregion

    #region Characters

    void DrawPeople(KitCanvas canvas, IReadOnlyList<Loadout> loadouts, LoadoutsView? view, UiRect r, float s)
    {
        float h = 26f * s;
        var people = _hud.Snapshot.Characters.Where(c => c.Faction == _player!.Viewer.Faction).OrderBy(c => c.Name).ThenBy(c => c.Id.Slot).ToArray();
        var well = Well(canvas, Text.Of("Characters"), new(r.X, r.Y, r.Width, r.Height - h - 8f * s), s);
        string[] names = [Text.Of("No loadout"), .. loadouts.Select(l => l.Name)];
        DrawList(canvas, PeopleScrollId, well, people.Length, 34f * s, 4f * s, s, (i, row) =>
        {
            var person = people[i];
            string key = person.Id.Slot.ToString();
            var has = view?.Assigned.FirstOrDefault(a => a.Character == person.Id);
            canvas.Renderer.Rect(row, UiTokens.Rgba(38, 32, 26, 0.9f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
            float y = row.Y + 5f * s, height = row.Height - 10f * s;
            DrawText(canvas, person.Name, new(row.X, row.Y, 200f * s, row.Height), 8f * s, 12.5f * s, canvas.Tokens.PaperLight);

            int at = has is null ? -1 : loadouts.ToList().FindIndex(l => l.Id == has.Loadout);
            canvas.Dropdown(KitMotion.Id(Scope + 20, key), new(row.X + 210f * s, y, 230f * s, height), names, at + 1,
                pick => Send(new AssignLoadout(person.Id, pick == 0 ? 0 : loadouts[pick - 1].Id)));
            if (has is null) return;

            var (text, colour) = StateOf(canvas, has);
            DrawText(canvas, text, new(row.X + 452f * s, row.Y, row.Width - 580f * s, row.Height), 0, 11.5f * s, colour);
            if (canvas.ForgedButton(KitMotion.Id(Scope + 21, key), new(row.X + row.Width - 115f * s, y, 110f * s, height), has.Busy ? Text.Of("Stop") : Text.Of("Equip now"),
                selected: has.Busy, fontSize: 11f, uppercase: false)) Send(new EquipLoadout(person.Id, has.Busy));
        });

        string[] gives = [Text.Of("Give everyone..."), .. names];
        canvas.Dropdown(KitMotion.Id(Scope + 23), new(r.X + 190f * s, r.Y + r.Height - h, 230f * s, h), gives, 0, pick =>
        {
            foreach (var person in pick == 0 ? [] : people) Send(new AssignLoadout(person.Id, pick == 1 ? 0 : loadouts[pick - 2].Id));
        });
        if (canvas.ForgedButton(KitMotion.Id(Scope + 22), new(r.X, r.Y + r.Height - h, 180f * s, h), Text.Of("Equip everyone now"), disabled: view is null or { Assigned.Count: 0 },
            fontSize: 11f, uppercase: false))
            foreach (var person in people)
                if (view!.Assigned.Any(a => a.Character == person.Id && !a.Busy)) Send(new EquipLoadout(person.Id, false));
    }

    static (string Text, Vector4 Colour) StateOf(KitCanvas canvas, AssignedView has)
    {
        if (has.Busy) return (Text.Of("Changing gear"), canvas.Tokens.BrassLight);
        if (has.Wrong == 0) return (Text.Of("Equipped"), canvas.Tokens.Main);

        string slots = string.Join(", ", Enumerable.Range(0, Slots.Count).Where(i => (has.Wrong & 1 << i) != 0).Select(i => Slots.Names[i]));

        return (has.Last switch
        {
            Outcome.Stopped => Text.Of("Stopped, still to change: {1}", slots),
            Outcome.Unable => Text.Of("Could not change now: {1}", slots),
            Outcome.NoRoom => Text.Of("Cannot take off or store the old gear: {1}", slots),
            Outcome.Done => Text.Of("Not found: {1}", slots),
            _ => Text.Of("To change: {1}", slots),
        }, canvas.Tokens.BadBright);
    }

    #endregion

    #region Items

    int SlotType => InventoryCommands.SectionSlot(Slots.Sections[_slot]) ?? -1;

    ILookup<int, Wearable> Wearables => _wearables ??= FindWearables();

    ILookup<int, Wearable> FindWearables()
    {
        var types = Slots.Sections.Select(x => InventoryCommands.SectionSlot(x) ?? -1).ToHashSet();
        FcsRecordType[] kinds = [FcsRecordType.Weapon, FcsRecordType.Crossbow, FcsRecordType.Armour, FcsRecordType.Item, FcsRecordType.Container];

        return kinds.SelectMany(k => context.Data.OfType(k)).Select(r => context.Population.Items.Create(r.StringId))
            .Where(i => i is { AttachSlot: not (int)AttachSlot.None, Width: > 0 } && types.Contains(i.AttachSlot) && i.Name.Length > 0
                && !Hidden(i.Record) && (i.AttachSlot != (int)AttachSlot.Weapon || i.Type is FcsRecordType.Weapon or FcsRecordType.Crossbow))
            .Select(i => new Wearable(i!.Record, i.ShownName(), i.Type, i.AttachSlot, i.Width, i.Height))
            .OrderBy(w => w.Name, StringComparer.CurrentCulture).ToLookup(w => w.Slot);
    }

    /// <summary>
    /// What the data keeps among the clothes but nobody chooses: the animals' own weapons, haircuts drawn as hats, and shackles.
    /// </summary>
    bool Hidden(string record) => context.Data.Find(record) is not { } r || r.Name.StartsWith('_') || r.Name == "REFERENCE" || r.Name.Contains("attachment", StringComparison.OrdinalIgnoreCase)
        || r.Name.Contains("shackles", StringComparison.OrdinalIgnoreCase);

    string NameOf(string record) => Wearables.SelectMany(w => w).FirstOrDefault(w => w.Record == record)?.Name ?? record;

    /// <summary>
    /// Draws an item's picture at the left of a row; answers where its text starts.
    /// </summary>
    float DrawIcon(KitCanvas canvas, string record, UiRect row, float s)
    {
        MeitouPanelHelpers.TryDrawItemIcon(canvas, _player!, record, "", "", new(row.X + 6f * s, row.Y + 3f * s, 40f * s, row.Height - 6f * s));

        return row.X + 54f * s;
    }

    #endregion

    #region Parts

    /// <summary>
    /// Draws a header and an empty well under it; answers the well.
    /// </summary>
    static UiRect Well(KitCanvas canvas, string caption, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawSectionHeader(canvas, caption, new(r.X, r.Y, r.Width, 18f * s), s);
        var well = new UiRect(r.X, r.Y + 23f * s, r.Width, MathF.Max(0, r.Height - 23f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);

        return well;
    }

    /// <summary>
    /// Draws the rows of a scrolled list that show; one partly out of it takes the pointer only inside.
    /// </summary>
    static void DrawList(KitCanvas canvas, ulong scrollId, UiRect well, int count, float height, float gap, float s, Action<int, UiRect> draw)
    {
        float pad = 6f * s;
        var inner = new UiRect(well.X + pad, well.Y + pad, well.Width - pad * 2 - 8f * s, MathF.Max(0, well.Height - pad * 2));
        float content = count * (height + gap);
        float scroll = canvas.Input.Scroll(scrollId, well, content, viewHeight: inner.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(inner);
        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow |= !inner.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        for (int i = 0; i < count; i++)
        {
            var row = new UiRect(inner.X, inner.Y + i * (height + gap) - scroll, inner.Width, height);
            if (row.Y + row.Height >= inner.Y && row.Y <= inner.Y + inner.Height) draw(i, row);
        }

        canvas.Input.BlockedByWindow = blocked;
        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, well, content, inner.Height, insetRight: 3f, padY: 5f);
    }

    static void DrawText(KitCanvas canvas, string text, UiRect r, float inset, float size, Vector4 colour) =>
        canvas.Renderer.DrawText(canvas.Renderer.FitText(text, MathF.Max(0, r.Width - inset), size), r.X + inset,
            r.Y + (r.Height - canvas.Renderer.LineHeight(size)) * 0.5f, size, colour);

    #endregion
}
