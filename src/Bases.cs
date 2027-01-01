using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Network;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace ColonyWindow;

/// <summary>
/// A base of a faction: an outpost, all its buildings in one town, or a place with buildings that stand alone. <paramref name="Key"/> lasts over a save.
/// </summary>
public sealed record BaseView(string Key, int Faction, string Name, Vector3 Position, IReadOnlyList<string> Sites);

/// <summary>
/// The players' bases, the largest of each faction first. This file is the same in all five mods, as <see cref="Colony"/>'s.
/// </summary>
public sealed record BasesView(IReadOnlyList<BaseView> All)
{
    /// <summary>
    /// The key of the base each character belongs to, "" for no one base; only for factions with several.
    /// </summary>
    public IReadOnlyDictionary<CharacterId, string> Homes { get; init; } = new Dictionary<CharacterId, string>();

    Dictionary<string, BaseView>? _at;

    /// <summary>
    /// The base a building is in; null for none.
    /// </summary>
    public BaseView? Of(string site) => (_at ??= All.SelectMany(b => b.Sites.Select(s => (Site: s, Base: b))).ToDictionary(b => b.Site, b => b.Base, StringComparer.Ordinal)).GetValueOrDefault(site);

    /// <summary>
    /// The base a faction has under a key; null when it is gone.
    /// </summary>
    public BaseView? Find(int faction, string key)
    {
        foreach (var one in All)
            if (one.Faction == faction && one.Key == key) return one;

        return null;
    }

    /// <summary>
    /// A faction's only base; null for none or several.
    /// </summary>
    public BaseView? Only(int faction) => For(faction).Take(2).ToArray() is [var one] ? one : null;

    public IEnumerable<BaseView> For(int faction) => All.Where(b => b.Faction == faction);

    /// <summary>
    /// The base of a faction nearest to a place, no farther than <paramref name="within"/>; null for none.
    /// </summary>
    public BaseView? Near(int faction, Vector3 at, float within) =>
        For(faction).Select(b => (Base: b, Far: Vector3.Distance(b.Position, at))).Where(b => b.Far <= within).OrderBy(b => b.Far).ThenBy(b => b.Base.Key, StringComparer.Ordinal)
            .Select(b => b.Base).FirstOrDefault();
}

/// <summary>
/// Finds the players' bases. Outposts get a mark the game saves with them, for it numbers them anew at each load.
/// </summary>
static class Bases
{
    /// <summary>
    /// The name of the mark on an outpost, the same for all five mods.
    /// </summary>
    const string Mark = "colony.base";

    /// <summary>
    /// Ticks after which the bases are looked at again though no building came or went: a name or an owner may have changed.
    /// </summary>
    const int Every = 300;

    static readonly BasesView s_none = new([]);

    sealed class Found
    {
        public volatile BasesView View = s_none;
        public long Tick = long.MinValue, Buildings = -1, Towns = -1;

        /// <summary>
        /// What the Job Manager mod answers for a character's base; null without it. It is looked for once.
        /// </summary>
        public Func<World, CharacterCold, string>? Home;

        /// <summary>
        /// What that mod answers for the resources taken out of the lists, and its answer when the bases were last looked at; null without it.
        /// </summary>
        public Func<IReadOnlySet<string>>? Removed;
        public IReadOnlySet<string>? Without;
        public bool Asked;
    }

    /// <summary>
    /// The system of the Job Manager mod, in which the player gives characters a base and takes resources out of the lists, and its members that tell them.
    /// </summary>
    const string JobsName = "JobManager.JobSystem", HomeName = "HomeOf", RemovedName = "RemovedSites";

    static readonly ConditionalWeakTable<World, Found> s_found = [];

    /// <summary>
    /// The bases as last looked at. Any thread.
    /// </summary>
    public static BasesView Of(World world) => s_found.TryGetValue(world, out var found) ? found.View : s_none;

    /// <summary>
    /// The key of the base a building is in, "" for none. Any thread.
    /// </summary>
    public static string KeyOf(World world, string site) => Of(world).Of(site)?.Key ?? "";

