using System.Numerics;
using ColonyWindow;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Editor;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Trading;

namespace LoadoutManager;

/// <summary>
/// The window's page of characters: by squad, what each fights best with, its loadout, what it wears in every slot, and what is still to change.
/// </summary>
sealed class PeoplePage(ModContext context)
{
    /// <summary>
    /// Keeps the ids of this page's widgets apart from the game's and the other page's.
    /// </summary>
    const uint Scope = 0x4C4D_1000u;

    static readonly ulong SearchId = KitMotion.Id(Scope + 1);
    static readonly ulong ScrollId = KitMotion.Id(Scope + 2);

    /// <summary>
    /// The height of a row and the widths of its name, loadout, slot and button, at scale 1.
    /// </summary>
    const float RowHeight = 44f, NameWidth = 178f, LoadoutWidth = 168f, SlotWidth = 45f, ButtonWidth = 78f;

    static readonly string[] Orders = ["By squad", "By name", "By fighting skill"];

    /// <summary>
    /// The situations, and a character's state in each.
    /// </summary>
    static readonly string[] Situations = ["Work", "War", "Travel"], At = ["At work", "At war", "Travelling"];

    /// <summary>
    /// The colours of the game's six grades, worst to best.
    /// </summary>
    static readonly Vector4[] GradeColours =
    [
        UiTokens.Rgba(102, 102, 102, 1), UiTokens.Rgba(150, 128, 104, 1), UiTokens.Rgba(217, 204, 191, 1),
        UiTokens.Rgba(64, 153, 179, 1), UiTokens.Rgba(102, 220, 120, 1), UiTokens.Rgba(236, 206, 60, 1),
    ];

    /// <summary>
    /// How a character stands with its loadout.
    /// </summary>
    enum Stand
    {
        None,
        ToChange,
        Equipped,
    }

    /// <summary>
    /// A character with what its row says; <paramref name="Has"/> is null for one without a loadout.
    /// </summary>
    sealed record Line(CharacterSnapshot Who, PersonView? Person, AssignedView? Has)
    {
        public Stand Stand => Has is null or { Loadout: 0 } ? Stand.None : Has.Wrong == 0 ? Stand.Equipped : Stand.ToChange;
    }

    string _search = "";

    /// <summary>
    /// What the list is narrowed to, null for everyone, and its order.
    /// </summary>
    Stand? _stand;
    int _order;

    /// <summary>
    /// The situation whose loadouts the list shows and gives.
    /// </summary>
    Situation _for;

    /// <summary>
    /// The items worn as the inventory shows them; null for one the data does not have.
    /// </summary>
    readonly Dictionary<WornView, InventoryItemView?> _items = [];

    /// <summary>
    /// Stops typing in the search box.
    /// </summary>
    public static void Leave(KitCanvas canvas)
    {
        if (canvas.Input.EditingId == SearchId) canvas.Input.CancelEdit();
    }

