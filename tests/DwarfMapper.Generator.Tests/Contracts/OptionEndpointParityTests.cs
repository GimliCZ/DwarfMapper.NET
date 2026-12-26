// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests.Contracts
{
    /// <summary>
    ///     What an option DOES at one endpoint, observed rather than declared.
    /// </summary>
    public enum OptionEffect
    {
        /// <summary>The option changed the emitted output.</summary>
        Honoured,

        /// <summary>The option produced a diagnostic — a refusal the caller can see.</summary>
        Refused,

        /// <summary>Neither. The option was accepted and had no effect anyone can observe.</summary>
        Silent,

        /// <summary>
        ///     The option changed nothing, but the build fails at this endpoint anyway. Distinguished from
        ///     <see cref="Silent" /> deliberately: silence is only dangerous when the code COMPILES. An option
        ///     that goes unhonoured while the compilation errors cannot ship wrong data — the developer is
        ///     stopped and told something, even if not the thing they configured. That is a missing feature,
        ///     which is a different and much smaller problem than a trust boundary evaporating.
        /// </summary>
        UnhonouredButLoud
    }

    /// <summary>
    ///     Endpoint parity for the class-level <c>[DwarfMapper]</c> options, as a PROPERTY rather than a table.
    ///     <para>
    ///         <see cref="OptionContractTests" /> hand-declares sixteen cells for one endpoint. Extending that by
    ///         hand to every endpoint means 112 declarations, and the declarations are the part most likely to be
    ///         written to match whatever the generator currently does — which is precisely how a silent divergence
    ///         gets ratified as intended behaviour.
    ///     </para>
    ///     <para>
    ///         So this asserts a relationship instead: <c>CreateMap</c> is the reference endpoint, and an option
    ///         that visibly does SOMETHING there (honoured or refused) must not go <see cref="OptionEffect.Silent" />
    ///         at another endpoint. Silence is the failure mode that matters — the option was accepted, no
    ///         diagnostic was raised, and the caller's configuration evaporated. This is the exact shape of all
    ///         seven divergences found so far, and unlike a table it needs no update when an option is added.
    ///     </para>
    /// </summary>
    public class OptionEndpointParityTests
    {
        /// <summary>
        ///     Endpoints that take a <c>[DwarfMapper]</c>-annotated mapper class, so a class-level option can
        ///     reach them at all. The registry front door and the co-located host are excluded structurally, not
        ///     by preference: neither has a mapper class to annotate, so there is no cell to compare.
        /// </summary>
        public static readonly Endpoint[] ComparableEndpoints =
            [Endpoint.UpdateInto, Endpoint.Projection, Endpoint.SpanMap, Endpoint.AsyncStream];

        /// <summary>
        ///     One row per option VALUE per endpoint. The value label is part of the key, not decoration: an
        ///     option whose domain holds several non-default values contributes several rows, xUnit collapses
        ///     rows whose arguments compare equal, and two rows keyed on the option name alone would silently
        ///     become one — reintroducing, at the theory level, the very under-probing the full-domain
        ///     enumeration in <see cref="OptionCatalog.ValueDomain" /> exists to prevent.
        /// </summary>
        public static TheoryData<string, string, Endpoint> Cells()
        {
            var data = new TheoryData<string, string, Endpoint>();
            foreach (var cell in OptionCatalog.Options)
            foreach (var endpoint in ComparableEndpoints)
                data.Add(cell.Name, cell.ValueLabel, endpoint);
            return data;
        }

        [Theory]
        [MemberData(nameof(Cells))]
        public void An_option_that_acts_at_CreateMap_does_not_go_silent_at_another_endpoint(
            string option,
            string value,
            Endpoint endpoint)
        {
            var cell = OptionCatalog.Options.Single(c => string.Equals(c.Name, option, StringComparison.Ordinal) && string.Equals(c.ValueLabel, value, StringComparison.Ordinal));

            var reference = OptionProbe.Classify(Endpoint.CreateMap, cell.NonDefault, cell.Types);

            // An option the REFERENCE endpoint ignores says nothing about the others — there is no parity to
            // break. Those cells are carried in the theory anyway so the count stays honest.
            if (reference.Effect == OptionEffect.Silent)
            {
                return;
            }

            var actual = OptionProbe.Classify(endpoint, cell.NonDefault, cell.Types);
            if (actual.Effect != OptionEffect.Silent)
            {
                return;
            }

            if (DeclaredDivergences.StructurallyInapplicable.TryGetValue((option, endpoint), out var why))
            {
                Assert.False(string.IsNullOrWhiteSpace(why));
                return;
            }

            // Known and recorded, but not yet fixed. Failing here would mean either hiding the gap or blocking
            // every future change on fixing it; DeclaredDivergences names it instead, and the ratchet there stops
            // it spreading and forces removal once it is fixed. Endpoint-aware (B3): a finding measured at the
            // element-wise endpoints must not excuse the same option's silence at projection.
            if (DeclaredDivergences.CoversOption(option, endpoint))
            {
                return;
            }

            Assert.Fail(
                $"[DwarfMapper({cell.NonDefault})] is {reference.Effect} at CreateMap " +
                $"({reference.Detail}) but SILENT at {endpoint}: no diagnostic, and output byte-identical to " +
                "the same source without the option.\n\n" +
                "The caller configured something and the generator accepted it, changed nothing, and said " +
                "nothing. Either honour it at this endpoint, refuse it with a diagnostic, or add an Exempt " +
                "entry saying why it structurally cannot apply here.");
        }

        [Fact]
        public void The_parity_property_is_not_vacuous()
        {
            // If Classify() were broken so that everything read Silent at CreateMap, every cell would return at
            // the first guard and the whole theory would pass without comparing anything.
            var acting = OptionCatalog.Options
                .Count(c => OptionProbe.Classify(Endpoint.CreateMap, c.NonDefault, c.Types).Effect != OptionEffect.Silent);

            Assert.True(acting >= 6,
                $"Expected several options to visibly act at CreateMap, but only {acting} did. Either the " + "fixtures stopped triggering their options or Classify() is not observing correctly — in " + "both cases the parity theory is passing without testing anything.");
        }

        [Fact]
        public void Every_exemption_names_a_real_option_and_endpoint()
        {
            // A stale exemption silently re-permits the divergence it was written to excuse.
            //
            // The endpoint is held to EndpointSources.All rather than to ComparableEndpoints, and the difference
            // is a fact about the store's consumers. This file compares CLASS-level options, so its own domain is
            // the four endpoints that take a [DwarfMapper]-annotated class; the SURFACE matrix consults the same
            // store through SurfaceParityTests.StructurallyInapplicableOption at all SEVEN, and the cell it needs
            // to excuse at the registry front door is an ASSEMBLY attribute, which needs no mapper class to reach
            // that endpoint. Asserting this file's domain over a shared store forbade a legitimate exemption the
            // other consumer required (RegisterCollectionShapes @ Registry, task A12).
            //
            // Nothing is lost by widening it: this assertion never detected staleness. A structural exemption is
            // not self-retiring — that is stated at StructurallyInapplicable itself — and its containment is
            // SurfaceParityTests.The_cells_excused_as_structural_are_counted, a shrink-only count of the cells
            // each row actually excuses.
            var known = OptionCatalog.Options.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var ((opt, ep), why) in DeclaredDivergences.StructurallyInapplicable)
            {
                Assert.True(known.Contains(opt), $"Exemption names unknown option '{opt}'.");
                Assert.Contains(ep, EndpointSources.All);
                Assert.False(string.IsNullOrWhiteSpace(why), $"Exemption for {opt}/{ep} states no reason.");
            }
        }

        /// <summary>
        ///     No cell may be excused twice (B12). <c>DeclaredDivergences.Reasons</c> says "it should apply here
        ///     and does not"; <c>StructurallyInapplicable</c> says "there is nothing here it could apply to".
        ///     They are opposite claims, and a cell making both is counted against two separate ratchets — so
        ///     deleting either row leaves it still excused, and closing the divergence for real lowers two
        ///     ceilings by one apiece for one fix.
        ///     <para>
        ///         Disjoint today and not by luck: the option matrix renders a structural cell as
        ///         <c>n/a (no such surface)</c> BEFORE it probes, so such a cell can never read
        ///         <c>**SILENT**</c>, which is the only reading a <c>Reasons</c> entry is written to excuse. The
        ///         overlap therefore arrives as a quiet contradiction rather than as a failure — an entry
        ///         excusing a silence that structurally cannot occur — which is exactly the shape that survives
        ///         review. Stated as an assertion so it cannot be created by accident, and so creating it on
        ///         purpose is a deliberate edit here with the reasoning attached.
        ///     </para>
        /// </summary>
        [Fact]
        public void No_option_cell_is_both_a_declared_divergence_and_structurally_inapplicable()
        {
            var structural = DeclaredDivergences.StructurallyInapplicable.Keys.ToHashSet();

            var both = DeclaredDivergences.DeclaredOptionCells
                .Where(structural.Contains)
                .Select(cell => $"{cell.Option} @ {cell.Endpoint}")
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            Assert.True(both.Count == 0,
                "Option cell(s) claimed by BOTH DeclaredDivergences.Reasons and StructurallyInapplicable:\n  " +
                string.Join("\n  ", both) +
                "\n\nThe two stores make opposite claims — 'the option should apply here and is discarded' " +
                "versus 'this endpoint has no surface the option could configure' — and a cell in both is " +
                "counted against two ratchets, so neither row is load-bearing and one fix would lower two " +
                "ceilings. Decide which claim is true and delete the other.");
        }

        [Theory]
        [InlineData(Endpoint.SpanMap)]
        [InlineData(Endpoint.AsyncStream)]
        public void An_explicit_only_mapper_asks_for_the_members_of_the_elements(Endpoint endpoint)
        {
            // The trust boundary the parity property found missing. [DwarfMapper(AutoMatchMembers = false)]
            // guarded .Map and silently did not guard .MapSpan on the SAME mapper, because span and async-stream
            // map the element pair through an auto-synthesized mapper that explicit-only did not reach. They were
            // refused for it (DWARF077, retired), and now the option holds for that pair as for any other.
            var src = EndpointSources.Build(endpoint, options: "AutoMatchMembers = false");
            var (diagnostics, _) = GeneratorTestHarness.Run(src);

            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF072", StringComparison.Ordinal));
        }

        [Fact]
        public void The_members_of_the_elements_are_not_asked_for_when_the_mapper_is_not_explicit_only()
        {
            // The negative control. A refusal that fires unconditionally would break every span mapper and would
            // still satisfy the test above.
            foreach (var endpoint in new[]
                     {
                         Endpoint.SpanMap, Endpoint.AsyncStream
                     })
            {
                var (diagnostics, _) = GeneratorTestHarness.Run(EndpointSources.Build(endpoint));
                Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "DWARF072", StringComparison.Ordinal));
            }
        }
    }
}