    /// <summary>
    /// Whether two buildings are of the same base; one that is in none counts with any. Any thread.
    /// </summary>
    public static bool Same(World world, string a, string b) => KeyOf(world, a) is var at && (at.Length == 0 || KeyOf(world, b) is var other && (other.Length == 0 || other == at));

    /// <summary>
    /// Whether the player took a building, a resource of the land, out of the lists in the Job Manager mod. Any thread.
    /// </summary>
    public static bool IsRemoved(World world, string site) => s_found.TryGetValue(world, out var found) && found.Without?.Contains(site) == true;

    #region Characters

    /// <summary>
    /// The key of the base the player gave a character in the Job Manager mod; "" for none, and without that mod. Serial phases only.
    /// </summary>
    public static string HomeOf(World world, CharacterCold cold) => Asks(world)?.Invoke(world, cold) ?? "";

    /// <summary>
    /// Whether a character is equipped from a building: one of its own base, or of none. Serial phases only.
    /// </summary>
    public static bool Serves(World world, CharacterCold cold, string site) =>
        HomeOf(world, cold) is var home && (home.Length == 0 || KeyOf(world, site) is var at && (at.Length == 0 || at == home));

    /// <summary>
    /// The base a character is counted with: its own, and without the Job Manager mod the nearest. Serial phases only.
    /// </summary>
    public static string WithOf(World world, int faction, int slot, CharacterCold cold) =>
        Asks(world) is { } asks ? asks(world, cold) : Of(world).Near(faction, world.Characters.Next[slot].Position, float.MaxValue)?.Key ?? "";

    static Func<World, CharacterCold, string>? Asks(World world)
    {
        var found = s_found.GetOrCreateValue(world);
        Ask(world, found);
        return found.Home;
    }

    /// <summary>
    /// Looks for the Job Manager mod, once.
    /// </summary>
    static void Ask(World world, Found found)
    {
        if (found.Asked) return;

        object? jobs = world._systems.Find(s => s.GetType().FullName == JobsName);
        found.Home = jobs?.GetType().GetMethod(HomeName, [typeof(World), typeof(CharacterCold)])?.CreateDelegate(typeof(Func<World, CharacterCold, string>), jobs) as Func<World, CharacterCold, string>;
        found.Removed = jobs?.GetType().GetProperty(RemovedName)?.GetMethod?.CreateDelegate(typeof(Func<IReadOnlySet<string>>), jobs) as Func<IReadOnlySet<string>>;
        found.Asked = true;
    }

    /// <summary>
    /// The bases of all characters of the factions that have several. Serial phases only.
    /// </summary>
    public static IReadOnlyDictionary<CharacterId, string> Homes(World world)
    {
        var homes = new Dictionary<CharacterId, string>();
        var several = Of(world).All.GroupBy(b => b.Faction).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        if (several.Count == 0) return homes;

        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (world.Characters.Cold(slot) is { DiedTick: < 0 } cold && world.Players.OfCharacter(cold)?.Index is { } faction && several.Contains(faction))
                homes[world.Characters.IdOf(slot)] = WithOf(world, faction, slot, cold);

        return homes;
    }

    #endregion

    /// <summary>
    /// Whether a resource was taken out of the lists or put back since the bases were last looked at.
    /// </summary>
    public static bool Stale(World world) => s_found.TryGetValue(world, out var found) && !ReferenceEquals(found.Removed?.Invoke(), found.Without);

    /// <summary>
    /// Looks for the bases when something may have changed. Serial phases only.
    /// </summary>
    public static BasesView Look(World world)
    {
        var found = s_found.GetOrCreateValue(world);
        var all = world.Buildings;
        Ask(world, found);
        var without = found.Removed?.Invoke();
        if (ReferenceEquals(without, found.Without) && found.Buildings == all.Revision && found.Towns == all.TownsRevision && world.Tick - found.Tick is >= 0 and < Every) return found.View;

        MarkOutposts(world);
        found.Without = without;
        found.View = Find(world);
        (found.Tick, found.Buildings, found.Towns) = (world.Tick, all.Revision, all.TownsRevision);
        return found.View;
    }

