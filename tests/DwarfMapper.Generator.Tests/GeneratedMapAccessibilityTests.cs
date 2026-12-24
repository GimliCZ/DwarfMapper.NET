// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     How far the map of a <c>[GenerateMap]</c> pair is seen (round 37, G-04). It was <c>public</c> whatever its types
    ///     are, and a method cannot be seen further than the types it names: an internal pair on a public mapper was CS0050
    ///     and CS0051 in the generated file.
    /// </summary>
    public class GeneratedMapAccessibilityTests
    {
        private const string Members = "{ public int V { get; set; } }";

        /// <summary>A pair and a mapper: the types' names as the mapper writes them, and the code around its attributes (<c>[@]</c>) and body (<c>#</c>).</summary>
        private sealed record Place(string Name, string A, string B, string Code)
        {
            public string WithMethod(string method)
            {
                return Code.Replace("[@]", "", StringComparison.Ordinal).Replace("#", method, StringComparison.Ordinal);
            }

            public string AsMapper()
            {
                return Code.Replace("[@]", $"[DwarfMapper] [GenerateMap<{A}, {B}>]", StringComparison.Ordinal).Replace("#", "", StringComparison.Ordinal);
            }
        }

        /// <summary>
        ///     Every accessibility of a pair with every one of a mapper: in a namespace, in one class, in a class and one inside
        ///     it, in a class and one derived from it, in two classes that have nothing to do with each other, in the mapper
        ///     itself. Two pairs are not hidden alike.
        /// </summary>
        private static List<Place> Places()
        {
            string[] levels = ["public", "protected internal", "internal", "protected", "private protected", "private"];
            var pairs = levels.Select(level => (Source: level, Target: level)).Append(("internal", "private")).Append(("private", "public")).ToList();
            var places = new List<Place>();
            foreach (var outer in new[] { "public", "internal" })
            {
                places.AddRange(new[] { "public", "internal" }.Select(mapper => new Place($"{outer} pair, {mapper} mapper", "A", "B",
                    $"{outer} class A {Members} {outer} class B {Members} [@] {mapper} partial class M {{ # }}")));

                foreach (var (from, to) in pairs)
                {
                    var hidden = $"{from} class A {Members} {to} class B {Members}";
                    foreach (var mapper in levels)
                    {
                        var name = $"{from} to {to} in a class that is {outer}, {mapper} mapper ";
                        var m = $"[@] {mapper} partial class M {{ # }}";
                        places.Add(new Place(name + "beside it", "A", "B", $"{outer} partial class H {{ {hidden} {m} }}"));
                        places.Add(new Place(name + "in a class inside it", "A", "B", $"{outer} partial class H {{ {hidden} public partial class I {{ {m} }} }}"));
                        places.Add(new Place(name + "in a derived one", "A", "B", $"{outer} class H {{ {hidden} }} {outer} partial class D : H {{ {m} }}"));
                        places.Add(new Place(name + "in another", "H.A", "H.B", $"{outer} class H {{ {hidden} }} {outer} partial class E {{ {m} }}"));
                        places.Add(new Place(name + "around it", "M.A", "M.B", $"{outer} partial class H {{ [@] {mapper} partial class M {{ {hidden} # }} }}"));
                    }
                }
            }

            return places;
        }

        /// <summary>One namespace for each place, each on a line of its own.</summary>
        private static string Source(IEnumerable<string> places)
        {
            return "using DwarfMapper;\n" + string.Join("\n", places.Select((code, i) => $"namespace N{i} {{ {code} }}"));
        }

        /// <summary>Which of the places compile with that method written in the mapper.</summary>
        private static bool[] Accepted(List<Place> places, Func<Place, string> method)
        {
            var source = Source(places.Select(p => p.WithMethod(method(p))));
            var refused = GeneratorTestHarness.BuildCompilation("WrittenByHand", source).GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Location.GetLineSpan().StartLinePosition.Line - 1).ToHashSet();
            return places.Select((_, i) => !refused.Contains(i)).ToArray();
        }

        [Fact]
        public void The_map_of_a_pair_is_seen_as_far_as_the_compiler_lets_it_be()
        {
            var all = Places();
            var writable = Accepted(all, p => $"private {p.B} Map({p.A} a) => null;"); // the others cannot name the pair at all
            var places = all.Where((_, i) => writable[i]).ToList();
            Assert.Equal((388, 484), (places.Count, all.Count));

            var asPublic = Accepted(places, p => $"public {p.B} Map({p.A} a) => null;");
            var asInternal = Accepted(places, p => $"internal {p.B} Map({p.A} a) => null;");
            var expected = places.Select((_, i) => asPublic[i] ? "public" : asInternal[i] ? "internal" : "private").ToList();
            Assert.Equal(["internal", "private", "public"], expected.Distinct().Order(StringComparer.Ordinal));

            var source = Source(places.Select(p => p.AsMapper()));
            Assert.Empty(GeneratorTestHarness.RunAndGetCompilationErrors(source).Select(d => d.ToString()));

            var levels = Regex.Matches(GeneratorTestHarness.RunAll(source).GeneratedSource, @"(\w+) global::N(\d+)\.(?:H\.)?(?:M\.)?B Map\(")
                .ToDictionary(m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m => m.Groups[1].Value);
            var wrong = places.Select((p, i) => $"{p.Name}: {levels[i]}, the compiler takes {expected[i]}").Where((_, i) => levels[i] != expected[i]).ToList();
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        [Theory]
        [InlineData("internal class A { public int V { get; set; } } public class B { public int V { get; set; } }", "A", "B", "internal")]
        [InlineData("public class A { public int V { get; set; } } internal class B { public int V { get; set; } }", "A", "B", "internal")]
        [InlineData("internal class A { public int V { get; set; } } internal class B { public int V { get; set; } }", "System.Collections.Generic.List<A>", "B[]", "internal")]
        [InlineData("internal class K { } public class O<T> { public class A { public int V { get; set; } } } public class B { public int V { get; set; } }", "O<K>.A", "B", "internal")]
        [InlineData("internal class K { } public class A<T> { public int V { get; set; } } public class B { public int V { get; set; } }", "A<A<K>[]>", "B", "internal")]
        [InlineData("public class A { public int V { get; set; } } public class B { public int V { get; set; } }", "A", "B", "public")]
        [InlineData("public class A { public int V { get; set; } } public class B { public int V { get; set; } }", "A[]", "B[]", "public")]
        [InlineData("public class A { public int V { get; set; } } public class B { public int V { get; set; } }", "A[][]", "B[][]", "public")]
        public void One_hidden_type_anywhere_in_the_pair_decides(string types, string source, string target, string expected)
        {
            var code = $"using DwarfMapper; namespace Demo; {types} [DwarfMapper] [GenerateMap<{source}, {target}>] public partial class M;";

            Assert.Empty(GeneratorTestHarness.RunAndGetCompilationErrors(code).Select(d => d.ToString()));
            Assert.Matches(expected + @" global::Demo\.B(\[\])* Map\(", GeneratorTestHarness.RunAll(code).GeneratedSource);
        }

        [Fact]
        public void The_map_of_an_internal_mapper_stays_public_and_implements_an_interface()
        {
            const string code = """
                                using DwarfMapper;
                                namespace Demo;
                                internal class A { public int V { get; set; } }
                                internal class B { public int V { get; set; } }
                                internal interface IMap { B Map(A a); }
                                [DwarfMapper] [GenerateMap<A, B>] internal partial class M : IMap;
                                [GenerateMap<A, B>] public class Host;
                                public static class Probe { public static string Run() => "" + ((IMap)new M()).Map(new A { V = 4 }).V + new HostMapper().Map(new A { V = 2 }).V; }
                                """;

            Assert.Equal("42", GeneratorTestHarness.RunProbe(code));
            Assert.Equal(2, Regex.Count(GeneratorTestHarness.RunAll(code).GeneratedSource, @"public global::Demo\.B Map\("));
        }

        [Theory]
        [InlineData("internal", true)]
        [InlineData("protected internal", true)]
        [InlineData("private", false)]
        [InlineData("protected", false)]
        [InlineData("private protected", false)]
        public void A_map_nobody_outside_can_call_gets_no_extension(string pair, bool extension)
        {
            var code = $"using DwarfMapper; namespace Demo; public partial class H {{ {pair} class A {Members} {pair} class B {Members} [DwarfMapper] [GenerateMap<A, B>] public partial class M; }}";

            Assert.Empty(GeneratorTestHarness.RunAndGetCompilationErrors(code).Select(d => d.ToString()));
            var (_, generated) = GeneratorTestHarness.RunAll(code);
            Assert.Equal(extension, generated.Contains("internal static global::Demo.H.B ToB(this global::Demo.H.A source)", StringComparison.Ordinal));
            Assert.Equal(extension, generated.Contains(" ToB(", StringComparison.Ordinal));
        }
    }
}
