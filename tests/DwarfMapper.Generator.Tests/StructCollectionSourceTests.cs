// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A collection that is a struct - <c>ImmutableArray&lt;T&gt;</c>, or a type of the user's own - is mapped like any other (round 37, C-07 and C-35
    ///     to C-37): into every destination, wherever a collection can stand, written with a <c>?</c> or without. Where there is none, the answer is the one
    ///     a <c>List&lt;T&gt;?</c> gets that is null, which is why that list is one of the sources.
    /// </summary>
    public class StructCollectionSourceTests
    {
        private const string Head =
            "#nullable enable\n" +
            "using System; using System.Collections; using System.Collections.Generic; using System.Collections.Immutable; using System.Linq; using DwarfMapper; namespace Demo;\n" +
            "public struct Row : IReadOnlyCollection<int> { private readonly int[] _all; public Row(params int[] all) { _all = all; } public int Count => _all.Length; " +
            "public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)_all).GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }\n" +
            "public struct Bag<T> : IReadOnlyDictionary<string, T> { private readonly Dictionary<string, T> _all; public Bag(string key, T value) { _all = new() { [key] = value }; } public int Count => _all.Count; " +
            "public T this[string key] => _all[key]; public IEnumerable<string> Keys => _all.Keys; public IEnumerable<T> Values => _all.Values; public bool ContainsKey(string key) => _all.ContainsKey(key); " +
            "public bool TryGetValue(string key, out T value) => _all.TryGetValue(key, out value!); public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => _all.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }\n" +
            "public static class Show { public static string Of(Func<object?> read) { try { return Text(read()); } catch (Exception e) { return e.GetType().Name; } }\n" +
            " static string Text(object? v) => v switch { null => \"null\", string s => s, IDictionary d => \"{\" + string.Join(\",\", d.Keys.Cast<object>().Select(k => k + \":\" + Text(d[k]))) + \"}\", " +
            "IEnumerable e => \"[\" + string.Join(\",\", v.GetType().Name.Contains(\"Set\") ? e.Cast<object?>().Select(Text).OrderBy(t => t, StringComparer.Ordinal) : e.Cast<object?>().Select(Text)) + \"]\", _ => v.ToString()! }; }\n";

        // The type, one with something in it, and one without: null, where the type has a null, and the ImmutableArray<T> nobody has set (C-06).
        private static readonly (string Type, string Value, string? Nothing, string? Unset)[] Sources =
        [
            ("List<int>?", "new List<int> { 1, 2 }", "null", null),
            ("ImmutableArray<int>", "ImmutableArray.Create(1, 2)", null, "default"),
            ("ImmutableArray<int>?", "ImmutableArray.Create(1, 2)", "null", "default(ImmutableArray<int>)"),
            ("Row", "new Row(1, 2)", null, null),
            ("Row?", "new Row(1, 2)", "null", null),
            ("Dictionary<string, int>?", "new Dictionary<string, int> { [\"a\"] = 1 }", "null", null),
            ("Bag<int>", "new Bag<int>(\"a\", 1)", null, null),
            ("Bag<int>?", "new Bag<int>(\"a\", 1)", "null", null),
            ("ImmutableArray<KeyValuePair<string, int>>?", "ImmutableArray.Create(new KeyValuePair<string, int>(\"a\", 1))", "null", "default(ImmutableArray<KeyValuePair<string, int>>)"),
        ];

        private static readonly Dictionary<string, string> Options = new(StringComparer.Ordinal)
        {
            ["default"] = "",
            ["AsNull"] = "(NullCollections = NullCollectionStrategy.AsNull)",
            ["Preserve"] = "(ReferenceHandling = ReferenceHandlingStrategy.Preserve)",
            ["Preserve, AsNull"] = "(ReferenceHandling = ReferenceHandlingStrategy.Preserve, NullCollections = NullCollectionStrategy.AsNull)",
            ["SetNull"] = "(OnCycle = OnCycleStrategy.SetNull)",
            ["SetDefault"] = "(NullStrategy = NullStrategy.SetDefault)",
        };

        // One for each way a collection is filled, with the elements as they are, widened and converted.
        private static readonly string[] Collections =
        [
            "int[]", "long[]", "string[]", "List<int>", "List<long>", "IReadOnlyList<string>", "HashSet<int>", "ISet<string>", "Queue<int>", "Stack<int>", "Stack<string>",
            "IEnumerable<int>", "IEnumerable<string>", "ImmutableArray<int>", "ImmutableArray<long>", "ImmutableArray<string>", "ImmutableList<int>", "IImmutableList<string>",
            "ImmutableHashSet<int>", "IImmutableSet<string>",
        ];

        private static readonly string[] Dictionaries =
        [
            "Dictionary<string, int>", "Dictionary<string, long>", "IDictionary<string, string>", "IReadOnlyDictionary<string, int>", "ImmutableDictionary<string, int>",
            "IImmutableDictionary<string, string>",
        ];

        // Those a query can make.
        private static readonly string[] Projectable = ["int[]", "long[]", "List<int>", "List<long>", "IReadOnlyList<int>", "IEnumerable<int>", "IEnumerable<long>"];

        // What stands on both sides, how the value gets there, and what is read of it.
        private static readonly Dictionary<string, (string Holds, string Value, string Read)> Members = new(StringComparer.Ordinal)
        {
            ["member"] = ("*", "v", ""),
            ["argument"] = ("*", "v", ""),
            ["updated"] = ("*", "v", ""),
            ["projected"] = ("*", "v", ""),
            ["element"] = ("List<*>", "new() { v }", "[0]"),
            ["value"] = ("Dictionary<string, *>", "new() { [\"k\"] = v }", "[\"k\"]"),
        };

        private static bool IsNullable(string type) => type.EndsWith('?');

        private static bool IsStruct(string type) => type.StartsWith("ImmutableArray<", StringComparison.Ordinal) || type.StartsWith("Bag<", StringComparison.Ordinal) || type.TrimEnd('?') == "Row";

        private static bool IsDictionary(string type) => type.StartsWith("Bag<", StringComparison.Ordinal) || type.Contains("Dictionary", StringComparison.Ordinal) || type.Contains("KeyValuePair", StringComparison.Ordinal);

        // What a null gives: the null, where the destination can hold it and either is asked to or is an ImmutableArray<T>?; and otherwise nothing.
        private static string OfNothing(string to, string options)
        {
            return IsNullable(to) && (options.Contains("AsNull", StringComparison.Ordinal) || IsStruct(to)) ? "null" : IsDictionary(to) ? "{}" : "[]";
        }

        public static TheoryData<string, string> Everywhere()
        {
            var rows = new TheoryData<string, string>();
            foreach (var place in Members.Keys.Append("declared").Append("generated"))
            foreach (var options in place == "projected" ? ["default", "AsNull"] : new[] { "default", "AsNull", "Preserve" })
                rows.Add(options, place);

            // (The others have nothing to say of a collection of numbers.)
            foreach (var options in new[] { "Preserve, AsNull", "SetNull", "SetDefault" })
            foreach (var place in new[] { "member", "declared" })
                rows.Add(options, place);

            return rows;
        }

        [Theory]
        [MemberData(nameof(Everywhere))]
        public void It_is_mapped_into_every_destination_as_a_list_is(string options, string place)
        {
            // (An attribute takes a type argument with a '?' only where that makes another type.)
            var pairs = Sources.Where(source => place != "projected" || !IsDictionary(source.Type)).SelectMany(source => (IsDictionary(source.Type) ? Dictionaries : place == "projected" ? Projectable : Collections)
                .SelectMany(to => place != "generated" || IsStruct(to) ? new[] { to, to + "?" } : [to])
                .Select(to => (From: source.Type, To: to))).ToList();

            var said = Run(options, place, pairs);

            var wrong = pairs.Zip(said).SelectMany(row =>
            {
                var ((from, to), answers) = row;
                var full = IsDictionary(from) ? "{a:1}" : "[1,2]";

                // A map that is itself given a null for a class throws, whatever it maps.
                var none = !IsNullable(from) ? full : !IsStruct(from) && place is "declared" or "generated" ? "ArgumentNullException" : OfNothing(to, options);

                // (A query guards what may be null, and asks nothing of an array. The same type on both sides is handed over as it is.)
                var unset = place == "projected" || Array.Find(Sources, source => source.Type == from).Unset is null ? full
                    : from == to && IsNullable(from) && place is not ("declared" or "generated") ? "InvalidOperationException" : OfNothing(to, options);
                return new[] { (Said: answers[0], Expected: full), (Said: answers[1], Expected: none), (Said: answers[2], Expected: unset) }
                    .Where(answer => answer.Said != answer.Expected).Select(answer => $"{from} into {to}: {answer.Said} and not {answer.Expected}");
            }).ToList();
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        // What each pair makes of the source with something in it, of the one without, and of the array nobody has set.
        private static List<string[]> Run(string options, string place, List<(string From, string To)> pairs)
        {
            string Each(string separator, Func<string, string, string, string> text) =>
                string.Join(separator, pairs.Select((pair, i) => text(pair.From, pair.To, i.ToString(CultureInfo.InvariantCulture))));
            string types, maps, made, read;
            if (Members.TryGetValue(place, out var member))
            {
                string Holding(string type) => member.Holds.Replace("*", type, StringComparison.Ordinal);
                types = $"public class A {{ {Each(" ", (from, _, n) => $"public {Holding(from)} P{n} {{ get; set; }} = default!;")} }}\n" + (place == "argument"
                    ? $"public record B({Each(", ", (_, to, n) => $"{Holding(to)} P{n}")});"
                    : $"public class B {{ {Each(" ", (_, to, n) => $"public {Holding(to)} P{n} {{ get; set; }} = default!;")} }}");
                maps = place switch { "updated" => "public partial B Map(A a, B b);", "projected" => "public partial IQueryable<B> Map(IQueryable<A> a);", _ => "public partial B Map(A a);" };
                made = $"var one = Of(Make.One); var none = Of(Make.None); var unset = Of(Make.{(place == "projected" ? "One" : "Unset")});";
                read = Each(", ", (_, _, n) => $"new[] {{ Show.Of(() => one.Value.P{n}{member.Read}), Show.Of(() => none.Value.P{n}{member.Read}), Show.Of(() => unset.Value.P{n}{member.Read}) }}");
                var a = $"new A {{ {Each(", ", (from, _, n) => $"P{n} = {member.Value.Replace("v", $"make.{Name(from)}", StringComparison.Ordinal)}")} }}";
                made += $" static Lazy<B> Of(Make make) => new(() => new M().Map({place switch { "updated" => a + ", new B())", "projected" => $"new[] {{ {a} }}.AsQueryable()).Single()", _ => a + ")" }});";
            }
            else
            {
                // A pair of its own for each destination, or two of them would be told apart by what they return.
                string Argument(string type) => IsStruct(type) ? type : type.TrimEnd('?');
                types = place == "generated" ? Each("\n", (from, to, n) => $"[DwarfMapper{Options[options]}] [GenerateMap<{Argument(from)}, {to}>] public partial class M{n} {{ }}") : "";
                maps = place == "declared" ? Each(" ", (from, to, n) => $"public partial {to} Map{n}({from} a);") : "";
                made = "";
                read = Each(", ", (from, _, n) =>
                {
                    var map = place == "declared" ? $"new M().Map{n}" : $"new M{n}().Map";
                    return $"new[] {{ Show.Of(() => {map}(Make.One.{Name(from)}!)), Show.Of(() => {map}(Make.None.{Name(from)}!)), Show.Of(() => {map}(Make.Unset.{Name(from)}!)) }}";
                });
            }

            string Name(string type) => "S" + Array.FindIndex(Sources, s => s.Type == type).ToString(CultureInfo.InvariantCulture);
            string Values(Func<(string Type, string Value, string? Nothing, string? Unset), string> value) => string.Join(", ", Sources.Select(s => $"{Name(s.Type)} = {value(s)}"));
            var source = Head + types + $"\n[DwarfMapper{Options[options]}] public partial class M {{ {maps} }}\n" +
                         $"public class Make {{ {string.Join(" ", Sources.Select(s => $"public {s.Type} {Name(s.Type)};"))} public static Make One => new() {{ {Values(s => s.Value)} }}; public static Make None => new() {{ {Values(s => s.Nothing ?? s.Value)} }}; public static Make Unset => new() {{ {Values(s => s.Unset ?? s.Value)} }}; }}\n" +
                         $"public static class Probe {{ public static List<string[]> Run() {{ {made} return new() {{ {read} }}; }} }}\n";

            return Assert.IsType<List<string[]>>(Value(source));
        }

        [Theory]
        [InlineData("ImmutableArray<int>", "ImmutableArray<int>", "collection type 'ImmutableArray<int>' is")]
        [InlineData("ImmutableArray<int>?", "ImmutableArray<int>", "collection type 'ImmutableArray<int>' is")]
        [InlineData("ImmutableArray<int>?", "ISet<int>", "collection type 'ISet<int>' is")]
        [InlineData("ImmutableArray<List<int>>?", "ImmutableArray<List<int>>?", "collection type 'ImmutableArray<List<int>>?' is")]
        [InlineData("Bag<int>", "IReadOnlyDictionary<string, int>", "Dictionary targets are")]
        [InlineData("Bag<int>?", "IReadOnlyDictionary<string, int>", "Dictionary targets are")]
        [InlineData("Bag<int>?", "IReadOnlyDictionary<string, int>?", "Dictionary targets are")]
        public void What_a_query_cannot_make_is_refused_with_a_question_mark_as_without(string from, string to, string what)
        {
            var refused = Assert.Single(GeneratorAssert.Reports(
                Head + $"public class A {{ public {from} V {{ get; set; }} }} public class B {{ public {to} V {{ get; set; }} = default!; }}\n[DwarfMapper] public partial class M {{ public partial IQueryable<B> Map(IQueryable<A> a); }}", "DWARF028"));

            Assert.Contains(what + " not translatable in projection", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("public partial B Map(A a);", "new M().Map(a)")]
        [InlineData("public partial IQueryable<B> Map(IQueryable<A> a);", "new M().Map(new[] { a }.AsQueryable()).Single()")]
        public void The_same_type_on_both_sides_is_handed_over_as_it_is(string map, string call)
        {
            // (Two immutable arrays are equal when they are one array, and a helper that is given one makes no other of it.)
            var source = Head + "public class A { public ImmutableArray<int>? V { get; set; } = ImmutableArray.Create(1, 2); } public class B { public ImmutableArray<int>? V { get; set; } }\n" +
                         $"[DwarfMapper] public partial class M {{ {map} }}\npublic static class Probe {{ public static object Run() {{ var a = new A(); return a.V == {call}.V; }} }}\n";

            Assert.Equal(true, Value(source));
            Assert.DoesNotContain(GeneratedNames.Collection, GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
        }

        public static TheoryData<string, string> Holders()
        {
            var rows = new TheoryData<string, string>();
            foreach (var place in Members.Keys.Where(place => place != "projected").Append("declared"))
            foreach (var type in new[] { "List<List<int>>?", "ImmutableArray<List<int>>", "ImmutableArray<List<int>>?", "ImmutableArray<IReadOnlyList<int>>?" })
                rows.Add(place, type);

            return rows;
        }

        [Theory]
        [MemberData(nameof(Holders))]
        public void The_same_type_is_copied_where_what_is_in_it_can_change(string place, string type)
        {
            ArgumentNullException.ThrowIfNull(type);
            var element = type[(type.IndexOf('<', StringComparison.Ordinal) + 1)..type.LastIndexOf('>')];
            var value = type.StartsWith("List", StringComparison.Ordinal) ? $"new List<{element}> {{ inner }}" : $"ImmutableArray.Create<{element}>(inner)";
            var (holds, made, read) = place == "declared" ? ("*", "v", "") : Members[place];
            var holder = holds.Replace("*", type, StringComparison.Ordinal);
            var source = Head + $"public class A {{ public {holder} V {{ get; set; }} = default!; }} " + (place == "argument" ? $"public record B({holder} V);" : $"public class B {{ public {holder} V {{ get; set; }} = default!; }}") +
                         $"\n[DwarfMapper] public partial class M {{ {place switch { "declared" => $"public partial {type} Map({type} a);", "updated" => "public partial B Map(A a, B b);", _ => "public partial B Map(A a);" }} }}\n" +
                         $"public static class Probe {{ public static string Run() {{ var inner = new List<int> {{ 1 }}; {type} v = {value}; " +
                         $"IEnumerable<IEnumerable<int>>? got = {(place == "declared" ? "new M().Map(v)" : $"new M().Map(new A {{ V = {made} }}{(place == "updated" ? ", new B()" : "")}).V{read}")}; return ReferenceEquals(inner, got!.Single()) ? \"the source's own\" : \"a copy\"; }} }}\n";

            Assert.Equal("a copy", Value(source));
        }

        [Theory]
        [InlineData("ImmutableArray<List<int>>", "ImmutableArray<List<int>>", "is not immutable")]
        [InlineData("ImmutableArray<List<int>>?", "ImmutableArray<List<int>>?", "is not immutable")]
        [InlineData("ImmutableArray<string?>", "ImmutableArray<string>", "elements differ in nullability")]
        [InlineData("ImmutableArray<string?>?", "ImmutableArray<string>?", "elements differ in nullability")]
        public void It_is_not_shared_where_the_array_in_it_is_not(string from, string to, string why)
        {
            var refused = Assert.Single(GeneratorAssert.Reports(
                Head + $"public class A {{ public {from} V {{ get; set; }} }} public class B {{ public {to} V {{ get; set; }} }}\n[DwarfMapper] public partial class M {{ [MapShare(\"V\")] public partial B Map(A a); }}", "DWARF104"));

            Assert.Contains(why, refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("default", "ImmutableArray<IReadOnlyList<int>>", "True []")]
        [InlineData("default", "ImmutableArray<IReadOnlyList<int>>?", "True null")]
        [InlineData("AsNull", "ImmutableArray<IReadOnlyList<int>>?", "True null")]
        [InlineData("AsNull", "ImmutableArray<int>?", "True null")]
        [InlineData("Preserve", "ImmutableArray<IReadOnlyList<int>>?", "True null")]
        public void It_is_shared_where_the_array_in_it_is_and_its_null_is_kept(string options, string type, string expected)
        {
            ArgumentNullException.ThrowIfNull(type);
            var element = type.Contains("int>>", StringComparison.Ordinal) ? "(IReadOnlyList<int>)new List<int> { 1 }" : "1";
            var source = Head + $"public class A {{ public {type} V {{ get; set; }} = ImmutableArray.Create({element}); }} public class B {{ public {type} V {{ get; set; }} }}\n" +
                         $"[DwarfMapper{Options[options]}] public partial class M {{ [MapShare(\"V\")] public partial B Map(A a); }}\n" +
                         "public static class Probe { public static string Run() { var a = new A(); return (a.V == new M().Map(a).V) + \" \" + Show.Of(() => new M().Map(new A { V = default }).V); } }\n";

            Assert.Equal(expected, Value(source));
            Assert.DoesNotContain(GeneratedNames.Collection, GeneratorTestHarness.Run(source).GeneratedSource, StringComparison.Ordinal);
        }

        // A body that says nothing of an ImmutableArray<T> leaves it unset. That is no value to take over, as a null is none.
        [Theory]
        [InlineData("(SkipNullSourceMembers = true)", "public partial B Map(A a);", "Map(a)")]
        [InlineData("(SkipNullSourceMembers = true)", "public partial B Map(A a, B b);", "Map(a, new B())")]
        [InlineData("", "[MapNullSkip] public partial B Map(A a);", "Map(a)")]
        [InlineData("", "[MapNullSkip] public partial B Map(A a, B b);", "Map(a, new B())")]
        [InlineData("(SkipNullSourceMembers = true, ReferenceHandling = ReferenceHandlingStrategy.Preserve)", "public partial B Map(A a);", "Map(a)")]
        [InlineData("(SkipNullSourceMembers = true)", "private static B Make(A a) => new B();", "Map(a)")]
        public void An_unset_array_is_skipped_where_a_null_is(string options, string map, string call)
        {
            ArgumentNullException.ThrowIfNull(map);
            var pairs = new[] { "List<int>?", "ImmutableArray<int>", "ImmutableArray<int>?" }
                .SelectMany(from => new[] { "int[]", "List<int>", "List<long>", "HashSet<string>", "ImmutableArray<int>", "ImmutableArray<int>?", "ImmutableArray<long>", "ImmutableArray<string>?" }.Select(to => (From: from, To: to))).ToList();
            string Each(string separator, Func<string, string, int, string> text) => string.Join(separator, pairs.Select((pair, i) => text(pair.From, pair.To, i)));
            string Of(string type, string number) => type.TrimEnd('?') switch
            {
                "int[]" => $"new int[] {{ {number} }}", "HashSet<string>" => $"new HashSet<string> {{ \"{number}\" }}", "ImmutableArray<string>" => $"ImmutableArray.Create(\"{number}\")",
                "ImmutableArray<long>" => $"ImmutableArray.Create({number}L)", "ImmutableArray<int>" => $"ImmutableArray.Create({number})", var list => $"new {list} {{ {number} }}",
            };
            var attributes = map.Contains("Make", StringComparison.Ordinal) ? "[GenerateMap<A, B>] [MapConstructor<A, B>(\"Make\")] " : "";
            string Source(Func<string, string> value) => Head +
                $"public class A {{ {Each(" ", (from, _, n) => $"public {from} P{n} {{ get; set; }} = {value(from)};")} }}\npublic class B {{ {Each(" ", (_, to, n) => $"public {to} P{n} {{ get; set; }} = {Of(to, "9")};")} }}\n" +
                $"{attributes}[DwarfMapper{options}] public partial class M {{ {map} }}\n" +
                $"public static class Probe {{ public static List<string> Run() {{ var a = new A(); var b = new M().{call}; return new() {{ {Each(", ", (_, _, n) => $"Show.Of(() => b.P{n})")} }}; }} }}\n";

            Assert.Equal(pairs.Select(_ => "[1]"), Assert.IsType<List<string>>(Value(Source(from => Of(from, "1")))));
            Assert.Equal(pairs.Select(_ => "[9]"), Assert.IsType<List<string>>(Value(Source(from => from.StartsWith("List", StringComparison.Ordinal) ? "null" : "default(ImmutableArray<int>)"))));
        }

        [Theory]
        [InlineData("ImmutableArray<int>", "a.V is { IsDefault: false }")]
        [InlineData("ImmutableArray<int>?", "a.V is { IsDefault: false }")]
        [InlineData("ImmutableList<int>?", "a.V is not null")]
        public void An_array_that_is_skipped_when_unset_is_asked_for_that_once(string type, string guard)
        {
            var source = Head + $"public class A {{ public {type} V {{ get; set; }} }} public class B {{ public {type} V {{ get; set; }} }}\n" +
                         "[DwarfMapper(SkipNullSourceMembers = true)] public partial class M { public partial B Map(A a); }";

            Assert.Contains($"if ({guard}) __dwarf_target.V = a.V;", GeneratorAssert.EmitsCompilableCode(source), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("ImmutableArray<int>", "List<int>", "InvalidOperationException")]
        [InlineData("ImmutableArray<int>", "long[]", "InvalidOperationException")]
        [InlineData("ImmutableArray<int>?", "List<int>", "[]")]
        [InlineData("ImmutableArray<int>?", "long[]", "[]")]
        public void A_query_guards_an_unset_array_where_it_guards_a_null(string from, string to, string expected)
        {
            ArgumentNullException.ThrowIfNull(from);
            // The documented bound: a query guards what may be null, and nothing else. To the type's own == an unset array is null.
            var source = Head + $"public class A {{ public {from} V {{ get; set; }} = default(ImmutableArray<int>); }} public class B {{ public {to} V {{ get; set; }} = default!; }}\n" +
                         "[DwarfMapper] public partial class M { public partial IQueryable<B> Map(IQueryable<A> a); }\n" +
                         "public static class Probe { public static string Run() => Show.Of(() => new M().Map(new[] { new A() }.AsQueryable()).Single().V); }\n";

            Assert.Equal(expected, Value(source));
            // Behind its guard the query reads what is in it. The Nullable itself would do in memory, boxed, and is nothing that a provider knows.
            Assert.Contains($">(__s.V{(from.EndsWith('?') ? ".Value" : "")}, __i0 =>", GeneratorAssert.EmitsCompilableCode(source), StringComparison.Ordinal);
        }

        public static TheoryData<string, string> Trees()
        {
            var rows = new TheoryData<string, string>();
            foreach (var options in new[] { "default", "AsNull", "SetNull", "Preserve", "Preserve, AsNull" })
            foreach (var from in new[] { "ImmutableArray<Node>", "ImmutableArray<Node>?", "ImmutableArray<KeyValuePair<string, Node>>", "ImmutableArray<KeyValuePair<string, Node>>?" })
                rows.Add(options, from);

            return rows;
        }

        // A tree, whose leaves have no array: the helpers are those of a type that leads back to itself.
        [Theory]
        [MemberData(nameof(Trees))]
        public void The_leaf_of_a_tree_has_an_unset_array(string options, string from)
        {
            ArgumentNullException.ThrowIfNull(from);
            var pairs = IsDictionary(from);
            var targets = (pairs ? new[] { "Dictionary<string, *>", "IReadOnlyDictionary<string, *>", "ImmutableDictionary<string, *>" } : ["*[]", "List<*>", "HashSet<*>", "IEnumerable<*>", "Stack<*>", "ImmutableArray<*>", "ImmutableList<*>"])
                .SelectMany(to => new[] { to, to + "?" }).ToList();
            string Each(string separator, Func<string, int, string> text) => string.Join(separator, targets.Select((to, i) => text(to.Replace("*", $"D{i}", StringComparison.Ordinal), i)));
            var source = Head +
                         $"public class Node {{ public int N {{ get; set; }} public {from} Kids {{ get; set; }} = default({from.TrimEnd('?')}); }}\n" +
                         Each("\n", (to, i) => $"public class D{i} {{ public int N {{ get; set; }} public {to} Kids {{ get; set; }} = default!; }}") + "\n" +
                         $"[DwarfMapper{Options[options]}] public partial class M {{ {Each(" ", (_, i) => $"public partial D{i} Map{i}(Node a);")} }}\n" +
                         $"public static class Probe {{ public static List<string> Run() {{ var leaf = new Node {{ N = 2 }}; var root = new Node {{ N = 1, Kids = ImmutableArray.Create({(pairs ? "new KeyValuePair<string, Node>(\"a\", leaf)" : "leaf")}) }}; " +
                         $"return new() {{ {Each(", ", (_, i) => $"Show.Of(() => {{ var kid = new M().Map{i}(root).Kids{(targets[i].StartsWith("ImmutableArray", StringComparison.Ordinal) && targets[i].EndsWith('?') ? "!.Value" : "!")}.Single(){(pairs ? ".Value" : "")}; return kid.N + Show.Of(() => kid.Kids); }})")} }}; }} }}\n";

            var said = Assert.IsType<List<string>>(Value(source));

            Assert.Empty(targets.Zip(said).Where(row => row.Second != "2" + OfNothing(row.First, options)).Select(row => $"{row.First}: {row.Second} and not 2{OfNothing(row.First, options)}"));
        }

        // What its elements go through: two of them, and what is said of both.
        private static readonly (string From, string To, string Two, string Says)[] Elements =
        [
            ("Point", "Place", "new Point { X = 1 }, new Point { X = 2 }", "[1,2]"),
            ("Size", "Extent", "Size.S, Size.L", "[S,L]"),
            ("Item", "ItemDto", "new Item { N = 1 }, new Item { N = 2 }", "[1,2]"),
            ("Item?", "ItemDto?", "new Item { N = 1 }, null", "[1,null]"),
            ("int?", "long?", "1, null", "[1,null]"),
            ("ImmutableArray<int>?", "List<long>", "ImmutableArray.Create(1), null", "[[1],[]]"),
        ];

        private static readonly string[] Around = ["ImmutableArray<*>", "ImmutableArray<*>?", "*[]", "List<*>", "IEnumerable<*>?", "ImmutableList<*>", "Stack<*>"];

        [Theory]
        [InlineData("default")]
        [InlineData("AsNull")]
        [InlineData("Preserve")]
        [InlineData("SetNull")]
        public void Its_elements_are_mapped_as_those_of_a_list(string options)
        {
            string In(string collection, string element) => collection.Replace("*", element, StringComparison.Ordinal);
            var pairs = Elements.SelectMany(e => new[] { "List<*>?", "ImmutableArray<*>", "ImmutableArray<*>?" }.SelectMany(from => Around.Select(to => (Element: e, From: In(from, e.From), To: In(to, e.To))))).ToList();
            string Each(string separator, Func<(string From, string To, string Two, string Says), string, string, int, string> text) => string.Join(separator, pairs.Select((pair, i) => text(pair.Element, pair.From, pair.To, i)));
            var source = Head +
                         "public struct Point { public int X { get; set; } } public struct Place { public int X { get; set; } public override string ToString() => X.ToString(); } public enum Size { S, L } public enum Extent { S, L }\n" +
                         "public class Item { public int N { get; set; } } public class ItemDto { public int N { get; set; } public override string ToString() => N.ToString(); }\n" +
                         $"public class A {{ {Each(" ", (e, from, _, n) => $"public {from} P{n} {{ get; set; }} = {(from.StartsWith("List", StringComparison.Ordinal) ? $"new List<{e.From}> {{ {e.Two} }}" : $"ImmutableArray.Create<{e.From}>({e.Two})")};")} }}\n" +
                         $"public class B {{ {Each(" ", (_, _, to, n) => $"public {to} P{n} {{ get; set; }} = default!;")} }}\n" +
                         $"[DwarfMapper{Options[options]}] public partial class M {{ public partial B Map(A a); }}\n" +
                         $"public static class Probe {{ public static List<string> Run() {{ var b = new M().Map(new A()); return new() {{ {Each(", ", (_, _, _, n) => $"Show.Of(() => b.P{n})")} }}; }} }}\n";

            var said = Assert.IsType<List<string>>(Value(source));

            Assert.Empty(pairs.Zip(said).Where(row => row.Second != row.First.Element.Says).Select(row => $"{row.First.From} into {row.First.To}: {row.Second}"));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
        }

        public static TheoryData<string, string, string, string> Cycles()
        {
            var rows = new TheoryData<string, string, string, string>();
            foreach (var (from, to) in new[]
                     {
                         ("ImmutableArray<Node>?", "NodeDto[]?"), ("ImmutableArray<Node>?", "List<NodeDto>?"), ("ImmutableArray<Node>?", "ImmutableArray<NodeDto>?"), ("ImmutableArray<Node>?", "Stack<NodeDto>?"),
                         ("Bag<Node>?", "Dictionary<string, NodeDto>?"), ("Bag<Node>?", "ImmutableDictionary<string, NodeDto>?"),
                     })
            {
                rows.Add("default", from, to, "DwarfMappingDepthException");
                rows.Add("SetNull", from, to, "1 of nothing");
                rows.Add("Preserve", from, to, "1 of 1");
            }

            return rows;
        }

        [Theory]
        [MemberData(nameof(Cycles))]
        public void A_cycle_through_it_is_cut_and_an_object_in_it_is_shared_as_through_a_list(string options, string from, string to, string expected)
        {
            ArgumentNullException.ThrowIfNull(from);

            // (It is read a thousand times at most, so that a map that is not cut says so.)
            var (make, items) = IsDictionary(from) ? ("new Bag<Node>(\"a\", node)", "dto.Next?.Values") : ("ImmutableArray.Create(node)", "((IEnumerable<NodeDto?>?)dto.Next)?");
            var source = Head +
                         $"public class Node {{ private int _reads; private {from} _next; public int N {{ get; set; }} public {from} Next {{ get => ++_reads > 1000 ? throw new InvalidOperationException() : _next; set => _next = value; }} }}\n" +
                         $"public class NodeDto {{ public int N {{ get; set; }} public {to} Next {{ get; set; }} }}\n" +
                         $"[DwarfMapper{Options[options]}] public partial class M {{ public partial NodeDto Map(Node a); }}\n" +
                         $"public static class Probe {{ public static string Run() => Show.Of(() => {{ var node = new Node {{ N = 1 }}; node.Next = {make}; var dto = new M().Map(node); " +
                         $"var next = {items}.Single(); return dto.N + \" of \" + (next is null ? \"nothing\" : ReferenceEquals(next, dto) ? next.N : \"another\"); }}); }}\n";

            Assert.Equal(expected, Value(source));
        }

        private static object? Value(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);

            Assert.True(assembly is not null, string.Join("\n", diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Concat(errors).Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture)).Distinct()));
            return assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null);
        }
    }
}