    static void MarkOutposts(World world)
    {
        foreach (var town in world.Buildings.Towns)
            if (world.Players.IsHuman(town.Owner) && !town.ModTags.ContainsKey(Mark)) town.ModTags[Mark] = FormattableString.Invariant($"{world.Tick}.{town.Number}");
    }

    static BasesView Find(World world)
    {
        var data = world.SystemOf<PopulationSystem>()?.Data;
        var found = new Dictionary<(int Faction, string Key), (string Name, List<BuildSite> Sites, bool Used)>();
        foreach (var site in world.Buildings.All)
        {
            if (!site.Complete || !world.Players.IsHuman(site.Owner) || IsRemoved(world, site.Id)) continue;

            var (key, name, outpost) = PlaceOf(world, data, site);
            var at = found.GetValueOrDefault((site.Owner, key));
            at.Sites ??= [];
            at.Sites.Add(site);
            found[(site.Owner, key)] = (name, at.Sites, at.Used || outpost || Useful(world, site));
        }

        JoinLone(found);
        var bases = new List<BaseView>();
        foreach (var faction in found.Where(b => b.Value.Used).GroupBy(b => b.Key.Faction).OrderBy(g => g.Key))
        {
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (key, one) in faction.OrderByDescending(b => b.Value.Sites.Count).ThenBy(b => b.Key.Key, StringComparer.Ordinal))
            {
                int same = names[one.Name] = names.GetValueOrDefault(one.Name) + 1;
                var middle = one.Sites.Aggregate(Vector3.Zero, (sum, s) => sum + s.Position) / one.Sites.Count;
                bases.Add(new(key.Key, key.Faction, same == 1 ? one.Name : $"{one.Name} {same}", middle, [.. one.Sites.Select(s => s.Id)]));
            }
        }

        return new(bases);
    }

    /// <summary>
    /// How near a building that stands alone is to those of a base to be a part of it, in world units: 200 m, as a mine at the foot of the walls.
    /// </summary>
    const float Joins = 2000;

    /// <summary>
    /// Counts lone buildings with the base they stand by: an outpost or a town's first, else the lone ones around them together.
    /// </summary>
    static void JoinLone(Dictionary<(int Faction, string Key), (string Name, List<BuildSite> Sites, bool Used)> found)
    {
        var bases = found.Keys.Where(k => !k.Key.StartsWith(Lone, StringComparison.Ordinal)).OrderBy(k => k.Key, StringComparer.Ordinal).ToList();
        foreach (var key in found.Keys.Where(k => k.Key.StartsWith(Lone, StringComparison.Ordinal)).OrderBy(k => k.Key, StringComparer.Ordinal).ToArray())
        {
            var (_, sites, used) = found[key];
            (float Far, (int, string) Key)? nearest = null;
            foreach (var other in bases.Where(b => b.Faction == key.Faction))
            {
                float far = found[other].Sites.Min(s => sites.Min(own => Vector3.DistanceSquared(s.Position, own.Position)));
                if (far <= Joins * Joins && (nearest is null || far < nearest.Value.Far)) nearest = (far, other);
            }

            if (nearest is not { } to)
            {
                bases.Add(key);
                continue;
            }

            var into = found[to.Key];
            into.Sites.AddRange(sites);
            found[to.Key] = (into.Name, into.Sites, into.Used || used);
            found.Remove(key);
        }
    }

    /// <summary>
    /// What the key of a building that stands alone begins with.
    /// </summary>
    const string Lone = "b:";

    /// <summary>
    /// Whether a building outside an outpost makes its place a base: one that stores or makes something.
    /// </summary>
    static bool Useful(World world, BuildSite site) => world.Machines.Find(site.Id) is { } machine && (machine.Data.IsStorage || machine.Craft is not null || machine.Output is not null);

    static (string Key, string Name, bool Outpost) PlaceOf(World world, PopulationData? data, BuildSite site)
    {
        if (TownLookup.MemberTown(world, site) is { } outpost && outpost.Owner == site.Owner && outpost.ModTags.TryGetValue(Mark, out string? mark))
            return ("o:" + mark, world.ShownName(outpost), true);

        var root = world.Buildings.TownRoot(site);
        if (data is not null && LevelSiteOf(world, data, root) is >= 0 and var town) return ("t:" + data.Sites[town].Town.Id, data.Sites[town].Town.ShownName(), false);

        // Furniture in a building of the map that is no town's is with the rest in there.
        string alone = TownLookup.ContainerKeyOf(world, root) ?? root.Id;
        return (Lone + alone, root.CustomName ?? world.ShownName("place", root.Record, root.Name), false);
    }

    /// <summary>
    /// The town of the map, by its place among all, that a building is in; -1 for none.
    /// </summary>
    static int LevelSiteOf(World world, PopulationData data, BuildSite root)
    {
        if (root.TownBuilt && root.TownSiteIndex >= 0 && root.TownSiteIndex < data.Sites.Count) return root.TownSiteIndex;

        string? house = root.LevelPlacement is not null ? root.Id : TownLookup.ContainerKeyOf(world, root);
        if (house is not null && world.Fixtures.LevelTownOf(house) is { Site: >= 0 } town) return town.Site;

        return TownLookup.ClosestContainingLevelSite(data, root.Position, out _);
    }
}

