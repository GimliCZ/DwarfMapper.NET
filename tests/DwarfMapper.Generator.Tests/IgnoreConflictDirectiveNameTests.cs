// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     DWARF012 — a destination member that is [MapIgnore]d AND named by a directive that maps it — must name
    ///     the directive the consumer actually wrote.
    /// </summary>
    /// <remarks>
    ///     The descriptor was written for [MapProperty] and later reused for three more directives that conflict
    ///     with an ignore the same way: [Reinterpret], [MapShare] and [MapDenseEnumKeys]. Its text still said
    ///     "mapped via [MapProperty]" for all four, so three of them sent the reader looking for an attribute
    ///     that is not on the method. Round 30 found it through the [MapDenseEnumKeys] case; the other two share
    ///     the wording and the fix.
    /// </remarks>
    public class IgnoreConflictDirectiveNameTests
    {
        private const string Dense = """
                                     using DwarfMapper;
                                     using System.Collections.Generic;
                                     using System.Runtime.CompilerServices;
                                     namespace Demo;
                                     public enum Platform { Web = 0, Ios = 1, Android = 2 }
                                     [InlineArray(3)] public struct Counts3 { private int _e0; }
                                     public sealed class A { public Dictionary<Platform, int> Counts { get; set; } = new(); }
                                     public sealed class B { public Counts3 Counts { get; set; } }
                                     [DwarfMapper] public partial class M { [MapIgnore("Counts")][MapDenseEnumKeys("Counts")] public partial B Map(A a); }
                                     """;

        private const string Property = """
                                        using DwarfMapper;
                                        namespace Demo;
                                        public class Source { public string Full { get; set; } = ""; }
                                        public class Target { public string Name { get; set; } = ""; }
                                        [DwarfMapper] public partial class M { [MapIgnore("Name")][MapProperty("Full", "Name")] public partial Target Map(Source s); }
                                        """;

        private const string Reinterpret = """
                                           using DwarfMapper;
                                           namespace Demo;
                                           public struct V { public int X; }
                                           public class C { public V[] Items { get; set; } = System.Array.Empty<V>(); }
                                           public class D { public V[] Items { get; set; } = System.Array.Empty<V>(); }
                                           [DwarfMapper] public partial class M { [Reinterpret("Items")][MapIgnore("Items")] public partial D Map(C c); }
                                           """;

        private const string Share = """
                                     using System.Collections.Immutable;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Src { public ImmutableArray<int> Items { get; set; } }
                                     public class Dst { public ImmutableArray<int> Items { get; set; } }
                                     [DwarfMapper] public partial class M { [MapShare("Items")][MapIgnore("Items")] public partial Dst Map(Src s); }
                                     """;

        public static TheoryData<string, string, string> Conflicts => new()
        {
            { Property, "Name", "[MapProperty]" },
            { Reinterpret, "Items", "[Reinterpret]" },
            { Share, "Items", "[MapShare]" },
            { Dense, "Counts", "[MapDenseEnumKeys]" }
        };

        [Theory]
        [MemberData(nameof(Conflicts))]
        public void The_conflict_names_the_directive_that_was_written(string source, string member, string directive)
        {
            var conflict = Assert.Single(GeneratorTestHarness.Run(source).Diagnostics, d => d.Id == "DWARF012");
            var message = conflict.GetMessage(CultureInfo.InvariantCulture);

            Assert.Equal($"Destination member '{member}' is both ignored via [MapIgnore] and mapped via {directive}; remove one",
                message);
            Assert.Equal("Conflicting [MapIgnore] and a mapping directive",
                conflict.Descriptor.Title.ToString(CultureInfo.InvariantCulture));
        }

        private const string Path = "[MapProperty(\"Number\", \"Into.Code\")]";
        private const string PathOfThePair = "[MapProperty<Src, Dst>(\"Number\", \"Into.Code\")]";
        private const string Create = "public partial Dst Map(Src s);";

        /// <summary>What fills a member in the rows below: a path into it, or the walk of a graph.</summary>
        private const string Filled = """
                                      using System;
                                      using System.Collections.Generic;
                                      using DwarfMapper;
                                      namespace Demo;
                                      public class Src { public int Id { get; set; } = 1; public int Number { get; set; } = 5; }
                                      public class In { public int Code { get; set; } public int Other { get; set; } }
                                      public class Node { public int Id { get; set; } = 7; }
                                      public class NodeDto { public int Id { get; set; } }
                                      public class Graph { public int Id { get; set; } = 1; public Node Entry { get; set; } = new(); }
                                      public class Out { public Src P { get; set; } = new(); }
                                      public class OutDto { public Dst P { get; set; } = new(); }

                                      """;

        /// <summary>
        ///     <b>A path into a member names that member</b> (round 37, M-47). Beside a <c>[MapIgnore]</c> for it, whatever its form
        ///     and whichever kind of map, the path was followed and the ignore was not, without a word.
        /// </summary>
        [Theory]
        [InlineData("", "[MapIgnore(\"Into\")] " + Path + Create)]
        [InlineData("[MapIgnore(\"Into\")]", Path + Create)]
        [InlineData("[MapIgnore<Dst>(\"Into\")]", Path + Create)]
        [InlineData("[MapIgnore<Dst>(\"Into\")] " + PathOfThePair, Create)]
        [InlineData("[MapIgnore<Dst>(\"Into\")]", Path + "public partial void Put(Src s, Dst d);")]
        [InlineData("", "[MapIgnore(\"Into\")]" + Path + "public partial void Put(Src s, Dst d);")]
        [InlineData("[MapIgnore<Dst>(\"Into\")] [GenerateMap<Src, Dst>] " + PathOfThePair, "")]
        [InlineData("[MapIgnore<Dst>(\"Into\")] " + PathOfThePair, "public partial OutDto Map(Out o);")]
        public void A_path_into_an_ignored_member_is_refused(string onClass, string maps)
        {
            Assert.Equal(["Destination member 'Into' is both ignored via [MapIgnore] and mapped via [MapProperty(\"Number\", \"Into.Code\")]; remove one"],
                Errors(onClass, maps, "public class Dst { public int Id { get; set; } public In? Into { get; set; } }"));
        }

        /// <summary>Each path is named, since each of them has to go.</summary>
        [Fact]
        public void Every_path_into_an_ignored_member_is_named()
        {
            Assert.Equal(
                [
                    "Destination member 'Into' is both ignored via [MapIgnore] and mapped via [MapProperty(\"Number\", \"Into.Code\")]; remove one",
                    "Destination member 'Into' is both ignored via [MapIgnore] and mapped via [MapProperty(\"Id\", \"Into.Other\")]; remove one",
                ],
                Errors("", "[MapIgnore(\"Into\")] [MapProperty(\"Id\", \"Into.Other\")] " + Path + Create, "public class Dst { public int Id { get; set; } public In? Into { get; set; } }").OrderBy(m => m.Contains("Other", StringComparison.Ordinal)));
        }

        /// <summary>What else is wrong with the path is not said as long as it is in question whether there is to be one.</summary>
        [Fact]
        public void A_path_into_an_ignored_member_is_not_looked_at_any_further()
        {
            Assert.Equal(["Destination member 'Into' is both ignored via [MapIgnore] and mapped via [MapProperty(\"Nothing\", \"Into.Nowhere\")]; remove one"],
                Errors("", "[MapIgnore(\"Into\")] [MapProperty(\"Nothing\", \"Into.Nowhere\")] " + Create, "public class Dst { public int Id { get; set; } public In? Into { get; set; } }"));
        }

        /// <summary>A <c>[FlattenGraph]</c> names the member that its walk fills.</summary>
        [Theory]
        [InlineData("", "[MapIgnore(\"Into\")]")]
        [InlineData("[MapIgnore(\"Into\")]", "")]
        [InlineData("[MapIgnore<Dst>(\"Into\")]", "")]
        public void The_walk_of_a_graph_into_an_ignored_member_is_refused(string onClass, string onMethod)
        {
            Assert.Equal(["Destination member 'Into' is both ignored via [MapIgnore] and mapped via [FlattenGraph]; remove one"],
                Errors(onClass, onMethod + "[FlattenGraph(\"Entry\", \"Into\")] public partial Dst Map(Graph g);", "public class Dst { public int Id { get; set; } public List<NodeDto>? Into { get; set; } }"));
        }

        /// <summary>
        ///     <c>IgnoreObsoleteMembers</c> is no contradiction: a directive that names an obsolete member keeps it in the map, and a
        ///     path into the member and a walk that fills it name it as well.
        /// </summary>
        [Theory]
        [InlineData("In", Path + Create, "new M().Map(new Src()).Into!.Code", "5")]
        [InlineData("In", Path + "public partial void Put(Src s, Dst d);", "new Func<Dst, int>(d => { new M().Put(new Src(), d); return d.Into!.Code; })(new Dst())", "5")]
        [InlineData("List<NodeDto>", "[FlattenGraph(\"Entry\", \"Into\")] public partial Dst Map(Graph g);", "new M().Map(new Graph()).Into![0].Id", "7")]
        public void An_obsolete_member_is_kept_by_what_names_it(string type, string map, string read, string expected)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Filled + $$"""
                public class Dst { public int Id { get; set; } [Obsolete] public {{type}} Into { get; set; } }
                [DwarfMapper(IgnoreObsoleteMembers = true)] public partial class M { {{map}} }
                public static class Probe { public static string Run() => ({{read}}).ToString(); }
                """);

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
            Assert.Equal(expected, assembly!.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null));
        }

        private static string[] Errors(string onClass, string maps, string dst)
        {
            return
            [
                .. GeneratorTestHarness.Run(Filled.Replace("using System;", "#nullable enable\nusing System;", StringComparison.Ordinal) + dst + "\n[DwarfMapper] " + onClass + " public partial class M { " + maps + " }").Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.GetMessage(CultureInfo.InvariantCulture)),
            ];
        }
    }
}