    /// <summary>
    /// Draws the page.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, IReadOnlyList<Loadout> loadouts, LoadoutsView? view, UiRect r, float s,
        Action<SimCommand> send)
    {
        var has = view?.Assigned.ToDictionary(a => a.Character) ?? [];
        var people = view?.People.ToDictionary(p => p.Character) ?? [];
        var lines = snapshot.Characters.Where(c => c.Faction == player.Viewer.Faction && (!c.Animal || has.ContainsKey(c.Id)) && Colony.Shows(snapshot, c.Id))
            .Select(c => new Line(c, people.GetValueOrDefault(c.Id), has.GetValueOrDefault(c.Id))).ToArray();
        var shown = lines.Where(l => (_stand is not { } stand || l.Stand == stand) && Matches(l, loadouts)).ToArray();

        float h = 26f * s, gap = 8f * s;
        DrawHead(canvas, lines, r with { Height = h }, s);
        var well = new UiRect(r.X, r.Y + h + gap, r.Width, r.Height - (h + gap) * 2);
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        if (shown.Length == 0) canvas.DrawCenteredText(Text.Of("No matches"), well, 12f * s, canvas.Tokens.GreyedBright);

        var rows = Rows(snapshot, shown);
        KitParts.DrawList(canvas, ScrollId, well, rows.Count, RowHeight * s, 4f * s, s, (i, row) =>
        {
            if (rows[i].Line is { } line) DrawLine(canvas, player, line, loadouts, row, s, send);
            else DrawSquad(canvas, rows[i].Squad, rows[i].Members, row with { Y = row.Y + 14f * s, Height = row.Height - 14f * s }, s, send);
        });

        DrawFoot(canvas, shown, loadouts, r with { Y = r.Y + r.Height - h, Height = h }, s, send);
    }

    bool Matches(Line line, IReadOnlyList<Loadout> loadouts)
    {
        string text = _search.Trim();
        bool Has(string? name) => name?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;

        return text.Length == 0 || Has(line.Who.Name) || Has(loadouts.FirstOrDefault(l => l.Id == line.Has?.Loadouts[(int)_for])?.Name)
            || line.Person is { } person && (Has(SkillName(person)) || person.Worn.Any(w => Has(ItemOf(w)?.Name)));
    }

    /// <summary>
    /// The rows in the order chosen; by squad each squad starts with a row of its name.
    /// </summary>
    List<(string Squad, Line? Line, Line[] Members)> Rows(WorldSnapshot snapshot, Line[] lines)
    {
        if (_order != 0)
            return [.. lines.OrderByDescending(l => _order == 2 ? l.Person?.Level ?? 0 : 0).ThenBy(l => l.Who.Name, StringComparer.CurrentCulture).ThenBy(l => l.Who.Id.Slot)
                .Select(l => ("", (Line?)l, Array.Empty<Line>()))];

        var left = lines.ToDictionary(l => l.Who.Id);
        var rows = new List<(string, Line?, Line[])>();
        foreach (var squad in snapshot.PlayerSquads.Concat(snapshot.IndependentSquads))
        {
            var members = new List<Line>();
            foreach (var id in squad.Members)
                if (left.Remove(id, out var member)) members.Add(member);
            if (members.Count == 0) continue;

            rows.Add((Text.Of("{1} ({2})", squad.Name, members.Count), null, [.. members]));
            rows.AddRange(members.Select(m => ("", (Line?)m, Array.Empty<Line>())));
        }

        if (left.Count == 0) return rows;

        if (rows.Count > 0) rows.Add((Text.Of("Others ({1})", left.Count), null, [.. left.Values]));
        rows.AddRange(lines.Where(l => left.ContainsKey(l.Who.Id)).Select(l => ("", (Line?)l, Array.Empty<Line>())));

        return rows;
    }

    void DrawHead(KitCanvas canvas, Line[] lines, UiRect r, float s)
    {
        float gap = 6f * s, search = 200f * s, order = 140f * s, situation = 216f * s;
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, SearchId, SearchId ^ 1, r with { Width = search }, _search, Text.Of("Name, skill, item or loadout"), s);
        if (typed != _search) canvas.Input.SetScroll(ScrollId, 0);
        _search = typed;

        var pick = new UiRect(r.X + search + gap, r.Y, situation, r.Height);
        _for = (Situation)canvas.SegmentedSwitch(KitMotion.Id(Scope + 9), pick, [.. Situations.Select(n => Text.Of(n))], (int)_for);
        if (canvas.Input.Hovers(pick)) canvas.Input.SetTooltip(pick, Text.Of("The situation whose loadouts you give below. One without its own uses the loadout for work"));
        search += gap + situation;

        (Stand? Stand, string Name)[] filters = [(null, Text.Of("All")), (Stand.None, Text.Of("No loadout")), (Stand.ToChange, Text.Of("To change")), (Stand.Equipped, Text.Of("Equipped"))];
        float width = (r.Width - search - order - gap * (filters.Length + 1)) / filters.Length;
        for (int i = 0; i < filters.Length; i++)
        {
            var (stand, name) = filters[i];
            int count = lines.Count(l => stand is null || l.Stand == stand);
            if (!canvas.ForgedButton(KitMotion.Id(Scope + 3, i), new(r.X + search + gap + i * (width + gap), r.Y, width, r.Height), Text.Of("{1} ({2})", name, count),
                selected: _stand == stand, fontSize: 11.5f, uppercase: false)) continue;

            _stand = stand;
            canvas.Input.SetScroll(ScrollId, 0);
        }

        canvas.Dropdown(KitMotion.Id(Scope + 4), new(r.X + r.Width - order, r.Y, order, r.Height), Orders, _order, chosen => _order = chosen);
    }

    /// <summary>
    /// Draws a squad's name with a button for each situation, which puts all of it in that.
    /// </summary>
    static void DrawSquad(KitCanvas canvas, string name, Line[] members, UiRect r, float s, Action<SimCommand> send)
    {
        KitParts.DrawText(canvas, name, r, 4f * s, 13f * s, canvas.Tokens.BrassLight);
        DrawSituations(canvas, name, members, new(r.X + r.Width - 230f * s, r.Y + 2f * s, 224f * s, r.Height - 6f * s), s, send);
    }

    /// <summary>
    /// Draws a button for each situation, lit when all who have loadouts are in it.
    /// </summary>
    static void DrawSituations(KitCanvas canvas, string key, Line[] members, UiRect r, float s, Action<SimCommand> send)
    {
        var dressed = members.Where(m => m.Has is not null).ToArray();
        float width = r.Width / Situations.Length;
        for (int i = 0; i < Situations.Length; i++)
        {
            var situation = (Situation)i;
            if (!canvas.ForgedButton(KitMotion.Id(Scope + 10 + (uint)i, key), new(r.X + i * width, r.Y, width - 4f * s, r.Height), Text.Of(Situations[i]), disabled: dressed.Length == 0,
                selected: dressed.Length > 0 && dressed.All(m => m.Has!.Now == situation), fontSize: 11f, uppercase: false,
                tooltip: Text.Of("Everyone here with a loadout puts on the one for this situation"))) continue;

            foreach (var member in dressed) send(new SwitchSituation(member.Who.Id, situation));
        }
    }

    void DrawLine(KitCanvas canvas, PlayerInterface player, Line line, IReadOnlyList<Loadout> loadouts, UiRect row, float s, Action<SimCommand> send)
    {
        string key = line.Who.Id.Slot.ToString();
        canvas.Renderer.Rect(row, UiTokens.Rgba(38, 32, 26, 0.9f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        float x = row.X, half = row.Height * 0.5f;
        KitParts.DrawText(canvas, line.Who.Name, new(x, row.Y + 3f * s, NameWidth * s, half - 2f * s), 8f * s, 13f * s, canvas.Tokens.PaperLight);
        if (line.Person is { Level: > 0 } person)
        {
            var under = new UiRect(x, row.Y + half - 1f * s, NameWidth * s, half - 2f * s);
            KitParts.DrawText(canvas, Text.Of("{1} {2}", SkillName(person), person.Level), under, 8f * s, 11f * s, canvas.Tokens.GreyedBright);
            if (canvas.Input.Hovers(under)) canvas.Input.SetTooltip(under, Text.Of("Best weapon skill. Attack {1}, defence {2}, strength {3}, toughness {4}", person.Attack, person.Defence,
                person.Strength, person.Toughness));
        }

        x += NameWidth * s;
        var situation = _for;
        int at = line.Has is null ? -1 : loadouts.ToList().FindIndex(l => l.Id == line.Has.Loadouts[(int)_for]);
        canvas.Dropdown(KitMotion.Id(Scope + 5, key), new(x, row.Y + 9f * s, LoadoutWidth * s, row.Height - 18f * s), [NoneOf(_for), .. loadouts.Select(l => l.Name)], at + 1,
            pick => send(new AssignLoadout(line.Who.Id, pick == 0 ? 0 : loadouts[pick - 1].Id, situation)));
        x += (LoadoutWidth + 10f) * s;

        for (int slot = 0; slot < Slots.Count; slot++, x += SlotWidth * s)
            DrawSlot(canvas, player, line, slot, new(x, row.Y + 3f * s, (SlotWidth - 3f) * s, row.Height - 6f * s), s);
        x += 8f * s;

        float right = row.X + row.Width - 6f * s;
        if (line.Has is not { Loadout: not 0 } has)
        {
            KitParts.DrawText(canvas, Text.Of("No loadout"), row with { X = x, Width = right - x }, 0, 11.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        right -= ButtonWidth * s;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 6, key), new(right, row.Y + 9f * s, ButtonWidth * s, row.Height - 18f * s), has.Busy ? Text.Of("Stop") : Text.Of("Equip now"),
            selected: has.Busy, fontSize: 11f, uppercase: false)) send(new EquipLoadout(line.Who.Id, has.Busy));

        var (says, colour) = StateOf(canvas, has);
        if (has.Now != Situation.Work || has.Loadouts.Count(l => l != 0) > 1) says = Text.Of("{1}. {2}", Text.Of(At[(int)has.Now]), says);
        var state = row with { X = x, Width = right - 6f * s - x };
        var parts = canvas.Renderer.WrapText(says, state.Width, 11f * s).ToArray();
        float height = 15f * s, y = row.Y + (row.Height - height * Math.Min(2, parts.Length)) * 0.5f;
        for (int i = 0; i < Math.Min(2, parts.Length); i++)
            KitParts.DrawText(canvas, i == 1 && parts.Length > 2 ? parts[1] + "..." : parts[i], new(x, y + i * height, state.Width, height), 0, 11f * s, colour);
        if (parts.Length > 2 && canvas.Input.Hovers(state)) canvas.Input.SetTooltip(state, says);
    }

    /// <summary>
    /// Draws what is worn in a slot: the item with a line in its quality's colour under it, on red where the loadout wants something else. A slot closed to the
    /// character has no well, only a cross.
    /// </summary>
    void DrawSlot(KitCanvas canvas, PlayerInterface player, Line line, int slot, UiRect r, float s)
    {
        bool wrong = line.Has is { Loadout: not 0 } has && (has.Wrong & 1 << slot) != 0;
        var worn = line.Person?.Worn.FirstOrDefault(w => w.Slot == slot);
        if (!wrong && worn is null && line.Person is { } person && (person.Closed & 1 << slot) != 0)
        {
            canvas.Renderer.Rect(r, UiTokens.Rgba(18, 15, 12, 0.2f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
            canvas.DrawCenteredText("X", r, 18f * s, canvas.Tokens.GreyedBright);
            if (canvas.Input.Hovers(r)) canvas.Input.SetTooltip(r, Text.Of("{1}: closed to this character by its race or limbs", Slots.Names[slot]));
            return;
        }

        canvas.Renderer.Rect(r, wrong ? UiTokens.Rgba(110, 38, 26, 0.75f) : UiTokens.Rgba(18, 15, 12, 0.75f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        if (worn is null || ItemOf(worn) is not { } item)
        {
            if (canvas.Input.Hovers(r)) canvas.Input.SetTooltip(r, wrong ? Text.Of("{1}: empty, to change", Slots.Names[slot]) : Text.Of("{1}: empty", Slots.Names[slot]));
            return;
        }

        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, item.Material, item.Colour, new(r.X + 2f * s, r.Y + 2f * s, r.Width - 4f * s, r.Height - 8f * s));
        if (worn.Grade >= 0) canvas.Renderer.Rect(new(r.X + 3f * s, r.Y + r.Height - 5f * s, r.Width - 6f * s, 3f * s), GradeColours[Math.Min(worn.Grade, GradeColours.Length - 1)], 1f * s);
        canvas.Input.SetItemTooltip(r, wrong ? Text.Of("{1}, to change", item.Name) : item.Name, item);
    }

    void DrawFoot(KitCanvas canvas, Line[] shown, IReadOnlyList<Loadout> loadouts, UiRect r, float s, Action<SimCommand> send)
    {
        var ready = shown.Where(l => l.Has is { Busy: false, Loadout: not 0 }).ToArray();
        if (canvas.ForgedButton(KitMotion.Id(Scope + 7), r with { Width = 200f * s }, Text.Of("Equip those shown ({1})", ready.Length), disabled: ready.Length == 0, fontSize: 11f,
            uppercase: false))
            foreach (var line in ready) send(new EquipLoadout(line.Who.Id, false));

        string[] gives = [Text.Of("Give those shown ({1})...", shown.Length), NoneOf(_for), .. loadouts.Select(l => l.Name)];
        var situation = _for;
        canvas.Dropdown(KitMotion.Id(Scope + 8), new(r.X + 210f * s, r.Y, 230f * s, r.Height), gives, 0, pick =>
        {
            foreach (var line in pick == 0 ? [] : shown) send(new AssignLoadout(line.Who.Id, pick == 1 ? 0 : loadouts[pick - 2].Id, situation));
        });

        KitParts.DrawText(canvas, Text.Of("Switch those shown to"), new(r.X + r.Width - 390f * s, r.Y, 156f * s, r.Height), 0, 12f * s, canvas.Tokens.PaperLight);
        DrawSituations(canvas, "", shown, new(r.X + r.Width - 230f * s, r.Y, 224f * s, r.Height), s, send);
    }

    static (string Text, Vector4 Colour) StateOf(KitCanvas canvas, AssignedView has)
    {
        if (has.Busy) return (Text.Of("Changing gear"), canvas.Tokens.BrassLight);
        if (has.Wrong == 0) return (Text.Of("Equipped"), canvas.Tokens.Main);

        string slots = string.Join(", ", Enumerable.Range(0, Slots.Count).Where(i => (has.Wrong & 1 << i) != 0).Select(i => Slots.Names[i])
            .Concat((has.Wrong & Supplies.Bit) != 0 ? [Text.Of("Carry")] : []));

        return (has.Last switch
        {
            Outcome.Stopped => Text.Of("Stopped, still to change: {1}", slots),
            Outcome.Unable => Text.Of("Could not change now: {1}", slots),
            Outcome.NoRoom => Text.Of("Cannot take off or store the old gear: {1}", slots),
            Outcome.Done => Text.Of("Not found: {1}", slots),
            _ => Text.Of("To change: {1}", slots),
        }, canvas.Tokens.BadBright);
    }

    /// <summary>
    /// What a situation without a loadout of its own is called.
    /// </summary>
    static string NoneOf(Situation situation) => situation == Situation.Work ? Text.Of("No loadout") : Text.Of("As for work");

    /// <summary>
    /// A person's best weapon skill; the game's own list of names leaves polearms out.
    /// </summary>
    static string SkillName(PersonView person) =>
        (StatsEnumerated)person.Skill == StatsEnumerated.Polearms ? Text.Of("Polearms") : EditorRaceStats.EditorStatName((StatsEnumerated)person.Skill);

    /// <summary>
    /// A worn item as the inventory shows it, made again from what the snapshot tells of it.
    /// </summary>
    InventoryItemView? ItemOf(WornView worn)
    {
        if (_items.TryGetValue(worn, out var known)) return known;

        var item = context.Population.Items.Create(worn.Record, 1, worn.Quality);
        if (item is not null) (item.Level, item.MaterialId, item.CompanyId, item.ColourId) = (worn.Level, worn.Material, worn.Company, worn.Colour);

        return _items[worn] = item is null ? null : InventoryItemView.Of(0, item);
    }
}
