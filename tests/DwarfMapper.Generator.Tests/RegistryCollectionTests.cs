// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What the <c>[MapTo]</c> registry does with a collection (round 37, R-04). One of the same type on both sides, or one that
    ///     C# converts, used to be handed over: the source and the object made from it then held one list, and what was added to
    ///     either was in both. The same list of another element type was copied, and so was every list of a <c>[DwarfMapper]</c>
    ///     class. A null list stayed null in the one case and was empty in the other.
    /// </summary>
    public class RegistryCollectionTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections;
                                     using System.Collections.Concurrent;
                                     using System.Collections.Frozen;
                                     using System.Collections.Generic;
                                     using System.Collections.Immutable;
                                     using System.Collections.ObjectModel;
                                     using System.Linq;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Doc { public int N { get; set; } public override string ToString() => "doc" + N; }
                                     public class DocSub : Doc { }
                                     public class DocDto { public int N { get; set; } public override string ToString() => "dto" + N; }
                                     public class Tags : List<string> { }
                                     public class Codes : Dictionary<string, int> { public Codes() : base(StringComparer.OrdinalIgnoreCase) { } public new string Comparer => "mine"; }
                                     public class Tally : Dictionary<string, int> { public Tally() : base(StringComparer.OrdinalIgnoreCase) { } public new string Count => "many"; }
                                     public class Written : List<string> { public static implicit operator Written(string[] all) { var w = new Written { "by hand" }; w.AddRange(all); return w; } }
                                     public class Splits : List<string> { public static implicit operator string[](Splits all) => new[] { "by hand", all.Count.ToString() }; }
                                     public class Opened : List<string> { public static explicit operator string[](Opened all) => new[] { "by hand", all.Count.ToString() }; }
                                     public class Steps : IEnumerable { private readonly ArrayList _all = new(); public int Number { get; set; } public void Add(int i) => _all.Add(i); public IEnumerator GetEnumerator() => _all.GetEnumerator(); }
                                     public class StepsDto : IEnumerable { private readonly ArrayList _all = new(); public int Number { get; set; } public void Add(int i) => _all.Add(i); public IEnumerator GetEnumerator() => _all.GetEnumerator(); }
                                     public readonly struct Single : IEnumerable<int> { private readonly int _n; public Single(int n) { _n = n; } public static Single Empty => new(0); public IEnumerator<int> GetEnumerator() { yield return _n; } IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }
                                     public sealed class Fixed : IEnumerable<int> { private readonly int _n; public Fixed(int n) { _n = n; } public IEnumerator<int> GetEnumerator() { yield return _n; } IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); }
                                     public class Keyless : IDictionary<string?, int>
                                     {
                                         private readonly List<KeyValuePair<string?, int>> _all = new() { new(null, 1) };
                                         public int this[string? key] { get => 1; set { } }
                                         public ICollection<string?> Keys => new List<string?> { null };
                                         public ICollection<int> Values => new[] { 1 };
                                         public int Count => 1;
                                         public bool IsReadOnly => true;
                                         public void Add(string? key, int value) { }
                                         public void Add(KeyValuePair<string?, int> item) { }
                                         public void Clear() { }
                                         public bool Contains(KeyValuePair<string?, int> item) => true;
                                         public bool ContainsKey(string? key) => key is null;
                                         public void CopyTo(KeyValuePair<string?, int>[] array, int arrayIndex) => _all.CopyTo(array, arrayIndex);
                                         public bool Remove(string? key) => false;
                                         public bool Remove(KeyValuePair<string?, int> item) => false;
                                         public bool TryGetValue(string? key, out int value) { value = 1; return key is null; }
                                         public IEnumerator<KeyValuePair<string?, int>> GetEnumerator() => _all.GetEnumerator();
                                         IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
                                     }
                                     public static class Shown
                                     {
                                         public static string Of(object? from, object? to) => to is null ? "null" : (ReferenceEquals(from, to) ? "the same " : "a new ") + to.GetType().Name.Split('`')[0] + " " + Text(to);
                                         public static string Text(object? o) => o switch { null => "null", string t => t, IEnumerable e => "[" + string.Join(",", e.Cast<object?>().Select(Text)) + "]", _ => o.ToString()! };
                                     }

                                     """;

        private const string Whole = "Shown.Of(s.V, d.V)";

        /// <summary>Runs one member through the registry.</summary>
        private static string InTheRegistry(string from, string to, string value, string show = Whole, string assembly = "")
        {
            return GeneratorTestHarness.RunProbe(Types.Replace("namespace Demo;", assembly + "\nnamespace Demo;", StringComparison.Ordinal) +
                                                 Member("[MapTo(typeof(Dst))] ", from, to, value) + Probe("s.ToDst()", show));
        }

        /// <summary>Runs one member through a <c>[DwarfMapper]</c> class.</summary>
        private static string InAMapper(string from, string to, string value, string show = Whole, string assembly = "")
        {
            return GeneratorTestHarness.RunProbe(Types.Replace("namespace Demo;", assembly + "\nnamespace Demo;", StringComparison.Ordinal) +
                                                 Member("", from, to, value) + "[DwarfMapper] public partial class M { public partial Dst Map(Src s); }\n" +
                                                 Probe("new M().Map(s)", show));
        }

        private static string Member(string attribute, string from, string to, string value)
        {
            return $"{attribute}public class Src {{ public {from} V {{ get; set; }} = {value}; }}\n" +
                   $"public class Dst {{ public {to} V {{ get; set; }} = default!; }}\n";
        }

        private static string Probe(string map, string show)
        {
            return "public static class Probe { public static string Run() { try { var s = new Src(); var d = " + map + "; return (" + show +
                   ").ToString()!; } catch (Exception e) { return e.GetType().Name; } } }";
        }

        /// <summary>What the generator reports about one member of a <c>[MapTo]</c> source, and what it writes.</summary>
        private static (List<Diagnostic> Reports, string Code) Reported(string from, string to, string directive = "")
        {
            var (diagnostics, code) = GeneratorTestHarness.RunMapToWithSource(
                Types + $"[MapTo(typeof(Dst))] public class Src {{ {directive}public {from} V {{ get; set; }} = default!; }}\n" +
                $"public class Dst {{ public {to} V {{ get; set; }} = default!; }}\n",
                NullableContextOptions.Enable);
            return (diagnostics.ToList(), code);
        }

        private static string Text(Diagnostic diagnostic)
        {
            return diagnostic.Id + ": " + diagnostic.GetMessage(CultureInfo.InvariantCulture);
        }

        [Theory]
        // The same type on both sides.
        [InlineData("List<int>", "List<int>", "new() { 1, 2 }", "a new List [1,2]")]
        [InlineData("int[]", "int[]", "new[] { 1, 2 }", "a new Int32[] [1,2]")]
        [InlineData("string[]", "string[]", "new[] { \"a\" }", "a new String[] [a]")]
        [InlineData("IEnumerable<int>", "IEnumerable<int>", "new List<int> { 1, 2 }", "a new List [1,2]")]
        [InlineData("ICollection<int>", "ICollection<int>", "new List<int> { 1, 2 }", "a new List [1,2]")]
        [InlineData("IList<int>", "IList<int>", "new[] { 1, 2 }", "a new List [1,2]")]
        [InlineData("IReadOnlyList<int>", "IReadOnlyList<int>", "new List<int> { 1, 2 }", "a new List [1,2]")]
        [InlineData("IReadOnlyCollection<int>", "IReadOnlyCollection<int>", "new List<int> { 1, 2 }", "a new List [1,2]")]
        [InlineData("HashSet<int>", "HashSet<int>", "new() { 1, 2 }", "a new HashSet [1,2]")]
        [InlineData("ISet<int>", "ISet<int>", "new HashSet<int> { 1, 2 }", "a new HashSet [1,2]")]
        [InlineData("IReadOnlySet<int>", "IReadOnlySet<int>", "new HashSet<int> { 1, 2 }", "a new HashSet [1,2]")]
        [InlineData("Queue<int>", "Queue<int>", "new(new[] { 1, 2 })", "a new Queue [1,2]")]
        [InlineData("Stack<int>", "Stack<int>", "new(new[] { 1, 2 })", "a new Stack [2,1]")]
        [InlineData("Dictionary<string, int>", "Dictionary<string, int>", "new() { [\"a\"] = 1 }", "a new Dictionary [[a, 1]]")]
        [InlineData("IDictionary<string, int>", "IDictionary<string, int>", "new Dictionary<string, int> { [\"a\"] = 1 }", "a new Dictionary [[a, 1]]")]
        [InlineData("IReadOnlyDictionary<string, int>", "IReadOnlyDictionary<string, int>", "new Dictionary<string, int> { [\"a\"] = 1 }", "a new Dictionary [[a, 1]]")]
        [InlineData("List<Doc>", "List<Doc>", "new() { new Doc { N = 1 } }", "a new List [doc1]")]
        // A type that C# converts.
        [InlineData("List<int>", "IEnumerable<int>", "new() { 1, 2 }", "a new Int32[] [1,2]")]
        [InlineData("List<int>", "IReadOnlyList<int>", "new() { 1, 2 }", "a new List [1,2]")]
        [InlineData("int[]", "IReadOnlyList<int>", "new[] { 1, 2 }", "a new List [1,2]")]
        [InlineData("HashSet<int>", "ISet<int>", "new() { 1, 2 }", "a new HashSet [1,2]")]
        [InlineData("SortedSet<int>", "ICollection<int>", "new() { 2, 1 }", "a new List [1,2]")]
        [InlineData("Dictionary<string, int>", "IReadOnlyDictionary<string, int>", "new() { [\"a\"] = 1 }", "a new Dictionary [[a, 1]]")]
        [InlineData("Tags", "List<string>", "new() { \"a\" }", "a new List [a]")]
        [InlineData("List<DocSub>", "IEnumerable<Doc>", "new() { new DocSub { N = 1 } }", "a new Doc[] [doc1]")]
        [InlineData("DocSub[]", "Doc[]", "new[] { new DocSub { N = 1 } }", "a new Doc[] [doc1]")]
        // Containers the registry had no conversion for.
        [InlineData("List<int>", "HashSet<int>", "new() { 1, 2, 1 }", "a new HashSet [1,2]")]
        [InlineData("List<int>", "ImmutableArray<int>", "new() { 1, 2 }", "a new ImmutableArray [1,2]")]
        [InlineData("int[]", "ImmutableList<int>", "new[] { 1, 2 }", "a new ImmutableList [1,2]")]
        [InlineData("ImmutableArray<int>", "List<int>", "ImmutableArray.Create(1, 2)", "a new List [1,2]")]
        [InlineData("List<Doc>", "IReadOnlyList<DocDto>", "new() { new Doc { N = 1 } }", "a new List [dto1]")]
        [InlineData("Dictionary<int, int>", "Dictionary<string, long>", "new() { [7] = 1 }", "a new Dictionary [[7, 1]]")]
        [InlineData("Dictionary<string, Doc>", "ImmutableDictionary<string, DocDto>", "new() { [\"a\"] = new Doc { N = 1 } }", "a new ImmutableDictionary [[a, dto1]]")]
        [InlineData("ImmutableArray<int>?", "ImmutableArray<int>", "ImmutableArray.Create(1, 2)", "a new ImmutableArray [1,2]")]
        // An operator that has to be asked for is not asked.
        [InlineData("Opened", "string[]", "new() { \"a\" }", "a new String[] [a]")]
        public void A_collection_is_built_again_as_a_mapper_builds_it(string from, string to, string value, string expected)
        {
            Assert.Equal(expected, InAMapper(from, to, value));
            Assert.Equal(expected, InTheRegistry(from, to, value));
        }

        [Theory]
        [InlineData("List<List<int>>", "new() { new() { 1 } }", "ReferenceEquals(s.V[0], d.V[0]) + \" \" + d.V[0][0]", "False 1")]
        [InlineData("int[][]", "new[] { new[] { 1 } }", "ReferenceEquals(s.V[0], d.V[0]) + \" \" + d.V[0][0]", "False 1")]
        [InlineData("ImmutableList<List<int>>", "ImmutableList.Create(new List<int> { 1 })", "ReferenceEquals(s.V[0], d.V[0]) + \" \" + d.V[0][0]", "False 1")]
        [InlineData("ImmutableList<ImmutableArray<List<int>>?>", "ImmutableList.Create<ImmutableArray<List<int>>?>(ImmutableArray.Create(new List<int> { 1 }))", "ReferenceEquals(s.V[0]!.Value[0], d.V[0]!.Value[0]) + \" \" + d.V[0]!.Value[0][0]", "False 1")]
        [InlineData("Dictionary<string, List<int>>", "new() { [\"a\"] = new() { 1 } }", "ReferenceEquals(s.V[\"a\"], d.V[\"a\"]) + \" \" + d.V[\"a\"][0]", "False 1")]
        // An object of the destination's own type is one object in both, in a list as beside it.
        [InlineData("List<Doc>", "new() { new Doc { N = 1 } }", "ReferenceEquals(s.V[0], d.V[0])", "True")]
        [InlineData("Dictionary<string, Doc>", "new() { [\"a\"] = new Doc { N = 1 } }", "ReferenceEquals(s.V[\"a\"], d.V[\"a\"])", "True")]
        public void What_a_collection_holds_goes_the_way_of_a_member(string type, string value, string show, string expected)
        {
            Assert.Equal(expected, InAMapper(type, type, value, show));
            Assert.Equal(expected, InTheRegistry(type, type, value, show));
        }

        [Theory]
        [InlineData("ImmutableList<int>", "ImmutableList<int>", "ImmutableList.Create(1)", "the same [1]")]
        [InlineData("ImmutableList<Doc>", "ImmutableList<Doc>", "ImmutableList.Create(new Doc { N = 1 })", "the same [doc1]")]
        [InlineData("ImmutableList<int>", "IReadOnlyList<int>", "ImmutableList.Create(1)", "the same [1]")]
        [InlineData("ImmutableSortedSet<int>", "ImmutableSortedSet<int>", "ImmutableSortedSet.Create(1)", "the same [1]")]
        [InlineData("ImmutableQueue<Doc>", "ImmutableQueue<Doc>", "ImmutableQueue.Create(new Doc { N = 1 })", "the same [doc1]")]
        [InlineData("ImmutableList<ImmutableList<Doc>>", "ImmutableList<ImmutableList<Doc>>", "ImmutableList.Create(ImmutableList.Create(new Doc { N = 1 }))", "the same [[doc1]]")]
        [InlineData("ImmutableDictionary<string, Doc>", "IReadOnlyDictionary<string, Doc>", "ImmutableDictionary<string, Doc>.Empty.Add(\"a\", new Doc { N = 1 })", "the same [[a, doc1]]")]
        [InlineData("FrozenSet<int>", "FrozenSet<int>", "new[] { 1 }.ToFrozenSet()", "the same [1]")]
        [InlineData("FrozenDictionary<int, Doc>", "IReadOnlyDictionary<int, Doc>", "new Dictionary<int, Doc> { [1] = new Doc { N = 1 } }.ToFrozenDictionary()", "the same [[1, doc1]]")]
        [InlineData("Fixed", "Fixed", "new Fixed(1)", "the same [1]")]
        [InlineData("Single", "Single", "new Single(1)", "a new [1]")]
        [InlineData("string", "IEnumerable<char>", "\"ab\"", "the same ab")]
        // What is written in the destination names no collection.
        [InlineData("List<int>", "object", "new() { 1 }", "the same [1]")]
        [InlineData("List<int>", "IEnumerable", "new() { 1 }", "the same [1]")]
        // An operator of the user's makes a collection of its own.
        [InlineData("string[]", "Written", "new[] { \"a\" }", "a new [by hand,a]")]
        [InlineData("Splits", "string[]", "new() { \"a\" }", "a new [by hand,1]")]
        public void What_nobody_can_change_and_what_is_no_collection_is_handed_over(string from, string to, string value, string expected)
        {
            Assert.Equal(expected, InTheRegistry(from, to, value, "(ReferenceEquals(s.V, d.V) ? \"the same \" : \"a new \") + Shown.Text(d.V)"));
        }

        [Theory]
        [InlineData("List<int>?", "List<int>?", "[]", "null")]
        [InlineData("List<int>?", "List<int>", "[]", "[]")]
        [InlineData("List<int>?", "List<long>?", "[]", "null")]
        [InlineData("int[]?", "int[]?", "[]", "null")]
        [InlineData("IEnumerable<int>?", "IEnumerable<int>?", "[]", "null")]
        [InlineData("Dictionary<string, int>?", "Dictionary<string, int>?", "[]", "null")]
        [InlineData("Dictionary<string, int>?", "Dictionary<string, int>", "[]", "[]")]
        [InlineData("ImmutableList<int>?", "ImmutableList<int>?", "[]", "null")]
        [InlineData("ImmutableList<int>?", "ImmutableList<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>?", "ImmutableArray<int>?", "null", "null")]
        [InlineData("ImmutableArray<int>?", "ImmutableArray<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>?", "List<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>?", "IReadOnlyList<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>?", "IReadOnlyList<int>?", "[]", "null")]
        // An array of this kind that nobody has set is none.
        [InlineData("ImmutableArray<int>", "ImmutableArray<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>", "ImmutableArray<int>?", "null", "null")]
        [InlineData("ImmutableArray<int>", "List<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>", "IReadOnlyList<int>", "[]", "[]")]
        [InlineData("ImmutableArray<int>", "IReadOnlyList<int>?", "[]", "null")]
        public void No_collection_becomes_an_empty_one_or_none_as_NullCollections_says(string from, string to, string byDefault, string underAsNull)
        {
            const string asNull = "[assembly: DwarfMapperDefaults(NullCollections = NullCollectionStrategy.AsNull)]";
            const string show = "Shown.Text(d.V)";

            Assert.Equal((byDefault, underAsNull), (InAMapper(from, to, "default!", show), InAMapper(from, to, "default!", show, asNull)));
            Assert.Equal((byDefault, underAsNull), (InTheRegistry(from, to, "default!", show), InTheRegistry(from, to, "default!", show, asNull)));
        }

        [Fact]
        public void A_collection_that_stays_null_and_one_that_becomes_empty_have_a_helper_each()
        {
            var answer = GeneratorTestHarness.RunProbe(
                Types.Replace("namespace Demo;", "[assembly: DwarfMapperDefaults(NullCollections = NullCollectionStrategy.AsNull)]\nnamespace Demo;", StringComparison.Ordinal) + """
                    [MapTo(typeof(Dst))] public class Src { public List<int>? A { get; set; } public List<int>? B { get; set; } public List<int>? C { get; set; } public Dictionary<int, int>? D { get; set; } public Dictionary<int, int>? E { get; set; } }
                    public class Dst { public List<int>? A { get; set; } = new(); public List<int> B { get; set; } = null!; public IReadOnlyList<int>? C { get; set; } = new List<int>(); public Dictionary<int, int>? D { get; set; } = new(); public Dictionary<int, int> E { get; set; } = null!; }
                    public static class Probe { public static string Run() { var d = new Src().ToDst(); return string.Join(" ", new object?[] { d.A, d.B, d.C, d.D, d.E }.Select(Shown.Text)); } }
                    """);

            Assert.Equal("null [] null null []", answer);
        }

        [Theory]
        [InlineData("Dictionary<string, int>", "Dictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("Dictionary<string, int>", "IDictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("Dictionary<string, int>", "IReadOnlyDictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("Dictionary<string, int>", "Dictionary<string, long>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("Dictionary<string, int>", "ImmutableDictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("ConcurrentDictionary<string, int>", "IDictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("OrderedDictionary<string, int>", "Dictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("ImmutableDictionary<string, List<int>>", "ImmutableDictionary<string, List<int>>", "ImmutableDictionary.Create<string, List<int>>(StringComparer.OrdinalIgnoreCase).Add(\"Key\", new())", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("FrozenDictionary<string, List<int>>", "IReadOnlyDictionary<string, List<int>>", "new Dictionary<string, List<int>> { [\"Key\"] = new() }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)", "d.V.ContainsKey(\"key\")", "True")]
        [InlineData("HashSet<string>", "HashSet<string>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "True")]
        [InlineData("HashSet<string>", "ISet<string>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "True")]
        [InlineData("HashSet<string?>", "HashSet<string>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "True")]
        [InlineData("HashSet<string>", "ImmutableHashSet<string>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "True")]
        [InlineData("ImmutableHashSet<string>", "HashSet<string>", "ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, \"Key\")", "d.V.Contains(\"key\")", "True")]
        [InlineData("FrozenSet<string>", "HashSet<string>", "new[] { \"Key\" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase)", "d.V.Contains(\"key\")", "True")]
        // One of the user's own that hides the comparer behind a member of the name.
        [InlineData("Codes", "Dictionary<string, int>", "new() { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        // And one that hides the number of its entries.
        [InlineData("Tally", "Dictionary<string, int>", "new() { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "True")]
        // Two that are equal by value and told apart by the comparer are two in the copy.
        [InlineData("HashSet<string>", "HashSet<string>", "new(ReferenceEqualityComparer.Instance) { \"a\", new string('a', 1) }", "d.V.Count", "2")]
        // Another type of key is compared by the rules of its own, and a list has no comparer.
        [InlineData("Dictionary<string, int>", "Dictionary<object, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "False")]
        [InlineData("HashSet<string>", "HashSet<object>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "False")]
        [InlineData("HashSet<string>", "List<string>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "False")]
        [InlineData("HashSet<string>", "ImmutableList<string>", "new(StringComparer.OrdinalIgnoreCase) { \"Key\" }", "d.V.Contains(\"key\")", "False")]
        // The comparer of an interface is not known, and a sorted one knows only which of two comes first.
        [InlineData("IDictionary<string, int>", "IDictionary<string, int>", "new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "False")]
        [InlineData("SortedDictionary<string, int>", "Dictionary<string, int>", "new(StringComparer.OrdinalIgnoreCase) { [\"Key\"] = 1 }", "d.V.ContainsKey(\"key\")", "False")]
        public void The_copy_tells_its_keys_apart_as_the_source_does(string from, string to, string value, string show, string expected)
        {
            Assert.Equal(expected, InTheRegistry(from, to, value, show));
        }

        public static TheoryData<string, string, string> CannotBeBuiltAgain => new()
        {
            { "SortedSet<int>", "SortedSet<int>", "System.Collections.Generic.SortedSet<int>" },
            { "ObservableCollection<int>", "ObservableCollection<int>", "System.Collections.ObjectModel.ObservableCollection<int>" },
            { "ObservableCollection<int>", "Collection<int>", "System.Collections.ObjectModel.Collection<int>" },
            { "ConcurrentDictionary<string, int>", "ConcurrentDictionary<string, int>", "System.Collections.Concurrent.ConcurrentDictionary<string, int>" },
            { "Tags", "Tags", "Demo.Tags" },
            { "ArraySegment<int>", "ArraySegment<int>", "System.ArraySegment<int>" },
            // What makes an immutable one can be changed.
            { "ImmutableList<int>.Builder", "ImmutableList<int>.Builder", "System.Collections.Immutable.ImmutableList<int>.Builder" },
            // Its lists would be one in both.
            { "FrozenDictionary<string, List<int>>", "FrozenDictionary<string, List<int>>", "System.Collections.Frozen.FrozenDictionary<string, System.Collections.Generic.List<int>>" },
            { "ImmutableQueue<List<int>>", "ImmutableQueue<List<int>>", "System.Collections.Immutable.ImmutableQueue<System.Collections.Generic.List<int>>" },
            { "ImmutableSortedSet<int[]>", "ImmutableSortedSet<int[]>", "System.Collections.Immutable.ImmutableSortedSet<int[]>" },
            // The collection in a collection is the one named.
            { "List<Tags>", "List<Tags>", "Demo.Tags" },
            { "Dictionary<string, Tags>", "Dictionary<string, Tags>", "Demo.Tags" }
        };

        [Theory]
        [MemberData(nameof(CannotBeBuiltAgain))]
        public void A_collection_that_cannot_be_built_again_is_refused_and_not_handed_over(string from, string to, string named)
        {
            var (reports, code) = Reported(from, to);

            Assert.Equal(
                $"DWARFR05: No built-in conversion for 'V' → 'V' on 'Dst'; the registry cannot build a '{named}', and to hand over the source's " +
                "own would leave one collection in both objects (make the destination a type it can build, such as T[], List<T>, HashSet<T>, " +
                "Dictionary<K, V>, ImmutableList<T>, ImmutableDictionary<K, V> or a generic collection interface, or use the [DwarfMapper] class " +
                "model with a method that copies it)",
                Text(Assert.Single(reports)));
            Assert.Equal("", code);
        }

        /// <summary>No destination takes one whose type does not tell what it holds, so none is advised.</summary>
        [Theory]
        [InlineData("int[,]", "int[,]", "int[*,*]")]
        [InlineData("ArrayList", "ArrayList", "System.Collections.ArrayList")]
        [InlineData("ArrayList", "IList", "System.Collections.IList")]
        public void A_collection_of_nobody_knows_what_is_refused_without_a_type_to_use_instead(string from, string to, string named)
        {
            var (reports, code) = Reported(from, to);

            Assert.Equal(
                $"DWARFR05: No built-in conversion for 'V' → 'V' on 'Dst'; the registry cannot build a '{named}', and to hand over the source's " +
                "own would leave one collection in both objects (use the [DwarfMapper] class model with a method that copies it)",
                Text(Assert.Single(reports)));
            Assert.Equal("", code);
        }

        /// <summary>
        ///     A text is no list of its characters either: <c>"red"</c> became <c>["r", "e", "d"]</c> in a <c>string[]</c> without
        ///     a word. Two collections of the user's own that are not generic were mapped by their members, and what they held was
        ///     lost. The class model refuses them all.
        /// </summary>
        [Theory]
        [InlineData("Tags", "SortedSet<int>")]
        [InlineData("string", "string[]")]
        [InlineData("string", "List<int>")]
        [InlineData("string", "char[]")]
        [InlineData("IEnumerable", "List<int>")]
        [InlineData("Steps", "StepsDto")]
        public void Two_types_with_nothing_in_common_are_still_called_incompatible(string from, string to)
        {
            var (reports, _) = Reported(from, to);

            Assert.Equal(
                "DWARFR05: No built-in conversion for 'V' → 'V' on 'Dst'; the source and destination member types are incompatible (use the " +
                "[DwarfMapper] class model for a custom converter)",
                Text(Assert.Single(reports)));
        }

        [Fact]
        public void A_dictionary_that_leads_back_to_its_own_type_is_refused_as_a_list_is()
        {
            static List<string> Of(string children)
            {
                return GeneratorTestHarness.RunMapTo(Types + $$"""
                    [MapTo(typeof(NodeDto))] public class Node { public Inner In { get; set; } = new(); }
                    public class Inner { public {{children.Replace("@", "Inner", StringComparison.Ordinal)}} All { get; set; } = new(); }
                    public class NodeDto { public InnerDto In { get; set; } = new(); }
                    public class InnerDto { public {{children.Replace("@", "InnerDto", StringComparison.Ordinal)}} All { get; set; } = new(); }
                    """).Select(Text).ToList();
            }

            var list = Of("List<@>");
            Assert.StartsWith("DWARFR06: ", Assert.Single(list), StringComparison.Ordinal);
            Assert.Equal(list, Of("Dictionary<string, @>"));
        }

        [Fact]
        public void Each_member_that_takes_a_null_element_is_reported_though_they_share_a_helper()
        {
            var (diagnostics, code) = GeneratorTestHarness.RunMapToWithSource(
                Types + """
                        [MapTo(typeof(Dst))] public class Src { public List<string?> A { get; set; } = new(); public List<string?> B { get; set; } = new(); public Dictionary<int, Doc?> C { get; set; } = new(); }
                        public class Dst { public List<string> A { get; set; } = new(); public List<string> B { get; set; } = new(); public Dictionary<int, Doc> C { get; set; } = new(); }
                        """,
                NullableContextOptions.Enable);

            const string element = "make the destination's element type nullable (List<T?>, T?[])";
            const string value = "make the destination's value type nullable (Dictionary<K, V?>)";
            var texts = diagnostics.Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(3, texts.Count);
            Assert.Single(texts, t => t.StartsWith("The source element mapped into 'A' is a nullable reference", StringComparison.Ordinal) && t.Contains(element, StringComparison.Ordinal));
            Assert.Single(texts, t => t.StartsWith("The source element mapped into 'B' is a nullable reference", StringComparison.Ordinal) && t.Contains(element, StringComparison.Ordinal));
            Assert.Single(texts, t => t.StartsWith("The source value mapped into 'C' is a nullable reference", StringComparison.Ordinal) && t.Contains(value, StringComparison.Ordinal));
            Assert.Equal(2, code.Split("private static global::System.Collections.Generic.").Length - 1);
        }

        [Theory]
        [InlineData("List<string>?", "List<string>")]
        [InlineData("ImmutableList<string>?", "ImmutableList<string>")]
        [InlineData("Dictionary<string, int>?", "Dictionary<string, int>")]
        public void A_null_list_does_not_land_so_there_is_none_to_report_or_to_accept(string from, string to)
        {
            Assert.Empty(Reported(from, to).Reports);

            var accepted = Assert.Single(Reported(from, to, "[MapProperty(\"V\", AllowNull = true)] ").Reports);
            Assert.Equal("DWARF116", accepted.Id);
            Assert.Contains("its value is converted rather than assigned", accepted.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("IImmutableQueue<int>?", "IImmutableQueue<int>")]
        [InlineData("string?", "IEnumerable<char>")]
        public void A_null_lands_where_there_is_no_empty_collection_to_give(string from, string to)
        {
            var landed = Assert.Single(Reported(from, to).Reports);
            Assert.Equal("DWARFR15", landed.Id);
            Assert.StartsWith("Source member 'V' is a nullable reference", landed.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

            Assert.Empty(Reported(from, to, "[MapProperty(\"V\", AllowNull = true)] ").Reports);
        }

        [Fact]
        public void A_null_key_does_not_land_for_no_dictionary_takes_one()
        {
            const string from = "IDictionary<string?, int>";
            const string to = "IDictionary<string, int>";

            Assert.Empty(Reported(from, to).Reports);
            Assert.Equal("ArgumentNullException", InTheRegistry(from, to, "new Keyless()", "d.V.Count"));
        }

        [Fact]
        public void An_array_of_another_element_type_is_allocated_once()
        {
            var (_, code) = Reported("int[]", "long[]");

            Assert.Contains("var __r = new long[src.Length];", code, StringComparison.Ordinal);
            Assert.DoesNotContain("ToArray", code, StringComparison.Ordinal);
        }
    }
}
