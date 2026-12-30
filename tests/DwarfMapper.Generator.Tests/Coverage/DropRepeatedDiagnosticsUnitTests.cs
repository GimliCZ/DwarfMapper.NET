// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Xunit;

// Covers: DiagnosticInfo.DropRepeats — a repeat among the new entries, and an entry that differs in its place alone
// Covers: DiagnosticInfo.SayOnce — kinds that it is not asked for, and whether what is left is confined to its method
// Two maps of one pair of types repeat what is wrong with the types in one
// order and at one place, so no mapper reaches a repeat among the new entries themselves, or a new entry that differs
// from an old one in nothing but its place. What a mapper says twice of one member is said at the map of its pair both
// times, so none reaches two that are confined to their method, or a repeat of a kind that is not asked for.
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

        [Fact]
        public void The_first_of_those_that_say_the_same_is_left_where_it_stood()
        {
            var entries = new List<DiagnosticInfo> { Entry("a"), Entry("b"), Entry("a"), Entry("a", 2), Entry("b"), Entry("a") };

            DiagnosticInfo.SayOnce(entries, DiagnosticDescriptors.AutoMatchDisabled, DiagnosticDescriptors.UnmappedMember);

            Assert.Equal([Entry("a"), Entry("b"), Entry("a", 2)], entries);
        }

        [Fact]
        public void Those_of_other_kinds_are_left_alone_whatever_they_repeat()
        {
            var entries = new List<DiagnosticInfo> { Entry("a"), Entry("a") };

            DiagnosticInfo.SayOnce(entries, DiagnosticDescriptors.AutoMatchDisabled);

            Assert.Equal([Entry("a"), Entry("a")], entries);
        }

        [Theory]
        [InlineData(true, true, true)]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(false, false, false)]
        public void What_is_left_is_confined_to_its_method_where_each_of_them_was(bool first, bool second, bool left)
        {
            var entries = new List<DiagnosticInfo> { Entry("a") with { ScopedToMethod = first }, Entry("b") with { ScopedToMethod = true }, Entry("a") with { ScopedToMethod = second } };

            DiagnosticInfo.SayOnce(entries, DiagnosticDescriptors.UnmappedMember);

            Assert.Equal([Entry("a") with { ScopedToMethod = left }, Entry("b") with { ScopedToMethod = true }], entries);
        }
    }
}
