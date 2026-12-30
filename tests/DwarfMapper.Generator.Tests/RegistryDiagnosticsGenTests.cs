// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DwarfMapper.Generator.Registry;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     The <c>[MapTo]</c> registry front door emits its own <c>DWARFR01</c>–<c>DWARFR06</c> family from
    ///     <see cref="RegistryDiagnostics" /> — a SEPARATE class that the DWARF0xx self-validation scans reflect
    ///     right past (by design: it is not AnalyzerReleases-tracked). Before these tests the entire error surface
    ///     of a public, shipping attribute (<c>[MapTo]</c>) had zero triggering tests and no completeness gate: a
    ///     seventh code, or a regression on the six, was caught by nothing. Each fact below drives one code from a
    ///     minimal source, and <see cref="Every_registry_diagnostic_is_triggered_and_documented" /> is the standing
    ///     gate — a new <c>DWARFR##</c> that isn't both triggered here and documented fails the build.
    /// </summary>
    public sealed class RegistryDiagnosticsGenTests
    {
        // DWARFR01 — [MapTo] target that isn't a mappable class/struct (here: abstract).
        [Fact]
        public void Abstract_target_reports_DWARFR01()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int A { get; set; } }
                             public abstract class Dto { public int A { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR01");
        }

        // DWARFR02 — a writable destination member with no source (the registry's DWARF001 counterpart).
        [Fact]
        public void Unmapped_destination_reports_DWARFR02()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int A { get; set; } }
                             public class Dto { public int A { get; set; } public int Orphan { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR02");
        }

        // DWARFR03 — two sources both claim one destination member.
        [Fact]
        public void Conflicting_sources_report_DWARFR03()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 [MapProperty("X")] public int A { get; set; }
                                 [MapProperty("X")] public int B { get; set; }
                             }
                             public class Dto { public int X { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR03");
        }

        // DWARFR04 — more [MapProperty] directives on a member than there are [MapTo] targets.
        [Fact]
        public void MapProperty_arity_mismatch_reports_DWARFR04()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 [MapProperty("X")]
                                 [MapProperty("Y")]
                                 public int A { get; set; }
                             }
                             public class Dto { public int X { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR04");
        }

        // DWARFR04 again, for the OTHER arity a caller can get wrong: not how many [MapProperty] attributes
        // were stacked, but how many values ONE of them carries. The member form takes a single name — the
        // destination this member supplies; the two-name form is the class model's METHOD form. Written here it
        // used to bind nothing: ParseDirectives reads a name only off a one-argument application, so the
        // directive became "no name at all" and the member quietly fell back to its own. The fixture is chosen so
        // that fallback SUCCEEDS (Dto.A is satisfied by Src.A), because a fixture where it fails reports DWARFR02
        // instead and the silence this pins would be invisible.
        [Fact]
        public void MapProperty_method_form_on_a_registry_member_reports_DWARFR04()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 [MapProperty("A", "X")]
                                 public int A { get; set; }
                             }
                             public class Dto { public int A { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR04");
        }

        // Positive control for the two DWARFR04 facts above: the LEGAL one-argument member form — a single
        // [MapProperty("Rename")], one value, one [MapTo] target — was previously guarded only by a Gallery
        // sample compiling and by the surface matrix, neither of which fails loudly if HasNonMemberFormMapProperty
        // or the stacked-count check above it is ever widened to catch this shape too. Pins both: no DWARFR04, and
        // the rename is actually applied rather than silently falling back to the member's own name.
        [Fact]
        public void MapProperty_legal_one_argument_member_form_is_honoured_without_DWARFR04()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 [MapProperty("Renamed")]
                                 public int A { get; set; }
                             }
                             public class Dto { public int Renamed { get; set; } }
                             """;
            var (diags, generated) = GeneratorTestHarness.RunMapToWithSource(s);

            Assert.DoesNotContain(diags, d => d.Id == "DWARFR04");
            Assert.Contains("Renamed =", generated, StringComparison.Ordinal);
        }

        // DWARFR05 — mapped members whose types have no built-in conversion (object member -> int).
        [Fact]
        public void No_conversion_reports_DWARFR05()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public Payload P { get; set; } }
                             public class Payload { public int V { get; set; } }
                             public class Dto { public int P { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR05");
        }

        // DWARFR06 — a self-referential graph the front door can't thread a reference context through.
        [Fact]
        public void Recursive_nesting_reports_DWARFR06()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(NodeDto))]
                             public class Node { public int V { get; set; } public Node Next { get; set; } }
                             public class NodeDto { public int V { get; set; } public NodeDto Next { get; set; } }
                             """;
            Assert.StartsWith("Nested mapping for 'Node' → 'NodeDto' is recursive;",
                Assert.Single(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR06").GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        // DWARFR07 — an implicit but precision-losing conversion. The class model reports DWARF038 for exactly this;
        // the registry used to emit a silent direct assignment, so the SAME mapping was loud through [DwarfMapper]
        // and quiet through [MapTo]. Both engines now share NumericConverter.IsCrossCategoryLossy.
        [Theory]
        [InlineData("long", "double")]
        [InlineData("int", "float")]
        [InlineData("long", "decimal")]
        public void Lossy_implicit_numeric_conversion_reports_DWARFR07(string srcType, string dstType)
        {
            var s = $$"""
                      using DwarfMapper;
                      namespace Demo;
                      [MapTo(typeof(Dto))] public class Src { public {{srcType}} V { get; set; } }
                      public class Dto { public {{dstType}} V { get; set; } }
                      """;
            var d = Assert.Single(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR07");
            Assert.Contains($"'{srcType}' → '{dstType}' for 'V'", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Fact]
        public void Same_category_widening_does_not_report_DWARFR07()
        {
            // Guard against over-reach: int→long and float→double stay on the silent zero-cost path.
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int A { get; set; } public float B { get; set; } }
                             public class Dto { public long A { get; set; } public double B { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR07");
        }

        // ISSUE-009 — the registry filtered on the PROPERTY's accessibility but never the ACCESSOR's, so
        // `public int X { get; private set; }` counted as writable and emitted `new Dto { X = … }` → CS0272, and a
        // `private get` emitted `source.X` → CS0271: raw compiler errors out of generated code. Such a member is now
        // simply not writable/readable: an unreadable source is a proper DWARFR02, and an unwritable destination a
        // source member matches is DWARFR18, the registry's DWARF007 (round 37, R-08 - until then it was dropped in
        // silence, which this test used to pin).
        [Fact]
        public void Private_setter_on_the_target_is_never_assigned_and_is_reported()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int A { get; set; } public int B { get; set; } }
                             public class Dto { public int A { get; set; } public int B { get; private set; } }
                             """;
            var (diags, generated) = GeneratorTestHarness.RunMapToWithSource(s);

            // A private-set property is not an assignable destination at all, so the registry must not EMIT `B = …`,
            // which the compiler rejected with CS0272 out of generated code. B's value would be lost, so it is refused.
            Assert.DoesNotContain("B =", generated, StringComparison.Ordinal);
            Assert.Single(diags, d => d.Id == "DWARFR18");
            Assert.Single(diags);

            // With the loss accepted at the source member, the rest of the pair maps and B still is not assigned.
            var (accepted, mapped) = GeneratorTestHarness.RunMapToWithSource(
                s.Replace("public int B { get; set; } }\npublic class Dto", "[MapIgnore] public int B { get; set; } }\npublic class Dto", StringComparison.Ordinal));
            Assert.Empty(accepted);
            Assert.Contains("A =", mapped, StringComparison.Ordinal);
            Assert.DoesNotContain("B =", mapped, StringComparison.Ordinal);
        }

        [Fact]
        public void Private_getter_on_the_source_is_not_read()
        {
            // Src.B is unreadable, so Dto.B has no source → DWARFR02 rather than an emitted `source.B` (CS0271).
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int A { get; set; } public int B { private get; set; } }
                             public class Dto { public int A { get; set; } public int B { get; set; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR02");
        }

        // ISSUE-010 — two targets whose SIMPLE names collide both generate `ToOrder(this Src)` in one static class,
        // which the compiler rejects with CS0111 out of generated code.
        [Fact]
        public void Targets_with_the_same_simple_name_report_DWARFR08()
        {
            const string src = """
                               using DwarfMapper;
                               namespace A { public class Order { public int Id { get; set; } } }
                               namespace B { public class Order { public int Id { get; set; } } }
                               namespace Demo
                               {
                                   [MapTo(typeof(A.Order), typeof(B.Order))]
                                   public class Src { public int Id { get; set; } }
                               }
                               """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(src), d => d.Id == "DWARFR08");
        }

        // ISSUE-011 — the registry builds targets with `new T { … }`. A ctor-only target also has no writable
        // members, so the completeness gate stayed silent and the only signal was CS1729 out of generated code.
        [Fact]
        public void Target_without_a_parameterless_constructor_reports_DWARFR09()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public Dto(int id) { Id = id; } public int Id { get; } }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR09");
        }

        [Fact]
        public void A_struct_target_is_not_flagged_by_DWARFR09()
        {
            // Over-reach guard: every struct has a parameterless constructor.
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public struct Dto { public int Id { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR09");
        }

        // ── B30 (round 22 W3) — the SECOND type this front door constructs ───────────────────────────────
        // DWARFR09 guarded the [MapTo] target and nothing else, while SynthNested writes `new T { … }` for every
        // nested object — and for a collection's ELEMENT, which reaches it through TryCollection → Resolve. So a
        // ctor-only nested type produced exactly the CS1729 the diagnostic was written to replace, out of a
        // generated file, with no diagnostic at all. One id at both sites rather than a second: a separate id
        // would restate the same refusal and re-open the asymmetry. The message says which type and how it was
        // reached, which is why the id's title now names the registry instead of the target.

        [Fact]
        public void A_ctor_only_NESTED_type_reports_DWARFR09_naming_the_type_and_the_member()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Leaf { public int Id { get; set; } }
                             public record LeafDto(int Id);
                             [MapTo(typeof(Dto))] public class Src { public Leaf Child { get; set; } = new(); }
                             public class Dto { public LeafDto? Child { get; set; } }
                             """;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);
            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR09");
            var message = d.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("'Demo.LeafDto'", message, StringComparison.Ordinal);
            Assert.Contains("member 'Child'", message, StringComparison.Ordinal);
            // The annotation belongs to the MEMBER, not to the type whose constructors are at fault.
            Assert.DoesNotContain("LeafDto?", message, StringComparison.Ordinal);
            // Nothing is emitted, so the CS1729 this replaces cannot reach the compiler.
            Assert.DoesNotContain("new global::Demo.LeafDto", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_ctor_only_collection_ELEMENT_type_reports_DWARFR09_too()
        {
            const string s = """
                             using System.Collections.Generic;
                             using DwarfMapper;
                             namespace Demo;
                             public class Leaf { public int Id { get; set; } }
                             public record LeafDto(int Id);
                             [MapTo(typeof(Dto))] public class Src { public List<Leaf> Items { get; set; } = new(); }
                             public class Dto { public List<LeafDto> Items { get; set; } = new(); }
                             """;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);
            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR09");
            Assert.Contains("'Demo.LeafDto'", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.DoesNotContain("new global::Demo.LeafDto", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     The legal neighbour, pinned so the guard cannot over-reach: a nested type that CAN be built with an
        ///     object initializer still is, with no diagnostic — the same over-reach guard the struct target has.
        /// </summary>
        [Fact]
        public void A_nested_type_with_a_parameterless_constructor_is_not_flagged_by_DWARFR09()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Leaf { public int Id { get; set; } }
                             public class LeafDto { public int Id { get; set; } }
                             [MapTo(typeof(Dto))] public class Src { public Leaf Child { get; set; } = new(); }
                             public class Dto { public LeafDto? Child { get; set; } }
                             """;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARFR09");
            Assert.Contains("new global::Demo.LeafDto", generated, StringComparison.Ordinal);
        }

        /// <summary>
        ///     The companion the refusal must NOT drag along. <c>Resolve</c> returning null makes the caller report
        ///     <c>DWARFR05</c> — <i>"the source and destination member types are incompatible"</i> — which is false
        ///     here: the types are perfectly compatible and the registry's construction strategy is what cannot
        ///     express the map. Two diagnostics about one member, one of them a lie, is how a caller ends up
        ///     reading the wrong one.
        /// </summary>
        [Fact]
        public void A_loud_nested_refusal_does_not_also_claim_the_member_types_are_incompatible()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Leaf { public int Id { get; set; } }
                             public record LeafDto(int Id);
                             [MapTo(typeof(Dto))] public class Src { public Leaf Child { get; set; } = new(); }
                             public class Dto { public LeafDto? Child { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR05");
        }

        /// <summary>
        ///     The same rule at its OTHER loud refusal — the sibling that made the cascade visible. A recursive
        ///     nesting drew one <c>DWARFR05</c> per level on the way back up, each of them false; only
        ///     <c>DWARFR06</c> is true.
        /// </summary>
        [Fact]
        public void A_recursive_nesting_refusal_does_not_also_claim_incompatible_member_types()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Node { public int Id { get; set; } public Node? Next { get; set; } }
                             public class NodeDto { public int Id { get; set; } public NodeDto? Next { get; set; } }
                             [MapTo(typeof(Dto))] public class Src { public Node Child { get; set; } = new(); }
                             public class Dto { public NodeDto? Child { get; set; } }
                             """;
            var diagnostics = GeneratorTestHarness.RunMapTo(s);
            Assert.Contains(diagnostics, d => d.Id == "DWARFR06");
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARFR05");
        }

        /// <summary>
        ///     A genuine no-conversion still reports: the suppression is scoped to a refusal that already said why,
        ///     cleared before every resolve, so it cannot swallow the next member's real failure.
        /// </summary>
        [Fact]
        public void A_genuine_no_conversion_still_reports_DWARFR05_after_a_loud_refusal_on_another_member()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Leaf { public int Id { get; set; } }
                             public record LeafDto(int Id);
                             [MapTo(typeof(Dto))]
                             public class Src { public Leaf Child { get; set; } = new(); public Leaf Blob { get; set; } = new(); }
                             public class Dto { public LeafDto? Child { get; set; } public int Blob { get; set; } }
                             """;
            var diagnostics = GeneratorTestHarness.RunMapTo(s);
            Assert.Contains(diagnostics, d => d.Id == "DWARFR09");
            Assert.Contains(diagnostics,
                d => d.Id == "DWARFR05" &&
                     d.GetMessage(CultureInfo.InvariantCulture)
                         .Contains("'Blob'", StringComparison.Ordinal));
        }

        // DWARFR10 — the explicit-only trust boundary, asked of the front door that used to read no
        // assembly-level configuration at all. [assembly: DwarfMapperDefaults(AutoMatchMembers = false)] means
        // nothing is mapped unless the caller said so; the by-name wire here is exactly the mass-assignment
        // surface, and the completeness gate could never notice it because the member IS mapped.
        [Fact]
        public void Auto_matched_member_under_an_explicit_only_assembly_reports_DWARFR10()
        {
            const string s = """
                             using DwarfMapper;
                             [assembly: DwarfMapperDefaults(AutoMatchMembers = false)]
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public int Id { get; set; } }
                             """;
            var refusal = Assert.Single(GeneratorTestHarness.RunMapTo(s));
            Assert.Equal(("DWARFR10",
                    "Destination member 'Id' on 'Dto' would be wired from a same-named source member, but this assembly is explicit-only ([assembly: DwarfMapperDefaults(AutoMatchMembers = false)]) so nothing is " +
                    "auto-wired across the trust boundary. Name the destination deliberately with [MapProperty(\"Id\")] on the source member; one that has to stay unwritten goes from 'Dto', or the pair to the " +
                    "[DwarfMapper] class model, where [MapIgnore<Dto>(\"Id\")] leaves it out. This is what stops an untrusted same-named member (e.g. IsAdmin) from silently over-posting onto a protected one."),
                (refusal.Id, refusal.GetMessage(CultureInfo.InvariantCulture)));
        }

        // The other half of the boundary: a destination the caller NAMED is a decision, not a coincidence, so it
        // maps. Without this the guard could be "refuse everything" and still pass the fact above.
        [Fact]
        public void An_explicitly_named_destination_is_not_flagged_by_DWARFR10()
        {
            const string s = """
                             using DwarfMapper;
                             [assembly: DwarfMapperDefaults(AutoMatchMembers = false)]
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { [MapProperty("Id")] public int Id { get; set; } }
                             public class Dto { public int Id { get; set; } }
                             """;
            Assert.Empty(GeneratorTestHarness.RunMapTo(s).Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        // The hole a "did the caller write an attribute?" test would have left open. [MapProperty("")] and
        // [MapProperty(null)] both have arity one — so DWARFR04 does not refuse them — and both leave
        // MemberDirective.Name empty, which sends the binding back to the member's OWN name. That is an IMPLICIT
        // match wearing an attribute, and crediting the attribute's mere presence would let it walk straight
        // through the trust boundary. Keyed on whether the caller NAMED the destination, so it does not.
        //
        // Written because a committed doc claimed this edge was tested when nothing under tests/ mentioned
        // MapProperty(""). Verified to FAIL against the plausible wrong implementation (guarding on
        // Directives.Count == 0), not merely to pass against the right one.
        [Theory]
        [InlineData("\"\"")]
        [InlineData("null")]
        public void A_MapProperty_that_names_nothing_still_reports_DWARFR10(string argument)
        {
            var s = $$"""
                      using DwarfMapper;
                      [assembly: DwarfMapperDefaults(AutoMatchMembers = false)]
                      namespace Demo;
                      #pragma warning disable CS8625
                      [MapTo(typeof(Dto))] public class Src { [MapProperty({{argument}})] public int Id { get; set; } }
                      public class Dto { public int Id { get; set; } }
                      """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR10");
        }

        // The same two shapes must NOT become errors where no boundary was asked for: the fallback to the
        // member's own name is long-standing behaviour, and the guard above must not leak into an ordinary
        // assembly.
        [Theory]
        [InlineData("\"\"")]
        [InlineData("null")]
        public void A_MapProperty_that_names_nothing_is_silent_without_the_boundary(string argument)
        {
            var s = $$"""
                      using DwarfMapper;
                      namespace Demo;
                      #pragma warning disable CS8625
                      [MapTo(typeof(Dto))] public class Src { [MapProperty({{argument}})] public int Id { get; set; } }
                      public class Dto { public int Id { get; set; } }
                      """;
            Assert.Empty(GeneratorTestHarness.RunMapTo(s).Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        // No assembly default, no boundary: the ordinary by-name wire must stay silent, or every [MapTo] in every
        // assembly would now be an error.
        [Fact]
        public void DWARFR10_is_silent_when_the_assembly_says_nothing()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public int Id { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR10");
        }

        // A refused member must NOT also draw DWARFR02. "Has no source member" would be false — it has one, and
        // declining to wire it is the whole point; two diagnostics about one member, one of them untrue, sends the
        // reader to the wrong fix.
        [Fact]
        public void A_member_refused_by_DWARFR10_is_not_also_reported_as_unmapped()
        {
            const string s = """
                             using DwarfMapper;
                             [assembly: DwarfMapperDefaults(AutoMatchMembers = false)]
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public int Id { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR02");
        }

        // ── the accessibility of the emitted extension class ────────────────────────
        // Not a diagnostic, but the same defect at the same front door: the registry chose public whenever the
        // types allowed it and never read [assembly: DwarfMapperOptions(PublicExtensions = true)], so the assembly
        // default was honoured for a caller's [DwarfMapper] classes and overridden for their [MapTo] types. Both
        // directions asserted, because a one-sided check passes for an emitter that hard-codes either answer.
        [Fact]
        public void The_registry_extension_class_is_internal_unless_the_assembly_opts_in()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public int Id { get; set; } }
                             """;
            Assert.Contains("internal static class __DwarfRegistry_Src",
                GeneratorTestHarness.RunAll(s).GeneratedSource,
                StringComparison.Ordinal);
        }

        [Fact]
        public void The_registry_extension_class_is_public_when_the_assembly_opts_in()
        {
            const string s = """
                             using DwarfMapper;
                             [assembly: DwarfMapperOptions(PublicExtensions = true)]
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public int Id { get; set; } }
                             """;
            Assert.Contains("public static class __DwarfRegistry_Src",
                GeneratorTestHarness.RunAll(s).GeneratedSource,
                StringComparison.Ordinal);
        }

        // The opt-in is a ceiling, not a decision: a non-public type still gets an internal extension class,
        // because a public member over an internal type does not compile.
        [Fact]
        public void The_opt_in_does_not_make_an_internal_typed_registry_extension_public()
        {
            const string s = """
                             using DwarfMapper;
                             [assembly: DwarfMapperOptions(PublicExtensions = true)]
                             namespace Demo;
                             [MapTo(typeof(Dto))] internal class Src { public int Id { get; set; } }
                             internal class Dto { public int Id { get; set; } }
                             """;
            Assert.Contains("internal static class __DwarfRegistry_Src",
                GeneratorTestHarness.RunAll(s).GeneratedSource,
                StringComparison.Ordinal);
        }

        // ── DWARFR11 — the constructor directive this front door has never read ──────
        // [DwarfMapperConstructor] names the constructor DwarfMapper must build a target with. The registry
        // builds every target with `new T { … }` and calls ConstructorSelector nowhere, so the directive was
        // accepted, ignored and unreported at all of this generator's construction sites. Surface matrix A11-F2.

        [Fact]
        public void An_annotated_constructor_on_a_MapTo_target_reports_DWARFR11()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto
                             {
                                 public Dto() { }
                                 [DwarfMapperConstructor] public Dto(int id) { Id = id; }
                                 public int Id { get; set; }
                             }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR11");
        }

        // The NESTED construction site. Reporting only at the target would have left the identical silence one
        // level down — the shape this branch has had to unpick repeatedly — so the nested-object helper carries
        // the same call. The outer target here is deliberately unannotated, so a passing assertion can only come
        // from the nested site.
        [Fact]
        public void An_annotated_constructor_on_a_NESTED_registry_target_reports_DWARFR11()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Leaf { public int X { get; set; } }
                             public class LeafDto
                             {
                                 public LeafDto() { }
                                 [DwarfMapperConstructor] public LeafDto(int x) { X = x; }
                                 public int X { get; set; }
                             }
                             [MapTo(typeof(Dto))] public class Src { public Leaf Child { get; set; } = new(); }
                             public class Dto { public LeafDto Child { get; set; } = new(); }
                             """;
            Assert.Contains(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR11");
        }

        // Non-vacuity in the other direction: an ordinary registry pair, whose targets carry no annotation
        // anywhere, must stay quiet. Without this the guard could be "always report" and still pass both facts
        // above.
        [Fact]
        public void An_unannotated_registry_pair_is_not_flagged_by_DWARFR11()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto { public Dto() { } public Dto(int id) { Id = id; } public int Id { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR11");
        }

        // The remedy the message prescribes, MEASURED rather than asserted: the same annotation on the same
        // target type, mapped through the [DwarfMapper] class model, selects the annotated constructor. A
        // refusal is only honest if the place it points at actually honours the directive.
        [Fact]
        public void The_DWARFR11_remedy_the_class_model_honours_the_annotated_constructor()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Src { public int Id { get; set; } }
                             public class Dto
                             {
                                 public Dto() { }
                                 [DwarfMapperConstructor] public Dto(int id) { Id = id; }
                                 public int Id { get; set; }
                             }
                             [DwarfMapper] public partial class M { public partial Dto Map(Src s); }
                             """;
            var generated = GeneratorAssert.CompilesClean(s);
            Assert.Contains("new global::Demo.Dto(", generated, StringComparison.Ordinal);
            Assert.Contains("id: s.Id", generated, StringComparison.Ordinal);
        }

        // ── DWARFR12 — the [MapIgnore] argument this front door has never read (B15, round 22 W1) ──────
        // The registry's member form ignores the ANNOTATED source member; an argument on it was accepted and
        // silently discarded, while the identical text on a co-located host member is DWARF089. A Warning that
        // keeps the behaviour: the member is still ignored, the discard is just no longer silent.
        [Fact]
        public void A_registry_MapIgnore_with_an_argument_reports_DWARFR12_and_still_ignores_the_member()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 public int A { get; set; }
                                 [MapIgnore("x")] public int B { get; set; }
                             }
                             public class Dto { public int A { get; set; } }
                             """;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);
            Assert.Contains(diagnostics,
                d => d.Id == "DWARFR12" &&
                     d.GetMessage(CultureInfo.InvariantCulture)
                         .Contains("'B'", StringComparison.Ordinal));
            // The ignore still acts: B is skipped, the mapping emits, and no completeness error fires.
            Assert.Contains("A = source.A", generated, StringComparison.Ordinal);
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARFR02");
        }

        [Fact]
        public void A_bare_registry_MapIgnore_is_not_flagged_by_DWARFR12()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 public int A { get; set; }
                                 [MapIgnore] public int B { get; set; }
                             }
                             public class Dto { public int A { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR12");
        }

        // ── DWARFR13 — a generic [MapTo] source ─────────────────────────────────────────────────────
        // The registry wrote `this global::Demo.Src<T> source` with T declared nowhere, so the generated extension
        // class did not compile (CS0246) and nothing in the build named the cause. The class model refuses the same
        // shape as DWARF054. A class nested in a generic type is generic too, and failed the same way.
        [Fact]
        public void A_generic_MapTo_source_reports_DWARFR13_and_emits_nothing()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src<T> { public int A { get; set; } }
                             public class Dto { public int A { get; set; } }
                             """;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);
            Assert.Contains(diagnostics,
                d => d.Id == "DWARFR13" &&
                     d.GetMessage(CultureInfo.InvariantCulture).Contains("Demo.Src<T>", StringComparison.Ordinal));
            Assert.Empty(generated);
            GeneratorAssert.EmitsCompilableCode(s);
        }

        [Fact]
        public void A_MapTo_source_nested_in_a_generic_type_reports_DWARFR13_and_emits_nothing()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             public class Outer<T> { [MapTo(typeof(Dto))] public class Src { public int A { get; set; } } }
                             public class Dto { public int A { get; set; } }
                             """;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);
            Assert.Contains(diagnostics,
                d => d.Id == "DWARFR13" &&
                     d.GetMessage(CultureInfo.InvariantCulture).Contains("Demo.Outer<T>.Src", StringComparison.Ordinal));
            Assert.Empty(generated);
            GeneratorAssert.EmitsCompilableCode(s);
        }

        // ── DWARFR14 — an open generic [MapTo] target ───────────────────────────────────────────────
        // typeof(Dto<>) names no type the registry can construct. It WAS refused, but as DWARFR09 "has no public
        // parameterless constructor" — loud, and the wrong reason: Dto<T> has one, and adding another changes nothing.
        // A class nested in an unbound generic type, typeof(Outer<>.Dto), is not generic itself and is just as open.
        [Theory]
        [InlineData("[MapTo(typeof(Dto<>))] public class Src { public int A { get; set; } } public class Dto<T> { public int A { get; set; } }", "Demo.Dto<>")]
        [InlineData("[MapTo(typeof(Outer<>.Dto))] public class Src { public int A { get; set; } } public class Outer<T> { public class Dto { public int A { get; set; } } }", "Demo.Outer<>.Dto")]
        public void An_open_generic_MapTo_target_reports_DWARFR14_not_DWARFR09(string types, string shown)
        {
            var s = "using DwarfMapper;\nnamespace Demo;\n" + types;
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(s);

            var r14 = Assert.Single(diagnostics, d => d.Id == "DWARFR14");
            Assert.Equal(
                $"[MapTo] target {shown} is an open generic type; the registry can only map to a closed type — close its " +
                "type arguments in the typeof(...), or map the pair with the [DwarfMapper] class model",
                r14.GetMessage(CultureInfo.InvariantCulture));
            Assert.DoesNotContain(diagnostics, d => d.Id is "DWARFR09" or "DWARFR01");
            Assert.Empty(generated);
            GeneratorAssert.EmitsCompilableCode(s);
        }

        [Fact]
        public void A_closed_generic_MapTo_target_is_not_DWARFR14()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto<int>))] public class Src { public int A { get; set; } }
                             public class Dto<T> { public int A { get; set; } }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR14");
        }

        // ── DWARFR15 — a nullable source written where the destination forbids null ────────────────────────
        // The registry twin of DWARF070. Emitted bare until 2026-10-11, so the consumer's build got CS8601 from
        // __DwarfRegistry_*.g.cs and no word from DwarfMapper; the edge-by-edge battery (members, elements, dictionary
        // values, nested types, what stays unchanged) is RegistryNullableSourceLeakTests. The message is asserted whole
        // here for the reason the DWARFR11 fact below gives: a diagnostic's entire value is its text.
        [Fact]
        public void A_nullable_member_into_a_non_nullable_one_reports_DWARFR15()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public string? Name { get; set; } }
                             public class Dto { public string Name { get; set; } = ""; }
                             """;

            var r15 = Assert.Single(GeneratorTestHarness.RunMapTo(s, NullableContextOptions.Enable), d => d.Id == "DWARFR15");
            Assert.Equal(DiagnosticSeverity.Warning, r15.Severity);
            Assert.Equal(
                "Source member 'Name' is a nullable reference but its destination is non-nullable, so a null would be " +
                "stored where the type forbids it. The generated assignment is null-forgiven so no CS8601/CS8619 reaches " +
                "a file you cannot edit - which means a null at run time is STORED rather than refused. Fix it at the " +
                "declaration: make the destination nullable, or the source non-nullable if it never holds null; if the " +
                "null is deliberate, [MapProperty(\"Name\", AllowNull = true)] on the source member accepts it for this " +
                "member alone; mapping the pair with the [DwarfMapper] class model instead offers " +
                "[MapProperty(NullSubstitute = …)] for a fallback value.",
                r15.GetMessage(CultureInfo.InvariantCulture));
        }

        // ── DWARFR17 — a [MapProperty] naming a destination member the target does not have ──────────────────
        // The registry's DWARF008. The binding loop skipped such a name in silence, so the misspelled directive itself
        // was never named: DWARFR02 at most, at the destination it was meant for, and NOTHING when another source member
        // already satisfies that destination - the shape below, where Name maps by name and Alias's "Nmae" binds nothing.
        // Found by round 34's silenced-checks inventory (MapToGenerator's `if (w.Symbol is null) continue;`).
        [Fact]
        public void A_MapProperty_naming_no_destination_member_reports_DWARFR17_at_the_directive()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src
                             {
                                 public string Name { get; set; } = "";
                                 [MapProperty("Nmae")] public string Alias { get; set; } = "";
                             }
                             public class Dto { public string Name { get; set; } = ""; }
                             """;

            var r17 = Assert.Single(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR17");
            Assert.Equal(DiagnosticSeverity.Error, r17.Severity);
            Assert.Equal("[MapProperty] destination member 'Nmae' on 'Dto' does not exist or is not writable (names match " +
                         "exactly, including case)",
                r17.GetMessage(CultureInfo.InvariantCulture));
            // At the attribute the caller wrote (line 7), not at the [MapTo] that declared the pair (line 3).
            Assert.Equal(6, r17.Location.GetLineSpan().StartLinePosition.Line);
        }

        // The directive can sit where there is no source to point at: on a member inherited from a referenced assembly.
        // DWARFR17 is still reported, at the source type that declared the pair. (Codecov read this fallback as half
        // covered on PR #11: every other test writes its directive in the compilation under test.)
        [Fact]
        public void A_MapProperty_inherited_from_a_referenced_assembly_reports_DWARFR17_at_the_source_type()
        {
            var library = GeneratorTestHarness.BuildCompilation("DwarfMapperR17Library" + Guid.NewGuid().ToString("N"),
                """
                using DwarfMapper;
                namespace Lib;
                public class Base
                {
                    [MapProperty("Nmae")] public string Alias { get; set; } = "";
                }
                """);
            Assert.Empty(library.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var compilation = GeneratorTestHarness.BuildCompilation("DwarfMapperR17Consumer" + Guid.NewGuid().ToString("N"),
                """
                using DwarfMapper;
                namespace Demo;
                [MapTo(typeof(Dto))]
                public class Src : Lib.Base
                {
                    public string Name { get; set; } = "";
                }
                public class Dto { public string Name { get; set; } = ""; }
                """);
            using (var image = new MemoryStream())
            {
                Assert.True(library.Emit(image).Success);
                compilation = compilation.AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
            }

            Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver.Create(new MapToGenerator())
                                 .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

            var r17 = Assert.Single(diagnostics, d => d.Id == "DWARFR17");
            Assert.Equal("[MapProperty] destination member 'Nmae' on 'Dto' does not exist or is not writable (names match " +
                         "exactly, including case)",
                r17.GetMessage(CultureInfo.InvariantCulture));
            // At the source type (line 4): the attribute itself is in metadata and has no position.
            Assert.Equal(3, r17.Location.GetLineSpan().StartLinePosition.Line);
        }

        // A member's OWN name finding nothing on the target is an unused source member, not a directive gone wrong.
        [Fact]
        public void A_source_member_without_a_directive_that_matches_nothing_is_not_DWARFR17()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))]
                             public class Src { public string Name { get; set; } = ""; public int Unused { get; set; } }
                             public class Dto { public string Name { get; set; } = ""; }
                             """;

            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR17");
        }

        // ── DWARFR16 — a [MapProperty] named argument the registry does not read ─────────────────────────────
        // The registry's member form reads the destination name (and, since round 32, AllowNull) and nothing else, so
        // Use, When, NullSubstitute, StringFormat and KeepDefault were accepted and DISCARDED - `Use = "Nope"` named a
        // converter that does not exist and nothing said so, and a real converter was silently not applied. The
        // DWARFR11/DWARFR12 family's rule: a written directive the emitted code does not follow is never silent.
        [Theory]
        [InlineData("Use = \"Nope\"", "Use")]
        [InlineData("When = \"Never\"", "When")]
        [InlineData("NullSubstitute = \"x\"", "NullSubstitute")]
        [InlineData("StringFormat = \"D2\"", "StringFormat")]
        [InlineData("KeepDefault = true", "KeepDefault")]
        public void A_MapProperty_named_argument_the_registry_does_not_read_reports_DWARFR16(string argument, string named)
        {
            var s = "using DwarfMapper;\nnamespace Demo;\n" +
                    "[MapTo(typeof(Dto))] public class Src { [MapProperty(\"Name\", " + argument + ")] public string Name { get; set; } = \"\"; }\n" +
                    "public class Dto { public string Name { get; set; } = \"\"; }\n";

            var r16 = Assert.Single(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR16");
            Assert.Equal(DiagnosticSeverity.Warning, r16.Severity);
            Assert.Equal(
                $"[MapProperty(\"Name\", …)] on 'Name' sets {named}, which the [MapTo] registry does not read: the member is " +
                "mapped as if it were not written. Map the pair with the [DwarfMapper] class model, where [MapProperty] " +
                "honours it, or remove it.",
                r16.GetMessage(CultureInfo.InvariantCulture));
        }

        // Several on one attribute are ONE report naming them all, in the attribute's declaration order - and the
        // sentence agrees with the count ("they were", "them"), or the reader is told about one argument of three.
        [Theory]
        [InlineData("StringFormat = \"D2\", Use = \"Nope\"", "Use and StringFormat")]
        [InlineData("KeepDefault = true, When = \"Never\", Use = \"Nope\"", "Use, When and KeepDefault")]
        public void Several_unread_named_arguments_are_one_DWARFR16_that_names_them_all(string arguments, string named)
        {
            var s = "using DwarfMapper;\nnamespace Demo;\n" +
                    "[MapTo(typeof(Dto))] public class Src { [MapProperty(\"Name\", " + arguments + ")] public string Name { get; set; } = \"\"; }\n" +
                    "public class Dto { public string Name { get; set; } = \"\"; }\n";

            var r16 = Assert.Single(GeneratorTestHarness.RunMapTo(s), d => d.Id == "DWARFR16");
            Assert.Equal(
                $"[MapProperty(\"Name\", …)] on 'Name' sets {named}, which the [MapTo] registry does not read: the member is " +
                "mapped as if they were not written. Map the pair with the [DwarfMapper] class model, where [MapProperty] " +
                "honours them, or remove them.",
                r16.GetMessage(CultureInfo.InvariantCulture));
        }

        [Fact]
        public void The_named_arguments_the_registry_does_read_report_nothing()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { [MapProperty("Name", AllowNull = true)] public string? Name { get; set; } }
                             public class Dto { public string Name { get; set; } = ""; }
                             """;
            Assert.DoesNotContain(GeneratorTestHarness.RunMapTo(s, NullableContextOptions.Enable), d => d.Id == "DWARFR16");
        }

        // The MESSAGE, not just the id — and this one is the reason the gate two facts below exists. DWARFR11
        // shipped with a literal `{ ... }` in its MessageFormat, which is an unescaped format-specifier brace:
        // string.Format throws FormatException, Roslyn catches it and hands back the UNFORMATTED string, and the
        // caller reads "on {0}" three times instead of their own type's name. Every one of DWARFR11's other
        // tests asserted d.Id alone and all four passed. A diagnostic's entire value is its text.
        [Fact]
        public void The_DWARFR11_message_renders_the_target_type_name()
        {
            const string s = """
                             using DwarfMapper;
                             namespace Demo;
                             [MapTo(typeof(Dto))] public class Src { public int Id { get; set; } }
                             public class Dto
                             {
                                 public Dto() { }
                                 [DwarfMapperConstructor] public Dto(int id) { Id = id; }
                                 public int Id { get; set; }
                             }
                             """;
            var d = Assert.Single(GeneratorTestHarness.RunMapTo(s), x => x.Id == "DWARFR11");
            var message = d.GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("Demo.Dto", message, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", message, StringComparison.Ordinal);
            // The escaped braces must still render as the object-initializer syntax the sentence is about.
            Assert.Contains("new Demo.Dto { ... }", message, StringComparison.Ordinal);
        }

        // ── the wording gate the DWARFR family did not have ─────────────────────────
        // B22's thesis, made executable for the one failure mode that needs no per-id prose: every DWARF0xx id
        // is pinned by an EXPECT-MESSAGE assertion somewhere, and the DWARFR family is excluded from all four of
        // those gates by written convention — so DWARFR11, the first new registry id of the round, shipped a
        // MessageFormat that cannot be formatted at all and nothing noticed. This does not pin any id's WORDING
        // (that is B22's larger, per-id job). It pins that every message in the family is a message: that
        // string.Format can render it, and that rendering consumes its placeholders. A literal brace in message
        // text is the only way to fail it, and it is exactly the mistake that was made.
        [Fact]
        public void Every_registry_message_format_actually_formats()
        {
            var descriptors = typeof(RegistryDiagnostics)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
                .Select(f => (f.Name, Descriptor: (DiagnosticDescriptor)f.GetValue(null)!))
                .ToList();

            Assert.True(descriptors.Count >= 6,
                $"Only {descriptors.Count} DWARFR descriptors reflected — the gate would be vacuous.");

            // Four arguments, so a format using any index 0..3 renders; string.Format ignores the surplus. An
            // unescaped literal brace throws FormatException here, which is precisely what Roslyn swallows.
            object[] args = ["ARG-ZERO", "ARG-ONE", "ARG-TWO", "ARG-THREE"];
            var broken = new List<string>();
            foreach (var (name, descriptor) in descriptors)
            {
                var format = descriptor.MessageFormat.ToString(CultureInfo.InvariantCulture);
                string rendered;
                try
                {
                    rendered = string.Format(CultureInfo.InvariantCulture, format, args);
                }
                catch (FormatException ex)
                {
                    broken.Add($"{descriptor.Id} ({name}): MessageFormat does not format — {ex.Message}. A " + "literal '{' or '}' in message text must be doubled ('{{' / '}}'); Roslyn " + "catches this and shows the caller the raw format string.");
                    continue;
                }

                if (!rendered.Contains("ARG-ZERO", StringComparison.Ordinal))
                {
                    broken.Add($"{descriptor.Id} ({name}): renders no argument at all, so nothing in the message " + "identifies WHICH declaration it is about.");
                }
            }

            Assert.True(broken.Count == 0,
                "Registry diagnostic message(s) that do not render:\n" + string.Join("\n", broken));
        }

        // ── the standing completeness gate ──────────────────────────────────────────
        // Mirrors AssemblyScanTests Scan3 (every id tested) + Scan7 (every id documented), but over the registry's
        // OWN descriptor class, which those scans deliberately skip. It does NOT assert AnalyzerReleases sync — the
        // DWARFR family is intentionally not release-tracked (RegistryDiagnostics.cs), and forcing it into that
        // scheme is a separate, deferred design decision. This closes the "no gate at all" hole while respecting it.
        [Fact]
        public void Every_registry_diagnostic_is_triggered_and_documented()
        {
            var ids = typeof(RegistryDiagnostics)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
                .Select(f => ((DiagnosticDescriptor)f.GetValue(null)!).Id)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            // Non-vacuity: the family must actually reflect, or the two subset checks below pass over nothing.
            Assert.True(ids.Count >= 6,
                $"Only {ids.Count} DWARFR descriptors reflected from RegistryDiagnostics — the gate would be vacuous. " + "The class moved or its field shape changed.");

            var thisFileText = File.ReadAllText(SourcePath());
            var docsText = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "diagnostics.md"));

            var untested = ids.Where(id => !thisFileText.Contains($"\"{id}\"", StringComparison.Ordinal)).ToList();
            Assert.True(untested.Count == 0,
                "Registry diagnostic id(s) with NO triggering test in this file (assert `d.Id == \"DWARFR##\"`): " + string.Join(", ", untested) + ". Add a fact that drives the diagnostic from a minimal [MapTo] source.");

            var undocumented = ids.Where(id => !docsText.Contains(id, StringComparison.Ordinal)).ToList();
            Assert.True(undocumented.Count == 0,
                "Registry diagnostic id(s) missing from docs/diagnostics.md: " + string.Join(", ", undocumented) + ". Document each DWARFR code in the registry-diagnostics table.");
        }

        private static string SourcePath([CallerFilePath] string path = "")
        {
            return path;
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(SourcePath())!);
            while (dir is not null && dir.GetFiles("DwarfMapper.NET.sln").Length == 0)
                dir = dir.Parent;
            Assert.True(dir is not null, "Could not locate the repository root (DwarfMapper.NET.sln).");
            return dir.FullName;
        }
    }
}
