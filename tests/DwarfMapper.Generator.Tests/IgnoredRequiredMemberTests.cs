// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <c>DWARF079</c> — <c>[MapIgnore]</c> on a <c>required</c> destination member.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Ignoring the member omits it from the generated object initializer, which C# refuses with
    ///         <c>CS9035</c> — an error reported against generated code, with nothing tying it back to the
    ///         attribute that caused it.
    ///     </para>
    ///     <para>
    ///         The single most-repeated friction point of the Round-18 migration: three separate conversions hit
    ///         it independently and each reinvented the same workaround. It is common specifically because
    ///         AutoMapper built destinations reflectively and so bypassed the rule — <c>.Ignore()</c> on a
    ///         <c>required</c> member simply left it null there. See <c>Issues/Rount18/</c>.
    ///     </para>
    /// </remarks>
    public class IgnoredRequiredMemberTests
    {
        private const string Id = "DWARF079";

        [Fact]
        public void Reports_when_a_required_member_is_ignored()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Name { get; set; } = ""; }
                               public class Doc { public required string Id { get; set; } public string Name { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(Doc.Id))]
                                   public partial Doc Map(Src s);
                               }
                               """;

            Assert.NotEmpty(GeneratorAssert.Reports(src, Id));
        }

        /// <summary>A field can be <c>required</c> as well as a property.</summary>
        [Theory]
        [InlineData("Doc Map(Src s)")]
        [InlineData("System.Linq.IQueryable<Doc> Project(System.Linq.IQueryable<Src> s)")]
        public void Reports_when_a_required_field_is_ignored(string map)
        {
            var src = $$"""
                        using DwarfMapper;
                        namespace Demo;
                        public class Src { public string Name { get; set; } = ""; }
                        public class Doc { public required string Id; public string Name { get; set; } = ""; }

                        [DwarfMapper]
                        public partial class M
                        {
                            [MapIgnore(nameof(Doc.Id))]
                            public partial {{map}};
                        }
                        """;

            Assert.Single(GeneratorAssert.Reports(src, Id));
        }

        [Fact]
        public void The_message_names_the_member_and_offers_MapValue()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Name { get; set; } = ""; }
                               public class Doc { public required string Id { get; set; } public string Name { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(Doc.Id))]
                                   public partial Doc Map(Src s);
                               }
                               """;

            var message = GeneratorAssert.Reports(src, Id)[0].GetMessage(CultureInfo.InvariantCulture);

            Assert.Contains("'Id'", message, StringComparison.Ordinal);

            // Naming CS9035 is what connects this diagnostic to the compiler error the consumer would otherwise
            // see alone, and [MapValue] is the remedy three separate migrations each had to discover unaided.
            Assert.Contains("(CS9035). Supply a placeholder with [MapValue(\"Id\", …)], map it, or drop `required` from the member", message, StringComparison.Ordinal);
        }

        [Fact]
        public void Carries_the_member_name_for_a_code_fix()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Name { get; set; } = ""; }
                               public class Doc { public required string Id { get; set; } public string Name { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(Doc.Id))]
                                   public partial Doc Map(Src s);
                               }
                               """;

            var reported = GeneratorAssert.Reports(src, Id)[0];

            Assert.True(reported.Properties.TryGetValue("Member", out var member));
            Assert.Equal("Id", member);
        }

        [Fact]
        public void Is_silent_when_the_ignored_member_is_not_required()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Name { get; set; } = ""; }
                               public class Doc { public string Id { get; set; } = ""; public string Name { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(Doc.Id))]
                                   public partial Doc Map(Src s);
                               }
                               """;

            GeneratorAssert.CompilesClean(src);
            GeneratorAssert.DoesNotReport(src, Id);
        }

        [Fact]
        public void Is_silent_when_the_constructor_carries_SetsRequiredMembers()
        {
            // [SetsRequiredMembers] tells C# every required member is already satisfied, so omitting it from the
            // initializer is legal and ignoring it is a legitimate choice. Reporting here would be a false
            // positive on the one shape that makes the pattern safe.
            const string src = """
                               using System.Diagnostics.CodeAnalysis;
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Name { get; set; } = ""; }
                               public class Doc
                               {
                                   [SetsRequiredMembers]
                                   public Doc() { Id = "generated"; }
                                   public required string Id { get; set; }
                                   public string Name { get; set; } = "";
                               }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(Doc.Id))]
                                   public partial Doc Map(Src s);
                               }
                               """;

            GeneratorAssert.DoesNotReport(src, Id);
        }

        [Fact]
        public void Is_silent_when_the_required_member_is_supplied_as_a_constructor_argument()
        {
            // A positional record member is both a ctor parameter and a required-ish init property. The ctor
            // supplies it, so there is nothing for the initializer to omit.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Id { get; set; } = ""; public string Name { get; set; } = ""; }
                               public record Doc(string Id) { public string Name { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   public partial Doc Map(Src s);
                               }
                               """;

            GeneratorAssert.CompilesClean(src);
            GeneratorAssert.DoesNotReport(src, Id);
        }

        [Fact]
        public void Reports_when_the_ignored_required_member_is_also_a_constructor_argument()
        {
            // Pipeline-leg survivor 11484 (Issues/ledgers/pipeline-mutation-survivors.md, "Left open"): the guard
            // exempted any required member the chosen constructor also binds, on the reasoning that the ctor
            // "supplies" it. C# disagrees. Without [SetsRequiredMembers] a required member bound through the
            // constructor must STILL appear in the object initializer (ComputeRequiredMustInitialize exists for
            // exactly that), so ignoring it emitted `new C(X: s.X) { … }` with X omitted — CS9035 in the
            // consumer's .g.cs and no DWARF079, the silent shape this diagnostic exists to prevent.
            // The parameter has a default, so that the constructor can do without it: one that cannot is reported first
            // (ConstructorSetMemberDirectiveTests).
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public int X { get; set; } public string Name { get; set; } = ""; }
                               public class C
                               {
                                   public C(int X = 1) { this.X = X; }
                                   public required int X { get; set; }
                                   public string Name { get; set; } = "";
                               }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(C.X))]
                                   public partial C Map(Src s);
                               }
                               """;

            var message = Assert.Single(GeneratorAssert.Reports(src, Id)).GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("'X'", message, StringComparison.Ordinal);
            Assert.Contains("CS9035", message, StringComparison.Ordinal);
        }

        [Fact]
        public void Is_silent_when_the_constructor_bound_required_member_is_not_ignored()
        {
            // The twin of the test above, so the fix cannot over-reach: the same constructor-bound required member,
            // NOT ignored, is double-set (ctor argument + initializer) and compiles clean with no DWARF079.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public int X { get; set; } public string Name { get; set; } = ""; }
                               public class C
                               {
                                   public C(int X) { this.X = X; }
                                   public required int X { get; set; }
                                   public string Name { get; set; } = "";
                               }

                               [DwarfMapper]
                               public partial class M
                               {
                                   public partial C Map(Src s);
                               }
                               """;

            GeneratorAssert.CompilesClean(src);
            GeneratorAssert.DoesNotReport(src, Id);
        }

        /// <summary>
        ///     A projection builds its target in an initializer as well, behind a constructor call when the type wants one, and it
        ///     never asked: the member was left out and CS9035 pointed at the generated file (round 37, M-15).
        /// </summary>
        [Theory]
        [InlineData("public string Name { get; set; } = \"\";", true)]
        [InlineData("public Doc(string name) { Name = name; } public string Name { get; }", true)]
        [InlineData("[SetsRequiredMembers] public Doc() { Id = \"generated\"; } public string Name { get; set; } = \"\";", false)]
        [InlineData("[SetsRequiredMembers] public Doc(string name) { Id = \"generated\"; Name = name; } public string Name { get; }", false)]
        public void A_projection_asks_the_same_of_the_member(string rest, bool reported)
        {
            var src = $$"""
                        using System.Diagnostics.CodeAnalysis;
                        using System.Linq;
                        using DwarfMapper;
                        namespace Demo;
                        public class Src { public string Name { get; set; } = ""; }
                        public class Doc { public required string Id { get; set; } {{rest}} }

                        [DwarfMapper]
                        public partial class M
                        {
                            [MapIgnore(nameof(Doc.Id))]
                            public partial IQueryable<Doc> Project(IQueryable<Src> s);
                        }
                        """;
            if (reported)
            {
                Assert.Contains("CS9035", Assert.Single(GeneratorAssert.Reports(src, Id)).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }
            else
            {
                GeneratorAssert.CompilesClean(src);
            }
        }

        [Fact]
        public void Is_silent_for_update_into_which_has_no_object_initializer()
        {
            // Update-into writes into an instance the CALLER already constructed. There is no object initializer
            // to omit a member from, and `required` only ever constrains construction — so ignoring a required
            // member here is legitimate, not an error.
            //
            // This started as a false positive: the first cut of DWARF079 broke NonTrivialShapeRuntimeTests,
            // which does exactly this on purpose. Pinned so the exemption cannot be lost again.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string A { get; set; } = ""; public string B { get; set; } = ""; }
                               public class Dst { public required string A { get; set; } public required string B { get; set; } }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapIgnore(nameof(Dst.B))]
                                   public partial void Update(Src s, Dst d);
                               }
                               """;

            GeneratorAssert.CompilesClean(src);
            GeneratorAssert.DoesNotReport(src, Id);
        }

        [Fact]
        public void The_MapValue_remedy_it_suggests_actually_compiles()
        {
            // A diagnostic that recommends a fix which does not work is worse than no diagnostic. This pins the
            // suggested remedy end-to-end rather than trusting the message text.
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public class Src { public string Name { get; set; } = ""; }
                               public class Doc { public required string Id { get; set; } public string Name { get; set; } = ""; }

                               [DwarfMapper]
                               public partial class M
                               {
                                   [MapValue(nameof(Doc.Id), "")]
                                   public partial Doc Map(Src s);
                               }
                               """;

            var generated = GeneratorAssert.CompilesClean(src);

            GeneratorAssert.DoesNotReport(src, Id);
            Assert.Contains("Id = ", generated, StringComparison.Ordinal);
        }
    }
}
