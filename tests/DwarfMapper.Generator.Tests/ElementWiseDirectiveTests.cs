// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <c>DWARF090</c> — the directives a span or async-stream map cannot apply, and the ones it must not
    ///     complain about.
    /// </summary>
    /// <remarks>
    ///     The interesting half is the negative. A class-level <c>[MapIgnore]</c> is class-WIDE and legitimately
    ///     matches nothing on some of the pairs the class declares, so reporting it against every element pair
    ///     would name a pair the caller never wrote about — the objection
    ///     <c>ReportClassIgnoresThatDoNotReachElements</c> makes in its own comment, and which was not applied to
    ///     <c>[MapIgnore]</c> until these tests existed.
    /// </remarks>
    public class ElementWiseDirectiveTests
    {
        /// <summary>
        ///     The shape the Important in A7's review named: one class, a create map over one pair and a span map
        ///     over an UNRELATED pair. The class-level ignore is about the create map's target and names nothing
        ///     on the span element's — so there is nothing here to tell the caller, and the remedy the message
        ///     would print (<c>[MapIgnore&lt;Bar&gt;("Id")]</c>) would be about a type with no such member.
        /// </summary>
        [Fact]
        public void Class_level_MapIgnore_naming_no_member_of_the_element_pair_is_not_reported()
        {
            const string s = """
                             using System;
                             using DwarfMapper;
                             namespace Demo;
                             public class Src { public int Id { get; set; } public string Name { get; set; } }
                             public class Dst { public int Id { get; set; } public string Name { get; set; } }
                             public struct Foo { public double Weight { get; set; } }
                             public struct Bar { public double Weight { get; set; } }
                             [DwarfMapper]
                             [MapIgnore("Id")]
                             public partial class M
                             {
                                 public partial Dst Map(Src s);
                                 public partial void MapSpan(ReadOnlySpan<Foo> src, Span<Bar> dst);
                             }
                             """;
            GeneratorAssert.DoesNotReport(s, "DWARF090");
        }

        /// <summary>
        ///     The other side of the same filter: where the class-level ignore DOES name a member of the element
        ///     pair's target and the class declares no map of that pair, the elements are copied whole, and that is what
        ///     <c>DWARF090</c> exists to state. Without this test the fix above could be "never report
        ///     the class site", which would silently re-open finding D1's class-site half.
        /// </summary>
        [Fact]
        public void Class_level_MapIgnore_naming_a_member_of_the_element_pair_is_reported()
        {
            const string s = """
                             using System;
                             using DwarfMapper;
                             namespace Demo;
                             public class Src { public int Id { get; set; } public string Name { get; set; } }
                             public class Dst { public int Id { get; set; } public string Name { get; set; } }
                             [DwarfMapper]
                             [MapIgnore("Id")]
                             public partial class M
                             {
                                 public partial void MapSpan(ReadOnlySpan<Src> src, Span<Dst> dst);
                             }
                             """;
            var reported = GeneratorAssert.Reports(s, "DWARF090");
            Assert.Contains("[MapIgnore<Dst>(\"Id\")]",
                reported[0].GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        /// <summary>
        ///     Where the class declares a map of the element pair, its ignore holds for that pair wherever it is met, and for the
        ///     elements of a span or a stream too. The report said that it did not reach them, and offered the form that names the
        ///     pair for something that was done already (round 37, M-37).
        /// </summary>
        [Theory]
        [InlineData("", "public partial Dst One(Src s);", "MapSpan")]
        [InlineData("[GenerateMap<Src, Dst>]", "", "MapSpan")]
        [InlineData("", "public partial void Put(Src s, Dst into);", "MapSpan")]
        [InlineData("", "public partial Dst With(Src s, string text);", "MapSpan")]
        [InlineData("", "public partial IQueryable<Dst> Project(IQueryable<Src> q);", "MapSpan")]
        [InlineData("", "public partial Dst One(Src s);", "MapStream")]
        public void Class_level_MapIgnore_is_not_reported_where_the_class_declares_the_element_pair(string onClass, string declared, string map)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit($$"""
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using System.Threading.Tasks;
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Id { get; set; } = 5; public string Name { get; set; } = "name"; }
                public class Dst { public int Id { get; set; } public string Name { get; set; } = ""; }
                [DwarfMapper] [MapIgnore("Id")] {{onClass}}
                public partial class M
                {
                    {{declared}}
                    public partial {{(map == "MapSpan" ? "void MapSpan(ReadOnlySpan<Src> src, Span<Dst> dst)" : "IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> src)")}};
                }
                public static class Probe
                {
                    public static string Run()
                    {
                        {{(map == "MapSpan"
                            ? "var made = new Dst[1]; new M().MapSpan(new Src[] { new() }, made); var one = made[0];"
                            : "var one = First(new M().MapStream(One())).GetAwaiter().GetResult();")}}
                        return one.Id + " " + one.Name;
                    }
                    private static async IAsyncEnumerable<Src> One() { await Task.Yield(); yield return new Src(); }
                    private static async Task<Dst> First(IAsyncEnumerable<Dst> all) { await foreach (var one in all) return one; throw new InvalidOperationException(); }
                }
                """);

            Assert.Empty(errors);
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF090");
            Assert.Equal("0 name", assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null));
        }

        /// <summary>
        ///     A CASE-MISMATCHED class-level ignore must not be reported either — because there is no gap to
        ///     report. The ignore set real resolution matches against is <c>StringComparer.Ordinal</c>, so
        ///     <c>[MapIgnore("id")]</c> against a property <c>Id</c> is inert at the create map as well;
        ///     <c>DWARF090</c> would be telling the caller to switch to a pair-scoped form that does not work
        ///     either.
        /// </summary>
        /// <remarks>
        ///     The companion assertion is the load-bearing one: it establishes the premise ON THE CREATE MAP,
        ///     where the directive is supposedly honoured. Without it this test pins a comparer choice against
        ///     nothing, and the first person to make the ignore set case-insensitive would make it wrong while it
        ///     went on passing.
        /// </remarks>
        [Fact]
        public void A_case_mismatched_class_level_MapIgnore_is_inert_everywhere_so_it_is_not_reported()
        {
            const string s = """
                             using System;
                             using DwarfMapper;
                             namespace Demo;
                             public class Src { public int Id { get; set; } public string Name { get; set; } }
                             public class Dst { public int Id { get; set; } public string Name { get; set; } }
                             [DwarfMapper]
                             [MapIgnore("id")]
                             public partial class M
                             {
                                 public partial Dst Map(Src s);
                                 public partial void MapSpan(ReadOnlySpan<Src> src, Span<Dst> dst);
                             }
                             """;

            // The premise: `id` excludes nothing from the CREATE map either. Id is still assigned there, so the
            // element-wise endpoints are not diverging from anything.
            var gen = GeneratorAssert.CompilesClean(s);
            Assert.Contains("Id = s.Id", gen, StringComparison.Ordinal);

            GeneratorAssert.DoesNotReport(s, "DWARF090");
        }

        /// <summary>
        ///     The METHOD site is not filtered the same way, deliberately. A directive written on the span method
        ///     itself is about that method and nothing else, so a name that matches no member of the element pair
        ///     is a mistake worth reporting rather than an unrelated pair's business — and the caller gets the
        ///     same message either way, which is the point.
        /// </summary>
        [Fact]
        public void Method_level_MapIgnore_on_the_span_method_is_reported_even_when_it_names_nothing()
        {
            const string s = """
                             using System;
                             using DwarfMapper;
                             namespace Demo;
                             public struct Foo { public double Weight { get; set; } }
                             public struct Bar { public double Weight { get; set; } }
                             [DwarfMapper]
                             public partial class M
                             {
                                 [MapIgnore("Nonexistent")]
                                 public partial void MapSpan(ReadOnlySpan<Foo> src, Span<Bar> dst);
                             }
                             """;
            GeneratorAssert.Reports(s, "DWARF090");
        }

        /// <summary>And also where the class declares a map of the element pair: only what stands on the class holds for that.</summary>
        [Fact]
        public void Method_level_MapIgnore_on_the_span_method_is_reported_where_the_class_declares_the_element_pair()
        {
            const string s = """
                             using System;
                             using DwarfMapper;
                             namespace Demo;
                             public class Src { public int Id { get; set; } }
                             public class Dst { public int Id { get; set; } }
                             [DwarfMapper]
                             public partial class M
                             {
                                 public partial Dst One(Src s);
                                 [MapIgnore("Id")]
                                 public partial void MapSpan(ReadOnlySpan<Src> src, Span<Dst> dst);
                             }
                             """;
            Assert.StartsWith("[MapIgnore(\"Id\")] on 'MapSpan' does not reach a 'Src': it becomes a 'Dst' through 'One(Src)', which takes its configuration from what stands on it",
                Assert.Single(GeneratorAssert.Reports(s, "DWARF090")).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        /// <summary>
        ///     A written <c>null</c> constant is echoed as <c>null</c>, in the directive and in its pair-scoped remedy.
        ///     Every other constant fixture carried a value, so the message's rendering of a null never ran.
        /// </summary>
        [Fact]
        public void Method_level_MapValue_with_a_null_constant_is_echoed_as_null()
        {
            const string s = """
                             using System;
                             using DwarfMapper;
                             namespace Demo;
                             public class Src { public int Id { get; set; } public string Name { get; set; } = ""; }
                             public class Dst { public int Id { get; set; } public string Name { get; set; } = ""; }
                             [DwarfMapper]
                             public partial class M
                             {
                                 [MapValue("Name", null)]
                                 public partial void MapSpan(ReadOnlySpan<Src> src, Span<Dst> dst);
                             }
                             """;
            var message = Assert.Single(GeneratorAssert.Reports(s, "DWARF090")).GetMessage(CultureInfo.InvariantCulture);
            Assert.StartsWith("[MapValue(\"Name\", null)] on 'MapSpan'", message, StringComparison.Ordinal);
            Assert.Contains("[MapValue<Dst>(\"Name\", null)]", message, StringComparison.Ordinal);
        }
    }
}
