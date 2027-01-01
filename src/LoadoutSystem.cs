using System.Text;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace LoadoutManager;

/// <summary>
/// Keeps the players' loadouts and who has which, and sees the errands through. Changed in the serial phases only.
/// </summary>
sealed class LoadoutSystem : IPausedCommandHandler, ISnapshotSource, IModSaveData, IStateHashed, IDitchItemFilter
{
    /// <summary>
    /// The version of the save data's layout.
    /// </summary>
    const int SaveVersion = 3;

    /// <summary>
    /// The layout before loadouts had things carried.
    /// </summary>
    const int WornOnlyVersion = 1;

    /// <summary>
    /// The layout before a character had a loadout for each situation.
    /// </summary>
    const int OneEachVersion = 2;

    /// <summary>
    /// The most loadouts a faction has.
    /// </summary>
    const int Most = 100;

    /// <summary>
    /// Ticks between two looks at what the characters wear, for the window: one second of game time.
    /// </summary>
    const int LookEvery = 30;

    /// <summary>
    /// Ticks between two looks of an idle character for something better: ten seconds of game time, and a hundred after a try that failed.
    /// </summary>
    const int TryEvery = 300, RetryAfter = 3000;

    /// <summary>
    /// The least ticks between two times a character leaves its work for what it carries: an hour of game time.
    /// </summary>
    const int WorkFor = 1800;

    /// <summary>
    /// A character's loadouts by situation, 0 for none, the situation it is in, the errand it is on, how the last one ended, and from when it may look for something better by itself.
    /// </summary>
    sealed class Wearer
    {
        public int[] Loadouts = new int[(int)Situation.Travel + 1];
        public Situation Now;
        public Errand? Errand;
        public Outcome Last;
        public long NextTry;

        /// <summary>
        /// The loadout in force: that of the situation, or that for work where there is none.
        /// </summary>
        public int Loadout => Loadouts[(int)Now] is not 0 and var own ? own : Loadouts[(int)Situation.Work];
    }

    /// <summary>
    /// The loadouts, by the player faction's place in the world's roster.
    /// </summary>
    readonly SortedDictionary<int, List<Loadout>> _loadouts = [];

    /// <summary>
    /// The characters with a loadout, by their lasting id.
    /// </summary>
    readonly SortedDictionary<ulong, Wearer> _wearers = [];

    /// <summary>
    /// Commands that came while no lasting id could be given (between a save made in pause and the next tick), applied at the next inputs.
    /// </summary>
    readonly List<SimCommand> _waiting = [];

    /// <summary>
    /// The view last published; null when something may have changed since.
    /// </summary>
    LoadoutsView? _view;

    #region Commands

    /// <inheritdoc/>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        SimCommand[] all = [.. _waiting, .. commands];
        _waiting.Clear();
        foreach (var command in all) Apply(world, command);

