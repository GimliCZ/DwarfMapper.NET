// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests.CodeFixes
{
    /// <summary>
    ///     ISSUE-028 — the contract between a diagnostic and the code fix that acts on it.
    ///     <para>
    ///         Both member-oriented fixes used to recover the member name by parsing the text between the first pair of
    ///         quotes in the human-readable message. That couples a fix to the exact wording of a display string:
    ///         rewording a message — or localising it, which <c>GetMessage(CultureInfo)</c> invites — silently breaks
    ///         the fix. No compile error, no failing test; the lightbulb just stops appearing. The member now travels in
    ///         the diagnostic's PROPERTY bag, which is what that bag is for, and so does the directive that is to be written:
    ///         a member's name does not say what to map it from, or which pair of types the directive has to name.
    ///     </para>
    ///     These pin the properties, so the messages stay free to change.
    /// </summary>
    public class DiagnosticPropertyContractTests
    {
        private const string UnmappedDestination = """
                                                   using DwarfMapper;
                                                   namespace Demo;
                                                   public class A { public int X { get; set; } }
                                                   public class B { public int X { get; set; } public int Extra { get; set; } }
                                                   [DwarfMapper] public partial class M { public partial B Map(A a); }
                                                   """;

        private const string AutoMatchDisabled = """
                                                 using DwarfMapper;
                                                 namespace Demo;
                                                 public class A { public int X { get; set; } }
                                                 public class B { public int X { get; set; } }
                                                 [DwarfMapper(AutoMatchMembers = false)]
                                                 public partial class M { public partial B Map(A a); }
                                                 """;

        /// <summary>A reported element type that inlines one transfer model of its own.</summary>
        private const string TransferModelWithNested = """
                                                       using DwarfMapper;
                                                       using System.Collections.Generic;
                                                       namespace Demo;
                                                       public sealed class Money { public long Units { get; set; } }
                                                       public sealed class Order { public long Id { get; set; } public Money Total { get; set; } }
                                                       public sealed class OrderDto { public long Id { get; set; } public Money Total { get; set; } }
                                                       public class C { public List<Order> Rows { get; set; } }
                                                       public class D { public List<OrderDto> Rows { get; set; } }
                                                       [DwarfMapper] public partial class M { public partial D Map(C c); }
                                                       """;

        [Fact]
        public void DWARF001_carries_the_member_name_as_a_property()
        {
            var d = Assert.Single(GeneratorAssert.Reports(UnmappedDestination, "DWARF001"));

            Assert.Equal("Extra", d.Properties.GetValueOrDefault("Member"));
            Assert.True(d.Properties.TryGetValue("LeaveOutWith", out var directive),
                "DWARF001 carries no 'LeaveOutWith' property — AddMapIgnoreCodeFixProvider would silently stop offering its fix.");
            Assert.Equal("global::DwarfMapper.MapIgnore(\"Extra\")", directive);
        }

        [Fact]
        public void DWARF072_carries_the_member_name_as_a_property()
        {
            var reported = GeneratorAssert.Reports(AutoMatchDisabled, "DWARF072");
            var d = reported[0];

            Assert.Equal("X", d.Properties.GetValueOrDefault("Member"));
            Assert.True(d.Properties.TryGetValue("MapWith", out var map) && d.Properties.TryGetValue("LeaveOutWith", out _),
                "DWARF072 carries no 'MapWith' or no 'LeaveOutWith' property — ResolveExplicitOnlyMemberCodeFixProvider would silently stop offering that fix.");
            Assert.Equal("global::DwarfMapper.MapProperty(\"X\", \"X\")", map);
            Assert.Equal("global::DwarfMapper.MapIgnore(\"X\")", d.Properties["LeaveOutWith"]);
        }

        /// <summary>
        ///     <c>DWARF103</c>'s handles must ROUND-TRIP, which is the whole reason they are
        ///     <c>DocumentationCommentId</c>s rather than the display names the message already prints.
        ///     <c>ConvertToRecordStructCodeFixProvider</c> rewrites a consumer's type declaration; resolving the
        ///     target by name would let the rewrite land on a different type of the same name, and resolving it
        ///     by parsing the message would let a rewording break the fix with nothing failing.
        /// </summary>
        [Fact]
        public void DWARF103s_handles_resolve_back_to_the_types_they_name()
        {
            var compilation = GeneratorTestHarness.BuildCompilation("DwarfMapperTestAsm", TransferModelWithNested);
            CSharpGeneratorDriver.Create(new DwarfGenerator())
                .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

            var d = Assert.Single(diagnostics.Where(x => x.Id == "DWARF103"));

            var target = DocumentationCommentId.GetFirstSymbolForDeclarationId(
                d.Properties["TransferModelId"]!,
                compilation);
            Assert.Equal("OrderDto", Assert.IsAssignableFrom<INamedTypeSymbol>(target).Name);

            var nested = DocumentationCommentId.GetFirstSymbolForDeclarationId(
                d.Properties["NestedTransferModelIds"]!,
                compilation);
            Assert.Equal("Money", Assert.IsAssignableFrom<INamedTypeSymbol>(nested).Name);
        }

        [Fact]
        public void The_member_property_does_not_depend_on_the_message_wording()
        {
            // The point of the change: the property must be recoverable WITHOUT reading the message at all.
            var d = Assert.Single(GeneratorAssert.Reports(UnmappedDestination, "DWARF001"));

            var member = d.Properties["Member"];
            Assert.False(string.IsNullOrEmpty(member));

            // Sanity: the message happens to mention it today, but nothing may depend on that continuing.
            Assert.NotNull(d.GetMessage(CultureInfo.InvariantCulture));
        }
    }
}
