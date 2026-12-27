using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>A tile list does what a <see cref="List{T}"/> does, changes as a whole or not at all, and tells its keeper.</summary>
public class TileListTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_random_walk_answers_as_a_List_does(bool kept)
    {
        var random = new Random(3117);
        PlaceKeeper? keeper = kept ? new PlaceKeeper() : null;
        TileList<Item> list = keeper is null ? new TileList<Item>() : new TileList<Item>(keeper);
        if (keeper is not null) keeper.List = list;
        List<Item> model = [];
        for (int step = 0; step < 20_000; step++)
        {
            if (keeper is not null) keeper.Refuses = random.Next(8) == 0;
            Item[] before = [.. model];
            int heard = keeper?.Changes ?? 0;
            TileList<Item>.Enumerator open = list.GetEnumerator();

            Step(random, list, model);

            SameItems(model, list);
            AssertFreeSlotsAreEmpty(list);

            bool changed = !Enumerable.SequenceEqual<object>(before, model, ReferenceEqualityComparer.Instance);
            Exception? ended = Record.Exception(() => open.MoveNext());
            if (changed) Assert.IsType<InvalidOperationException>(ended);
            else Assert.Null(ended);

            if (keeper is null) continue;
            Assert.Equal(changed ? 1 : 0, keeper.Changes - heard);
            Assert.Equal(model.Count, keeper.Placed.Count);
            Assert.True(keeper.Placed.SetEquals(model));
            if (!changed) continue;
            Assert.True(Enumerable.SequenceEqual<object>(model, keeper.ItemsWhenHeard, ReferenceEqualityComparer.Instance));
            Assert.Equal(model.Count, keeper.PlacedWhenHeard);
        }
    }

    // One call of a public member on both lists.
    private static void Step(Random random, TileList<Item> list, List<Item> model)
    {
        int count = model.Count;
        int index = random.Next(-1, count + 2);
        Item fresh = new(random.Next(10));
        // A new item, one that the list holds, or null. A keeper refuses the last two.
        Item any = random.Next(6) switch { 0 when count > 0 => model[random.Next(count)], 1 => null!, _ => fresh };
        Item probe = random.Next(2) == 0 ? new Item(random.Next(10)) : any;
        Item[] more = [.. Enumerable.Range(0, random.Next(4)).Select(_ => new Item(random.Next(10)))];
        if (random.Next(4) == 0) more = [.. more, any];
        int rest = random.Next(4);
        Predicate<Item> match = x => x?.Key % 4 == rest;
        Comparison<Item> byKey = (a, b) => Nullable.Compare(a?.Key, b?.Key);

        switch (count > 40 ? 7 : random.Next(24))
        {
            case 0:
                Both(() => { list.Add(any); return null; }, () => { model.Add(any); return null; });
                break;
            case 1:
                Both(() => { list.Insert(index, any); return null; }, () => { model.Insert(index, any); return null; });
                break;
            case 2:
                Item written = index >= 0 && index < count && random.Next(3) == 0 ? model[index] : any;
                Both(() => { list[index] = written; return null; }, () => { model[index] = written; return null; });
                break;
            case 3:
                Both(() => list[index], () => model[index]);
                break;
            case 4:
                Both(() => { list.RemoveAt(index); return null; }, () => { model.RemoveAt(index); return null; });
                break;
            case 5:
                Both(() => list.Remove(probe), () => model.Remove(probe));
                break;
            case 6:
                Both(() => list.RemoveAll(match), () => model.RemoveAll(match));
                break;
            case 7:
                if (count <= 40 && random.Next(4) != 0) goto case 0;
                Both(() => { list.Clear(); return null; }, () => { model.Clear(); return null; });
                break;
            case 8:
                Both(() => { list.AddRange(more); return null; }, () => { model.AddRange(more); return null; });
                break;
            case 9:
                Both(() => { list.AddRange(Walking(more)); return null; }, () => { model.AddRange(Walking(more)); return null; });
                break;
            case 10:
                Both(() => { list.AddRange(list); return null; }, () => { model.AddRange(model); return null; });
                break;
            case 11:
                // A List<T> keeps the item that it added before the walk ended. This list adds all or nothing, so its model stays.
                List<Item> copy = [.. model];
                // Prepend opens the list only after an item of its own. An empty List<T> has that item by then.
                bool late = count > 0 && random.Next(2) == 0;
                IEnumerable<Item> Sent(IEnumerable<Item> items) => late ? items.Prepend(fresh) : Walking(items);
                Exception? theirs = Record.Exception(() => copy.AddRange(Sent(copy)));
                Exception? mine = Record.Exception(() => list.AddRange(Sent(list)));
                Assert.Equal(theirs?.GetType(), mine?.GetType());
                break;
            case 12:
                Both(() => { list.Sort(); return null; }, () => { model.Sort(); return null; });
                break;
            case 13:
                Both(() => { list.Sort(byKey); return null; }, () => { model.Sort(byKey); return null; });
                break;
            case 14:
                Comparer<Item> backwards = Comparer<Item>.Create((a, b) => byKey(b, a));
                Both(() => { list.Sort(backwards); return null; }, () => { model.Sort(backwards); return null; });
                break;
            case 15:
                Both(() => { list.Reverse(); return null; }, () => { model.Reverse(); return null; });
                break;
            case 16:
                Both(() => (list.Contains(probe), list.IndexOf(probe)), () => (model.Contains(probe), model.IndexOf(probe)));
                break;
            case 17:
                Both(() => list.Find(match), () => model.Find(match));
                break;
            case 18:
                Both(() => (list.FindIndex(match), list.Exists(match)), () => (model.FindIndex(match), model.Exists(match)));
                break;
            case 19:
                Both(() => new TileList<Item>(Walking(list)).ToArray(), () => new List<Item>(Walking(model)).ToArray());
                break;
            case 20:
                int size = random.Next(count + 3), at = random.Next(-1, 3);
                Item[] mineTarget = new Item[size], theirsTarget = new Item[size];
                Both(() => { list.CopyTo(mineTarget, at); return mineTarget; }, () => { model.CopyTo(theirsTarget, at); return theirsTarget; });
                break;
            case 21:
                // The room itself can differ after a refusal, so it has a test of its own.
                int room = random.Next(-1, count + 3);
                Both(() => { list.EnsureCapacity(room); return null; }, () => { model.EnsureCapacity(room); return null; });
                break;
            case 22:
                Both(() => Walked(list), () => Walked(model));
                Both(() => ((ICollection<Item>)list).IsReadOnly, () => ((ICollection<Item>)model).IsReadOnly);
                break;
            default:
                BadArgument(random.Next(8), list, model);
                break;
        }
    }

    private static void BadArgument(int which, TileList<Item> list, List<Item> model)
    {
        switch (which)
        {
            case 0:
                Both(() => { list.AddRange(null!); return null; }, () => { model.AddRange(null!); return null; });
                break;
            case 1:
                Both(() => list.RemoveAll(null!), () => model.RemoveAll(null!));
                break;
            case 2:
                Both(() => list.Find(null!), () => model.Find(null!));
                break;
            case 3:
                Both(() => list.FindIndex(null!), () => model.FindIndex(null!));
                break;
            case 4:
                Both(() => list.Exists(null!), () => model.Exists(null!));
                break;
            case 5:
                Both(() => { list.Sort((Comparison<Item>)null!); return null; }, () => { model.Sort((Comparison<Item>)null!); return null; });
                break;
            case 6:
                Both(() => { list.CopyTo(null!, 0); return null; }, () => { model.CopyTo(null!, 0); return null; });
                break;
            default:
                Both(() => new TileList<Item>((IEnumerable<Item>)null!), () => new List<Item>((IEnumerable<Item>)null!));
                break;
        }
    }

    // The same result or the same type of exception. A refusal of the keeper ends the step before the model is asked.
    private static void Both(Func<object?> mine, Func<object?> theirs)
    {
        object? got = null, expected = null;
        Exception? failed = Record.Exception(() => { got = mine(); });
        if (failed is Refused) return;
        Exception? thrown = Record.Exception(() => { expected = theirs(); });
        Assert.Equal(thrown?.GetType(), failed?.GetType());
        Same(expected, got);
    }

    private static void Same(object? expected, object? actual)
    {
        if (expected is object[] several)
        {
            object[] others = Assert.IsAssignableFrom<object[]>(actual);
            Assert.Equal(several.Length, others.Length);
            for (int i = 0; i < several.Length; i++) Same(several[i], others[i]);
        }
        else if (expected is null or Item) Assert.Same(expected, actual);
        else Assert.Equal(expected, actual);
    }

    private static IEnumerable<Item> Walking(IEnumerable<Item> items)
    {
        foreach (Item item in items) yield return item;
    }

    // What the enumerator of the interface gives, before the first step and behind the last one too.
    private static object?[] Walked(IEnumerable source)
    {
        IEnumerator walk = source.GetEnumerator();
        List<object?> seen = [Record.Exception(() => walk.Current)?.GetType()];
        while (walk.MoveNext()) seen.Add(walk.Current);
        seen.Add(Record.Exception(() => walk.Current)?.GetType());
        walk.Reset();
        seen.Add(walk.MoveNext());
        return [.. seen];
    }

    // The same instances in the same order. Items are equal by key, so Assert.Equal would not do.
    private static void SameItems(IReadOnlyList<Item> expected, TileList<Item> list)
    {
        Assert.Equal(expected.Count, list.Count);
        for (int i = 0; i < expected.Count; i++) Assert.Same(expected[i], list[i]);
    }

    // A slot behind the last item that still holds one would keep a removed object alive.
    private static void AssertFreeSlotsAreEmpty(TileList<Item> list)
    {
        int room = list.EnsureCapacity(0);
        ReadOnlySpan<Item> slots = MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetReference(list.Items), room);
        for (int i = list.Count; i < room; i++) Assert.Null(slots[i]);
    }

    [Fact]
    public void Room_grows_as_the_room_of_a_List_does()
    {
        TileList<Item> list = new();
        List<Item> model = [];
        for (int i = 0; i < 20; i++)
        {
            list.Insert(0, new Item(i));
            model.Insert(0, new Item(i));
            Assert.Equal(model.Capacity, list.EnsureCapacity(0));
        }
        Item[] more = [.. Enumerable.Range(0, 100).Select(i => new Item(i))];
        list.AddRange(more);
        model.AddRange(more);
        Assert.Equal(model.Capacity, list.EnsureCapacity(0));
        Assert.Equal(model.EnsureCapacity(500), list.EnsureCapacity(500));
    }

    public static TheoryData<string> OuterCalls => new() { "RemoveAll", "Sort by comparison", "Sort by comparer", "AddRange" };

    // Runs one call of the list that runs the given code in its middle.
    private static void Run(string call, TileList<Item> list, Action inside)
    {
        Comparison<Item> byKey = (a, b) => { inside(); return a.Key.CompareTo(b.Key); };
        switch (call)
        {
            case "RemoveAll": list.RemoveAll(x => { inside(); return x.Key == 4; }); break;
            case "Sort by comparison": list.Sort(byKey); break;
            case "Sort by comparer": list.Sort(Comparer<Item>.Create(byKey)); break;
            default: list.AddRange(Yielding(inside)); break;
        }
    }

    private static IEnumerable<Item> Yielding(Action inside)
    {
        for (int i = 0; i < 3; i++)
        {
            yield return new Item(9);
            inside();
        }
    }

    private static (PlaceKeeper Keeper, TileList<Item> List) Kept(params int[] keys)
    {
        PlaceKeeper keeper = new();
        TileList<Item> list = new(keeper);
        foreach (int key in keys) list.Add(new Item(key));
        return (keeper, list);
    }

    [Theory]
    [MemberData(nameof(OuterCalls))]
    public void Code_of_the_caller_that_throws_leaves_the_list_as_it_was(string call)
    {
        (PlaceKeeper keeper, TileList<Item> list) = Kept(4, 3, 2, 1, 0);
        Item[] before = list.ToArray();
        int heard = keeper.Changes;
        TileList<Item>.Enumerator open = list.GetEnumerator();
        Boom boom = new();
        int calls = 0;

        // The third call throws, when a list that worked on itself would have moved something already.
        Exception? thrown = Record.Exception(() => Run(call, list, () => { if (++calls == 3) throw boom; }));

        if (call.StartsWith("Sort", StringComparison.Ordinal))
            Assert.Same(boom, Assert.IsType<InvalidOperationException>(thrown).InnerException);
        else
            Assert.Same(boom, thrown);
        SameItems(before, list);
        Assert.Equal(heard, keeper.Changes);
        Assert.True(keeper.Placed.SetEquals(before));
        Assert.Null(Record.Exception(() => open.MoveNext()));
        list.Add(new Item(5));
        Assert.Equal(6, list.Count);
    }

    [Theory]
    [MemberData(nameof(OuterCalls))]
    public void Code_of_the_caller_cannot_change_the_list_that_runs_it(string call)
    {
        (PlaceKeeper keeper, TileList<Item> list) = Kept(4, 3, 2, 1, 0);
        List<Exception?> refusals = [];
        Action[] changes =
        [
            () => list.Add(new Item(7)),
            () => list.Insert(0, new Item(7)),
            () => list[0] = new Item(7),
            () => list.RemoveAt(0),
            () => list.Remove(list[0]),
            () => list.RemoveAll(_ => true),
            () => list.Clear(),
            () => list.AddRange(new[] { new Item(7) }),
            () => list.Sort((a, b) => a.Key.CompareTo(b.Key)),
            () => list.Reverse(),
        ];

        Run(call, list, () =>
        {
            // A call that changes nothing passes, and the list stays closed after it.
            list.RemoveAll(_ => false);
            foreach (Action change in changes) refusals.Add(Record.Exception(change));
        });

        Assert.NotEmpty(refusals);
        Assert.All(refusals, refusal => Assert.IsType<InvalidOperationException>(refusal));
        int[] expected = call switch
        {
            "RemoveAll" => [3, 2, 1, 0],
            "AddRange" => [4, 3, 2, 1, 0, 9, 9, 9],
            _ => [0, 1, 2, 3, 4],
        };
        Assert.Equal(expected, list.ToArray().Select(x => x.Key));
        Assert.True(keeper.Placed.SetEquals(list));
    }

    private static readonly Dictionary<string, (int[] Keys, Action<TileList<Item>> Call)> Idle = new()
    {
        ["RemoveAll without a hit"] = ([1, 2, 3], list => list.RemoveAll(_ => false)),
        ["Remove of a stranger"] = ([1, 2, 3], list => list.Remove(new Item(9))),
        ["Clear of an empty list"] = ([], list => list.Clear()),
        ["AddRange of an empty collection"] = ([1, 2, 3], list => list.AddRange([])),
        ["AddRange of an empty sequence"] = ([1, 2, 3], list => list.AddRange(Walking([]))),
        ["the same item at its index"] = ([1, 2, 3], list => { Item same = list[1]; list[1] = same; }),
        ["Sort of a sorted list"] = ([1, 2, 3], list => list.Sort()),
        ["Sort by comparison of a sorted list"] = ([1, 2, 3], list => list.Sort((a, b) => a.Key.CompareTo(b.Key))),
        ["Sort by comparer of a sorted list"] = ([1, 2, 3], list => list.Sort(Comparer<Item>.Default)),
        ["Sort of one item"] = ([5], list => list.Sort()),
        ["Reverse of one item"] = ([5], list => list.Reverse()),
        ["Reverse of an empty list"] = ([], list => list.Reverse()),
        ["EnsureCapacity that grows"] = ([1, 2, 3], list => list.EnsureCapacity(64)),
    };

    public static TheoryData<string> IdleCalls => [.. Idle.Keys];

    [Theory]
    [MemberData(nameof(IdleCalls))]
    public void A_call_that_changes_nothing_does_not_count(string call)
    {
        (int[] keys, Action<TileList<Item>> run) = Idle[call];
        (PlaceKeeper keeper, TileList<Item> list) = Kept(keys);
        Item[] before = list.ToArray();
        int heard = keeper.Changes;
        keeper.Refuses = true;
        TileList<Item>.Enumerator open = list.GetEnumerator();

        run(list);

        Assert.Equal(heard, keeper.Changes);
        SameItems(before, list);
        Assert.Null(Record.Exception(() => open.MoveNext()));
    }

    [Fact]
    public void A_write_to_a_field_inside_a_loop_goes_on_and_a_change_of_the_list_ends_it()
    {
        TileList<Item> list = [new(1), new(2)];

        foreach (Item item in list) item.Key += 10;

        Assert.Equal(new[] { 11, 12 }, list.ToArray().Select(x => x.Key));
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (Item item in list) list.Add(item);
        });
    }

    // A question that set a flag would refuse the change. A List<T> allows it.
    [Fact]
    public void A_question_sets_no_flag()
    {
        TileList<Item> list = [new(1)];

        list.Find(_ => { list.Add(new Item(2)); return true; });
        list.FindIndex(_ => { list.Add(new Item(3)); return true; });
        list.Exists(_ => { list.Add(new Item(4)); return true; });

        Assert.Equal(4, list.Count);
    }

    [Fact]
    public void Two_threads_can_ask_one_list_at_once()
    {
        TileList<Item> list = [new(0), new(1), new(2), new(3)];
        using Barrier gate = new(2);
        Item?[] found = new Item?[2];
        Exception?[] failed = new Exception?[2];
        // Each step of a question waits for the other thread, so both stand inside the list together.
        Thread[] threads = [.. Enumerable.Range(0, 2).Select(n => new Thread(() =>
        {
            failed[n] = Record.Exception(() => { found[n] = list.Find(x => { gate.SignalAndWait(); return x.Key == 1 + n * 2; }); });
            gate.RemoveParticipant();
        }))];

        foreach (Thread thread in threads) thread.Start();
        foreach (Thread thread in threads) thread.Join();

        Assert.Null(failed[0]);
        Assert.Null(failed[1]);
        Assert.Same(list[1], found[0]);
        Assert.Same(list[3], found[1]);
    }

    [Fact]
    public void Exchange_takes_a_free_list_copies_one_that_stands_elsewhere_and_frees_the_one_before()
    {
        Heard owner = new(), other = new();
        TileList<string>? place = null, elsewhere = null;
        TileList<string> free = ["a", "b"];

        Assert.True(TileList<string>.Exchange(ref place, free, owner));
        Assert.Same(free, place);
        Assert.False(TileList<string>.Exchange(ref place, free, owner));

        Assert.True(TileList<string>.Exchange(ref elsewhere, place, other));
        Assert.NotSame(place, elsewhere);
        free.Add("c");
        Assert.Equal(new[] { "a", "b" }, elsewhere!.ToArray());
        elsewhere.Add("x");
        Assert.Equal((1, 1), (owner.Changes, other.Changes));

        Assert.True(TileList<string>.Exchange(ref place, ["d"], owner));
        free.Add("e");
        Assert.Equal(new[] { "a", "b", "c", "e" }, free.ToArray());
        Assert.Equal(1, owner.Changes);

        Assert.True(TileList<string>.Exchange(ref place, free, owner));
        Assert.Same(free, place);

        Assert.True(TileList<string>.Exchange(ref place, null, owner));
        Assert.Null(place);
        free.Add("f");
        Assert.Equal(1, owner.Changes);
        Assert.False(TileList<string>.Exchange(ref place, null, owner));
    }

    [Fact]
    public void A_List_an_array_and_a_collection_expression_become_a_free_list_of_their_own()
    {
        List<string> source = ["a", "b"];
        string[] array = ["a", "b"];

        TileList<string> fromList = source;
        TileList<string> fromArray = array;
        TileList<string> written = ["a", "b"];
        source.Add("c");
        array[0] = "z";

        foreach (TileList<string> list in new[] { fromList, fromArray, written })
        {
            Assert.Equal(new[] { "a", "b" }, list.ToArray());
            Assert.Null(list.Keeper);
        }
        TileList<string>? none = (List<string>?)null;
        Assert.Null(none);
        none = (string[]?)null;
        Assert.Null(none);
    }

    private sealed class Item(int key) : IComparable<Item>
    {
        public int Key { get; set; } = key;
        public int CompareTo(Item? other) => other is null ? 1 : Key.CompareTo(other.Key);
        // Equal by key, so that a search by value and a keeper that goes by reference tell apart.
        public override bool Equals(object? obj) => obj is Item other && other.Key == Key;
        public override int GetHashCode() => Key;
    }

    private sealed class Refused : Exception;

    private sealed class Boom : Exception;

    // Counts places: an item has one here at most.
    private sealed class PlaceKeeper : ITileListKeeper<Item>
    {
        public HashSet<Item> Placed { get; } = new(ReferenceEqualityComparer.Instance);
        public TileList<Item>? List { get; set; }
        public int Changes { get; private set; }
        public Item[] ItemsWhenHeard { get; private set; } = [];
        public int PlacedWhenHeard { get; private set; }
        public bool Refuses { get; set; }

        public void Take(ReadOnlySpan<Item> items)
        {
            if (Refuses) throw new Refused();
            HashSet<Item> coming = new(ReferenceEqualityComparer.Instance);
            foreach (Item item in items)
                if (item is null || Placed.Contains(item) || !coming.Add(item)) throw new Refused();
            Placed.UnionWith(coming);
        }

        public void Release(Item item) => Assert.True(Placed.Remove(item));

        // The call comes last, so the list and the places are as they stay.
        public void Changed()
        {
            Changes++;
            ItemsWhenHeard = List?.ToArray() ?? [];
            PlacedWhenHeard = Placed.Count;
        }
    }

    private sealed class Heard : ITileListKeeper<string>
    {
        public int Changes { get; private set; }
        public void Changed() => Changes++;
    }
}

/// <summary>A walk over a tile list allocates nothing.</summary>
[Collection("AllocSensitive")]
public class TileListAllocationTests
{
    [Fact]
    public void A_foreach_over_a_list_allocates_nothing()
    {
        TileList<string> list = ["a", "bb", "ccc"];
        int sum = 0;
        Action walk = () =>
        {
            for (int i = 0; i < 64; i++)
            {
                sum = 0;
                foreach (string text in list) sum += text.Length;
            }
        };
        walk();

        AllocAssert.NoPerCallAllocation("foreach over a tile list", walk);

        Assert.Equal(6, sum);
    }
}
