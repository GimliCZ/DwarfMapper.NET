// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests.Contracts
{
    /// <summary>
    ///     The class-level <c>[DwarfMapper(...)]</c> OPTIONS crossed with the projection endpoint.
    ///     <para>
    ///         The attribute matrix covers attributes and the <c>[MapProperty]</c> modifiers. It never covered the
    ///         sixteen class-level options — and that is where every silent projection divergence this project has
    ///         shipped actually lived: <c>SkipNullSourceMembers</c>, <c>AllowNonPublic</c>, <c>NameConvention</c>,
    ///         and the nullable-to-non-nullable decision were each honoured by the runtime resolver and quietly
    ///         ignored by the projection one. The option was tested, the endpoint was tested, the CELL was not.
    ///     </para>
    ///     <para>
    ///         The load-bearing rule is that <see cref="CellStatus.Honoured" /> must produce OBSERVABLY DIFFERENT
    ///         output from the same source compiled without the option. A silent drop cannot satisfy that, which
    ///         is the whole reason this file exists — asserting "compiles clean" would have passed against all
    ///         four defects.
    ///     </para>
    /// </summary>
    /// <summary>
    ///     One option's declared contract at the projection endpoint. <c>Types</c> substitutes the
    ///     DTO pair when an option only becomes observable against a shape that triggers it — an enum for
    ///     <c>EnumStrategy</c>, a nested class for <c>AutoNest</c>. Declaring an option without a triggering
    ///     shape would make "no difference" indistinguishable from "silently dropped".
    /// </summary>
    public sealed record OptionCell(
        string Option,
        CellStatus Status,
        string? DiagnosticId,
        string Reason);

    public class OptionContractTests
    {
        /// <summary>
        ///     The exact size of the <see cref="CellStatus.NotApplicable" /> class in
        ///     <see cref="ProjectionCells" />. Measured 2026-08-23 at 5 of 18 rows — 8 when B3 was picked up,
        ///     7 after the FIRST run of the live re-measurement below retired EnumStrategy's stale excuse, 6
        ///     since I19 retired NullCollections' and I20 retired ImplicitConversions': the first was not merely
        ///     stale but wrong when written (List/array/IEnumerable rebuilds ARE translatable), and the second was
        ///     wrong in a subtler way worth naming — both halves of its reasoning were TRUE and its conclusion was
        ///     false, because the pair it did not consider was neither widening nor narrowing but cross-category.
        ///     It passed its own live re-measurement for a year of rounds because the FIXTURE behind it could not
        ///     pose the question, which is the one way a live check can still be an allowlist. That one was not
        ///     merely stale but wrong when written
        ///     (List/array/IEnumerable rebuilds ARE translatable), and the endpoint was answering the null
        ///     policy on its own the whole time. Shrink-only: a row leaving
        ///     the class (measured into Honoured or Refused) lowers the pin in the same commit, and a new
        ///     NotApplicable row is a deliberate act with a number attached — the same rule every excuse
        ///     population in the surface matrix already lives under.
        /// </summary>
        private const int NotApplicablePin = 5;

        /// <summary>
        ///     Every class-level option, with what projection is expected to do about it. A cell declared
        ///     <c>Refused</c> that reports nothing, or <c>Honoured</c> that changes nothing, is a silent divergence
        ///     — the test does not care which, because both are the same bug from the caller's side.
        /// </summary>
        public static readonly OptionCell[] ProjectionCells =
        [
            new("SkipNullSourceMembers",
                CellStatus.Refused,
                "DWARF028",
                "merge-shaped semantics: a projection CREATES a row, so 'leave the target alone' has no meaning"),

            new("AllowNonPublic",
                CellStatus.Refused,
                "DWARF028",
                "an expression tree the provider translates cannot read a non-public member"),

            new("RegisterCollectionShapes",
                CellStatus.NotApplicable,
                null,
                "governs what goes into the AMBIENT REGISTRY, not how any endpoint maps. A projection emits an " +
                "expression tree for a query provider, not a runtime Func<object, object> the registry can " +
                "hold, so a projection contributes no registration rows for this option to add or withhold. " +
                "NotApplicable rather than Refused: nothing is rejected, there is simply nothing here to " +
                "configure"),

            new("NullStrategy",
                CellStatus.NotApplicable,
                null,
                "int?->int is refused with DWARF028 structurally, with or without this option, so the option is " +
                "never consulted. Recorded as NotApplicable rather than Refused because an earlier Refused " +
                "declaration passed for the WRONG reason: it asserted DWARF028 was present, and the baseline " +
                "emits it too. The endpoint-parity classifier caught that by only counting diagnostics the " +
                "option itself introduces"),

            new("AutoNest",
                CellStatus.Refused,
                "DWARF005",
                "explicit-nesting mode still refuses an unmapped nested member, as it does everywhere else"),

            new("AutoMatchMembers",
                CellStatus.Refused,
                "DWARF072",
                "the mass-assignment guard is a trust boundary and must not weaken at the projection endpoint"),

            new("NameConvention",
                CellStatus.Honoured,
                null,
                "name resolution happens before translatability, so it applies identically here"),

            new("CaseInsensitive",
                CellStatus.Honoured,
                null,
                "name resolution happens before translatability, so it applies identically here"),

            new("IgnoreObsoleteMembers",
                CellStatus.Honoured,
                null,
                "member filtering is a resolution concern and precedes translatability"),

            new("ReferenceHandling",
                CellStatus.Refused,
                "DWARF028",
                "identity preservation needs a runtime dictionary, which an expression tree cannot carry"),

            new("RequiredMapping",
                CellStatus.Refused,
                "DWARF039",
                "source-side completeness: an unconsumed source member is reported here exactly as it is at the " + "create and update endpoints"),

            new("NullCollections",
                CellStatus.Honoured,
                null,
                "the projection resolver reads the option and computes its effective answer with the SAME " +
                "predicate the runtime endpoint uses: AsNull propagates the null only when the destination " +
                "member can hold it and degrades to AsEmpty when it cannot. This row was declared " +
                "NotApplicable — 'collection rebuilds are untranslatable outright, so the null policy for them " +
                "is unreachable' — and the excuse was FALSE twice over: List/array/IEnumerable rebuilds are " +
                "translatable and always were (only HashSet/dictionary/immutable ones are refused), and the " +
                "endpoint answered the null policy anyway, always with `null`, whatever the mapper had " +
                "configured. That is I19: the same member answering differently through .Map and .Project"),

            new("EnumStrategy",
                CellStatus.Honoured,
                null,
                "the projection resolver consults the strategy directly: ByValue emits a plain enum cast in the " +
                "SELECT (translatable), where the ByName default is refused as DWARF028 whose own remedy text " +
                "says 'use EnumStrategy.ByValue'. This row was declared NotApplicable — 'the member is refused " +
                "before the strategy is consulted' — until the B3 live re-measurement read it Honoured on its " +
                "first run (2026-08-22): the excuse had gone stale against MapperExtractor.Projection's " +
                "explicit ByValue branch, and nothing before that check could notice"),

            // ── Declared NotApplicable ────────────────────────────────────────────────────────────────────────
            // No longer the unverified class (B3). Each row still states why nothing distinguishes honoured
            // from dropped — "I could not think of a fixture" and "there is nothing to observe" must not look
            // alike — but the claim is now EXECUTED every run: the theory re-classifies each NotApplicable cell
            // with OptionProbe and fails if the option has become observable, and the class is exactly counted
            // by The_NotApplicable_excuse_class_is_a_counted_population. The first run of that check retired
            // EnumStrategy from this section (its excuse had gone stale; see its row above).
            new("GenerateExtensions",
                CellStatus.NotApplicable,
                null,
                "projection emits no convenience extension in the first place (verified: no static class appears " + "in the output with or without the option), so there is nothing for it to suppress"),

            // Was declared NotApplicable until 2026-08-23 (I20), on an excuse BOTH OF WHOSE HALVES WERE TRUE and
            // whose conclusion was false: a widening pair really does leave both endpoints indifferent, and a
            // narrowing pair really is refused with DWARF028 before any conversion policy is read. The pair it
            // did not consider is CROSS-CATEGORY (long->double) — a C# IMPLICIT conversion the product classifies
            // as lossy — which takes the direct-assign path at BOTH endpoints, so projection observes the option
            // there and used to say nothing at all about it. The B3 live re-measurement could not catch that,
            // because the fixture behind this row carried no cross-category pair; it caught it on the first run
            // AFTER the fixture was widened, and the message it printed is quoted in the commit. Refused rather
            // than Honoured because the option's whole content is that the build STOPS: DWARF038 escalates to an
            // Error here exactly as it does at CreateMap, so the endpoints agree on whether the build breaks.
            new("ImplicitConversions",
                CellStatus.Refused,
                "DWARF038",
                "measured, not assumed, at a fixture that can pose the question: a cross-category numeric pair " +
                "(long->double) is implicit in C# and lossy in this product, so it reaches the direct-assign " +
                "path at both endpoints. ImplicitConversions = false escalates DWARF038 to an Error at " +
                "projection just as it does at CreateMap, and the mapper is refused — the same answer at both " +
                "endpoints, which is the whole promise of a strictness setting"),

            new("EnumStringSource",
                CellStatus.Refused,
                "DWARF028",
                "measured, not assumed: enum<->string mapping is a generated switch, which projection refuses " + "outright with DWARF028 before any string-source policy is consulted. The member is rejected, " + "so the option cannot be silently dropped here — the failure mode this matrix exists for"),

            new("OnCycle",
                CellStatus.NotApplicable,
                null,
                "cycles require reference tracking, which is refused at this endpoint for the same reason"),

            new("MaxDepth",
                CellStatus.NotApplicable,
                null,
                "projection depth is bounded by what the provider can translate, not by this budget")
        ];

        /// <summary>
        ///     Driven by the SCANNED catalogue, not by the declaration list: an option added to the attribute
        ///     becomes a failing cell here immediately, instead of waiting for someone to notice the list.
        ///     <para>
        ///         Keyed on option AND value. The declared contract below is per option — projection either
        ///         translates that concept or it does not — but the contract is CHECKED once per value, so a
        ///         three-member enum whose third member projects differently from its second cannot hide behind
        ///         a row written for the first. Keying on the name alone would also make the
        ///         <c>Single</c> below throw the day any option domain grows past one value.
        ///     </para>
        /// </summary>
        public static TheoryData<string, string> OptionValues()
        {
            var data = new TheoryData<string, string>();
            foreach (var c in OptionCatalog.Options) data.Add(c.Name, c.ValueLabel);
            return data;
        }

        [Theory]
        [MemberData(nameof(OptionValues))]
        public void Projection_honours_or_refuses_each_option_as_declared(string option, string value)
        {
            var scanned = OptionCatalog.Options.Single(c => string.Equals(c.Name, option, StringComparison.Ordinal) && string.Equals(c.ValueLabel, value, StringComparison.Ordinal));
            var cell = ProjectionCells.SingleOrDefault(c => string.Equals(c.Option, option, StringComparison.Ordinal));

            Assert.True(cell is not null,
                $"[DwarfMapper] option '{option}' exists on the attribute but has no declared projection " + "contract. Add a ProjectionCells row saying whether projection honours it, refuses it, or " + "cannot observe it.");

            // Probe value comes from the catalogue so the doc and the contract test cannot disagree about what
            // was actually set.
            var withOption = EndpointSources.Build(
                Endpoint.Projection,
                options: scanned.NonDefault,
                types: scanned.Types);
            var withoutOption = EndpointSources.Build(Endpoint.Projection, types: scanned.Types);

            var (diagnostics, generated) = GeneratorTestHarness.Run(withOption);
            var (_, baseline) = GeneratorTestHarness.Run(withoutOption);

            switch (cell.Status)
            {
                case CellStatus.Refused:
                    Assert.True(
                        diagnostics.Any(d => string.Equals(d.Id, cell.DiagnosticId, StringComparison.Ordinal)),
                        $"[DwarfMapper({scanned.NonDefault})] on a Project method must report {cell.DiagnosticId} " + $"({cell.Reason}), but reported: {Describe(diagnostics)}. A projection that accepts the " + "option and quietly ignores it produces silently wrong data — this is the exact shape of " + "the four divergences this matrix was built for.");
                    break;

                case CellStatus.Honoured:
                    Assert.True(
                        !diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error),
                        $"[DwarfMapper({scanned.NonDefault})] is declared Honoured at projection but errored: " + Describe(diagnostics));

                    // The assertion that a silent drop cannot survive. "Compiles clean" would pass against every
                    // defect this file exists to catch, because a dropped option compiles perfectly well.
                    Assert.True(
                        !string.Equals(generated, baseline, StringComparison.Ordinal),
                        $"[DwarfMapper({scanned.NonDefault})] is declared Honoured at projection, but the generated " + "output is byte-identical to the same source without it. Either the option is silently " + $"dropped ({cell.Reason} says it should not be), or the fixture does not trigger it — " + "and those must not be indistinguishable.");
                    break;

                case CellStatus.NotApplicable:
                    Assert.False(string.IsNullOrWhiteSpace(cell.Reason),
                        $"{cell.Option} is declared NotApplicable without saying why it cannot be observed.");

                    // The excuse is re-measured, not taken on the reason's word (B3). NotApplicable claims the
                    // option is UNOBSERVABLE at projection, and until this check that claim was never executed:
                    // a non-blank reason passed forever, so a cell whose option later started acting — or being
                    // refused — kept its excuse with nothing anywhere going red. The surface matrix's
                    // DeclaredDivergences re-runs Classify over every excused cell for exactly this reason;
                    // this is the option matrix's same obligation. Silent and UnhonouredButLoud both satisfy
                    // "unobservable" — in each the option itself introduced no diagnostic and no output change;
                    // they differ only in whether the fixture's BASELINE already fails to build.
                    var live = OptionProbe.Classify(Endpoint.Projection, scanned.NonDefault, scanned.Types);
                    Assert.True(live.Effect is OptionEffect.Silent or OptionEffect.UnhonouredButLoud,
                        $"[DwarfMapper({scanned.NonDefault})] is declared NotApplicable at projection — " +
                        $"unobservable, because {cell.Reason} — but re-measurement reads {live.Effect} " +
                        $"({live.Detail}). The excuse is STALE: the option now observably " +
                        (live.Effect == OptionEffect.Honoured ? "changes the output" : "draws a refusal") +
                        " at this endpoint. Re-declare the row as " +
                        (live.Effect == OptionEffect.Honoured ? "Honoured" : "Refused with the id measured") +
                        ", and lower the NotApplicable pin in the same commit — a stale excuse left standing " +
                        "is an allowlist wearing a measurement's clothes.");
                    break;

                default:
                    throw new InvalidOperationException($"Unhandled status {cell.Status}");
            }
        }

        /// <summary>
        ///     B3's counting half. The theory above makes each NotApplicable row LIVE (re-measured every run);
        ///     this makes the class COUNTED, so trading a fixed excuse for a fresh one cannot happen at constant
        ///     visibility. Exact in both directions for the small-population reason
        ///     <c>SurfaceParityTests.AssertExactPin</c> states: under a tolerance band, closing one row buys
        ///     silent room for a brand-new one of the same shape.
        /// </summary>
        [Fact]
        public void The_NotApplicable_excuse_class_is_a_counted_population()
        {
            var excused = ProjectionCells
                .Where(c => c.Status == CellStatus.NotApplicable)
                .Select(c => "  " + c.Option)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();

            Assert.True(excused.Count <= NotApplicablePin,
                $"{excused.Count} ProjectionCells rows are excused as NotApplicable, above the pinned " +
                $"{NotApplicablePin}:\n" +
                string.Join("\n", excused) +
                "\n\nThis population may only shrink. A new excuse is a maintainer decision with a number " +
                "attached: raise the pin in the same commit that states why projection cannot observe the " +
                "option, and expect the live re-measurement in the theory to hold you to it.");

            Assert.True(excused.Count >= NotApplicablePin,
                $"Only {excused.Count} ProjectionCells rows are excused as NotApplicable, under the pinned " + $"{NotApplicablePin}. A row was measured into Honoured or Refused — good — but the pin must " + "move in the same commit, or the room it freed silently funds a replacement excuse.");
        }

        [Fact]
        public void Every_class_level_option_has_a_declared_projection_contract()
        {
            // The growth ratchet. Option 17 must not reach a release having been considered only at the runtime
            // endpoint — that omission is precisely how the four divergences shipped.
            var declared = ProjectionCells.Select(c => c.Option).ToHashSet(StringComparer.Ordinal);

            var actual = typeof(DwarfMapperAttribute)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite)
                .Select(p => p.Name)
                .ToList();

            var missing = actual.Where(n => !declared.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();

            Assert.True(missing.Count == 0,
                "Class-level [DwarfMapper] option(s) with no declared projection contract:\n" + string.Join("\n", missing) + "\n\nAdd a row to ProjectionCells saying whether projection honours it, refuses it (with the " + "diagnostic id), or genuinely cannot observe it (with the reason).");

            var stale = declared.Where(n => !actual.Contains(n, StringComparer.Ordinal)).ToList();
            Assert.True(stale.Count == 0,
                "ProjectionCells declares option(s) that no longer exist: " + string.Join(", ", stale));
        }

        [Fact]
        public void The_option_slot_actually_reaches_the_generated_source()
        {
            // Guards the harness rather than the generator: if Build() dropped the options argument, every Refused
            // cell would fail loudly but every Honoured and NotApplicable cell would pass for the wrong reason.
            var built = EndpointSources.Build(Endpoint.Projection, options: "CaseInsensitive = true");
            Assert.Contains("[DwarfMapper(CaseInsensitive = true)]", built, StringComparison.Ordinal);
            Assert.DoesNotContain("[DwarfMapper]\n[DwarfMapper", built, StringComparison.Ordinal);
        }

        [Fact]
        public void Every_non_default_member_of_every_option_enum_is_probed_by_the_matrix()
        {
            // The catalogue used to build an enum's probe with FirstOrDefault(v => !v.Equals(def)): complete for a
            // two-member enum, and silently dropping members two and three on anything larger. A partially-probed
            // enum reads in the matrix exactly like a fully-covered one, so the omission would be invisible at the
            // moment it was introduced — the first non-default member would be probed at every endpoint and the
            // rest would ship with no cell at all.
            //
            // The DEFAULT member is deliberately not demanded. A probe that assigns the value the option already
            // has is byte-identical to the baseline everywhere, so it can only read Silent whatever the generator
            // does; [DwarfMapper]'s own zero-argument case carries an Unmeasured declaration for that same reason.
            var missing = new List<string>();

            foreach (var p in typeof(DwarfMapperAttribute)
                         .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                         .Where(p => p.CanWrite && p.CanRead && p.GetIndexParameters().Length == 0))
            {
                var t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                if (!t.IsEnum)
                {
                    continue;
                }

                var def = p.GetValue(new DwarfMapperAttribute());
                var probed = OptionCatalog.Options
                    .Where(o => string.Equals(o.Name, p.Name, StringComparison.Ordinal))
                    .Select(o => o.ValueLabel)
                    .ToList();

                foreach (var member in Enum.GetNames(t))
                {
                    if (string.Equals(member, def?.ToString(), StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!probed.Contains($"{t.Name}.{member}", StringComparer.Ordinal))
                    {
                        missing.Add($"{p.Name}.{member}");
                    }
                }
            }

            Assert.True(missing.Count == 0,
                "Enum option member(s) never probed by any matrix cell: " + string.Join(", ", missing) + ". Every member is a distinct behaviour; probing one alternative and calling the option covered " + "is how a member ships with no test at all.");
        }

        [Fact]
        public void The_derived_value_domain_of_a_three_member_enum_holds_both_non_default_members()
        {
            // Non-vacuity proof for the test above, and the only place the full-domain rule is actually exercised.
            // Every option enum shipped today has exactly two members, so FirstOrDefault happened to be COMPLETE
            // and the completeness test passes against the defect it was written to catch. That makes the
            // completeness test a guard against a future edit, not a demonstration of one — which is worth having
            // and worth being honest about. This asserts the derivation itself on a domain large enough to tell
            // "picks one alternative" apart from "enumerates the domain", so the rule is proven on data the
            // library does not yet contain.
            // The default is read off a fresh instance, exactly as OptionCatalog.Build() reads the attribute's.
            var property = typeof(ThreeWayHolder).GetProperty(nameof(ThreeWayHolder.Mode));
            Assert.NotNull(property);
            var domain = OptionCatalog.ValueDomain(property, property.GetValue(new ThreeWayHolder()));

            Assert.Equal<string>(
                [$"{nameof(ThreeWay)}.{nameof(ThreeWay.Second)}", $"{nameof(ThreeWay)}.{nameof(ThreeWay.Third)}"],
                domain);
        }

        [Fact]
        public void No_option_is_probed_at_its_own_default()
        {
            // A probe that sets an option to the value it already has is byte-identical to the baseline at every
            // endpoint, so every cell it reaches reads Silent whatever the generator does — the mistake the
            // hand-written list made for RequiredMapping. ValueDomain leaves the default out by construction, but a
            // [DwarfSurfaceProbe(Value = ...)] override REPLACES the domain, and ValidateProbeClaims checks the size
            // of the domain it replaces, never the value. This holds each row to the default the catalogue recorded.
            var atDefault = OptionCatalog.Options
                .Where(o => string.Equals(o.ValueLabel, Spell(OptionProperty(o.Name), o.Default), StringComparison.Ordinal))
                .Select(o => o.NonDefault)
                .ToList();

            Assert.True(atDefault.Count == 0,
                "Option probe(s) set to the value the option already has, so every cell they reach reads Silent by " +
                "construction: " + string.Join(", ", atDefault) + ".");

            // Non-vacuity: Spell writes each kind of value the catalogue holds exactly as ValueDomain writes a probe of
            // it. Two notations that never meet would let the comparison above pass over anything.
            var flag = OptionProperty(nameof(DwarfMapperAttribute.CaseInsensitive));
            var depth = OptionProperty(nameof(DwarfMapperAttribute.MaxDepth));
            var mode = typeof(ThreeWayHolder).GetProperty(nameof(ThreeWayHolder.Mode));
            Assert.NotNull(mode);
            Assert.Contains(Spell(flag, true), OptionCatalog.ValueDomain(flag, false));
            Assert.Contains(Spell(depth, 8), OptionCatalog.ValueDomain(depth, 7));
            Assert.Contains(Spell(mode, ThreeWay.Third), OptionCatalog.ValueDomain(mode, ThreeWay.First));
        }

        private static PropertyInfo OptionProperty(string name)
        {
            var property = typeof(DwarfMapperAttribute).GetProperty(name);
            Assert.NotNull(property);
            return property;
        }

        /// <summary>
        ///     A value of <paramref name="property" /> written as <see cref="OptionCatalog.ValueDomain" /> writes a probe:
        ///     the bool literal, the invariant integer, or <c>Type.Member</c>.
        /// </summary>
        private static string Spell(PropertyInfo property, object? value)
        {
            var t = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            return value switch
            {
                bool b => b ? "true" : "false",
                int i => i.ToString(CultureInfo.InvariantCulture),
                _ when t.IsEnum => $"{t.Name}.{value}",
                _ => throw new InvalidOperationException(
                    $"No spelling for a value of {property.Name} ({t.Name}): ValueDomain has no probe strategy for " +
                    "it either. Add both.")
            };
        }

        private static string Describe(IEnumerable<Diagnostic> diagnostics)
        {
            var list = diagnostics
                .Select(d => $"{d.Id}: {d.GetMessage(CultureInfo.InvariantCulture)}")
                .ToList();
            return list.Count == 0 ? "(nothing)" : string.Join(" | ", list);
        }

        /// <summary>A three-member enum, which no shipped option has — see the test below for why that matters.</summary>
        private enum ThreeWay
        {
            First,
            Second,
            Third
        }

        private sealed class ThreeWayHolder
        {
            public ThreeWay Mode { get; set; } = ThreeWay.First;
        }
    }
}
