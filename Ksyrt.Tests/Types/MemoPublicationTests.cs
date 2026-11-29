using System.Reflection;
using Ksyrt.Repeats;
using Ksyrt.Types;

namespace Ksyrt.Tests.Types;

/// <summary>
/// A memo is read with no lock, so everything a reader can see of one must be published whole:
/// an immutable object put in place by a compare-and-swap, or a field the type reads and writes
/// only through <see cref="Volatile"/> or <see cref="Interlocked"/>. A plain mutable field is
/// correct only by an accident of ordering that a new reader (Locate, a walk) breaks - on ARM64 it
/// shows a flag set with the value it guards still default. This test lists every mutable instance
/// field of the memo types, so a new one has to be written down and explained here.
/// </summary>
public class MemoPublicationTests
{
    private static readonly Type[] Types =
    [
        typeof(MemberMemo), typeof(ScratchMemo), typeof(PlacementBox), typeof(ValueMemo), typeof(InstanceSite),
        typeof(KsObject), typeof(KsArray),
    ];

    /// <summary>Private mutable fields, each with how it is published.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        // Published by Interlocked.CompareExchange (write once) and read with Volatile.Read.
        "MemberMemo.placement",
        "MemberMemo.child",
        "MemberMemo.value",
        "MemberMemo.site",
        "MemberMemo.processed",

        // A scratch object's own state: reachable only from the one thread's walk that owns it
        // (KsObject.IsWalkScratch), moved between elements by ResetTo; never shared.
        "ScratchMemo.scratchPlacement",
        "ScratchMemo.hasScratchPlacement",
        "KsObject.spareContext",
        "KsObject.arguments",
        "KsObject.io",
        "KsObject.<StartBits>k__BackingField",
        "KsObject.<Parent>k__BackingField",
        "KsObject.<ElementIndex>k__BackingField",
        "ScratchMemo.<Spare>k__BackingField",

        // KsObject.endianState: written and read with Volatile; every writer writes the same answer.
        "KsObject.endianState",

        // KsObject.nesting: [ThreadStatic], one thread's own counter.
        "KsObject.nesting",

        // KsArray: the snapshots are immutable objects, kept by Interlocked.CompareExchange and read with Volatile.Read.
        "KsArray.count",
        "KsArray.walk",
        "KsArray.whole",

        // KsArray.recent: an immutable array of immutable blocks, replaced by Interlocked.CompareExchange, read with Volatile.Read.
        "KsArray.recent",

        // KsArray.stepping: an immutable record of how far a block was stepped through under a budget (its array
        // is only ever written with the values every thread computes), replaced with Volatile.Write and read with Volatile.Read.
        "KsArray.stepping",

        // KsArray.children and KsArray.processed: the dictionary is made once by Interlocked.CompareExchange and is itself thread-safe.
        "KsArray.children",
        "KsArray.processed",

        // KsArray.walking: [ThreadStatic], the walk this thread is in the middle of; and that walk's own
        // progress record, written only by that thread.
        "KsArray.walking",
        "KsArray+InProgress.<Checkpoints>k__BackingField",
        "KsArray+InProgress.<Tail>k__BackingField",
        "KsArray+InProgress.<NextStart>k__BackingField",
        "KsArray+InProgress.<Reached>k__BackingField",
        "KsArray+InProgress.<Window>k__BackingField",
        "KsArray+InProgress.<StepBase>k__BackingField",
        "KsArray+InProgress.<StepStarts>k__BackingField",
        "KsArray+InProgress.<StepFilled>k__BackingField",

        // KsArray.forwardMark: a monotone hint of how far a forward pass has evaluated, advanced with Interlocked.CompareExchange and read
        // with Volatile.Read; a stale value only means evaluated elements are looked at again, whose memos are published.
        "KsArray.forwardMark",
    };

    [Fact]
    public void NoMemoTypeHasAMutableFieldThatIsNotWrittenDown()
    {
        var problems = new List<string>();
        foreach (var type in Types.SelectMany(Nested).Where(type => !type.IsEnum))
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.IsInitOnly || field.IsLiteral)
                {
                    continue;
                }

                var name = $"{(type.DeclaringType is null ? type.Name : type.DeclaringType.Name + "+" + type.Name)}.{field.Name}";
                if (field.IsPrivate)
                {
                    if (!Allowed.Contains(name))
                    {
                        problems.Add($"{type.FullName}.{field.Name} is a private mutable field not on the list");
                    }
                }
                else if (!field.IsStatic)
                {
                    problems.Add($"{type.FullName}.{field.Name} is a {(field.IsPublic ? "public" : "internal")} mutable field");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static IEnumerable<Type> Nested(Type type)
    {
        yield return type;
        foreach (var inner in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(Nested))
        {
            yield return inner;
        }
    }
}
