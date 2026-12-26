// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     The directives the generator reads at ONE mapping endpoint only, and what the other four now say about
    ///     them — <c>DWARF092</c>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The surface matrix recorded the identical shape three times pointing one way: a directive honoured
    ///         at <c>CreateMap</c> and SILENT at <c>UpdateInto</c>, <c>Projection</c>, <c>SpanMap</c> and
    ///         <c>AsyncStream</c> — accepted, no diagnostic, output byte-identical to the same mapper without it
    ///         (<c>D11</c>, and its two siblings <c>D8</c> and <c>D13</c>). One declaration on one mapper class
    ///         meant one thing on one overload and nothing on the next four.
    ///     </para>
    ///     <para>
    ///         And once pointing the other way: <c>[MapCollectionKey]</c> is honoured at <c>UpdateInto</c> and was
    ///         silent at the other four, the CREATE MAP included (<c>D14</c>). The gate is therefore called from
    ///         all five branches with each arm naming its own home endpoint, and the tests below assert the
    ///         skip-at-home in both directions — an arm that fired at its own home would refuse the one place the
    ///         directive works.
    ///     </para>
    ///     <para>
    ///         The remedy the message names was MEASURED before it was prescribed, which on this branch is not a
    ///         formality: a <c>DWARF090</c> tail asserting an endpoint behaviour that was false has already
    ///         shipped here once and been reverted. At the two element-wise endpoints the claim is specific —
    ///         the emitted loop calls a declared create map for the element pair — and it is pinned below by
    ///         reading the emitted loop, not by trusting the sentence.
    ///     </para>
    /// </remarks>
    public class DirectiveEndpointReachTests
    {
        /// <summary>
        ///     A recursive source navigation and a flat destination collection: the two halves a graph flatten
        ///     needs. <c>Src.Flat</c> exists so the BASELINE compiles — without it the directive is the only thing
        ///     supplying <c>Dst.Flat</c> and a fixture that cannot compile without the element under test can
        ///     never show that element doing nothing.
        /// </summary>
        private const string Types = """
                                     using System;
                                     using System.Linq;
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Node { public int Id { get; set; } public List<Node> Children { get; set; } = new(); }
                                     public class NodeDto { public int Id { get; set; } }
                                     public class Src { public int Id { get; set; } public Node Root { get; set; } public List<Node> Flat { get; set; } = new(); }
                                     public class Dst { public int Id { get; set; } public List<NodeDto> Flat { get; set; } = new(); }
                                     """;

        // ── [MapDerivedType], both of its forms ──────────────────────────────────

        /// <summary>
        ///     A real base/derived hierarchy on both sides, which is the only shape a dispatch arm has anything
        ///     to say about. The derived types carry an extra member each, so the arm is observable.
        /// </summary>
        private const string Hierarchy = """
                                         using System;
                                         using System.Linq;
                                         using System.Collections.Generic;
                                         using DwarfMapper;
                                         namespace Demo;
                                         public class Src { public int Id { get; set; } }
                                         public sealed class SrcDerived : Src { public string Extra { get; set; } }
                                         public class Dst { public int Id { get; set; } }
                                         public sealed class DstDerived : Dst { public string Extra { get; set; } }
                                         """;

        // ── [ReverseMap] ─────────────────────────────────────────────────────────

        /// <summary>A pair with a RENAME, which is the only thing <c>[ReverseMap]</c> inherits.</summary>
        private const string Renamed = """
                                       using System;
                                       using System.Linq;
                                       using System.Collections.Generic;
                                       using DwarfMapper;
                                       namespace Demo;
                                       public class Src { public int Id { get; set; } public string A { get; set; } }
                                       public class Dst { public int Id { get; set; } public string B { get; set; } }
                                       """;

        // ── [MapCollectionKey]: the mirror image, whose home is the UPDATE-INTO ───

        /// <summary>
        ///     A <c>List&lt;T&gt;</c> member with the SAME element type on both sides and a key on that element.
        ///     The v1 upsert requires the same element type — a differing one is <c>DWARF074</c>, an Error — and
        ///     the surface fixture that had <c>Item</c> / <c>ItemDto</c> could therefore never show the directive
        ///     working at the one endpoint it exists for. That is what falsified <c>D14</c>'s filed evidence.
        /// </summary>
        private const string KeyedTypes = """
                                          using System;
                                          using System.Linq;
                                          using System.Collections.Generic;
                                          using DwarfMapper;
                                          namespace Demo;
                                          public class Item { public int Id { get; set; } public string Label { get; set; } }
                                          public class Src { public int Id { get; set; } public List<Item> Items { get; set; } = new(); }
                                          public class Dst { public int Id { get; set; } public List<Item> Items { get; set; } = new(); }
                                          """;

        // ── The four endpoints that do not read it now say so ────────────────────

        [Theory]
        [InlineData("public partial void Update(Src s, Dst d);", "Update", "update-into")]
        [InlineData("public partial IQueryable<Dst> Project(IQueryable<Src> q);", "Project", "projection")]
        [InlineData("public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "MapSpan", "span-map")]
        [InlineData("public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);",
            "MapStream",
            "async-stream")]
        public void A_graph_flatten_written_anywhere_but_a_create_map_is_refused_and_names_the_endpoint(
            string signature,
            string methodName,
            string endpointName)
        {
            var reported = GeneratorAssert.Reports(Types +
                                                   $$"""

                                                     [DwarfMapper]
                                                     public partial class M
                                                     {
                                                         [FlattenGraph("Root", "Flat")]
                                                         {{signature}}
                                                     }
                                                     """,
                "DWARF092");

            var message = reported[0].GetMessage(CultureInfo.InvariantCulture);

            // The written form is echoed rather than described, so a reader can find the line it is about.
            Assert.Contains("[FlattenGraph(\"Root\", \"Flat\")]", message, StringComparison.Ordinal);
            Assert.Contains($"on '{methodName}'", message, StringComparison.Ordinal);
            Assert.Contains($"the {endpointName} endpoint", message, StringComparison.Ordinal);
            Assert.Contains("Declare it on a create map over the same pair", message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_element_wise_endpoints_alone_claim_the_create_map_is_reached_from_here()
        {
            const string claim = "so that create map is what this method's loop calls";

            foreach (var signature in new[]
                     {
                         "public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);"
                     })
                Assert.Contains(claim, Message(signature), StringComparison.Ordinal);

            // Pinned in BOTH directions. An update-into and a projection resolve their own members and never call
            // a sibling create map, so the transfer claim is FALSE there — and a message that tells a caller an
            // endpoint is handled when it is not is the defect this whole matrix exists to find.
            foreach (var signature in new[]
                     {
                         "public partial void Update(Src s, Dst d);", "public partial IQueryable<Dst> Project(IQueryable<Src> q);"
                     })
                Assert.DoesNotContain(claim, Message(signature), StringComparison.Ordinal);

            static string Message(string signature)
            {
                return GeneratorAssert.Reports(Types +
                                               $$"""

                                                 [DwarfMapper]
                                                 public partial class M
                                                 {
                                                     [FlattenGraph("Root", "Flat")]
                                                     {{signature}}
                                                 }
                                                 """,
                    "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);
            }
        }

        // ── The remedy, measured rather than asserted ────────────────────────────

        [Theory]
        [InlineData("public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "d[__i] = Map(s[__i]);")]
        [InlineData("public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);",
            "yield return Map(")]
        public void The_prescribed_remedy_really_does_carry_the_flatten_to_an_element_wise_endpoint(
            string signature,
            string expectedCall)
        {
            var generated = GeneratorAssert.EmitsCompilableCode(Types +
                                                                $$"""

                                                                  [DwarfMapper]
                                                                  public partial class M
                                                                  {
                                                                      [FlattenGraph("Root", "Flat")]
                                                                      public partial Dst Map(Src s);

                                                                      {{signature}}
                                                                  }
                                                                  """);

            // The element pair resolves to the DECLARED create map, so the walk runs per element through the
            // method that carries the directive. Without this the message would be prescribing a form nobody ran.
            Assert.Contains(expectedCall, generated, StringComparison.Ordinal);
            Assert.Contains("__DwarfMap_FlattenGraph_", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void The_remedy_is_not_reported_as_a_gap_on_the_create_map_that_carries_it()
        {
            // The gate is called from ALL FIVE branches, and this arm names the create map as its home and is
            // skipped there. An arm that did not skip its own home would refuse the very shape the message tells
            // the caller to write.
            GeneratorAssert.DoesNotReport(Types +
                                          """

                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [FlattenGraph("Root", "Flat")]
                                              public partial Dst Map(Src s);
                                          }
                                          """,
                "DWARF092");
        }

        // ── Malformed input, through the create map's own reader ─────────────────

        [Fact]
        public void A_null_directive_argument_is_reported_as_the_empty_name_and_never_rendered_as_null()
        {
            // ReadFlattenGraphAttributes — the reader the create-map branch resolves with — reads a null name as the
            // empty name (round 34 B, as d474e9f and fc58fb0 did for the pair-scoped readers). The gate calls that
            // reader rather than re-parsing the attributes, so it reports exactly what it reports for "", and the
            // word "null" still never appears in a remedy. Both of this branch's generator crashes came from a
            // second reader that did re-parse.
            static string Source(string arguments) => Types + $$"""

                                                                 [DwarfMapper]
                                                                 public partial class M
                                                                 {
                                                                     [FlattenGraph({{arguments}})]
                                                                     public partial void Update(Src s, Dst d);
                                                                 }
                                                                 """;

            static string[] Reports(string source) =>
                GeneratorTestHarness.Run(source).Diagnostics
                    .Where(d => d.Id.StartsWith("DWARF", StringComparison.Ordinal))
                    .Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToArray();

            var withNull = Reports(Source("null, null"));

            Assert.Equal(Reports(Source("\"\", \"\"")), withNull);
            Assert.Contains(withNull, m => m.StartsWith("DWARF092", StringComparison.Ordinal));
            Assert.DoesNotContain(withNull, m => m.Contains("(null", StringComparison.Ordinal));
        }

        [Fact]
        public void A_directive_naming_members_that_do_not_exist_is_still_reported_and_echoed_verbatim()
        {
            // Reported per APPLICATION, malformed included: at a create map this is DWARF034, and here it was
            // refused as nothing at all — so "it does not reach this endpoint" is the true statement either way.
            // Echoed as written, not normalized, so the caller can find the line.
            var message = GeneratorAssert.Reports(Types +
                                                  """

                                                  [DwarfMapper]
                                                  public partial class M
                                                  {
                                                      [FlattenGraph("NoSuchNavigation", "NoSuchCollection")]
                                                      public partial void Update(Src s, Dst d);
                                                  }
                                                  """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("[FlattenGraph(\"NoSuchNavigation\", \"NoSuchCollection\")]",
                message,
                StringComparison.Ordinal);
            Assert.DoesNotContain("null", message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_same_directive_written_twice_is_reported_twice()
        {
            // Two wrong applications are two mistakes to fix, the rule DWARF088 and DWARF090 already follow.
            var reported = GeneratorAssert.Reports(Types +
                                                   """

                                                   [DwarfMapper]
                                                   public partial class M
                                                   {
                                                       [FlattenGraph("Root", "Flat")]
                                                       [FlattenGraph("Root", "Flat")]
                                                       public partial void Update(Src s, Dst d);
                                                   }
                                                   """,
                "DWARF092");

            Assert.Equal(2, reported.Count);
        }

        [Theory]
        [InlineData("[MapDerivedType(typeof(SrcDerived), typeof(DstDerived))]",
            "[MapDerivedType(typeof(SrcDerived), typeof(DstDerived))]")]
        [InlineData("[MapDerivedType<SrcDerived, DstDerived>]", "[MapDerivedType<SrcDerived, DstDerived>]")]
        public void A_dispatch_arm_outside_a_create_map_is_refused_and_quoted_in_the_form_it_was_written(
            string written,
            string expectedInMessage)
        {
            // The two forms mean the same thing to resolution, and the reader carries which one was TYPED for
            // exactly this: a caller handed back a syntax they did not write has to translate the remedy before
            // they can apply it.
            var message = GeneratorAssert.Reports(Hierarchy +
                                                  $$"""

                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        {{written}}
                                                        public partial void Update(Src s, Dst d);
                                                    }
                                                    """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains(expectedInMessage, message, StringComparison.Ordinal);

            // What is actually lost, named: the members the derived DTO declares beyond the base one.
            Assert.Contains("dropped", message, StringComparison.Ordinal);
        }

        /// <summary>What becomes of the object is said in whole sentences, with the article that goes with each type.</summary>
        [Fact]
        public void A_dispatch_arm_outside_a_create_map_is_refused_in_sentences_about_its_types()
        {
            var message = Assert.Single(GeneratorAssert.Reports("""
                                                                using DwarfMapper;
                                                                namespace Demo;
                                                                public class Animal { public int Id { get; set; } }
                                                                public class Eagle : Animal { public int Width { get; set; } }
                                                                public class AnimalDto { public int Id { get; set; } }
                                                                public class EagleDto : AnimalDto { public int Width { get; set; } }

                                                                [DwarfMapper]
                                                                public partial class M
                                                                {
                                                                    [MapDerivedType<Eagle, EagleDto>]
                                                                    public partial void Update(Animal s, AnimalDto d);
                                                                }
                                                                """, "DWARF092")).GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("an 'Eagle' becomes an 'EagleDto' rather than an 'AnimalDto' — from the source's RUNTIME type", message, StringComparison.Ordinal);
            Assert.Contains("an 'Eagle' is mapped as an 'Animal', so every member 'EagleDto' declares beyond 'AnimalDto' is dropped.", message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_open_form_is_refused_at_all_four_endpoints_that_are_not_a_create_map()
        {
            foreach (var signature in new[]
                     {
                         "public partial void Update(Src s, Dst d);", "public partial IQueryable<Dst> Project(IQueryable<Src> q);", "public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);"
                     })
                GeneratorAssert.Reports(Hierarchy +
                                        $$"""

                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [MapDerivedType(typeof(SrcDerived), typeof(DstDerived))]
                                              {{signature}}
                                          }
                                          """,
                    "DWARF092");
        }

        [Fact]
        public void The_prescribed_remedy_really_does_carry_the_dispatch_to_an_element_wise_endpoint()
        {
            var generated = GeneratorAssert.EmitsCompilableCode(Hierarchy +
                                                                """

                                                                [DwarfMapper]
                                                                public partial class M
                                                                {
                                                                    [MapDerivedType(typeof(SrcDerived), typeof(DstDerived))]
                                                                    [MapDerivedType(typeof(Src), typeof(Dst))]
                                                                    public partial Dst Map(Src s);

                                                                    public partial DstDerived MapDerived(SrcDerived s);

                                                                    public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);
                                                                }
                                                                """);

            // The span loop calls the DECLARED create map, and that create map is the runtime-type switch.
            Assert.Contains("d[__i] = Map(s[__i]);", generated, StringComparison.Ordinal);
            Assert.Contains("global::Demo.SrcDerived __s => MapDerived(__s)", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void The_dispatch_remedy_is_pinned_at_AsyncStream_and_not_only_at_SpanMap()
        {
            // The message prescribes the same remedy at BOTH element-wise endpoints, and the test above measures
            // one of them. D6/D7 are the standing proof that one endpoint does not carry to its twin, and A8's
            // review dinged exactly this omission for its own two remedies. Pinned rather than assumed.
            var generated = GeneratorAssert.EmitsCompilableCode(Hierarchy +
                                                                """

                                                                [DwarfMapper]
                                                                public partial class M
                                                                {
                                                                    [MapDerivedType(typeof(SrcDerived), typeof(DstDerived))]
                                                                    [MapDerivedType(typeof(Src), typeof(Dst))]
                                                                    public partial Dst Map(Src s);

                                                                    public partial DstDerived MapDerived(SrcDerived s);

                                                                    public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);
                                                                }
                                                                """);

            Assert.Contains("yield return Map(", generated, StringComparison.Ordinal);
            Assert.Contains("global::Demo.SrcDerived __s => MapDerived(__s)", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_dispatch_arm_naming_a_type_that_is_not_assignable_is_still_reported_and_never_crashes()
        {
            // At a create map this is DWARF035, an Error; here it was refused as nothing at all. Reported per
            // application, malformed included, because "it does not reach this endpoint" is true either way —
            // and the arm reads through ReadDerivedTypeAttributes, whose `is INamedTypeSymbol` patterns are what
            // keep a half-typed application from reaching a message or a crash.
            var message = GeneratorAssert.Reports(Hierarchy +
                                                  """

                                                  [DwarfMapper]
                                                  public partial class M
                                                  {
                                                      [MapDerivedType(typeof(string), typeof(DstDerived))]
                                                      public partial void Update(Src s, Dst d);
                                                  }
                                                  """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("[MapDerivedType(typeof(string), typeof(DstDerived))]",
                message,
                StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("public partial void Update(Src s, Dst d);", "update-into")]
        [InlineData("public partial IQueryable<Dst> Project(IQueryable<Src> q);", "projection")]
        [InlineData("public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "span-map")]
        [InlineData("public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);", "async-stream")]
        public void A_ReverseMap_outside_a_create_map_is_refused_and_never_claims_a_transfer(
            string signature,
            string endpointName)
        {
            var message = GeneratorAssert.Reports(Renamed +
                                                  $$"""

                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        [ReverseMap]
                                                        [MapProperty("A", "B")]
                                                        {{signature}}
                                                    }
                                                    """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("[ReverseMap]", message, StringComparison.Ordinal);
            Assert.Contains($"the {endpointName} endpoint", message, StringComparison.Ordinal);

            // NO transfer claim, at ANY of the four — including the two element-wise ones, where the other two
            // directives do carry one. [ReverseMap] does not change what the create map emits; it makes a
            // separately-declared inverse inherit renames, and "your inverse reaches the span map" is not a claim
            // about anything. This is the assertion that would have caught the false-tail defect this branch
            // already shipped once.
            Assert.DoesNotContain("so that create map is what this method's loop calls",
                message,
                StringComparison.Ordinal);
        }

        [Fact]
        public void The_message_does_not_say_the_inverse_is_generated_because_it_is_not()
        {
            // The finding's own wording said [ReverseMap] "asks for the inverse mapping to be GENERATED", and the
            // caller "discovers the absence at the call site of a method that was never generated". Measured: the
            // caller DECLARES the inverse partial themselves, [ReverseMap] only makes it inherit the forward
            // renames inverted, and a missing inverse is DWARF052 rather than a silent absence. A message that
            // repeated the entry's mechanism would have taught a reader the wrong model of the feature.
            var message = GeneratorAssert.Reports(Renamed +
                                                  """

                                                  [DwarfMapper]
                                                  public partial class M
                                                  {
                                                      [ReverseMap]
                                                      [MapProperty("A", "B")]
                                                      public partial void Update(Src s, Dst d);
                                                  }
                                                  """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("separately-declared inverse", message, StringComparison.Ordinal);
            Assert.DoesNotContain("generated", message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_prescribed_remedy_really_does_invert_the_rename_on_a_create_map_pair()
        {
            // Measured before it was prescribed. The inverse inherits `A <- B`; without [ReverseMap] the same two
            // methods are DWARF001, because Src.A has no source on the way back.
            var generated = GeneratorAssert.EmitsCompilableCode(Renamed +
                                                                """

                                                                [DwarfMapper]
                                                                public partial class M
                                                                {
                                                                    [ReverseMap]
                                                                    [MapProperty("A", "B")]
                                                                    public partial Dst Map(Src s);

                                                                    public partial Src Back(Dst d);
                                                                }
                                                                """);

            Assert.Contains("A = d.B", generated, StringComparison.Ordinal);

            GeneratorAssert.Reports(Renamed +
                                    """

                                    [DwarfMapper]
                                    public partial class M
                                    {
                                        [MapProperty("A", "B")]
                                        public partial Dst Map(Src s);

                                        public partial Src Back(Dst d);
                                    }
                                    """,
                "DWARF001");
        }

        [Fact]
        public void An_inverse_UPDATE_does_not_inherit_the_renames_which_is_the_silence_being_refused()
        {
            // The shape a caller who wrote [ReverseMap] on an update-into actually has: an inverse update
            // declared, and the renames not inherited — DWARF001, from the same pair that compiles clean when
            // both halves are create maps. The refusal now sits beside it and says why.
            const string source = Renamed +
                                  """

                                  [DwarfMapper]
                                  public partial class M
                                  {
                                      [ReverseMap]
                                      [MapProperty("A", "B")]
                                      public partial void Update(Src s, Dst d);

                                      public partial void Back(Dst d, Src s);
                                  }
                                  """;

            GeneratorAssert.Reports(source, "DWARF001");
            GeneratorAssert.Reports(source, "DWARF092");
        }

        [Fact]
        public void A_typeof_naming_a_type_that_does_not_exist_is_reported_without_crashing()
        {
            // Measured, because the reasoning was WRONG. The first write-up of this said the application "falls
            // out at ReadDerivedTypeAttributes' `is INamedTypeSymbol` patterns" — it does not: IErrorTypeSymbol
            // IMPLEMENTS INamedTypeSymbol, so the pattern matches and the arm IS reported. The outcome is still
            // safe (no crash, the name echoed as written, CS0246 from the compiler regardless, and the create-map
            // path reaches the same symbol and refuses it as DWARF035), but "safe for the reason I gave" was not
            // true and this test is what makes the claim measured instead of reasoned.
            var message = GeneratorAssert.Reports(Hierarchy +
                                                  """

                                                  [DwarfMapper]
                                                  public partial class M
                                                  {
                                                      [MapDerivedType(typeof(NoSuchType), typeof(DstDerived))]
                                                      public partial void Update(Src s, Dst d);
                                                  }
                                                  """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("NoSuchType", message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_refusal_is_a_warning_so_the_rest_of_the_mapper_is_still_emitted()
        {
            // A blocking error suppresses the class's emission, and every partial mapping method on it then
            // arrives as CS8795 with this refusal buried underneath — which would also move the cells into the
            // "judged by nothing" population rather than out of it.
            var reported = GeneratorAssert.Reports(Types +
                                                   """

                                                   [DwarfMapper]
                                                   public partial class M
                                                   {
                                                       [FlattenGraph("Root", "Flat")]
                                                       public partial void Update(Src s, Dst d);
                                                   }
                                                   """,
                "DWARF092");

            Assert.Equal(DiagnosticSeverity.Warning, reported[0].Severity);

            var generated = GeneratorAssert.EmitsCompilableCode(Types +
                                                                """

                                                                [DwarfMapper]
                                                                public partial class M
                                                                {
                                                                    [FlattenGraph("Root", "Flat")]
                                                                    public partial void Update(Src s, Dst d);
                                                                }
                                                                """);
            Assert.Contains("public partial void Update(", generated, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("public partial Dst Map(Src s);", "Map", "create-map")]
        [InlineData("public partial IQueryable<Dst> Project(IQueryable<Src> q);", "Project", "projection")]
        [InlineData("public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "MapSpan", "span-map")]
        [InlineData("public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);",
            "MapStream",
            "async-stream")]
        public void A_collection_key_written_anywhere_but_an_update_into_is_refused_and_names_the_endpoint(
            string signature,
            string methodName,
            string endpointName)
        {
            var message = GeneratorAssert.Reports(KeyedTypes +
                                                  $$"""

                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        [MapCollectionKey("Items", "Id")]
                                                        {{signature}}
                                                    }
                                                    """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("[MapCollectionKey(\"Items\", \"Id\")]", message, StringComparison.Ordinal);
            Assert.Contains($"on '{methodName}'", message, StringComparison.Ordinal);
            Assert.Contains($"the {endpointName} endpoint", message, StringComparison.Ordinal);
            Assert.Contains("Declare it on an update-into over the same pair", message, StringComparison.Ordinal);
        }

        /// <summary>
        ///     The half that makes the gate one gate rather than two: an arm is skipped AT ITS OWN HOME. Asserted
        ///     in both directions, because an arm that fired at home would refuse the one endpoint where the
        ///     directive works, and an arm that fired nowhere would restore the silence.
        /// </summary>
        [Fact]
        public void Each_arm_is_skipped_at_its_own_home_endpoint()
        {
            GeneratorAssert.DoesNotReport(KeyedTypes +
                                          """

                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [MapCollectionKey("Items", "Id")]
                                              public partial void Update(Src s, Dst d);
                                          }
                                          """,
                "DWARF092");

            GeneratorAssert.DoesNotReport(Types +
                                          """

                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [FlattenGraph("Root", "Flat")]
                                              public partial Dst Map(Src s);
                                          }
                                          """,
                "DWARF092");
        }

        /// <summary>
        ///     The remedy, MEASURED rather than asserted: the update-into declared beside the refused method emits
        ///     the key index and the replace-or-append merge, so moving the directive there really does make it
        ///     act. A remedy nobody ran is how a diagnostic sends a caller in a circle.
        /// </summary>
        [Theory]
        [InlineData("public partial Dst Map(Src s);")]
        [InlineData("public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);")]
        public void The_named_update_into_remedy_emits_the_key_based_merge(string sibling)
        {
            var generated = GeneratorAssert.EmitsCompilableCode(KeyedTypes +
                                                                $$"""

                                                                  [DwarfMapper]
                                                                  public partial class M
                                                                  {
                                                                      {{sibling}}
                                                                      [MapCollectionKey("Items", "Id")]
                                                                      public partial void Update(Src s, Dst d);
                                                                  }
                                                                  """);

            Assert.Contains("Dictionary<int, int>", generated, StringComparison.Ordinal);
            Assert.Contains("__idx.TryGetValue(__e.Id, out var __j)", generated, StringComparison.Ordinal);
            Assert.Contains("d.Items.Add(__e);", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     No transfer claim, at any endpoint. <c>[ReverseMap]</c> suppresses the element-wise adoption
        ///     sentence because it changes nothing about the method it sits on; <c>[MapCollectionKey]</c>
        ///     suppresses it for a sharper reason — what a span or stream loop adopts is a declared CREATE map for
        ///     the element pair, and a declared update-into is not one.
        /// </summary>
        [Theory]
        [InlineData("public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);")]
        [InlineData("public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);")]
        public void A_collection_key_never_claims_an_element_wise_transfer(string signature)
        {
            var message = GeneratorAssert.Reports(KeyedTypes +
                                                  $$"""

                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        [MapCollectionKey("Items", "Id")]
                                                        {{signature}}
                                                    }
                                                    """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.DoesNotContain("so that create map is what this method's loop calls",
                message,
                StringComparison.Ordinal);
        }

        /// <summary>
        ///     Malformed input, through the one reader. <c>ReadCollectionKeys</c> requires both arguments to be
        ///     strings, so a null pair yields no directive and reaches neither the model nor a message — the
        ///     guard that already existed on the apply path, inherited rather than rewritten.
        /// </summary>
        [Fact]
        public void A_null_collection_key_argument_produces_no_report_and_no_crash()
        {
            GeneratorAssert.DoesNotReport(KeyedTypes +
                                          """

                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [MapCollectionKey(null, null)]
                                              public partial Dst Map(Src s);
                                          }
                                          """,
                "DWARF092");
        }

        /// <summary>
        ///     A key or collection naming nothing real is still reported and echoed VERBATIM: at the update-into
        ///     even nonsense is validated (<c>DWARF074</c>), and here it was validated by nothing at all, so "it
        ///     does not reach this endpoint" is the true statement in both cases.
        /// </summary>
        [Theory]
        [InlineData("\"NoSuchCollection\", \"NoSuchKey\"")]
        [InlineData("\"\", \"\"")]
        public void A_collection_key_naming_nothing_real_is_still_reported_and_echoed_verbatim(string arguments)
        {
            var message = GeneratorAssert.Reports(KeyedTypes +
                                                  $$"""

                                                    [DwarfMapper]
                                                    public partial class M
                                                    {
                                                        [MapCollectionKey({{arguments}})]
                                                        public partial Dst Map(Src s);
                                                    }
                                                    """,
                "DWARF092")[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains($"[MapCollectionKey({arguments})]", message, StringComparison.Ordinal);
            Assert.DoesNotContain("null", message, StringComparison.Ordinal);
        }

        [Fact]
        public void The_same_collection_key_written_twice_is_reported_twice()
        {
            var reported = GeneratorAssert.Reports(KeyedTypes +
                                                   """

                                                   [DwarfMapper]
                                                   public partial class M
                                                   {
                                                       [MapCollectionKey("Items", "Id")]
                                                       [MapCollectionKey("Items", "Id")]
                                                       public partial Dst Map(Src s);
                                                   }
                                                   """,
                "DWARF092");

            Assert.Equal(2, reported.Count);
        }
        // ── Round 29's other two directives, added 2026-09-10 ────────────────────────────────────────────
        // Round 29 shipped three method-level directives and gave this family an arm for ONE of them.
        // [MapShare] and [Reinterpret] were discarded in silence at every endpoint that does not read them --
        // verified by probe before the arms were written: the generator reported NOTHING at all.

        /// <summary>
        ///     <c>[MapShare]</c> on a span map does not reach it, and now says so under <c>DWARF090</c> — the
        ///     same gate its sibling <c>[Reinterpret]</c> already used. Silently the member was COPIED instead
        ///     of shared: correct code, and not the aliasing the caller asked for, which is the worst kind of
        ///     silence because nothing fails and their assumption about reference identity is simply false.
        /// </summary>
        [Fact]
        public void A_share_written_on_a_span_map_is_refused_and_names_the_endpoint()
        {
            var diagnostic = GeneratorAssert.Reports("""
                                                     using System;
                                                     using System.Collections.Generic;
                                                     using DwarfMapper;
                                                     namespace Demo;
                                                     public sealed class Badge { public int Id { get; } public Badge(int id) { Id = id; } }
                                                     public sealed class Src { public IReadOnlyList<Badge> Items { get; set; } = []; }
                                                     public sealed class Dst { public IReadOnlyList<Badge> Items { get; set; } = []; }
                                                     [DwarfMapper]
                                                     public partial class M
                                                     {
                                                         public partial Dst Map(Src s);

                                                         [MapShare(nameof(Dst.Items))]
                                                         public partial void MapSpan(ReadOnlySpan<Src> src, Span<Dst> dst);
                                                     }
                                                     """, "DWARF090");

            var message = Assert.Single(diagnostic).GetMessage(CultureInfo.InvariantCulture);

            Assert.StartsWith("[MapShare(nameof(Dst.Items))] on 'MapSpan' does not reach a 'Src': it becomes a 'Dst' through 'Map(Src)'", message, StringComparison.Ordinal);
            Assert.EndsWith("[MapShare] cannot name a pair: put it on 'Map(Src)' instead.", message, StringComparison.Ordinal);
        }

        /// <summary>
        ///     Its home endpoints stay silent, which is what makes the refusal above a statement about the
        ///     ENDPOINT rather than about the directive.
        /// </summary>
        [Fact]
        public void A_share_on_a_create_map_is_not_reported()
        {
            GeneratorAssert.DoesNotReport("""
                                          using System.Collections.Generic;
                                          using DwarfMapper;
                                          namespace Demo;
                                          public sealed class Badge { public int Id { get; } public Badge(int id) { Id = id; } }
                                          public sealed class Src { public IReadOnlyList<Badge> Items { get; set; } = []; }
                                          public sealed class Dst { public IReadOnlyList<Badge> Items { get; set; } = []; }
                                          [DwarfMapper]
                                          public partial class M
                                          {
                                              [MapShare(nameof(Dst.Items))]
                                              public partial Dst Map(Src s);
                                          }
                                          """, "DWARF090");
        }

        /// <summary>Neither was reported on a query, the one endpoint where nothing read them and nothing said so (round 37, M-34).</summary>
        [Theory]
        [InlineData("[MapShare(\"Data\")]", "A query is an expression that its provider runs, and it makes each collection anew from what the provider reads, so 'Data' is not shared with the source here.")]
        [InlineData("[Reinterpret(\"Data\")]", "A query is an expression that its provider runs, and a copy of memory cannot be part of one, so 'Data' is mapped as it is without the directive.")]
        public void A_directive_about_a_copy_is_refused_on_a_query_and_nowhere_else_under_this_id(string directive, string why)
        {
            const string types = """
                                 using System;
                                 using System.Collections.Generic;
                                 using System.Linq;
                                 using DwarfMapper;
                                 namespace Demo;
                                 public sealed class Src { public int[] Data { get; set; } = []; }
                                 public sealed class Dst { public int[] Data { get; set; } = []; }

                                 """;

            Assert.Equal($"{directive} on 'Project' is not read at the projection endpoint. {why} Declare it on a create map over the same pair — {directive} on a " +
                         "`partial Dst <Name>(Src s)` on this mapper class — which does honour it.",
                Assert.Single(GeneratorAssert.Reports(types + "[DwarfMapper] public partial class M { " + directive + " public partial IQueryable<Dst> Project(IQueryable<Src> q); }", "DWARF092"))
                      .GetMessage(CultureInfo.InvariantCulture));

            foreach (var elsewhere in new[]
                     {
                         "public partial Dst Map(Src s);", "public partial void Put(Src s, Dst d);", "public partial void MapSpan(ReadOnlySpan<Src> s, Span<Dst> d);", "public partial IAsyncEnumerable<Dst> MapStream(IAsyncEnumerable<Src> s);"
                     })
                GeneratorAssert.DoesNotReport(types + "[DwarfMapper] public partial class M { " + directive + " " + elsewhere + " }", "DWARF092");
        }
    }
}
