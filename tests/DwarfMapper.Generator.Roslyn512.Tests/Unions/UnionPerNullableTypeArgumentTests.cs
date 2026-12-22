// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Roslyn512.Tests.Unions
{
    /// <summary>
    ///     Round 37, C-13, on the Roslyn 5.12 build. The case dispatch synthesized for a union member is reserved by the
    ///     same registry as a nested object map, so it is keyed on its pair with the nullable annotations of the type
    ///     arguments, and its signature has to carry them as well: <c>Opt&lt;Holder&lt;string?&gt;&gt;</c> and
    ///     <c>Opt&lt;Holder&lt;string&gt;&gt;</c> are two dispatches. Typed in the plain format, one of the two calls
    ///     passed its member to a parameter of the other type, CS8620 inside the generated file.
    /// </summary>
    public sealed class UnionPerNullableTypeArgumentTests
    {
        private const string Source = """
            #nullable enable
            using DwarfMapper;
            namespace Demo;
            public record class None;
            public union Opt<T>(T, None);
            public union OptDto<T>(T, None);
            public class Holder<T> { public T Value { get; set; } = default!; }
            public class S { public Opt<Holder<A>> A { get; set; } public Opt<Holder<B>> B { get; set; } }
            public class D { public OptDto<Holder<A>> A { get; set; } public OptDto<Holder<B>> B { get; set; } }
            [DwarfMapper] public partial class M { public partial D Map(S s); }
            public static class Probe
            {
                public static string Run()
                {
                    var d = new M().Map(new S { A = new Opt<Holder<A>>(new Holder<A> { Value = "a" }), B = new Opt<Holder<B>>(new Holder<B> { Value = "b" }) });
                    return ((Holder<A>)d.A.Value!).Value + "|" + ((Holder<B>)d.B.Value!).Value;
                }
            }
            """;

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_nullable_and_a_plain_type_argument_get_a_dispatch_each(bool nullableFirst)
        {
            var (a, b) = nullableFirst ? ("string?", "string") : ("string", "string?");
            var source = Source.Replace("<A>", "<" + a + ">", StringComparison.Ordinal).Replace("<B>", "<" + b + ">", StringComparison.Ordinal);

            var run = Roslyn512Harness.CompilesClean(source);

            Assert.Equal("a|b", (string)Roslyn512Harness.Invoke(run, "Demo.Probe", "Run")!);
        }

        /// <summary>
        ///     An arm named with <c>[MapDerivedType]</c> cannot spell an annotation (CS8970), so it takes the case as the union
        ///     declares it. Taken as the attribute spells it, the null of a <c>Holder&lt;string?&gt;</c> case went into a
        ///     <c>string</c> with no DWARF070.
        /// </summary>
        [Theory]
        [InlineData("string?", "string", true)]
        [InlineData("string?", "string?", false)]
        [InlineData("string", "string", false)]
        public void An_arm_named_explicitly_maps_the_case_as_the_union_declares_it(string value, string destination, bool reported)
        {
            var run = Roslyn512Harness.Run("""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public record class None;
                public class Holder<T> { public T Value { get; set; } = default!; }
                public class Dto { public DESTINATION Value { get; set; } = ""; }
                public union Opt<T>(T, None);
                public union Out(Dto, None);
                [DwarfMapper] public partial class M { [MapDerivedType<Holder<string>, Dto>] public partial Out Map(Opt<Holder<VALUE>> o); }
                """.Replace("DESTINATION", destination, StringComparison.Ordinal).Replace("VALUE", value, StringComparison.Ordinal));

            Assert.Equal(reported ? ["DWARF070"] : [],
                run.GeneratorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.Id));
            Assert.DoesNotContain(run.CompileDiagnostics,
                d => d.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) ?? false);
        }

        /// <summary>The same arm's target: its map returns what the target union's case holds, CS8620 otherwise.</summary>
        [Fact]
        public void An_arm_named_explicitly_returns_the_case_the_target_union_declares()
        {
            var run = Roslyn512Harness.CompilesClean("""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public record class None;
                public class Holder<T> { public T Value { get; set; } = default!; }
                public class Box<T> { public T Value { get; set; } = default!; }
                public union Opt<T>(T, None);
                public union OptDto<T>(T, None);
                [DwarfMapper] public partial class M { [MapDerivedType<Holder<string>, Box<string>>] public partial OptDto<Box<string?>> Map(Opt<Holder<string?>> o); }
                public static class Probe
                {
                    public static string? Run() => ((Box<string?>)new M().Map(new Opt<Holder<string?>>(new Holder<string?> { Value = "a" })).Value!).Value;
                }
                """);

            Assert.Equal("a", (string)Roslyn512Harness.Invoke(run, "Demo.Probe", "Run")!);
        }
    }
}