/// <summary>
/// Sends the bases to the windows.
/// </summary>
sealed class BasesViewCodec : ISnapshotExtraCodec<BasesView>
{
    public void Write(BinaryWriter writer, BasesView view)
    {
        writer.Write(view.All.Count);
        foreach (var one in view.All)
        {
            writer.Write(one.Key);
            writer.Write(one.Faction);
            writer.Write(one.Name);
            writer.Write(one.Position.X);
            writer.Write(one.Position.Y);
            writer.Write(one.Position.Z);
            writer.Write(one.Sites.Count);
            foreach (string site in one.Sites) writer.Write(site);
        }

        writer.Write(view.Homes.Count);
        foreach (var (who, home) in view.Homes)
        {
            writer.Write(who.Slot);
            writer.Write(who.Generation);
            writer.Write(home);
        }
    }

    public BasesView Read(BinaryReader reader)
    {
        var all = new List<BaseView>();
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            string key = reader.ReadString();
            int faction = reader.ReadInt32();
            string name = reader.ReadString();
            var at = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var sites = new List<string>();
            for (int count = reader.ReadInt32(); count > 0; count--) sites.Add(reader.ReadString());
            all.Add(new(key, faction, name, at, sites));
        }

        var homes = new Dictionary<CharacterId, string>();
        for (int left = reader.ReadInt32(); left > 0; left--) homes[new(reader.ReadInt32(), reader.ReadInt32())] = reader.ReadString();

        return new(all) { Homes = homes };
    }
}

/// <summary>
/// Looks at the bases and publishes them, in each mod for itself: the mods share no types.
/// </summary>
sealed class BasesSystem : ISnapshotSource, IPausedCommandHandler
{
    /// <summary>
    /// Ticks between two looks at the characters' bases: a second of game time.
    /// </summary>
    const int Every = 30;

    BasesView? _view, _bases;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        var bases = Bases.Look(world);
        if (ReferenceEquals(bases, _bases) && world.Tick % Every != 0 && commands.Count == 0) return;

        _bases = bases;
        _view = bases with { Homes = Bases.Homes(world) };
    }

    public object? Publish(World world)
    {
        // What a command took out or put back shows at once, also while the clock is stopped.
        if (Bases.Stale(world) || _bases is not null && !ReferenceEquals(Bases.Of(world), _bases))
        {
            _bases = Bases.Look(world);
            _view = _bases with { Homes = Bases.Homes(world) };
        }

        return _view is { All.Count: > 0 } ? _view : null;
    }
}
