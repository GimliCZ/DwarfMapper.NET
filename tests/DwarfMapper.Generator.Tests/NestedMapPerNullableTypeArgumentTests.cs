// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

// Round 37, C-13. A nested object map is memoized by its pair, and the pair was keyed - and the map's signature typed -
// in the fully qualified format, which drops every `?`. So `Holder<string?>` and `Holder<string>` mapped to one
// destination shared one map, written for whichever member came first: after a plain member, the nullable member's
// null `Value` passed silently into a non-nullable destination, with no DWARF070; either way round, the other call was
// a CS8620 inside a generated file no consumer can edit. The destination's type arguments are part of the pair too:
// `Box<string>` and `Box<string?>` shared a map whose return type fitted one of them. The [MapTo] registry's nested
// helpers were keyed and typed the same way, with DWARFR15 in the place of DWARF070.
namespace DwarfMapper.Generator.Tests
{
    public class NestedMapPerNullableTypeArgumentTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Holder<T> { public T Value { get; set; } = default!; }
                                     public class Box<T> { public T Value { get; set; } = default!; }
                                     public class HolderDto { public string Value { get; set; } = ""; }
                                     public class WideDto { public string? Value { get; set; } public int Missing { get; set; } }
                                     public record PositionalDto(string? Value, int Missing);
                                     public class Noted<T> { public T Value { get; set; } = default!; public string? Note { get; set; } }
                                     public class NotedDto { public string? Value { get; set; } public string Note { get; set; } = ""; }

