using System.Diagnostics.CodeAnalysis;
using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace LoadoutManager;

/// <summary>
/// What <see cref="EditLoadout"/> changes.
/// </summary>
public enum LoadoutChange : byte
{
    /// <summary>
    /// A new one: empty, or of what the command's character wears.
    /// </summary>
    Add,

    /// <summary>
    /// A new one like this one.
    /// </summary>
    Copy,

    /// <summary>
    /// Takes it off the list, and off the characters that had it.
    /// </summary>
    Remove,

    /// <summary>
    /// The name, the text.
    /// </summary>
    Rename,

    /// <summary>
    /// Whether idle characters look for something better by themselves, on or off.
    /// </summary>
    Auto,

    /// <summary>
    /// The <see cref="Purpose"/>, the value.
    /// </summary>
    For,

    /// <summary>
    /// A slot's <see cref="SlotMode"/>, the value.
    /// </summary>
    Mode,

    /// <summary>
    /// Allows an item, the text, in a slot.
    /// </summary>
    Allow,

    /// <summary>
    /// Takes an item, the text, off a slot's list.
    /// </summary>
    Forbid,

    /// <summary>
    /// The lowest quality of a slot's item, by the value.
    /// </summary>
    MinGrade,

    /// <summary>
    /// The highest quality of a slot's item, by the value.
    /// </summary>
    MaxGrade,

    /// <summary>
    /// How many of an item, the text, are carried, by the value; one not carried yet is added.
    /// </summary>
    Carry,

    /// <summary>
    /// Takes an item, the text, off what is carried.
    /// </summary>
    Leave,
}

/// <summary>
/// Changes a loadout of the giver's faction. Applied at once while the game is paused.
/// </summary>
[method: SetsRequiredMembers]
public sealed record EditLoadout(int Loadout, LoadoutChange Change, int Slot = 0, string Text = "", int Value = 0) : SimCommand, IPausedCommand
{
    /// <summary>
    /// The character whose gear a new loadout starts from; none for an empty one.
    /// </summary>
    public CharacterId Character { get; init; } = CharacterId.None;
}

/// <summary>
/// What a character dresses for.
/// </summary>
public enum Situation : byte
{
    /// <summary>
    /// The usual one; its loadout also serves a situation without its own.
    /// </summary>
    Work,
    War,
    Travel,
}

/// <summary>
/// Gives a character a loadout for a situation; 0 for none.
/// </summary>
[method: SetsRequiredMembers]
public sealed record AssignLoadout(CharacterId Character, int Loadout, Situation Situation = Situation.Work) : SimCommand, IPausedCommand;

/// <summary>
/// Puts a character in a situation; it goes to change if it has another loadout for it.
/// </summary>
[method: SetsRequiredMembers]
public sealed record SwitchSituation(CharacterId Character, Situation Situation) : SimCommand, IPausedCommand;

/// <summary>
/// Sends a character to put on its loadout, or calls it off.
/// </summary>
[method: SetsRequiredMembers]
public sealed record EquipLoadout(CharacterId Character, bool Stop) : SimCommand, IPausedCommand;

/// <summary>
/// How a character's last errand ended.
/// </summary>
public enum Outcome : byte
{
    None,

    /// <summary>
    /// It went through every slot; what it could not find is still wrong.
    /// </summary>
    Done,

    /// <summary>
    /// Another order, or no way there.
    /// </summary>
    Stopped,

    /// <summary>
    /// A fight, a wound or a cage.
    /// </summary>
    Unable,

    /// <summary>
    /// What it wears is locked on or has nowhere to go, or there is no room in the pack.
    /// </summary>
    NoRoom,
}

/// <summary>
/// The loadouts of a player faction.
/// </summary>
public sealed record FactionView(int Faction, IReadOnlyList<Loadout> Loadouts);

/// <summary>
/// A character's loadout in force, 0 for none, whether it is fetching it now, the slots not as it says (a bit each, and one for what is carried), how the
/// last errand ended, the situation it is in, and its loadout for each situation.
/// </summary>
public sealed record AssignedView(CharacterId Character, int Loadout, bool Busy, int Wrong, Outcome Last, Situation Now, IReadOnlyList<int> Loadouts);

/// <summary>
/// What the mod's window shows, published with each snapshot.
/// </summary>
public sealed record LoadoutsView(IReadOnlyList<FactionView> Factions, IReadOnlyList<AssignedView> Assigned, IReadOnlyList<PersonView> People);

/// <summary>
/// An item worn in a slot, with what its look and its numbers depend on, and its quality of the game's six grades (-1 for an item without).
/// </summary>
public sealed record WornView(byte Slot, string Record, int Level, float Quality, string Material, string Company, string Colour, sbyte Grade);

/// <summary>
/// What a character wears and how it fights: its best weapon skill, bare hands included, with its level, and the skills that go with any weapon.
/// <paramref name="Closed"/> has a bit for each slot its race or its lost legs close to it.
/// </summary>
public sealed record PersonView(CharacterId Character, byte Skill, byte Level, byte Attack, byte Defence, byte Strength, byte Toughness, int Closed, IReadOnlyList<WornView> Worn);

