// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests.Round31
{
    /// <summary>
    ///     <c>Dwarf.Map</c> and <c>IDwarfMapper.Map&lt;TSource, TDestination&gt;</c> refuse a null source - and, for
    ///     update-into, a null destination - with <c>ArgumentNullException</c> on every path, and say so with
    ///     <c>[DisallowNull]</c>. Their bodies used to forward the unconstrained value with <c>source!</c>; the attribute
    ///     is what makes that unnecessary, and what tells an annotated caller at compile time. A generic forwarder - the
    ///     shape of the registry-path helpers in DwarfStaticMapTests and the AotSample - is the caller that sees it: its
    ///     own unconstrained parameter may be null, so the compiler asks it to state the same contract (CS8607).
    /// </summary>
    public sealed class DwarfNullContractTests
    {
        private static string[] NullableWarnings(string members)
        {
            var source = "#nullable enable\nusing DwarfMapper;\nnamespace Probe;\npublic static class P\n{\n" + members + "\n}\n";
            var diagnostics = GeneratorTestHarness.BuildCompilation("DwarfNullContractProbe", source, NullableContextOptions.Enable)
                                                  .GetDiagnostics();

            // The probe must compile: a reference gone missing would also silence every nullable warning.
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            return diagnostics.Where(d => d.Id.StartsWith("CS86", StringComparison.Ordinal)).Select(d => d.Id).ToArray();
        }

        [Fact]
        public void A_generic_forwarder_to_Dwarf_Map_is_asked_for_the_non_null_contract()
        {
            var warnings = NullableWarnings(
                "public static TOut Create<TIn, TOut>(TIn source) => Dwarf.Map<TIn, TOut>(source);\n" +
                "public static void Update<TIn, TOut>(TIn source, TOut destination) => Dwarf.Map(source, destination);");

            // One for Create's source, two for Update's source and destination.
            Assert.Equal(3, warnings.Count(id => id == "CS8607"));
        }

        [Fact]
        public void A_generic_forwarder_to_IDwarfMapper_is_asked_for_the_non_null_contract()
        {
            var warnings = NullableWarnings(
                "public static TOut Create<TIn, TOut>(IDwarfMapper m, TIn source) => m.Map<TIn, TOut>(source);\n" +
                "public static void Update<TIn, TOut>(IDwarfMapper m, TIn source, TOut destination) => m.Map(source, destination);");

            Assert.Equal(3, warnings.Count(id => id == "CS8607"));
        }

        [Fact]
        public void A_forwarder_that_states_the_contract_compiles_without_a_nullable_warning()
        {
            Assert.Empty(NullableWarnings(
                "public static TOut Create<TIn, TOut>([System.Diagnostics.CodeAnalysis.DisallowNull] TIn source) =>\n" +
                "    Dwarf.Map<TIn, TOut>(source);\n" +
                "public static TOut Via<TIn, TOut>(IDwarfMapper m, [System.Diagnostics.CodeAnalysis.DisallowNull] TIn source) =>\n" +
                "    m.Map<TIn, TOut>(source);"));
        }
    }
}