                                     """;

        private const string Mapper = """
                                      [DwarfMapper]
                                      public partial class M { public partial Dst Map(Src s); }
                                      """;

        private const string Registry = "[MapTo(typeof(Dst))] ";

        /// <summary>The nullable type argument on the second member, then on the first: A is mapped first either way.</summary>
        public static TheoryData<bool> EveryOrder() => new() { false, true };

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void The_nullable_source_is_reported_whichever_member_comes_first(bool nullableFirst)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(SourceSide(nullableFirst, "") + Mapper);
            Assert.Contains(diagnostics, d => d.Id == "DWARF070");
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void A_nullable_and_a_plain_source_emit_no_warning(bool nullableFirst)
        {
            AssertNoWarning(SourceSide(nullableFirst, "") + Mapper, false);
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void A_nullable_and_a_plain_destination_emit_no_warning(bool nullableFirst)
        {
            AssertNoWarning(TargetSide(nullableFirst, "") + Mapper, false);
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void Lists_of_a_nullable_and_a_plain_source_emit_no_warning(bool nullableFirst)
        {
            // The element converter of each list is the nested map, so it has to take the element as the list holds it.
            var (a, b) = nullableFirst ? ("Holder<string?>", "Holder<string>") : ("Holder<string>", "Holder<string?>");
            var lists = Types +
                        "public class Src { public System.Collections.Generic.List<" + a + "> A { get; set; } = new(); " +
                        "public System.Collections.Generic.List<" + b + "> B { get; set; } = new(); }\n" +
                        "public class Dst { public System.Collections.Generic.List<HolderDto> A { get; set; } = new(); " +
                        "public System.Collections.Generic.List<HolderDto> B { get; set; } = new(); }\n";
            AssertNoWarning(lists + Mapper, false);
        }

        /// <summary>
        ///     What the two maps do differs too: a null element of the nullable one meets <c>NullStrategy</c>, which throws by
        ///     default. In the plain one's map it was copied into the <c>List&lt;string&gt;</c>.
        /// </summary>
        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void A_null_element_inside_the_nullable_source_is_not_copied(bool nullableFirst)
        {
            var (a, b, nullable) = nullableFirst ? ("Holder<List<string?>>", "Holder<List<string>>", "A") : ("Holder<List<string>>", "Holder<List<string?>>", "B");
            var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(
                "#nullable enable\nusing System.Collections.Generic;\nusing DwarfMapper;\nnamespace Demo;\n" +
                "public class Holder<T> where T : new() { public T Value { get; set; } = new(); }\n" +
                "public class ListDto { public List<string> Value { get; set; } = new(); }\n" +
                "public class Src { public " + a + " A { get; set; } = new(); public " + b + " B { get; set; } = new(); }\n" +
                "public class Dst { public ListDto A { get; set; } = new(); public ListDto B { get; set; } = new(); }\n" +
                Mapper + "\npublic static class Probe { public static object Run() { var s = new Src(); s." + nullable + ".Value.Add(null!); return new M().Map(s); } }");

            Assert.Empty(errors);
            var run = assembly?.GetType("Demo.Probe")?.GetMethod("Run");
            Assert.NotNull(run);
            var thrown = Assert.Throws<TargetInvocationException>(() => run.Invoke(null, null));
            Assert.IsType<InvalidOperationException>(thrown.InnerException);
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void The_registry_reports_the_nullable_source_whichever_member_comes_first(bool nullableFirst)
        {
            var (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource(SourceSide(nullableFirst, Registry), NullableContextOptions.Enable);
            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR15");
            Assert.StartsWith("Member 'Value' of nested type 'Holder' is a nullable reference", d.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void The_registry_emits_no_warning_for_a_nullable_and_a_plain_source(bool nullableFirst)
        {
            AssertNoWarning(SourceSide(nullableFirst, Registry), true);
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void The_registry_emits_no_warning_for_a_nullable_and_a_plain_destination(bool nullableFirst)
        {
            AssertNoWarning(TargetSide(nullableFirst, Registry), true);
        }

        /// <summary>
        ///     Two maps are built for one pair of types, and both are written by the same method. What is wrong with the
        ///     types themselves is wrong with both, and is said once: a second copy would name the same member at the same
        ///     place.
        /// </summary>
        [Theory]
        [InlineData(false, "WideDto", "DWARF001")]
        [InlineData(true, "WideDto", "DWARF001")]
        [InlineData(false, "PositionalDto", "DWARF024")]
        [InlineData(true, "PositionalDto", "DWARF024")]
        public void What_is_wrong_with_both_maps_is_reported_once(bool nullableFirst, string destination, string id)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(SourceSide(nullableFirst, "", destination) + Mapper);
            Assert.Single(diagnostics, d => d.Id == id);
        }

        [Theory]
        [InlineData(false, "WideDto", "DWARFR02")]
        [InlineData(true, "WideDto", "DWARFR02")]
        [InlineData(false, "PositionalDto", "DWARFR09")]
        [InlineData(true, "PositionalDto", "DWARFR09")]
        public void What_is_wrong_with_both_registry_maps_is_reported_once(bool nullableFirst, string destination, string id)
        {
            var (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource(SourceSide(nullableFirst, Registry, destination),
                NullableContextOptions.Enable);
            Assert.Single(diagnostics, d => d.Id == id);
        }

        /// <summary>The null of <c>Note</c> has nothing to do with the type argument: both maps store it.</summary>
        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void A_null_that_both_maps_store_is_reported_once(bool nullableFirst)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(SourceSide(nullableFirst, "", "NotedDto", "Noted") + Mapper);
            Assert.Single(diagnostics, d => d.Id == "DWARF070");

            (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource(SourceSide(nullableFirst, Registry, "NotedDto", "Noted"),
                NullableContextOptions.Enable);
            Assert.Single(diagnostics, d => d.Id == "DWARFR15");
        }

        private static string SourceSide(bool nullableFirst, string attributes, string destination = "HolderDto", string source = "Holder")
        {
            var (a, b) = nullableFirst ? (source + "<string?>", source + "<string>") : (source + "<string>", source + "<string?>");
            return Types +
                   attributes + "public class Src { public " + a + " A { get; set; } = new(); public " + b + " B { get; set; } = new(); }\n" +
                   "public class Dst { public " + destination + " A { get; set; } = default!; public " + destination + " B { get; set; } = default!; }\n";
        }

        private static string TargetSide(bool nullableFirst, string attributes)
        {
            var (a, b) = nullableFirst ? ("Box<string?>", "Box<string>") : ("Box<string>", "Box<string?>");
            return Types +
                   attributes + "public class Src { public Holder<string> A { get; set; } = new(); public Holder<string> B { get; set; } = new(); }\n" +
                   "public class Dst { public " + a + " A { get; set; } = new(); public " + b + " B { get; set; } = new(); }\n";
        }

        private static void AssertNoWarning(string source, bool includeRegistry)
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: includeRegistry);
            Assert.True(warnings.IsEmpty,
                "Warnings in generated code:\n  " + string.Join("\n  ", warnings.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))));
        }
    }
}