/// <summary>
/// <see cref="EditLoadout"/> between a player's game and a server.
/// </summary>
sealed class EditLoadoutCodec : ICommandCodec<EditLoadout>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, EditLoadout command)
    {
        writer.Write(command.Loadout);
        writer.Write((byte)command.Change);
        writer.Write((byte)command.Slot);
        writer.Write(command.Text);
        writer.Write(command.Value);
        Wire.Write(writer, command.Character);
    }

    /// <inheritdoc/>
    public EditLoadout Read(BinaryReader reader, long tick) =>
        new(reader.ReadInt32(), (LoadoutChange)reader.ReadByte(), reader.ReadByte(), reader.ReadString(), reader.ReadInt32())
        {
            Character = Wire.ReadCharacter(reader),
            Tick = tick,
        };
}

/// <summary>
/// <see cref="AssignLoadout"/> between a player's game and a server.
/// </summary>
sealed class AssignLoadoutCodec : ICommandCodec<AssignLoadout>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, AssignLoadout command)
    {
        Wire.Write(writer, command.Character);
        writer.Write(command.Loadout);
        writer.Write((byte)command.Situation);
    }

    /// <inheritdoc/>
    public AssignLoadout Read(BinaryReader reader, long tick) => new(Wire.ReadCharacter(reader), reader.ReadInt32(), (Situation)reader.ReadByte()) { Tick = tick };
}

/// <summary>
/// <see cref="SwitchSituation"/> between a player's game and a server.
/// </summary>
sealed class SwitchSituationCodec : ICommandCodec<SwitchSituation>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SwitchSituation command)
    {
        Wire.Write(writer, command.Character);
        writer.Write((byte)command.Situation);
    }

    /// <inheritdoc/>
    public SwitchSituation Read(BinaryReader reader, long tick) => new(Wire.ReadCharacter(reader), (Situation)reader.ReadByte()) { Tick = tick };
}

/// <summary>
/// <see cref="EquipLoadout"/> between a player's game and a server.
/// </summary>
sealed class EquipLoadoutCodec : ICommandCodec<EquipLoadout>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, EquipLoadout command)
    {
        Wire.Write(writer, command.Character);
        writer.Write(command.Stop);
    }

    /// <inheritdoc/>
    public EquipLoadout Read(BinaryReader reader, long tick) => new(Wire.ReadCharacter(reader), reader.ReadBoolean()) { Tick = tick };
}

/// <summary>
/// <see cref="LoadoutsView"/> from a server to the players' games.
/// </summary>
sealed class LoadoutsViewCodec : ISnapshotExtraCodec<LoadoutsView>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, LoadoutsView view)
    {
        writer.Write(view.Factions.Count);
        foreach (var faction in view.Factions)
        {
            writer.Write(faction.Faction);
            writer.Write(faction.Loadouts.Count);
            foreach (var loadout in faction.Loadouts) loadout.Write(writer);
        }

        writer.Write(view.Assigned.Count);
        foreach (var assigned in view.Assigned)
        {
            Wire.Write(writer, assigned.Character);
            writer.Write(assigned.Loadout);
            writer.Write(assigned.Busy);
            writer.Write(assigned.Wrong);
            writer.Write((byte)assigned.Last);
            writer.Write((byte)assigned.Now);
            foreach (int loadout in assigned.Loadouts) writer.Write(loadout);
        }

        writer.Write(view.People.Count);
        foreach (var person in view.People) Write(writer, person);
    }

    /// <inheritdoc/>
    public LoadoutsView Read(BinaryReader reader) =>
        new(Wire.ReadList(reader, r => new FactionView(r.ReadInt32(), Wire.ReadList(r, Loadout.Read))),
            Wire.ReadList(reader, r => new AssignedView(Wire.ReadCharacter(r), r.ReadInt32(), r.ReadBoolean(), r.ReadInt32(), (Outcome)r.ReadByte(), (Situation)r.ReadByte(),
                [r.ReadInt32(), r.ReadInt32(), r.ReadInt32()])),
            Wire.ReadList(reader, ReadPerson));

    static void Write(BinaryWriter writer, PersonView person)
    {
        Wire.Write(writer, person.Character);
        foreach (byte number in new[] { person.Skill, person.Level, person.Attack, person.Defence, person.Strength, person.Toughness }) writer.Write(number);
        writer.Write(person.Closed);
        writer.Write(person.Worn.Count);
        foreach (var worn in person.Worn)
        {
            writer.Write(worn.Slot);
            writer.Write(worn.Record);
            writer.Write(worn.Level);
            writer.Write(worn.Quality);
            writer.Write(worn.Material);
            writer.Write(worn.Company);
            writer.Write(worn.Colour);
            writer.Write(worn.Grade);
        }
    }

    static PersonView ReadPerson(BinaryReader reader) =>
        new(Wire.ReadCharacter(reader), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadInt32(),
            Wire.ReadList(reader, r => new WornView(r.ReadByte(), r.ReadString(), r.ReadInt32(), r.ReadSingle(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadSByte())));
}

/// <summary>
/// The parts the codecs share.
/// </summary>
static class Wire
{
    /// <summary>
    /// The longest list read from another machine.
    /// </summary>
    const int MaxList = 4096;

    public static void Write(BinaryWriter writer, CharacterId id)
    {
        writer.Write(id.Slot);
        writer.Write(id.Generation);
    }

    public static CharacterId ReadCharacter(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32());

    public static IReadOnlyList<T> ReadList<T>(BinaryReader reader, Func<BinaryReader, T> read)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > MaxList) throw new InvalidDataException($"a list of {count}");

        var list = new List<T>(count);
        for (int i = 0; i < count; i++) list.Add(read(reader));

        return list;
    }
}
