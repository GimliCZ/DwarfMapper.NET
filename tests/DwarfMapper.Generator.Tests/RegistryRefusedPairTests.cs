// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

// Round 37. The [MapTo] registry builds a nested pair once and hands its helper to every member that needs it, but it
// did not remember a pair it could NOT build. The next member that needed it built it again and reported it again: the
// same words at the same place, once per member, for one thing to fix.
namespace DwarfMapper.Generator.Tests
{
    public class RegistryRefusedPairTests
    {
        private const string Leaf = "public class Leaf { public int A { get; set; } public int Sum { get; set; } }\n";

        [Theory]
        [InlineData("public class LeafDto { public int A { get; set; } public int Missing { get; set; } }", "DWARFR02")]
        [InlineData("public class LeafDto { public int A { get; set; } public int Sum => A; }", "DWARFR18")]
        [InlineData("public record LeafDto(int A);", "DWARFR09")]
        public void A_nested_pair_that_cannot_be_built_is_reported_once(string destination, string id)
        {
            AssertReported(id, Leaf + destination + "\n" +
                               "[MapTo(typeof(Dst))] public class Src { public Leaf First { get; set; } = new(); public Leaf Second { get; set; } = new(); " +
                               "public System.Collections.Generic.List<Leaf> Many { get; set; } = new(); }\n" +
                               "public class Dst { public LeafDto First { get; set; } = null!; public LeafDto Second { get; set; } = null!; " +
                               "public System.Collections.Generic.List<LeafDto> Many { get; set; } = new(); }\n");
        }

        [Fact]
        public void A_pair_that_leads_back_to_itself_through_two_members_is_reported_once()
        {
            AssertReported("DWARFR06", """
                                       public class Node { public Node? Next { get; set; } public Node? Previous { get; set; } }
                                       public class NodeDto { public NodeDto? Next { get; set; } public NodeDto? Previous { get; set; } }
                                       [MapTo(typeof(Dst))] public class Src { public Node Head { get; set; } = new(); }
                                       public class Dst { public NodeDto Head { get; set; } = new(); }

                                       """);
        }

        /// <summary>A pair in which a member has only its name to go by is refused once as well, whatever its annotations are.</summary>
        [Fact]
        public void A_pair_that_is_not_matched_by_name_is_reported_once()
        {
            AssertReported("DWARFR10", """
                                       public class Holder<T> { public T Held { get; set; } = default!; }
                                       public class Kept<T> { public T Held { get; set; } = default!; }
                                       [MapTo(typeof(Dst))] public class Src
                                       {
                                           [MapProperty("First")] public Holder<string> First { get; set; } = new();
                                           [MapProperty("Second")] public Holder<string> Second { get; set; } = new();
                                           [MapProperty("Third")] public Holder<string?> Third { get; set; } = new();
                                       }
                                       public class Dst { public Kept<string> First { get; set; } = new(); public Kept<string> Second { get; set; } = new(); public Kept<string?> Third { get; set; } = new(); }

                                       """, "[assembly: DwarfMapperDefaults(AutoMatchMembers = false)]\n");
        }

        /// <summary>A pair refused before says nothing about the member after it, which is refused for itself.</summary>
        [Fact]
        public void A_member_with_no_conversion_after_a_refused_pair_is_still_reported()
        {
            AssertReported("DWARFR02 DWARFR05", Leaf + """
                                                       public class LeafDto { public int A { get; set; } public int Missing { get; set; } }
                                                       [MapTo(typeof(Dst))] public class Src { public Leaf First { get; set; } = new(); public Leaf Second { get; set; } = new(); public System.Guid Id { get; set; } }
                                                       public class Dst { public LeafDto First { get; set; } = null!; public LeafDto Second { get; set; } = null!; public System.DateTime Id { get; set; } }

                                                       """);
        }

        /// <summary>A method that leaves the refused member out would build as soon as somebody silences the report.</summary>
        [Theory]
        [InlineData("DWARFR02", "", "public int A { get; set; }", "public int A { get; set; } public int Sum { get; set; }")]
        [InlineData("DWARFR03", "", "public int A { get; set; } [MapProperty(\"A\")] public int Other { get; set; }", "public int A { get; set; }")]
        [InlineData("DWARFR05", "", "public System.Guid A { get; set; }", "public System.DateTime A { get; set; }")]
        [InlineData("DWARFR10", "[assembly: DwarfMapperDefaults(AutoMatchMembers = false)]", "public int A { get; set; }", "public int A { get; set; }")]
        [InlineData("DWARFR17", "", "public int A { get; set; } [MapProperty(\"Nowhere\")] public int Other { get; set; }", "public int A { get; set; }")]
        [InlineData("DWARFR18", "", "public int A { get; set; } public int Sum { get; set; }", "public int A { get; set; } public int Sum => A;")]
        [InlineData("", "", "public int A { get; set; }", "public int A { get; set; }")]
        public void A_target_with_a_refused_member_gets_no_method(string id, string defaults, string source, string destination)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(
                "using DwarfMapper;\n" + defaults + "\nnamespace Demo;\n[MapTo(typeof(Dst))] public class Src { " + source + " }\npublic class Dst { " + destination + " }\n");

            Assert.Equal(id, string.Join(" ", diagnostics.Select(d => d.Id)));
            Assert.Equal(string.IsNullOrEmpty(id), generated.Contains(" ToDst(", StringComparison.Ordinal));
        }

        private static void AssertReported(string ids, string types, string defaults = "")
        {
            var (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource("#nullable enable\nusing DwarfMapper;\n" + defaults + "namespace Demo;\n" + types,
                NullableContextOptions.Enable);
            Assert.True(ids == string.Join(" ", diagnostics.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal)),
                "Expected " + ids + ", got:\n  " + string.Join("\n  ", diagnostics));
        }
    }
}
