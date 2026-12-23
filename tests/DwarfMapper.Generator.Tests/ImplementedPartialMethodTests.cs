// SPDX-License-Identifier: GPL-2.0-only

using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A partial method of a mapper can have both its halves from its author. Every partial declaration was taken for a map
    ///     to implement, and the generated file held a second body: <c>CS0757</c> (round 37, E-19). Such a method is one written
    ///     by hand, and converts what it converts.
    /// </summary>
    public class ImplementedPartialMethodTests
    {
        [Theory]
        [InlineData("public partial InDto One(In s); public partial InDto One(In s) => new() { X = 99 };", "return m.One(new In()).X + \" \" + dto.A.X + \" \" + dto.L[0].X;", "99 99 99")]
        [InlineData("private static partial string Mask(int i); private static partial string Mask(int i) => \"#\" + i;", "return dto.N;", "#7")]
        [InlineData("public partial void Into(In s, InDto d); public partial void Into(In s, InDto d) => d.X = 98;", "var d = new InDto(); m.Into(new In(), d); return d.X + \" \" + dto.A.X;", "98 1")]
        [InlineData("public partial IQueryable<InDto> Query(IQueryable<In> q); public partial IQueryable<InDto> Query(IQueryable<In> q) => q.Select(i => new InDto { X = 97 });", "return \"\" + m.Query(new[] { new In() }.AsQueryable()).First().X;", "97")]
        [InlineData("public partial void Copy(ReadOnlySpan<int> s, Span<long> d); public partial void Copy(ReadOnlySpan<int> s, Span<long> d) => d[0] = 96;", "var to = new long[1]; m.Copy(new[] { 1 }, to); return \"\" + to[0];", "96")]
        [InlineData("public partial IAsyncEnumerable<InDto>? Stream(IAsyncEnumerable<In> s); public partial IAsyncEnumerable<InDto>? Stream(IAsyncEnumerable<In> s) => null;", "return \"\" + (m.Stream(null!) is null);", "True")]
        public void A_partial_method_its_author_implements_is_not_implemented_again(string methods, string read, string expected)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit($$"""
                #nullable enable
                using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                namespace Demo;
                public class In { public int X { get; set; } = 1; }
                public class InDto { public int X { get; set; } }
                public class Src { public int N { get; set; } = 7; public In A { get; set; } = new(); public List<In> L { get; set; } = new() { new() }; }
                public class Dst { public string N { get; set; } = ""; public InDto A { get; set; } = new(); public List<InDto> L { get; set; } = new(); }
                [DwarfMapper] public partial class M { public partial Dst Map(Src s); {{methods}} }
                public static class Probe { public static string Run() { var m = new M(); var dto = m.Map(new Src()); {{read}} } }
                """);

            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Concat(errors));
            Assert.Equal(expected, assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>A property has methods too, and another generator may have to write them.</summary>
        [Fact]
        public void A_partial_property_nobody_implements_is_no_map()
        {
            const string source = """
                using DwarfMapper;
                namespace Demo;
                public class Src { public int N { get; set; } }
                public class Dst { public int N { get; set; } }
                [DwarfMapper] public partial class M { public partial Dst Map(Src s); public partial int Maps { get; set; } }
                """;

            Assert.Empty(GeneratorTestHarness.Run(source).Diagnostics);
        }
    }
}
