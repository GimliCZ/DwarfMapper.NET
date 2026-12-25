// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37, P-03. An <c>[InlineArray(n)]</c> struct declares one field, and that field is its first element. The
    ///     object map read it as the struct's only member, so a map between an inline array and another type copied
    ///     element 0 (a public field) or nothing at all (the usual private <c>_e0</c>), wherever the mapper builds an object
    ///     map, and nothing said so. Such a pair is refused (DWARF121). The same inline array on both sides of a member is
    ///     assigned as it is, a conversion the mapper declares for the pair is used, and an array, a list or a span of two
    ///     inline arrays that line up keeps the block copy, which moves every element.
    /// </summary>
    public class InlineArrayObjectMapTests
    {
        /// <summary>
        ///     One shape: the classes around the pair (none for a map of the pair itself), the mapper's attributes and
        ///     members, the statements of <c>Probe.Run</c>, which end by returning what the map produced, and - for a
        ///     map the refusal leaves alone - what that is.
        /// </summary>
        private sealed record Shape(string Containers, string Attributes, string Members, string Probe, string Expected = "1,2,3,4");

        private const string Types = """
                                     [System.Runtime.CompilerServices.InlineArray(4)] public struct SrcBuf { private int _e0; }
                                     [System.Runtime.CompilerServices.InlineArray(4)] public struct DstBuf { private int _e0; }
                                     [System.Runtime.CompilerServices.InlineArray(8)] public struct Dst8 { private int _e0; }
                                     [System.Runtime.CompilerServices.InlineArray(4)] public struct SrcPub { public int E; }
                                     [System.Runtime.CompilerServices.InlineArray(4)] public struct DstPub { public int E; }
                                     [System.Runtime.CompilerServices.InlineArray(4)] public struct SrcOp
                                     {
                                         private int _e0;
                                         public static implicit operator DstBuf(SrcOp s) { var d = new DstBuf(); for (var i = 0; i < 4; i++) d[i] = s[i]; return d; }
                                     }
                                     [System.Runtime.CompilerServices.InlineArray(2)] public struct SrcNames { private string _e0; }
                                     [System.Runtime.CompilerServices.InlineArray(2)] public struct DstNames { private string _e0; }
                                     public struct Plain { public int E; }
                                     public class Holder { public int E { get; set; } }
                                     public struct Outer { public SrcBuf Buf; }
                                     public struct OuterDto { public DstBuf Buf; }
                                     public static class Fill
                                     {
                                         public static SrcBuf Buf() { var s = new SrcBuf(); s[0] = 1; s[1] = 2; s[2] = 3; s[3] = 4; return s; }
                                         public static Outer Wrap() => new Outer { Buf = Buf() };
                                         public static SrcPub Pub() { var s = new SrcPub(); s[0] = 1; s[1] = 2; s[2] = 3; s[3] = 4; return s; }
                                         public static SrcNames Names() { var s = new SrcNames(); s[0] = "a"; s[1] = "b"; return s; }
                                         public static SrcOp Op() { var s = new SrcOp(); s[0] = 1; s[1] = 2; s[2] = 3; s[3] = 4; return s; }
                                         public static async IAsyncEnumerable<SrcBuf> Stream() { await System.Threading.Tasks.Task.CompletedTask; yield return Buf(); }
                                         public static string Show(SrcBuf d) => d[0] + "," + d[1] + "," + d[2] + "," + d[3];
                                         public static string Show(DstBuf d) => d[0] + "," + d[1] + "," + d[2] + "," + d[3];
                                         public static string Show(Dst8 d) => d[0] + "," + d[1] + "," + d[2] + "," + d[3] + "," + d[4] + "," + d[5] + "," + d[6] + "," + d[7];
                                         public static string Show(SrcPub d) => d[0] + "," + d[1] + "," + d[2] + "," + d[3];
                                         public static string Show(DstPub d) => d[0] + "," + d[1] + "," + d[2] + "," + d[3];
                                         public static string Show(DstNames d) => d[0] + "," + d[1];
                                         public static string Show(Plain d) => d.E.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                         public static string Show(Holder d) => d.E.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                     }
                                     """;

        private const string Plain = "[DwarfMapper]";
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";
        // Reverses the elements, so a map that bypassed it for the block copy would show.
        private const string DeclaredReverse = "private static DstBuf Reverse(SrcBuf s) { var d = new DstBuf(); d[0] = s[3]; d[1] = s[2]; d[2] = s[1]; d[3] = s[0]; return d; }";

        private static readonly Dictionary<string, Shape> Refused = new(StringComparer.Ordinal)
        {
            ["a declared map of the pair"] = new("", Plain, "public partial DstBuf Map(SrcBuf s);",
                "return Fill.Show(new M().Map(Fill.Buf()));"),
            ["a declared map of two inline arrays with a public field"] = new("", Plain, "public partial DstPub Map(SrcPub s);",
                "return Fill.Show(new M().Map(Fill.Pub()));"),
            ["a declared map of an inline array to itself"] = new("", Plain, "public partial SrcPub Map(SrcPub s);",
                "return Fill.Show(new M().Map(Fill.Pub()));"),
            ["a declared map from an inline array into a class"] = new("", Plain, "public partial Holder Map(SrcPub s);",
                "return Fill.Show(new M().Map(Fill.Pub()));"),
            // Its private field leaves the class's member without a source, so a map built past the refusal says so too.
            ["a declared map from an inline array with a private field into a class"] = new("", Plain,
                "public partial Holder Map(SrcBuf s);", "return Fill.Show(new M().Map(Fill.Buf()));"),
            ["[GenerateMap] of the pair"] = new("", Plain + " [GenerateMap<SrcBuf, DstBuf>]", "",
                "return Fill.Show(new M().Map(Fill.Buf()));"),
            ["an update-into map from an inline array"] = new("", Plain, "public partial void Map(SrcPub s, Holder h);",
                "var h = new Holder(); new M().Map(Fill.Pub(), h); return Fill.Show(h);"),
            ["a member"] = new(Members("SrcBuf", "DstBuf"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V);"),
            // A type's own operator comes after the object map, as for every object pair; it is not a conversion the
            // mapper declares, and the object map it loses to is refused.
            ["a member whose source type declares a conversion to the target"] = new(Members("SrcOp", "DstBuf"), Plain,
                "public partial D Map(C c);", "return Fill.Show(new M().Map(new C { V = Fill.Op() }).V);"),
            ["a member of an update-into map"] = new(Members("SrcBuf", "DstBuf"), Plain, "public partial void Map(C c, D d);",
                "var d = new D(); new M().Map(new C { V = Fill.Buf() }, d); return Fill.Show(d.V);"),
            // Three arms unwrap a Nullable<T>, one per shape; the pair inside is refused once, and nothing else is said.
            ["an optional member"] = new(Members("SrcBuf?", "DstBuf?"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V.Value);"),
            ["an optional member into a required one"] = new(Members("SrcBuf?", "DstBuf"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V);"),
            ["a required member into an optional one"] = new(Members("SrcBuf", "DstBuf?"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V.Value);"),
            ["a constructor parameter"] = new(
                "public class C { public SrcBuf V { get; set; } } public class D { public D(DstBuf v) { V = v; } public DstBuf V { get; } }",
                Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V);"),
            ["a dictionary value"] = new(Members("Dictionary<int, SrcBuf>", "Dictionary<int, DstBuf>"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new Dictionary<int, SrcBuf> { [0] = Fill.Buf() } }).V[0]);"),
            ["an array under Preserve"] = new(Members("SrcBuf[]", "DstBuf[]"), Preserve, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new[] { Fill.Buf() } }).V[0]);"),
            ["a list under Preserve"] = new(Members("List<SrcBuf>", "List<DstBuf>"), Preserve, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new List<SrcBuf> { Fill.Buf() } }).V[0]);"),
            ["an enumerable into a list"] = new(Members("IEnumerable<SrcBuf>", "List<DstBuf>"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new[] { Fill.Buf() } }).V[0]);"),
            ["an array of inline arrays of strings"] = new(Members("SrcNames[]", "DstNames[]"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new[] { Fill.Names() } }).V[0]);"),
            ["a span of two inline arrays of different lengths"] = new("", Plain,
                "public partial void Map(System.ReadOnlySpan<SrcBuf> s, System.Span<Dst8> d);",
                "var b = new Dst8[1]; new M().Map(new[] { Fill.Buf() }, b); return Fill.Show(b[0]);"),
            ["an async stream of the pair"] = new("", Plain, "public partial IAsyncEnumerable<DstBuf> Map(IAsyncEnumerable<SrcBuf> s);",
                "var e = new M().Map(Fill.Stream()).GetAsyncEnumerator(); e.MoveNextAsync().AsTask().GetAwaiter().GetResult(); return Fill.Show(e.Current);"),
            // The struct's map is built for the member; its field is the pair.
            ["a struct that holds the pair"] = new(Members("Outer", "OuterDto"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Wrap() }).V.Buf);"),
            ["an inline array into a plain struct"] = new(Members("SrcPub", "Plain"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Pub() }).V);"),
            ["a plain struct into an inline array"] = new(Members("Plain", "DstPub"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new Plain { E = 1 } }).V);"),
            // With a private field the projection was already refused (DWARF028, "no writable members"); a public one
            // projected element 0.
            ["a projection member"] = new(Members("SrcPub", "DstPub"), Plain, "public partial IQueryable<D> Project(IQueryable<C> q);",
                "return Fill.Show(new M().Project(new[] { new C { V = Fill.Pub() } }.AsQueryable()).First().V);"),
            ["a projection of the pair"] = new("", Plain, "public partial IQueryable<DstPub> Project(IQueryable<SrcPub> q);",
                "return Fill.Show(new M().Project(new[] { Fill.Pub() }.AsQueryable()).First());"),
        };

        private static readonly Dictionary<string, Shape> Kept = new(StringComparer.Ordinal)
        {
            ["the same inline array on both sides"] = new(Members("SrcBuf", "SrcBuf"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V);"),
            ["a conversion the mapper declares for the pair"] = new(Members("SrcBuf", "DstBuf"), Plain,
                "public partial D Map(C c); " + DeclaredReverse,
                "return Fill.Show(new M().Map(new C { V = Fill.Buf() }).V);", "4,3,2,1"),
            ["an array with a conversion the mapper declares for the pair"] = new(Members("SrcBuf[]", "DstBuf[]"), Plain,
                "public partial D Map(C c); " + DeclaredReverse,
                "return Fill.Show(new M().Map(new C { V = new[] { Fill.Buf() } }).V[0]);", "4,3,2,1"),
            ["an array of the pair"] = new(Members("SrcBuf[]", "DstBuf[]"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new[] { Fill.Buf() } }).V[0]);"),
            ["a list of the pair"] = new(Members("List<SrcBuf>", "List<DstBuf>"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new List<SrcBuf> { Fill.Buf() } }).V[0]);"),
            // The block copy of the outer struct moves the inner inline array whole; no element map is built.
            ["an array of structs that hold the pair"] = new(Members("Outer[]", "OuterDto[]"), Plain, "public partial D Map(C c);",
                "return Fill.Show(new M().Map(new C { V = new[] { Fill.Wrap() } }).V[0].Buf);"),
            ["a declared map of arrays of the pair"] = new("", Plain, "public partial DstBuf[] Map(SrcBuf[] s);",
                "return Fill.Show(new M().Map(new[] { Fill.Buf() })[0]);"),
            ["a span of the pair"] = new("", Plain, "public partial void Map(System.ReadOnlySpan<SrcBuf> s, System.Span<DstBuf> d);",
                "var b = new DstBuf[1]; new M().Map(new[] { Fill.Buf() }, b); return Fill.Show(b[0]);"),
            ["a span with a conversion the mapper declares for the pair"] = new("", Plain,
                "public partial void Map(System.ReadOnlySpan<SrcBuf> s, System.Span<DstBuf> d); " + DeclaredReverse,
                "var b = new DstBuf[1]; new M().Map(new[] { Fill.Buf() }, b); return Fill.Show(b[0]);", "4,3,2,1"),
        };

        /// <summary>
        ///     With auto-nesting off no object map is built for any struct pair, so there is nothing for DWARF121 to refuse:
        ///     the pair is DWARF005, as every other struct pair is.
        /// </summary>
        private static readonly Dictionary<string, Shape> WithoutAutoNest = new(StringComparer.Ordinal)
        {
            ["an optional member"] = new(Members("SrcBuf?", "DstBuf?"), "[DwarfMapper(AutoNest = false)]", "public partial D Map(C c);", "return \"\";"),
            ["a span"] = new("", "[DwarfMapper(AutoNest = false)]",
                "public partial void Map(System.ReadOnlySpan<SrcBuf> s, System.Span<DstBuf> d);", "return \"\";"),
        };

        /// <summary>The <c>[MapTo]</c> registry builds its own object maps; each shape is one source after <see cref="Types" />.</summary>
        private static readonly Dictionary<string, string> RegistryRefused = new(StringComparer.Ordinal)
        {
            ["a member"] = "[MapTo(typeof(D))] public class C { public SrcBuf V { get; set; } } public class D { public DstBuf V { get; set; } }",
            ["an array member"] = "[MapTo(typeof(D))] public class C { public SrcBuf[] V { get; set; } } public class D { public DstBuf[] V { get; set; } }",
            ["the type itself"] = "[MapTo(typeof(DstPub))] [System.Runtime.CompilerServices.InlineArray(4)] public struct SrcOwn { public int E; }",
            // As above for the class model: a plan built past the refusal would find no source for Holder.E.
            ["the type itself, with a private field, into a class"] =
                "[MapTo(typeof(Holder))] [System.Runtime.CompilerServices.InlineArray(4)] public struct SrcHidden { private int _e0; }",
        };

        public static TheoryData<string> RefusedShapes()
        {
            return new TheoryData<string>(Refused.Keys);
        }

        public static TheoryData<string> KeptShapes()
        {
            return new TheoryData<string>(Kept.Keys);
        }

        public static TheoryData<string> RegistryShapes()
        {
            return new TheoryData<string>(RegistryRefused.Keys);
        }

        public static TheoryData<string> WithoutAutoNestShapes()
        {
            return new TheoryData<string>(WithoutAutoNest.Keys);
        }

        [Theory]
        [MemberData(nameof(WithoutAutoNestShapes))]
        public void Without_auto_nesting_the_pair_is_refused_as_any_struct_pair_is(string shape)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(WithoutAutoNest[shape]));
            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF005", StringComparison.Ordinal));
            Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "DWARF121", StringComparison.Ordinal));
        }

        /// <summary>
        ///     Refused with one explained error. Where it is missing, the message says what the map produced instead,
        ///     which before round 37 was a clean build that kept element 0 or nothing.
        /// </summary>
        [Theory]
        [MemberData(nameof(RefusedShapes))]
        public void A_map_between_an_inline_array_and_another_type_is_refused(string shape)
        {
            var (diagnostics, _, assembly, _) = GeneratorTestHarness.RunAndEmit(Source(Refused[shape]));
            var hits = diagnostics.Where(d => string.Equals(d.Id, "DWARF121", StringComparison.Ordinal)).ToList();
            Assert.True(hits.Count > 0,
                shape + ": no DWARF121; the generator reported [" + string.Join(", ", diagnostics.Select(d => d.Id)) + "] and the map " +
                (assembly is null ? "did not compile" : "returned '" + Probe(assembly) + "'"));
            Assert.All(hits, d => Assert.Contains("is an [InlineArray(", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            Assert.All(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error),
                d => Assert.Equal("DWARF121", d.Id));
        }

        /// <summary>What the refusal leaves alone keeps every element.</summary>
        [Theory]
        [MemberData(nameof(KeptShapes))]
        public void A_map_the_refusal_leaves_alone_keeps_every_element(string shape)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Source(Kept[shape]));
            Assert.True(assembly is not null,
                shape + ": did not compile:\n  " + string.Join("\n  ", errors.Concat(diagnostics)));
            Assert.Equal(Kept[shape].Expected, Probe(assembly));
        }

        /// <summary>The <c>[MapTo]</c> registry refuses the pair the same way, in its nested helpers and at its own target.</summary>
        [Theory]
        [MemberData(nameof(RegistryShapes))]
        public void A_MapTo_map_between_an_inline_array_and_another_type_is_refused(string shape)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(
                "using System.Collections.Generic;\nusing DwarfMapper;\nnamespace Demo;\n" + Types + "\n" + RegistryRefused[shape]);
            var hits = diagnostics.Where(d => string.Equals(d.Id, "DWARF121", StringComparison.Ordinal)).ToList();
            Assert.True(hits.Count > 0,
                shape + ": no DWARF121; the registry reported [" + string.Join(", ", diagnostics.Select(d => d.Id)) + "] and built:\n  " +
                string.Join("\n  ", generated.Split('\n').Where(l => l.Contains("new global::Demo.", StringComparison.Ordinal)).Select(l => l.Trim())));
            Assert.All(hits, d => Assert.Contains("is an [InlineArray(", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            Assert.All(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error),
                d => Assert.Equal("DWARF121", d.Id));
        }

        private const string Body =
            " struct: its one declared field is its first element, so an object map would reach element 0 at most (none at " +
            "all when that field is private) and never the rest. ";

        /// <summary>
        ///     The whole message, for each of the three remedies and for an inline array on the destination side only: it
        ///     names the pair, says which side is the inline array and how long it is, and what to do instead.
        /// </summary>
        [Theory]
        [InlineData("a member",
            "'V' maps 'Demo.SrcBuf' to 'Demo.DstBuf', and 'Demo.SrcBuf' is an [InlineArray(4)]" + Body +
            "Convert it yourself - a method of the mapper that takes the one type and returns the other is used wherever " +
            "the pair appears, and [MapProperty(Use = nameof(...))] names one for a single member - or keep one inline " +
            "array type on both sides of a member, which is copied as-is")]
        [InlineData("[GenerateMap] of the pair",
            "'[GenerateMap<Demo.SrcBuf, Demo.DstBuf>]' maps 'Demo.SrcBuf' to 'Demo.DstBuf', and 'Demo.SrcBuf' is an [InlineArray(4)]" + Body +
            "Convert it yourself - a method of the mapper that takes the one type and returns the other is used wherever " +
            "the pair appears, and [MapProperty(Use = nameof(...))] names one for a single member - or keep one inline " +
            "array type on both sides of a member, which is copied as-is")]
        [InlineData("a plain struct into an inline array",
            "'V' maps 'Demo.Plain' to 'Demo.DstPub', and 'Demo.DstPub' is an [InlineArray(4)]" + Body +
            "Convert it yourself - a method of the mapper that takes the one type and returns the other is used wherever " +
            "the pair appears, and [MapProperty(Use = nameof(...))] names one for a single member - or keep one inline " +
            "array type on both sides of a member, which is copied as-is")]
        [InlineData("a projection member",
            "'V' maps 'Demo.SrcPub' to 'Demo.DstPub', and 'Demo.SrcPub' is an [InlineArray(4)]" + Body +
            "Keep one inline array type on both sides of the member, which is projected as-is, or project the source " +
            "type and convert it after the query with a method of the mapper that takes the one type and returns the other")]
        public void The_refusal_names_the_inline_array_and_what_to_do_instead(string shape, string expected)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(Refused[shape]));
            var hit = Assert.Single(diagnostics, d => string.Equals(d.Id, "DWARF121", StringComparison.Ordinal));
            Assert.Equal(expected, hit.GetMessage(CultureInfo.InvariantCulture));
        }

        /// <summary>
        ///     The registry's remedy: it reads no conversion method, so the advice is the class model. At a member the
        ///     subject is the member; at the registry's own target it is the attribute that asked for the map.
        /// </summary>
        [Theory]
        [InlineData("a member", "'V' maps 'Demo.SrcBuf' to 'Demo.DstBuf', and 'Demo.SrcBuf'")]
        [InlineData("the type itself", "'[MapTo(typeof(Demo.DstPub))]' maps 'Demo.SrcOwn' to 'Demo.DstPub', and 'Demo.SrcOwn'")]
        public void The_MapTo_refusal_points_at_the_class_model(string shape, string subject)
        {
            var (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource(
                "using System.Collections.Generic;\nusing DwarfMapper;\nnamespace Demo;\n" + Types + "\n" + RegistryRefused[shape]);
            var hit = Assert.Single(diagnostics, d => string.Equals(d.Id, "DWARF121", StringComparison.Ordinal));
            Assert.Equal(
                subject + " is an [InlineArray(4)]" + Body +
                "Map the pair in a [DwarfMapper] class, where a method you write for it converts it, or keep one inline array " +
                "type on both sides of the member, which is copied as-is",
                hit.GetMessage(CultureInfo.InvariantCulture));
        }

        /// <summary>
        ///     A refused target withholds its source's other targets, as every refusal in the registry's target loop does:
        ///     a source's extensions are emitted whole or not at all. The second run is the control - the same source
        ///     without the inline array target does get its extension.
        /// </summary>
        [Fact]
        public void A_refused_MapTo_target_withholds_the_other_targets_of_its_source()
        {
            const string Prefix = "using System.Collections.Generic;\nusing DwarfMapper;\nnamespace Demo;\n" + Types + "\n";
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(
                Prefix + "[MapTo(typeof(DstPub), typeof(Holder))] public class Both { public int E { get; set; } }");
            Assert.Contains(diagnostics, d => string.Equals(d.Id, "DWARF121", StringComparison.Ordinal));
            Assert.DoesNotContain("ToHolder", generated, StringComparison.Ordinal);

            var (_, control) = GeneratorTestHarness.RunMapToWithSource(
                Prefix + "[MapTo(typeof(Holder))] public class Both { public int E { get; set; } }");
            Assert.Contains("ToHolder", control, StringComparison.Ordinal);
        }

        private static string Members(string src, string dst)
        {
            return $"public class C {{ public {src} V {{ get; set; }} }} public class D {{ public {dst} V {{ get; set; }} }}";
        }

        private static string Probe(Assembly assembly)
        {
            var run = assembly.GetType("Demo.Probe")?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(run);
            return run.Invoke(null, null) as string ?? "<null>";
        }

        private static string Source(Shape shape)
        {
            return $$"""
                     using System.Collections.Generic;
                     using System.Linq;
                     using DwarfMapper;
                     namespace Demo;
                     {{Types}}
                     {{shape.Containers}}
                     {{shape.Attributes}} public partial class M { {{shape.Members}} }
                     public static class Probe
                     {
                         public static string Run()
                         {
                             {{shape.Probe}}
                         }
                     }
                     """;
        }
    }
}