        if (world.Tick % LookEvery == 0) _view = null;
        SeeThrough(world);
    }

    /// <summary>
    /// Carries out one of the mod's commands; any other is left alone.
    /// </summary>
    void Apply(World world, SimCommand command)
    {
        if (command is not (EditLoadout or AssignLoadout or EquipLoadout or SwitchSituation)) return;

        _view = null;
        if (world.Players.SeatOf(command) is not { } seat || RosterPlace(world, seat.Faction) is not (>= 0 and var place)) return;

        if (!_loadouts.TryGetValue(place, out var loadouts)) _loadouts[place] = loadouts = [];
        if (command is EditLoadout edit)
        {
            Edit(world, seat, loadouts, edit);
            return;
        }

        var character = command switch
        {
            AssignLoadout assign => assign.Character,
            EquipLoadout equips => equips.Character,
            _ => ((SwitchSituation)command).Character,
        };
        if (Member(world, seat, character) is not { } cold) return;
        if (cold.LastingId.Value == 0 && !GiveId(world, character))
        {
            _waiting.Add(command);
            return;
        }

        var wearer = _wearers.GetValueOrDefault(cold.LastingId.Value);
        if (command is AssignLoadout to)
        {
            if (to.Situation <= Situation.Travel) Assign(cold.LastingId.Value, wearer, to.Situation, loadouts.Exists(l => l.Id == to.Loadout) ? to.Loadout : 0);
        }
        else if (command is SwitchSituation change)
        {
            if (wearer is not null && change.Situation <= Situation.Travel) Switch(wearer, change.Situation);
        }
        else if (command is EquipLoadout equip && wearer is not null)
        {
            wearer.Errand = equip.Stop ? null : new();
            wearer.Last = equip.Stop ? Outcome.Stopped : Outcome.None;
            if (equip.Stop) wearer.NextTry = world.Tick + RetryAfter;
        }
    }

    /// <summary>
    /// Gives a character a loadout for a situation; one left without any is no longer looked after.
    /// </summary>
    void Assign(ulong id, Wearer? wearer, Situation situation, int loadout)
    {
        if (wearer is null && loadout == 0) return;

        wearer ??= _wearers[id] = new();
        int had = wearer.Loadout;
        wearer.Loadouts[(int)situation] = loadout;
        if (wearer.Loadout != had) (wearer.Errand, wearer.Last, wearer.NextTry) = (null, Outcome.None, 0);
        if (wearer.Loadouts.All(l => l == 0)) _wearers.Remove(id);
    }

    /// <summary>
    /// Puts a character in another situation, and sends it to change into the loadout for it.
    /// </summary>
    static void Switch(Wearer wearer, Situation situation)
    {
        int had = wearer.Loadout;
        wearer.Now = situation;
        if (wearer.Loadout == had && wearer.Errand is not null) return;

        (wearer.Errand, wearer.Last, wearer.NextTry) = (wearer.Loadout == 0 ? null : new(), Outcome.None, 0);
    }

    static bool GiveId(World world, CharacterId character)
    {
        try
        {
            world.LastingIds.GetOrGive(character);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// A character of the seat's faction; null for any other.
    /// </summary>
    static CharacterCold? Member(World world, PlayerSeat seat, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { } cold && seat.Faction.Includes(cold) ? cold : null;

    /// <summary>
    /// A player faction's place in the roster; -1 for none.
    /// </summary>
    static int RosterPlace(World world, PlayerFaction? faction)
    {
        for (int i = 0; faction is not null && i < world.Players.Factions.Count; i++)
            if (ReferenceEquals(world.Players.Factions[i], faction)) return i;

        return -1;
    }

    void Edit(World world, PlayerSeat seat, List<Loadout> loadouts, EditLoadout edit)
    {
        int at = loadouts.FindIndex(l => l.Id == edit.Loadout), next = loadouts.Count == 0 ? 1 : loadouts.Max(l => l.Id) + 1;
        if (edit.Change == LoadoutChange.Add)
        {
            if (loadouts.Count >= Most) return;

            string name = edit.Text.Length > 0 ? Shortened(edit.Text) : Text.Of("Loadout {1}", next);
            loadouts.Add(Member(world, seat, edit.Character)?.Inventory is { } worn ? Loadout.Of(next, name, worn) : Loadout.New(next, name));
            return;
        }

        if (at < 0 || (uint)edit.Slot >= Slots.Count) return;

        var loadout = loadouts[at];
        foreach (var (_, wearer) in WearersOf(world, seat.Faction, loadout.Id)) wearer.NextTry = 0;

        var rule = loadout.Rules[edit.Slot];
        switch (edit.Change)
        {
            case LoadoutChange.Copy when loadouts.Count < Most:
                loadouts.Insert(at + 1, loadout with { Id = next, Name = Shortened(Text.Of("{1} copy", loadout.Name)) });
                break;
            case LoadoutChange.Remove:
                loadouts.RemoveAt(at);
                foreach (var (id, wearer) in WearersOf(world, seat.Faction, loadout.Id))
                    foreach (var situation in Enum.GetValues<Situation>())
                        if (wearer.Loadouts[(int)situation] == loadout.Id) Assign(id, wearer, situation, 0);
                break;
            case LoadoutChange.Rename when edit.Text.Trim().Length > 0:
                loadouts[at] = loadout with { Name = Shortened(edit.Text) };
                break;
            case LoadoutChange.Auto:
                loadouts[at] = loadout with { Auto = !loadout.Auto };
                break;
            case LoadoutChange.For when edit.Value is >= 0 and <= (int)Purpose.Unarmed:
                loadouts[at] = loadout with { For = (Purpose)edit.Value };
                break;
            case LoadoutChange.Mode when edit.Value is >= 0 and <= (int)SlotMode.Empty:
                loadouts[at] = loadout.With(edit.Slot, rule with { Mode = (SlotMode)edit.Value });
                break;
            case LoadoutChange.Allow when edit.Text.Length > 0:
                loadouts[at] = loadout.With(edit.Slot, rule.Add(edit.Text));
                break;
            case LoadoutChange.Forbid:
                loadouts[at] = loadout.With(edit.Slot, rule.Remove(edit.Text));
                break;
            case LoadoutChange.Carry when edit.Text.Length > 0:
                loadouts[at] = loadout.Carrying(edit.Text, edit.Value);
                break;
            case LoadoutChange.Leave:
                loadouts[at] = loadout.Leaving(edit.Text);
                break;
            case LoadoutChange.MinGrade or LoadoutChange.MaxGrade:
                loadouts[at] = loadout.With(edit.Slot, rule.Grade(edit.Text, edit.Change == LoadoutChange.MaxGrade, Math.Clamp(edit.Value, -Allowed.Best, Allowed.Best)));
                break;
        }
    }

    static string Shortened(string name) => name.Length > Loadout.LongestName ? name[..Loadout.LongestName] : name;

    KeyValuePair<ulong, Wearer>[] WearersOf(World world, PlayerFaction faction, int loadout) =>
        [.. _wearers.Where(w => w.Value.Loadouts.Contains(loadout) && Resolve(world, w.Key) is var (_, cold) && faction.Includes(cold))];

    #endregion

    #region Errands

    void SeeThrough(World world)
    {
        Wardrobe? wardrobe = null;
        foreach (var (id, wearer) in _wearers)
        {
            bool turn = (world.Tick + (long)(id % TryEvery)) % TryEvery == 0 && world.Tick >= wearer.NextTry;
            if (wearer.Errand is null && !turn || Resolve(world, id) is not var (slot, cold)) continue;
            if (LoadoutOf(world, cold, wearer) is not { } loadout || world.SystemOf<PopulationSystem>()?.Data is not { } data) continue;

            if (wearer.Errand is null && !Sets(world, slot, cold, wearer, loadout)) continue;

            wardrobe ??= new(world, data);
            var errand = wearer.Errand ??= new();
            if (errand.Step(world, slot, cold, loadout, wardrobe, i => MeantForAnother(errand, i)) is not { } end) continue;

            (wearer.Errand, wearer.Last) = (null, end);
            if (end != Outcome.Done) wearer.NextTry = world.Tick + RetryAfter;
            _view = null;
        }
    }

    /// <summary>
    /// Whether a character sets out by itself: an idle one always, one at work when it runs low on what it carries.
    /// </summary>
    static bool Sets(World world, int slot, CharacterCold cold, Wearer wearer, Loadout loadout)
    {
        if (!loadout.Auto) return false;
        if (Errand.Idle(world, slot, cold)) return true;
        if (!Errand.CanLeaveWork(cold) || !Supplies.Low(loadout, cold)) return false;

        wearer.NextTry = world.Tick + WorkFor;

        return true;
    }

    /// <summary>
    /// Whether the character has an item because its loadout has it carried. A pure read, also asked from the parallel phases.
    /// </summary>
    internal bool Carries(World world, CharacterCold cold, ItemInstance item) =>
        _wearers.TryGetValue(cold.LastingId.Value, out var wearer) && LoadoutOf(world, cold, wearer) is { Carry.Count: > 0 } loadout
            && Supplies.Keeps(loadout, cold, item);

    /// <inheritdoc/>
    public bool Keeps(World world, in DitchItemAsk ask) =>
        world.Characters.TryResolveNext(ask.Character, out int slot) && world.Characters.Cold(slot) is { } cold && Carries(world, cold, ask.Item);

    bool MeantForAnother(Errand errand, ItemInstance item) =>
        _wearers.Values.Any(w => w.Errand is { } other && other != errand && other.Means(item));

    /// <summary>
    /// The character of a lasting id while it is in the world.
    /// </summary>
    static (int Slot, CharacterCold Cold)? Resolve(World world, ulong lasting) =>
        world.LastingIds.Find(new(lasting)) is { IsNone: false } id && world.Characters.TryResolveNext(id, out int slot)
            && world.Characters.Cold(slot) is { } cold ? (slot, cold) : null;

    Loadout? LoadoutOf(World world, CharacterCold cold, Wearer wearer) =>
        _loadouts.GetValueOrDefault(Math.Max(0, RosterPlace(world, world.Players.OfCharacter(cold))))?.Find(l => l.Id == wearer.Loadout);

    #endregion

    #region View

    /// <inheritdoc/>
    public object? Publish(World world) => _view ??= View(world);

    LoadoutsView View(World world)
    {
        var assigned = new List<AssignedView>();
        foreach (var (id, wearer) in _wearers)
            if (Resolve(world, id) is var (slot, cold))
                assigned.Add(new(world.Characters.IdOf(slot), wearer.Loadout, wearer.Errand is not null,
                    LoadoutOf(world, cold, wearer) is { } loadout ? Wardrobe.Wrong(loadout, cold) : 0, wearer.Last, wearer.Now, [.. wearer.Loadouts]));

        return new([.. _loadouts.Where(l => l.Key < world.Players.Factions.Count)
            .Select(l => new FactionView(world.Players.Factions[l.Key].Index, [.. l.Value]))], assigned, People(world));
    }

    /// <summary>
    /// The weapon skills, bare hands included.
    /// </summary>
    static readonly StatsEnumerated[] s_fighting = [StatsEnumerated.Katanas, StatsEnumerated.Sabres, StatsEnumerated.Hackers, StatsEnumerated.HeavyWeapons,
        StatsEnumerated.Blunt, StatsEnumerated.Polearms, StatsEnumerated.Crossbows, StatsEnumerated.MartialArts];

    static PersonView[] People(World world)
    {
        var people = new List<PersonView>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (world.Characters.Cold(slot) is { DiedTick: < 0 } cold && world.Players.OfCharacter(cold) is not null) people.Add(PersonOf(world.Characters.IdOf(slot), cold));

        return [.. people];
    }

    static PersonView PersonOf(CharacterId id, CharacterCold cold)
    {
        byte Level(StatsEnumerated stat) => cold.Stats is { } stats ? (byte)Math.Clamp((int)stats[stat], 0, 255) : (byte)0;

        var best = s_fighting.MaxBy(Level);
        var worn = new List<WornView>();
        for (int slot = 0; slot < Slots.Count; slot++)
            if (cold.Inventory?.Items.Find(i => i.Section == Slots.Sections[slot]) is { } item)
                worn.Add(new((byte)slot, item.Record, item.Level, item.Quality, item.MaterialId, item.CompanyId, item.ColourId, (sbyte)ShopQuality.GradeOf(item.Type, item.Level)));

        return new(id, (byte)best, Level(best), Level(StatsEnumerated.MeleeAttack), Level(StatsEnumerated.MeleeDefence), Level(StatsEnumerated.Strength),
            Level(StatsEnumerated.Toughness), Wardrobe.Closed(cold), worn);
    }

    #endregion

    #region For other mods

    /// <summary>
    /// The loadouts of the player faction at a place in the roster: each one's id and name, and for every item allowed in a slot the slot, its name,
    /// the item's record and its lowest and highest quality. Job Manager finds this method by its name and types to offer the production of whole
    /// sets, so neither changes.
    /// </summary>
    public IReadOnlyList<(int Id, string Name, IReadOnlyList<(int Slot, string SlotName, string Record, int Min, int Max)> Items)> SetsOf(int place) =>
        [.. (_loadouts.GetValueOrDefault(place) ?? []).Select(l => (l.Id, l.Name, ItemsOf(l)))];

    /// <summary>
    /// Whether an item the character carries is one its loadout has carried, or allows in a slot where it does not wear an allowed one, so it is still
    /// to be put on.
    /// Job Manager finds this method by its name and types to leave such an item with its character, so neither changes.
    /// </summary>
    public bool Wants(World world, CharacterCold cold, ItemInstance item)
    {
        if (!_wearers.TryGetValue(cold.LastingId.Value, out var wearer) || LoadoutOf(world, cold, wearer) is not { } loadout) return false;

        if (Supplies.Keeps(loadout, cold, item)) return true;

        int wrong = Wardrobe.Wrong(loadout, cold);

        return Enumerable.Range(0, Slots.Count).Any(slot => (wrong & 1 << slot) != 0 && loadout.RuleOf(slot) is { Mode: SlotMode.Listed } rule && rule.Takes(item));
    }

    static IReadOnlyList<(int, string, string, int, int)> ItemsOf(Loadout loadout) =>
        [.. Enumerable.Range(0, Slots.Count).Where(slot => loadout.RuleOf(slot).Mode == SlotMode.Listed)
            .SelectMany(slot => loadout.RuleOf(slot).Items.Select(i => (slot, Slots.Names[slot], i.Record, (int)i.Min, (int)i.Max)))];

    #endregion

    #region Save and hash

    /// <inheritdoc/>
    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(SaveVersion);
        writer.Write(_loadouts.Count);
        foreach (var (place, loadouts) in _loadouts)
        {
            writer.Write(place);
            writer.Write(loadouts.Count);
            foreach (var loadout in loadouts) loadout.Write(writer);
        }

        writer.Write(_wearers.Count);
        foreach (var (id, wearer) in _wearers)
        {
            writer.Write(id);
            foreach (int loadout in wearer.Loadouts) writer.Write(loadout);
            writer.Write((byte)wearer.Now);
            writer.Write(wearer.Errand is not null);
            writer.Write((byte)wearer.Last);
        }
    }

    /// <inheritdoc/>
    public void Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        int version = reader.ReadInt32();
        if (version is not (SaveVersion or OneEachVersion or WornOnlyVersion)) throw new InvalidDataException($"Loadout Manager save data of version {version}; this mod reads {SaveVersion}");

        _loadouts.Clear();
        _wearers.Clear();
        _view = null;
        for (int left = reader.ReadInt32(); left > 0; left--) _loadouts[reader.ReadInt32()] = [.. Wire.ReadList(reader, r => Loadout.Read(r, carries: version != WornOnlyVersion))];

        // An errand under way starts again from where the character stands.
        for (int left = reader.ReadInt32(); left > 0; left--)
            _wearers[reader.ReadUInt64()] = ReadWearer(reader, version);
    }

    static Wearer ReadWearer(BinaryReader reader, int version)
    {
        var wearer = new Wearer();
        for (int i = 0; i < (version > OneEachVersion ? wearer.Loadouts.Length : 1); i++) wearer.Loadouts[i] = reader.ReadInt32();
        if (version > OneEachVersion) wearer.Now = (Situation)Math.Min(reader.ReadByte(), (byte)Situation.Travel);
        (wearer.Errand, wearer.Last) = (reader.ReadBoolean() ? new() : null, (Outcome)reader.ReadByte());

        return wearer;
    }

    /// <inheritdoc/>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var (place, loadouts) in _loadouts)
        {
            hasher.Add(place);
            foreach (var loadout in loadouts) loadout.Hash(ref hasher);
        }

        foreach (var (id, wearer) in _wearers)
        {
            hasher.Add(id);
            foreach (int loadout in wearer.Loadouts) hasher.Add(loadout);
            hasher.Add((int)wearer.Now);
            hasher.Add(wearer.Errand is null ? 0 : 1);
        }
    }

    #endregion
}
