// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

// A collection or dictionary helper is memoized by NAME, so the name must carry everything its body is built from.
// `List<string>` and `List<string?>` print alike in the fully qualified format, yet their helpers differ: the nullable
// source null-tests each element before it lands in a `List<string>`, and the parameter is typed with the source's
// annotations. Keyed on the plain name, whichever member came first wrote the helper for both - after a plain member, a
// null element passed silently into the non-nullable destination; either way round, the other call was a CS8620 inside
// a generated file no consumer can edit.
namespace DwarfMapper.Generator.Tests
{
    public class CollectionHelperPerNullableSourceTests
    {
        private const string Probe = """
                                     [DwarfMapper]
                                     public partial class M { public partial Dst Map(Src s); }
                                     public static class Probe
                                     {
                                         public static string Run()
                                         {
                                             var s = new Src();
                                             NULL
                                             try
                                             {
                                                 new M().Map(s);
                                                 return "mapped";
                                             }
                                             catch (System.Exception e)
                                             {
                                                 return "threw " + e.GetType().Name;
                                             }
                                         }
                                     }
                                     """;

        private const string Lists = """
                                     #nullable enable
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class Src { MEMBERS }
                                     public class Dst { public List<string> A { get; set; } = new(); public List<string> B { get; set; } = new(); }

                                     """;

        private const string Dictionaries = """
                                            #nullable enable
                                            using System.Collections.Generic;
                                            using DwarfMapper;
                                            namespace Demo;
                                            public class Src { MEMBERS }
                                            public class Dst { public Dictionary<string, string> A { get; set; } = new(); public Dictionary<string, string> B { get; set; } = new(); }

                                            """;

        // Both shapes, the nullable source on the second member and then on the first. The source and the destination
        // both declare A before B, so A's source is mapped first, whichever of them orders the helpers.
        public static TheoryData<string, bool> EveryOrder() => new()
        {
            { "list", false },
            { "list", true },
            { "dictionary", false },
            { "dictionary", true }
        };

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void A_null_element_of_the_nullable_source_throws_whichever_member_comes_first(string shape, bool nullableFirst)
        {
            Assert.StartsWith("threw", Run(Compose(shape, nullableFirst)), StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(EveryOrder))]
        public void A_nullable_and_a_plain_source_emit_no_warning(string shape, bool nullableFirst)
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(Compose(shape, nullableFirst));
            Assert.True(warnings.IsEmpty,
                "Warnings in generated code:\n  " + string.Join("\n  ", warnings.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))));
        }

        private static string Compose(string shape, bool nullableFirst)
        {
            var (types, plain, nullable, addNull) = shape switch
            {
                "list" => (Lists, "List<string>", "List<string?>", ".Add(null);"),
                "dictionary" => (Dictionaries, "Dictionary<string, string>", "Dictionary<string, string?>", "[\"k\"] = null;"),
                _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null)
            };
            var (a, b, nullableMember) = nullableFirst ? (nullable, plain, "A") : (plain, nullable, "B");
            var members = "public " + a + " A { get; set; } = new(); public " + b + " B { get; set; } = new();";
            return types.Replace("MEMBERS", members, StringComparison.Ordinal) +
                   Probe.Replace("NULL", "s." + nullableMember + addNull, StringComparison.Ordinal);
        }

        private static string Run(string source)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }
    }
}
