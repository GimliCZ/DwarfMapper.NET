// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests.SelfValidation
{
    /// <summary>
    ///     Asserts the MESSAGE, not only the id — for every diagnostic whose value is the message.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Round 18 produced three tasks that existed purely because a message was unhelpful or wrong:
    ///         <c>DWARF076</c> documented a suppression that did not work, <c>CS9035</c> said nothing about the
    ///         mapper that caused it, and <c>DwarfMapMissingException</c> named an unpronounceable compiler-
    ///         generated iterator type. In each case the id was correct and the message was the defect.
    ///     </para>
    ///     <para>
    ///         Individual diagnostic suites assert their own text. This is the layer above: a single table saying
    ///         which diagnostics carry an obligation to name a REMEDY, checked against the descriptors so a
    ///         reworded message cannot quietly drop it. It is deliberately about the contract, not the wording —
    ///         each row names a substring that must survive any reasonable rewrite.
    ///     </para>
    /// </remarks>
    public class DiagnosticMessageContractTests
    {
        /// <summary>
        ///     Diagnostics whose message must name a way OUT, and the token that proves it does.
        /// </summary>
        /// <remarks>
        ///     Every entry is a diagnostic a consumer meets while their build is red. "Here is what is wrong" is
        ///     half a message; the other half is what to write instead, and that half is what these pin.
        /// </remarks>
        private static readonly (string Id, string MustMention, string Why)[] RemedyContracts =
        [
            ("DWARF007", "[MapIgnore(", "a read-only member the source would have filled needs an explicit decision"),
            ("DWARF014", "signature", "a Use= that does not resolve is almost always a signature mismatch"),
            ("DWARF078", "CS8795", "its entire job is connecting the cascade to its cause"),
            ("DWARF080", "[MapProperty]", "prefer constructor-parameter binding to a factory — the generalisable fix"),
            ("DWARF082", "public", "the shape requirement is the fix"),
            ("DWARF083", "display", "the whole point is that the annotation was probably meant for display"),
            ("DWARF086", "[UsesMap", "a refusal of the only spelling a reader knows must name the one that works")

            // Deliberately absent: DWARF084 and DWARF085, whose MessageFormat is the pass-through "{0}" — the
            // text is composed at report time, so there is no format string here to pin and a row asserting
            // "{0}" would pass vacuously forever. Their rendered messages ARE asserted, by the EXPECT-MESSAGE
            // lines of tests/DwarfMapper.NegativeCases/Cases/DWARF084_*.cs and DWARF085_*.cs, which is the
            // stronger check: it reads what the consumer actually sees. Same reasoning for DWARF073/074, and for DWARF079,
            // whose ways out differ between a `required` member and one that a constructor parameter sets: the two
            // DWARF079_*.cs cases pin each, [MapValue] for the first among them. And for DWARF001 and DWARF072: the directive they
            // advise is the one that holds where the member is, on the method for the pair it maps, and with the types of the pair on
            // the class for any other. ExplicitOnlyHoldsForEveryPairTests writes each of them where the message says, beside the cases.
        ];

        private static DiagnosticDescriptor Descriptor(string id)
        {
            var field = typeof(DiagnosticDescriptors)
                .GetFields()
                .Select(f => f.GetValue(null))
                .OfType<DiagnosticDescriptor>()
                .FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));

            Assert.True(field is not null, $"No descriptor with id '{id}'. Update RemedyContracts if it was retired.");
            return field;
        }

        [Theory]
        [MemberData(nameof(RemedyContractRows))]
        public void A_diagnostic_that_promises_a_remedy_still_names_it(string id, string mustMention, string why)
        {
            var message = Descriptor(id).MessageFormat.ToString(CultureInfo.InvariantCulture);

            Assert.True(message.Contains(mustMention, StringComparison.Ordinal),
                $"{id}'s message no longer mentions '{mustMention}'.\n\nWhy that matters: {why}.\n\n" + $"Current message:\n  {message}\n\n" + "Reword freely, but keep the remedy. A diagnostic that says only what is wrong leaves the " + "reader exactly where they started — which is how three Round-18 tasks came to exist.");
        }

        public static TheoryData<string, string, string> RemedyContractRows()
        {
            var data = new TheoryData<string, string, string>();
            foreach (var (id, mustMention, why) in RemedyContracts) data.Add(id, mustMention, why);
            return data;
        }

        [Fact]
        public void Every_contract_row_names_a_diagnostic_that_still_exists()
        {
            // Cheap, but it is what keeps the table from rotting into a list of retired ids that vacuously pass.
            foreach (var (id, _, _) in RemedyContracts) Descriptor(id);
        }
    }
}
