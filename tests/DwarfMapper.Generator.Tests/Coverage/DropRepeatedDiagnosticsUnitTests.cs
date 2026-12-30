// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Xunit;

// Covers: DiagnosticInfo.DropRepeats — a repeat among the new entries, and an entry that differs in its place alone
// Two maps of one pair of types repeat what is wrong with the types in one
// order and at one place, so no mapper reaches a repeat among the new entries themselves, or a new entry that differs
// from an old one in nothing but its place.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class DropRepeatedDiagnosticsUnitTests
    {
        private static DiagnosticInfo Entry(string message, int line = 1, DiagnosticSeverity? severity = null)
        {
            return new DiagnosticInfo(DiagnosticDescriptors.UnmappedMember,
                new LocationInfo("Mapper.cs", new TextSpan(line * 10, 3), new LinePositionSpan(new LinePosition(line, 4), new LinePosition(line, 7))),
                message, severity);
        }

        [Fact]
        public void What_an_earlier_entry_says_word_for_word_at_the_same_place_is_dropped()
        {
            var entries = new List<DiagnosticInfo> { Entry("a"), Entry("b"), Entry("b"), Entry("c"), Entry("a") };

            DiagnosticInfo.DropRepeats(entries, 2);

            Assert.Equal([Entry("a"), Entry("b"), Entry("c")], entries);
        }

        [Fact]
        public void An_entry_that_differs_in_its_words_its_place_or_its_severity_is_kept()
        {
            var entries = new List<DiagnosticInfo> { Entry("a"), Entry("a", 2), Entry("a", severity: DiagnosticSeverity.Info), Entry("b") };

            DiagnosticInfo.DropRepeats(entries, 1);

            Assert.Equal([Entry("a"), Entry("a", 2), Entry("a", severity: DiagnosticSeverity.Info), Entry("b")], entries);
        }

        [Fact]
        public void Entries_before_the_mark_are_left_alone_whatever_they_repeat()
        {
            var entries = new List<DiagnosticInfo> { Entry("a"), Entry("a"), Entry("b"), Entry("b") };

            DiagnosticInfo.DropRepeats(entries, 2);

            Assert.Equal([Entry("a"), Entry("a"), Entry("b"), Entry("b")], entries);
        }
    }
}
