// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     The rules by which a user-written method becomes a converter — pinned, because they are
    ///     action-at-a-distance by nature and were undocumented until Round 18.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The generator scans the mapper's methods for one whose signature converts <c>srcType</c> to
    ///         <c>tgtType</c> and adopts it automatically. That is a deliberate feature: it is the replacement for
    ///         AutoMapper's <c>ConvertUsing</c> / <c>ITypeConverter&lt;S,D&gt;</c>, and it is why a plain
    ///         <c>Dst Convert(Src s)</c> on the mapper "just works".
    ///     </para>
    ///     <para>
    ///         It is also the mechanism behind two silent-data-loss bugs Round 18 found, both fixed by RESERVING
    ///         methods the author had already dedicated to something: a <c>Use=</c> converter written for one
    ///         member was being applied to another, and a <c>[MapConstructor]</c> factory was being adopted as a
    ///         collection element converter.
    ///     </para>
    ///     <para>
    ///         <b>The decision (2026-08-12): keep the convenience, document it, and pin it.</b> Requiring an
    ///         attribute on every converter would break the AutoMapper migration story the feature exists to
    ///         serve, and the two real failures were both cases of a DEDICATED method being reused — which
    ///         reservation already prevents. Ambiguity was already a hard error. What was missing was that none of
    ///         this was written down or asserted, so a change here would have been invisible.
    ///     </para>
    /// </remarks>
    public class ConverterAdoptionPolicyTests
    {
        [Fact]
        public void A_signature_matching_method_is_adopted_as_a_converter()
        {
            // The feature itself: no attribute, no Use=, just a method whose signature fits.
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public Guid Code { get; set; } }
                               public class Dst { public string Code { get; set; } = ""; }

                               [DwarfMapper]
                               [GenerateMap<Src, Dst>]
                               public partial class M
                               {
                                   private static string Render(Guid g) => "G:" + g;
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            Assert.Contains("Render(", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void Two_matching_methods_are_a_hard_error_not_a_silent_choice()
        {
            // Picking one arbitrarily would make the mapping depend on declaration order. DWARF013 refuses.
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public Guid Code { get; set; } }
                               public class Dst { public string Code { get; set; } = ""; }

                               [DwarfMapper]
                               [GenerateMap<Src, Dst>]
                               public partial class M
                               {
                                   private static string RenderA(Guid g) => "A:" + g;
                                   private static string RenderB(Guid g) => "B:" + g;
                               }
                               """;

            Assert.NotEmpty(GeneratorAssert.Reports(src, "DWARF013"));
        }

        private const string MapOne = " public partial PartDto MapOne(Part p);";
        private const string MapTwo = " public partial PartDto MapTwo(Part p);";
        private const string MapThree = " public partial PartDto MapThree(Part p);";
        private const string HandOne = " private static PartDto HandOne(Part p) => new();";
        private const string HandTwo = " private static PartDto HandTwo(Part p) => new();";
        private const string HandThree = " private static PartDto HandThree(Part p) => new();";

        /// <summary>
        ///     Two or more of them, declared or written by hand, are as many too many. And the refusal is the whole answer: the
        ///     member is not mapped, so nothing is said about the null it might be given.
        /// </summary>
        [Theory]
        [InlineData(HandOne + HandTwo)]
        [InlineData(HandOne + HandTwo + HandThree)]
        [InlineData(MapOne + MapTwo)]
        [InlineData(MapOne + MapTwo + MapThree)]
        [InlineData(MapOne + HandOne)]
        [InlineData(MapOne + HandOne + HandTwo)]
        public void However_many_methods_match_the_pair_is_refused_once(string methods)
        {
            var source = """
                         #nullable enable
                         using DwarfMapper;
                         namespace Demo;
                         public class Part { public string V { get; set; } = ""; }
                         public class PartDto { public string V { get; set; } = ""; }
                         public class Src { public Part? Item { get; set; } }
                         public class Dst { public PartDto Item { get; set; } = new(); }
                         [DwarfMapper] public partial class M { public partial Dst Map(Src s);
                         """ + methods + " }";

            Assert.Equal(["DWARF013", "DWARF078"], GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity > DiagnosticSeverity.Info).Select(d => d.Id));
        }

        // ── of several that take the value, the one for exactly the two types ───────────────────────────────────

        private const string Teams = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public interface ITeam { string Name { get; } }
                                     public class TeamBase { public string Name { get; set; } = "n"; }
                                     public class Team : TeamBase, ITeam { }
                                     public class TeamDto { public string Name { get; set; } = ""; public string Mark { get; set; } = "by name"; }
                                     public class SpecialDto : TeamDto { }
                                     public class Club { public Team Held { get; set; } = new(); public List<Team> Listed { get; set; } = new() { new() }; public Dictionary<string, Team> ByName { get; set; } = new() { ["a"] = new() }; }
                                     public class ClubDto { public TeamDto Held { get; set; } = null!; public List<TeamDto> Listed { get; set; } = null!; public Dictionary<string, TeamDto> ByName { get; set; } = null!; }
                                     public record HeldDto(TeamDto Held);

                                     """;

        private const string WideMap = "[MapValue(\"Mark\", \"wide\")] public partial TeamDto Wide(TeamBase t); ";
        private const string WideHand = "private static TeamDto Wide(TeamBase t) => new() { Mark = \"wide\" }; ";
        private const string WideInterface = "[MapValue(\"Mark\", \"wide\")] public partial TeamDto WideToo(ITeam t); ";
        private const string MadeWide = "[MapValue(\"Mark\", \"wide\")] public partial SpecialDto Special(Team t); ";
        private const string ExactMap = "[MapValue(\"Mark\", \"exact\")] public partial TeamDto Exact(Team t); ";
        private const string ExactHand = "private static TeamDto Exact(Team t) => new() { Mark = \"exact\" }; ";

        /// <summary>
        ///     It is the pair's own, declared or written by hand, wherever it stands in the class - and what C# would call. It was
        ///     refused like two that fit equally well, and under <c>Preserve</c> nothing the author could write was accepted: a
        ///     <c>Use</c> loses the identity of what it makes (DWARF032).
        /// </summary>
        [Theory]
        [InlineData("a map beside that of a base class", "", WideMap + ExactMap)]
        [InlineData("the other way round", "", ExactMap + WideMap)]
        [InlineData("a map beside that of an interface", "", WideInterface + ExactMap)]
        [InlineData("a map beside one that makes a derived type", "", MadeWide + ExactMap)]
        [InlineData("a map beside all three", "", WideMap + WideInterface + ExactMap + MadeWide)]
        [InlineData("a method beside a map", "", WideMap + ExactHand)]
        [InlineData("a map beside a method", "", WideHand + ExactMap)]
        [InlineData("two methods", "", WideHand + ExactHand)]
        [InlineData("a pair of the class", "[GenerateMap<Team, TeamDto>] [MapValue<TeamDto>(\"Mark\", \"exact\")] ", WideMap)]
        public void The_one_for_exactly_the_two_types_goes_first(string which, string onClass, string methods)
        {
            foreach (var mode in new[] { "", "ReferenceHandling = ReferenceHandlingStrategy.Preserve", "OnCycle = OnCycleStrategy.SetNull" })
                Assert.Equal((which, mode, "exact exact exact exact"), (which, mode, GeneratorTestHarness.RunProbe(Teams +
                    "[DwarfMapper(" + mode + ")] " + onClass + "public partial class M { public partial ClubDto Map(Club c); public partial HeldDto Hold(Club c); " + methods + " }\n" +
                    "public static class Probe { public static string Run() { var d = new M().Map(new Club()); return d.Held.Mark + \" \" + d.Listed[0].Mark + \" \" + d.ByName[\"a\"].Mark + \" \" + new M().Hold(new Club()).Held.Mark; } }")));
        }

        /// <summary>A value has such a method as an object does, and an array that could be copied as a block goes by it.</summary>
        [Fact]
        public void The_one_for_exactly_the_two_types_goes_first_for_values_as_well()
        {
            Assert.Equal("G G,a 1 0 1 0", GeneratorTestHarness.RunProbe("""
                                                                using System; using System.Collections.Generic; using DwarfMapper;
                                                                namespace Demo;
                                                                public interface IPoint { int X { get; } }
                                                                public struct Point : IPoint { public int X { get; set; } public int Y { get; set; } }
                                                                public struct PointDto { public int X { get; set; } public int Y { get; set; } }
                                                                public class Src { public Guid Id { get; set; } public string Ids { get; set; } = "a"; public Point[] Points { get; set; } = [new() { X = 1, Y = 2 }]; public Point At { get; set; } = new() { X = 1, Y = 2 }; }
                                                                public class Dst { public string Id { get; set; } = ""; public List<string> Ids { get; set; } = []; public PointDto[] Points { get; set; } = []; public PointDto? At { get; set; } }
                                                                [DwarfMapper] public partial class M
                                                                {
                                                                    public partial Dst Map(Src s);
                                                                    private static string Show(object o) => "O"; private static string Show(Guid g) => "G";
                                                                    private static List<string> All(object o) => ["O"]; private static List<string> All(string s) => ["G", s];
                                                                    private static PointDto Wide(IPoint p) => new() { X = 9, Y = 9 }; private static PointDto Exact(Point p) => new() { X = p.X };
                                                                }
                                                                public static class Probe { public static string Run() { var d = new M().Map(new Src()); return d.Id + " " + string.Join(",", d.Ids) + " " + d.Points[0].X + " " + d.Points[0].Y + " " + d.At!.Value.X + " " + d.At.Value.Y; } }
                                                                """));
        }

        /// <summary>Where none is, and where two are, the report says what to do. A <c>Use</c> is no way out under <c>Preserve</c>, one for exactly the types is.</summary>
        [Theory]
        [InlineData(WideMap + WideInterface, "Cannot map to 'Held': more than one mapping method converts these types, none of them for exactly these; declare one that is, or name one with [MapProperty(Use = ...)]")]
        [InlineData(WideHand + MadeWide, "Cannot map to 'Held': more than one mapping method converts these types, none of them for exactly these; declare one that is, or name one with [MapProperty(Use = ...)]")]
        [InlineData(WideMap + ExactMap + ExactHand, "Cannot map to 'Held': more than one mapping method converts these types; disambiguate with [MapProperty(Use = ...)]")]
        public void The_report_says_whether_one_for_exactly_the_types_would_settle_it(string methods, string expected)
        {
            ArgumentNullException.ThrowIfNull(methods);
            // Two methods of one name and one parameter list are one too many for C#.
            var source = Teams + "[DwarfMapper] public partial class M { public partial HeldDto Hold(Club c); " + methods.Replace("private static TeamDto Exact(", "private static TeamDto ExactToo(", StringComparison.Ordinal) + " }";

            Assert.Equal(expected, Assert.Single(GeneratorAssert.Reports(source, "DWARF013")).GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        ///     The same refusal one arm earlier. A layout-identical struct array would block-copy, so the blit gate
        ///     asks whether the element pair belongs to a user conversion before taking it — and two candidates are
        ///     still no answer. The pair keeps the element loop, and the loop's own resolution reports DWARF013
        ///     rather than the gate silently blitting past both methods.
        /// </summary>
        [Fact]
        public void Two_matching_element_methods_refuse_a_blittable_array_instead_of_blitting_past_them()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public struct P { public int X; }
                               public struct Q { public int X; }
                               public class C { public P[] V { get; set; } = System.Array.Empty<P>(); }
                               public class D { public Q[] V { get; set; } = System.Array.Empty<Q>(); }

                               [DwarfMapper]
                               public partial class M
                               {
                                   public partial D Map(C c);
                                   private static Q One(P p) => new Q { X = p.X };
                                   private static Q Two(P p) => new Q { X = p.X + 1 };
                               }
                               """;

            var (diagnostics, generated) = GeneratorTestHarness.Run(src);

            Assert.Contains(diagnostics, d => d.Id == "DWARF013");
            Assert.DoesNotContain("__DwarfMapBlit", generated, StringComparison.Ordinal);
        }

        /// <summary>A method without a parameter maps nothing, so what is written on it dedicates no method to anything.</summary>
        [Fact]
        public void A_Use_on_a_method_that_takes_nothing_withholds_no_method()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public int Id { get; set; } }
                               public class Dst { public string Id { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   public partial Dst Map(Src s);
                                   [MapProperty("Id", "Id", Use = nameof(Mask))] public static string Now() => "now";
                                   private static string Mask(int id) => "#" + id;
                               }
                               """;

            Assert.Contains("Id = Mask(s.Id)", GeneratorAssert.EmitsCompilableCode(src), StringComparison.Ordinal);
        }

        [Fact]
        public void A_method_dedicated_by_Use_is_withheld_from_auto_adoption()
        {
            // Round-18 bug #1, pinned as policy rather than only as a regression: naming a converter for a member
            // says it belongs to THAT member. In the codebase that surfaced it, a `string BuildDocumentId(Guid)`
            // written for Document.Id was also serving Document.DispatchId — every record would have stored the
            // date-prefixed id in the plain field.
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public Guid Code { get; set; } }
                               public class Dst
                               {
                                   public string Tag { get; set; } = "";
                                   public string Code { get; set; } = "";
                               }

                               [DwarfMapper]
                               [GenerateMap<Src, Dst>]
                               [MapProperty<Src, Dst>(nameof(Src.Code), nameof(Dst.Tag), Use = nameof(Decorate))]
                               public partial class M
                               {
                                   private static string Decorate(Guid g) => "X_" + g;
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            Assert.Contains("Tag = Decorate(", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("Code = Decorate(", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void Reservation_is_mapper_wide_not_per_method()
        {
            // The first fix reserved per-method, and a sibling method with no Use= of its own still stole the
            // converter. Pinned because the narrower version looked correct and was not.
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               public class Source { public Guid Code { get; set; } }
                               public class TargetA { public string Code { get; set; } = ""; }
                               public class TargetB { public string Code { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapProperty(nameof(Source.Code), nameof(TargetA.Code), Use = nameof(Decorate))]
                                   public partial TargetA ToA(Source s);

                                   public partial TargetB ToB(Source s);

                                   private static string Decorate(Guid g) => "X_" + g;
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            // ToA asked for it; ToB did not. Exactly one call site.
            Assert.Equal(1, generated.Split("Decorate(").Length - 1);
        }

        /// <summary>
        ///     Withheld wherever a value is converted, not only from the members of a plain map. A constructor parameter, a dotted
        ///     target and a leaf of a flattened node each resolved their conversion without the reserved names and took the method:
        ///     a record got "***" where a class of the same members got the number (round 37, M-13).
        /// </summary>
        [Theory]
        [InlineData("a property", "public class Dst { public string Open { get; set; } = \"\"; }", "", "public partial Dst Map(Src s);", "Map(new Src()).Open")]
        [InlineData("a property of a nested object", "public class InDto { public string Open { get; set; } = \"\"; } public class Dst { public InDto? In { get; set; } } public class Outer { public Src In { get; set; } = new(); }", "", "public partial Dst Map(Outer o);", "Map(new Outer()).In!.Open")]
        [InlineData("a property of an object that is updated", "public class Dst { public string Open { get; set; } = \"\"; } public static class Updates { public static Dst Updated(this M m) { var d = new Dst(); m.Map(new Src(), d); return d; } }", "", "public partial void Map(Src s, Dst d);", "Updated().Open")]
        [InlineData("a constructor parameter", "public record Dst(string Open);", "", "public partial Dst Map(Src s);", "Map(new Src()).Open")]
        [InlineData("a parameter beside the one it is for", "public record Dst(string Secret, string Open);", "", "[MapProperty(nameof(Src.Secret), nameof(Dst.Secret), Use = nameof(Mask))] public partial Dst Map(Src s);", "Map(new Src()).Open")]
        [InlineData("a list a constructor takes", "public record Dst(List<string> Opens);", "", "public partial Dst Map(Src s);", "Map(new Src()).Opens[0]")]
        [InlineData("the constructor of a nested object", "public record InDto(string Open); public class Dst { public InDto? In { get; set; } } public class Outer { public Src In { get; set; } = new(); }", "", "public partial Dst Map(Outer o);", "Map(new Outer()).In!.Open")]
        [InlineData("the constructor of a generated pair", "public record Dst(string Open);", "[GenerateMap<Src, Dst>]", "", "Map(new Src()).Open")]
        [InlineData("a dotted target", "public class InDto { public string Text { get; set; } = \"\"; } public class Dst { public InDto In { get; set; } = new(); }", "", "[MapProperty(nameof(Src.Open), \"In.Text\")] public partial Dst Map(Src s);", "Map(new Src()).In.Text")]
        [InlineData("a leaf of a flattened node", "public class NodeDto { public string Open { get; set; } = \"\"; } public class Root { public Src? Entry { get; set; } = new(); } public class Dst { public List<NodeDto> Nodes { get; set; } = new(); }", "", "[FlattenGraph(nameof(Root.Entry), nameof(Dst.Nodes))] public partial Dst Map(Root r);", "Map(new Root()).Nodes[0].Open")]
        [InlineData("a leaf of a flattened node of a derived type", "public abstract class Node { } public class Leaf : Node { public int Open { get; set; } = 7; } public abstract class NodeDto { } public class LeafDto : NodeDto { public string Open { get; set; } = \"\"; } public class Root { public Node? Entry { get; set; } = new Leaf(); } public class Dst { public List<NodeDto> Nodes { get; set; } = new(); }", "", "[FlattenGraph(nameof(Root.Entry), nameof(Dst.Nodes))] [MapDerivedType<Leaf, LeafDto>] public partial Dst Map(Root r);", "Map(new Root()).Nodes.OfType<LeafDto>().Single().Open")]
        public void A_method_dedicated_by_Use_is_withheld_wherever_a_value_is_converted(string place, string types, string pair, string map, string read)
        {
            var source = $$"""
                #nullable enable
                using System.Collections.Generic; using System.Linq; using DwarfMapper;
                namespace Demo;
                public class Src { public int Secret { get; set; } = 1; public int Open { get; set; } = 7; public List<int> Opens { get; set; } = new() { 7 }; }
                public class Masked { public string Secret { get; set; } = ""; }
                {{types}}
                [DwarfMapper]
                {{pair}}
                public partial class M
                {
                    [MapProperty(nameof(Src.Secret), nameof(Masked.Secret), Use = nameof(Mask))] public partial Masked Dedicated(Src s);
                    private static string Mask(int i) => "***";
                    {{map}}
                }
                public static class Probe { public static string Run() => new M().Dedicated(new Src()).Secret + " " + new M().{{read}}; }
                """;
            var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.Empty(errors);

            Assert.Equal((place, "*** 7"), (place, assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null)));
        }

        /// <summary>
        ///     A <c>Use</c> names one method, not everything of that name: the overload that takes what the member holds. The
        ///     others convert what they convert, and a declared map among them stays the map of its pair, directives and all.
        /// </summary>
        [Theory]
        [InlineData("a method for another type", "[DwarfMapper]", "private static InDto Conv(In i) => new InDto { V = 100 + i.V };", "Conv", "In.V", "#1 105")]
        [InlineData("a declared map for another type", "[DwarfMapper]", "[MapIgnore(nameof(InDto.V))] public partial InDto Conv(In i);", "Conv", "In.V", "#1 0")]
        [InlineData("a declared map for another type, in a list", "[DwarfMapper]", "[MapIgnore(nameof(InDto.V))] public partial InDto Conv(In i);", "Conv", "Ins[0].V", "#1 0")]
        [InlineData("a generated pair", "[DwarfMapper(AutoNest = false)] [GenerateMap<In, InDto>]", "", "Map", "In.V", "#1 5")]
        [InlineData("a method for a wider number", "[DwarfMapper]", "private static string Conv(long l) => \"L\" + l;", "Conv", "Long", "#1 L9")]
        [InlineData("a factory of the same name", "[DwarfMapper] [GenerateMap<In, InDto>] [MapConstructor<In, InDto>(nameof(Conv))]", "private static InDto Conv(In i) => new InDto { W = 8 };", "Conv", "In.V", "#1 5")]
        [InlineData("an overload of a factory", "[DwarfMapper] [GenerateMap<In, InDto>] [MapConstructor<In, InDto>(nameof(Build))]", "private static InDto Build(In i) => new InDto(); private static string Build(long l) => \"L\" + l;", "Conv", "Long", "#1 L9")]
        public void A_Use_is_about_the_overload_that_takes_the_member(string other, string onClass, string overload, string name, string read, string expected)
        {
            var source = $$"""
                #nullable enable
                using System.Collections.Generic; using DwarfMapper;
                namespace Demo;
                public class In { public int V { get; set; } = 5; }
                public class InDto { public int V { get; set; } public int W { get; set; } = 1; }
                public class Src { public int Number { get; set; } = 1; public long Long { get; set; } = 9; public In In { get; set; } = new(); public List<In> Ins { get; set; } = new() { new() }; }
                public class Dst { public string Number { get; set; } = ""; public string Long { get; set; } = ""; public InDto In { get; set; } = new(); public List<InDto> Ins { get; set; } = new(); }
                {{onClass}}
                [MapIgnore<InDto>("W")]
                public partial class M
                {
                    [MapProperty(nameof(Src.Number), nameof(Dst.Number), Use = "{{name}}")] public partial Dst ToDst(Src s);
                    private static string {{name}}(int i) => "#" + i;
                    {{overload}}
                }
                public static class Probe { public static string Run() { var d = new M().ToDst(new Src()); return d.Number + " " + d.{{read}}; } }
                """;
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, other + ": " + string.Join("; ", diagnostics.Concat(errors).Select(d => d.ToString())));

            Assert.Equal((other, expected), (other, assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null)));
        }

        /// <summary>
        ///     A value that no overload takes exactly goes to one it converts to, and any of them can be the one C# picks. A
        ///     <c>[MapValue]</c> names a method without a parameter, so it is about none of them.
        /// </summary>
        [Theory]
        [InlineData("[MapProperty(nameof(Src.Short), nameof(Dst.Named), Use = nameof(Conv))]", "private static string Conv(int i) => \"I\" + i; private static string Conv(In i) => \"N\";", "I2 5 N")]
        [InlineData("[MapValue(nameof(Dst.Named), Use = nameof(Conv))]", "private static string Conv() => \"P\"; private static string Conv(int i) => \"I\" + i; private static string Conv(In i) => \"N\";", "P I5 N")]
        public void What_a_directive_names_is_told_from_what_it_converts(string directive, string methods, string expected)
        {
            var source = $$"""
                using DwarfMapper;
                namespace Demo;
                public class In { public int V { get; set; } = 5; }
                public class Src { public short Short { get; set; } = 2; public int Number { get; set; } = 5; public In In { get; set; } = new(); }
                public class Dst { public string Named { get; set; } = ""; public string Number { get; set; } = ""; public string In { get; set; } = ""; }
                [DwarfMapper]
                public partial class M { {{directive}} public partial Dst Map(Src s); {{methods}} }
                public static class Probe { public static string Run() { var d = new M().Map(new Src()); return d.Named + " " + d.Number + " " + d.In; } }
                """;
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("; ", diagnostics.Concat(errors).Select(d => d.ToString())));

            Assert.Equal(expected, assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>
        ///     The overload a <c>Use</c> means is the one C# calls, the closest to the value, and it has to give what the member
        ///     holds. A wider one that does was taken for it, and the call in the generated file gave the wrong type.
        /// </summary>
        [Fact]
        public void A_Use_whose_closest_overload_gives_something_else_is_refused()
        {
            const string source = """
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Number { get; set; } }
                public class Dst { public System.Uri? Number { get; set; } }
                [DwarfMapper]
                public partial class M
                {
                    private static System.Uri Conv(long l) => new("urn:" + l);
                    private static string Conv(int i) => "#" + i;
                    [MapProperty(nameof(Src.Number), nameof(Dst.Number), Use = nameof(Conv))] public partial Dst Map(Src s);
                }
                """;
            GeneratorAssert.Reports(source, "DWARF014");
        }

        /// <summary>Where no overload is the closest by its type alone, C# still picks one, and the member gets what it gives.</summary>
        [Theory]
        [InlineData("private static string Conv(ushort v) => \"U\"; private static string Conv(short v) => \"S\";", "S")]
        [InlineData("private static string Conv(long v) => \"L\"; private static string Conv(byte v) => \"B\";", "B")]
        public void A_Use_runs_the_overload_that_is_called(string overloads, string expected)
        {
            var source = $$"""
                using DwarfMapper;
                namespace Demo;
                public class Src { public byte Number { get; set; } }
                public class Dst { public string Number { get; set; } = ""; }
                [DwarfMapper]
                public partial class M { [MapProperty(nameof(Src.Number), nameof(Dst.Number), Use = nameof(Conv))] public partial Dst Map(Src s); {{overloads}} }
                public static class Probe { public static string Run() => new M().Map(new Src()).Number; }
                """;
            var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.Empty(errors);

            Assert.Equal(expected, assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>
        ///     A <c>MapConfig</c> method names a converter and a factory as the attributes do, and each is withheld in the same way.
        ///     Only the attributes were read for it: <c>Open</c> came out masked, and the nested object was refused as ambiguous.
        /// </summary>
        [Theory]
        [InlineData("[MapProperty<Src, Dst>(nameof(Src.Secret), nameof(Dst.Secret), Use = nameof(Mask))]", "")]
        [InlineData("", "private static void Members(MapConfig<Src, Dst> c) => c.Map(d => d.Secret, s => s.Secret, Mask);")]
        [InlineData("[MapConstructor<In, InDto>(nameof(Make))]", "")]
        [InlineData("", "private static void Factory(MapConfig<In, InDto> c) => c.Construct(Make);")]
        public void A_method_the_configuration_names_is_withheld_however_it_is_written(string onClass, string config)
        {
            ArgumentNullException.ThrowIfNull(onClass);
            ArgumentNullException.ThrowIfNull(config);
            var masks = onClass.Contains("Mask", StringComparison.Ordinal) || config.Contains("Mask", StringComparison.Ordinal);
            var source = $$"""
                using DwarfMapper;
                namespace Demo;
                public class In { public int X { get; set; } = 3; }
                public class InDto { public int X { get; set; } }
                public class Src { public int Secret { get; set; } = 1; public int Open { get; set; } = 7; public In Inner { get; set; } = new(); }
                public class Dst { public string Secret { get; set; } = ""; public string Open { get; set; } = ""; public InDto Inner { get; set; } = new(); }
                [DwarfMapper]
                [GenerateMap<Src, Dst>]
                [GenerateMap<In, InDto>]
                {{onClass}}
                public partial class M
                {
                    {{config}}
                    {{(masks ? "private static string Mask(int i) => \"***\";" : "private static InDto Make(In i) => new InDto();")}}
                }
                public static class Probe { public static string Run() { var d = new M().Map(new Src()); return d.Secret + " " + d.Open + " " + d.Inner.X; } }
                """;
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("; ", diagnostics.Concat(errors).Select(d => d.ToString())));

            Assert.Equal(masks ? "*** 7 3" : "1 7 3", assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>A type that hosts its own map names a converter on the member it is for, and that says the same.</summary>
        [Fact]
        public void A_method_a_hosting_type_names_is_withheld()
        {
            const string source = """
                using DwarfMapper;
                namespace Demo;
                public class Src { public int Secret { get; set; } = 1; public int Open { get; set; } = 7; }
                [GenerateMap<Src, Dst>]
                public class Dst
                {
                    [MapProperty(nameof(Src.Secret), Use = nameof(Mask))] public string Secret { get; set; } = "";
                    public string Open { get; set; } = "";
                    public static string Mask(int i) => "***";
                }
                public static class Probe { public static string Run() { var d = new DstMapper().Map(new Src()); return d.Secret + " " + d.Open; } }
                """;
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null, string.Join("; ", diagnostics.Concat(errors).Select(d => d.ToString())));

            Assert.Equal("*** 7", assembly.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>The attribute on a stream map reaches no element (DWARF090), so nothing says which overload it means. It names them all.</summary>
        [Fact]
        public void A_Use_that_reaches_no_member_dedicates_its_method_all_the_same()
        {
            const string source = """
                using System.Collections.Generic; using DwarfMapper;
                namespace Demo;
                public class Src { public int Secret { get; set; } = 1; public int Open { get; set; } = 7; }
                public class Dst { public string Secret { get; set; } = ""; public string Open { get; set; } = ""; }
                [DwarfMapper]
                public partial class M
                {
                    [MapProperty(nameof(Src.Secret), nameof(Dst.Secret), Use = nameof(Mask))] public partial IAsyncEnumerable<Dst> Stream(IAsyncEnumerable<Src> s);
                    public partial Dst Map(Src s);
                    private static string Mask(int i) => "***";
                }
                public static class Probe { public static string Run() => new M().Map(new Src()).Open; }
                """;
            var (diagnostics, _, assembly, _) = GeneratorTestHarness.RunAndEmit(source);

            Assert.Contains(diagnostics, d => d.Id == "DWARF090");
            Assert.Equal("7", assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        [Fact]
        public void A_MapConstructor_factory_is_withheld_from_a_constructor_parameter()
        {
            const string source = """
                using DwarfMapper;
                namespace Demo;
                public class In { public int X { get; set; } = 3; }
                public class InDto { public int X { get; set; } }
                public class Src { public In Inner { get; set; } = new(); }
                public record Dst(InDto Inner);
                [DwarfMapper]
                [GenerateMap<In, InDto>]
                [MapConstructor<In, InDto>(nameof(Make))]
                public partial class M { public partial Dst Map(Src s); private static InDto Make(In i) => new InDto(); }
                public static class Probe { public static string Run() => new M().Map(new Src()).Inner.X.ToString(); }
                """;
            var (diagnostics, _, assembly, _) = GeneratorTestHarness.RunAndEmit(source);

            Assert.Empty(diagnostics);
            Assert.Equal("3", assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        [Fact]
        public void A_MapConstructor_factory_is_withheld_too()
        {
            // Round-18 bug #2, same root cause, different attribute. A factory only CONSTRUCTS its pair's target;
            // adopted as a general element converter it produced objects with nothing filled in — a whole
            // collection of blanks, behind a green build.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Item { public int V { get; set; } }
                               // Ordinary and constructible on purpose: the point under test is that the FACTORY is not
                               // adopted as a general element converter, not the separate (and known) limitation that a
                               // synthesized element mapper cannot see a factory at all.
                               public class ItemDto
                               {
                                   public int V { get; set; }
                                   public static ItemDto Empty => new();
                               }
                               public class Box { public Item Only { get; set; } = new(); }
                               public class BoxDto { public ItemDto Only { get; set; } = ItemDto.Empty; }

                               [DwarfMapper]
                               [GenerateMap<Item, ItemDto>]
                               [MapConstructor<Item, ItemDto>(nameof(Create))]
                               [GenerateMap<Box, BoxDto>]
                               public partial class M
                               {
                                   private static ItemDto Create(Item i) => ItemDto.Empty;
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            // The nested Box -> BoxDto mapping must not route through the factory: it would hand back Empty and
            // discard V. The factory belongs to the pair that named it.
            Assert.Contains("Only = ", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("Only = Create(", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_declared_collection_METHOD_withholds_the_factory_too()
        {
            // The same bug at the other door, found by building a real consumer against this generator. The
            // [GenerateMap] collection path reserved the factory; the DECLARED-METHOD path did not, and emitted
            // `result.Add(CreateUserCommand(i))` — the bare factory, without the member assignments the real
            // element map performs afterwards. That factory ignores its argument, so the call returned a list of
            // blank objects. Silent, total data loss, no diagnostic. The consumer's own source carries a
            // fourteen-line comment describing it and telling readers not to rely on the map.
            const string src = """
                               using System.Collections.Generic;
                               using DwarfMapper;
                               namespace Demo;
                               public class DbCommand { public int V { get; set; } }
                               public class UserCommand
                               {
                                   private UserCommand() { }
                                   public int V { get; init; }
                                   public static UserCommand Empty => new();
                               }

                               [DwarfMapper]
                               [GenerateMap<DbCommand, UserCommand>]
                               [MapConstructor<DbCommand, UserCommand>(nameof(CreateUserCommand))]
                               public partial class M
                               {
                                   public partial ICollection<UserCommand> ToUserCommands(List<DbCommand> source);

                                   private static UserCommand CreateUserCommand(DbCommand source) => UserCommand.Empty;
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            // The element route is the declared pair, which applies the factory AND the member assignments.
            Assert.Contains("__r.Add(Map(__item))", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("Add(CreateUserCommand(", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_declared_collection_method_does_not_resolve_to_itself()
        {
            // Its own signature is the perfect match for the pair it is declared for, so the whole-pair
            // resolution has to exclude it — otherwise `return ToItems(source);` inside ToItems.
            const string src = """
                               using System.Collections.Generic;
                               using DwarfMapper;
                               namespace Demo;
                               public class Item { public int V { get; set; } }
                               public class ItemDto { public int V { get; set; } }

                               [DwarfMapper]
                               public partial class M
                               {
                                   public partial List<ItemDto> ToItems(List<Item> source);
                               }
                               """;

            var generated = GeneratorAssert.CompilesClean(src);

            Assert.DoesNotContain("return ToItems(source)", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void An_unrelated_helper_with_a_non_matching_signature_is_never_adopted()
        {
            // The boundary of the feature: adoption is by SIGNATURE, so a helper that does not convert the pair
            // is irrelevant no matter what it is called.
            const string src = """
                               using System;
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public Guid Code { get; set; } }
                               public class Dst { public string Code { get; set; } = ""; }

                               [DwarfMapper]
                               [GenerateMap<Src, Dst>]
                               public partial class M
                               {
                                   private static int Unrelated(string s) => s.Length;
                               }
                               """;

            var generated = GeneratorAssert.EmitsCompilableCode(src);

            Assert.DoesNotContain("Unrelated(", generated, StringComparison.Ordinal);
        }
    }
}
