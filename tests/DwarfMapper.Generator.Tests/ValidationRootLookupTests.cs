// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What a <c>[DwarfMapperValidationRoot]</c> takes for provided (round 37, R-05). It compared the types of a call with the
    ///     provided pairs word for word, while the registry looks a collection up under its interfaces as well, which is how the
    ///     collection shapes of every object map are found. So the documented <c>mapper.Map&lt;ICollection&lt;Dst&gt;&gt;(list)</c>
    ///     was an error in the build (DWARF061), <c>DwarfMap.Validate()</c> refused to start for it, and the call itself worked.
    /// </summary>
    public class ValidationRootLookupTests
    {
        private const string Types = """
                                     public interface IDoc { int V { get; } }
                                     public class Doc : IDoc { public int V { get; set; } = 7; }
                                     public class Sub : Doc { public int Extra { get; set; } }
                                     public class Cat { public int V { get; set; } }
                                     public class Docs : List<Doc> { }
                                     public class Both : List<Sub>, IEnumerable<Doc> { IEnumerator<Doc> IEnumerable<Doc>.GetEnumerator() => GetEnumerator(); }
                                     public class Node : List<Node> { }
                                     public interface IBasket : IEnumerable<int> { int V { get; } }
                                     public class Basket : List<int>, IBasket { public int V { get; set; } = 7; }
                                     public class Gift : Basket { public int Extra { get; set; } }
                                     public struct Point { public int V { get; set; } }
                                     public class Model { public int V { get; set; } }

                                     """;

        private const string One = "[DwarfMapper][GenerateMap<Doc, Model>] public partial class M { }";

        private const string Provides = "public partial class M { [ProvidesMap] public static ";

        private static string Program(string maps, string argument, string value, string destination, string call = "Map<@>(Argument!)")
        {
            return $$"""
                     using System.Collections.Generic; using System.Collections.Immutable; using System.Collections.ObjectModel; using System.Linq; using DwarfMapper; using Microsoft.Extensions.DependencyInjection;
                     [assembly: DwarfMapperValidationRoot]
                     namespace Demo;
                     {{Types}}{{maps}}
                     public static class Probe
                     {
                         private static {{argument}} Argument => {{value}};
                         public static string Run()
                         {
                             string start;
                             try { start = new ServiceCollection().ValidateDwarfMaps() is null ? "loses the services" : "starts"; } catch (DwarfMapValidationException) { start = "does not start"; }
                             try { return start + (DwarfMapperFacade.Instance.{{call.Replace("@", destination, StringComparison.Ordinal)}} is null ? ", null" : ", maps"); } catch (DwarfMapMissingException) { return start + ", throws"; }
                         }
                     }
                     """;
        }

        private static IEnumerable<string> Missing(IEnumerable<Diagnostic> diagnostics)
        {
            return diagnostics.Where(d => d.Id == "DWARF061").Select(d => d.GetMessage(CultureInfo.InvariantCulture));
        }

        [Theory]
        [InlineData(One, "Doc", "new()", "Model")]
        [InlineData(One, "IEnumerable<Doc>", "new List<Doc>()", "ICollection<Model>")]
        [InlineData(One, "List<Doc>", "new()", "ICollection<Model>")]
        [InlineData(One, "List<Doc>", "new()", "List<Model>")]
        [InlineData(One, "List<Doc>", "new()", "IEnumerable<Model>")]
        [InlineData(One, "List<Doc>", "new()", "IReadOnlyList<Model>")]
        [InlineData(One, "List<Doc>", "new()", "IReadOnlyCollection<Model>")]
        [InlineData(One, "Doc[]", "new Doc[] { new() }", "Model[]")]
        [InlineData(One, "HashSet<Doc>", "new()", "List<Model>")]
        [InlineData(One, "IReadOnlyList<Doc>", "new List<Doc>()", "List<Model>")]
        [InlineData(One, "ImmutableArray<Doc>", "ImmutableArray.Create(new Doc())", "List<Model>")]
        [InlineData(One, "ImmutableArray<Doc>?", "ImmutableArray.Create(new Doc())", "List<Model>")]
        [InlineData(One, "Docs", "new()", "List<Model>")]
        [InlineData("[DwarfMapper][GenerateMap<Doc, Model>][GenerateMap<Cat, Model>] public partial class M { }", "List<Doc>", "new()", "List<Model>")]
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>] public partial class M { }", "List<Sub>", "new()", "List<Model>")]
        [InlineData("[DwarfMapper(RegisterCollectionShapes = false)] public partial class M { public partial List<Model> All(List<Doc> d); }", "Docs", "new()", "List<Model>")]
        [InlineData("[DwarfMapper(RegisterCollectionShapes = false)] public partial class M { public partial List<Model> All(IReadOnlyCollection<Doc> d); }", "List<Doc>", "new()", "List<Model>")]
        [InlineData("[DwarfMapper][GenerateMap<Point, Model>] public partial class M { }", "Point?", "new Point()", "Model")]
        // The registry does not take a Sub[] for the Doc[] it is as well.
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>]" + Provides + "List<Model> All(Doc[] d) => new(); }", "Sub[]", "new Sub[0]", "List<Model>")]
        // Neither of these second maps takes the list: an IList<Sub> is no IList<Doc>, and a value is no object before it is boxed.
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>] public partial class M { [ProvidesMap] public static List<Model> All(IList<Doc> d) => new(); }", "List<Sub>", "new()", "List<Model>")]
        [InlineData("[DwarfMapper][GenerateMap<Point, Model>] public partial class M { [ProvidesMap] public static List<Model> All(IEnumerable<object> d) => new(); }", "List<Point>", "new()", "List<Model>")]
        [InlineData("[DwarfMapper] public partial class M { [ProvidesMap] public static Model Provide(Doc d) => new() { V = d.V }; }", "Doc", "new()", "Model")]
        [InlineData("[DwarfMapper] public partial class M { [ProvidesMap] public static Model Provide(IEnumerable<Doc> d) => new() { V = d.Count() }; }", "Doc[]", "new Doc[0]", "Model")]
        // A collection of .NET's has nothing of its own to lose, whatever is made of it, and in a collection of .NET's there is no place for more.
        [InlineData("[DwarfMapper]" + Provides + "Model Provide(Collection<Doc> d) => new(); }", "ObservableCollection<Doc>", "new()", "Model")]
        [InlineData("[DwarfMapper]" + Provides + "Model[] Provide(Basket b) => new Model[0]; }", "Gift", "new()", "Model[]")]
        [InlineData("[DwarfMapper]" + Provides + "List<Model> Provide(IBasket b) => new(); }", "Gift", "new()", "List<Model>")]
        // One that enumerates two types has a map for either, and one that holds itself is of no end of types.
        [InlineData("[DwarfMapper][GenerateMap<Doc, Model>] public partial class M { }", "Both", "new()", "List<Model>")]
        [InlineData("[DwarfMapper]" + Provides + "List<Model> Provide(IEnumerable<Node> d) => new(); }", "Node", "new()", "List<Model>")]
        public void What_the_registry_finds_without_a_loss_is_provided(string maps, string argument, string value, string destination)
        {
            foreach (var call in new[] { "Map<@>(Argument!)", $"Map<{argument}, @>(Argument!)" })
            {
                var source = Program(maps, argument, value, destination, call);

                Assert.Empty(Missing(GeneratorTestHarness.Run(source).Diagnostics));
                Assert.Equal("starts, maps", GeneratorTestHarness.RunProbe(source));
            }
        }

        [Theory]
        // Nothing of the kind is registered.
        [InlineData(One, "List<Doc>", "new()", "HashSet<Model>", "throws")]
        [InlineData("[DwarfMapper(RegisterCollectionShapes = false)][GenerateMap<Doc, Model>] public partial class M { }", "List<Doc>", "new()", "List<Model>", "throws")]
        [InlineData("public partial class Holder { [DwarfMapper][GenerateMap<Doc, Model>] private partial class M { } }", "Doc", "new()", "Model", "throws")]
        // The map of the base type or of the interface would take the value and leave out what only its own type has.
        [InlineData(One, "Sub", "new()", "Model", "maps")]
        [InlineData("[DwarfMapper][GenerateMap<IDoc, Model>] public partial class M { }", "Doc", "new()", "Model", "maps")]
        [InlineData(One, "List<Sub>", "new()", "List<Model>", "maps")]
        [InlineData(One, "Sub[]", "new Sub[0]", "Model[]", "maps")]
        [InlineData("[DwarfMapper]" + Provides + "List<Model> Provide(Doc d) => new(); }", "Sub", "new()", "List<Model>", "maps")]
        // A value of the type may be anything that derives from it.
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>] public partial class M { }", "Doc", "new Sub()", "Model", "maps")]
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>] public partial class M { }", "List<Doc>", "new()", "List<Model>", "throws")]
        // Two maps take the value, and the registry chooses none.
        [InlineData("[DwarfMapper] public partial class M { public partial Model One(Doc d); public partial List<Model> All(IReadOnlyList<Doc> d); }", "List<Doc>", "new()", "List<Model>", "throws")]
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>][GenerateMap<Doc, Model>] public partial class M { }", "List<Sub>", "new()", "List<Model>", "throws")]
        [InlineData("[DwarfMapper][GenerateMap<Doc, Model>][GenerateMap<IDoc, Model>] public partial class M { }", "Doc[]", "new Doc[0]", "List<Model>", "throws")]
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>] public partial class M { [ProvidesMap] public static List<Model> All(IReadOnlyList<Doc> d) => new(); }", "IReadOnlyList<Sub>", "new List<Sub>()", "List<Model>", "throws")]
        // An array takes part in it with every interface it has, and an element with every type it is of.
        [InlineData("[DwarfMapper][GenerateMap<Sub, Model>]" + Provides + "List<Model> All(IList<Doc> d) => new(); }", "Sub[]", "new Sub[0]", "List<Model>", "throws")]
        [InlineData("[DwarfMapper][GenerateMap<IDoc, Model>]" + Provides + "List<Model> All(IEnumerable<object> d) => new(); }", "List<IDoc>", "new()", "List<Model>", "throws")]
        [InlineData("[DwarfMapper]" + Provides + "Model A(IEnumerable<Sub[]> d) => new(); [ProvidesMap] public static Model B(IEnumerable<Doc[]> d) => new(); }", "List<Sub[]>", "new()", "Model", "throws")]
        [InlineData("[DwarfMapper]" + Provides + "Model A(IEnumerable<Sub[]> d) => new(); [ProvidesMap] public static Model B(IList<ICollection<Doc>> d) => new(); }", "Sub[][]", "new Sub[0][]", "Model", "throws")]
        [InlineData("[DwarfMapper]" + Provides + "Model A(IEnumerable<Sub[,]> d) => new(); [ProvidesMap] public static Model B(IEnumerable<Doc[,]> d) => new(); }", "List<Sub[,]>", "new()", "Model", "throws")]
        [InlineData("[DwarfMapper]" + Provides + "Model A(IEnumerable<List<Sub>> d) => new(); [ProvidesMap] public static Model B(IEnumerable<IEnumerable<Doc>> d) => new(); }", "List<List<Sub>>", "new()", "Model", "throws")]
        // One that is an object besides: its elements are not all there is of it.
        [InlineData("[DwarfMapper]" + Provides + "Model Provide(Basket b) => new(); }", "Gift", "new()", "Model", "maps")]
        [InlineData("[DwarfMapper]" + Provides + "Model Provide(IBasket b) => new(); }", "Gift", "new()", "Model", "maps")]
        [InlineData("[DwarfMapper]" + Provides + "Model Provide(IEnumerable<int> b) => new(); }", "Gift", "new()", "Model", "maps")]
        [InlineData("[DwarfMapper]" + Provides + "Docs Provide(Basket b) => new(); }", "Gift", "new()", "Docs", "maps")]
        [InlineData("[DwarfMapper]" + Provides + "string Provide(Basket b) => string.Empty; }", "Gift", "new()", "string", "maps")]
        public void What_it_does_not_find_or_finds_with_a_loss_is_reported(string maps, string argument, string value, string destination, string call)
        {
            var source = Program(maps, argument, value, destination);

            Assert.Single(Missing(GeneratorTestHarness.Run(source).Diagnostics));
            Assert.Equal("does not start, " + call, GeneratorTestHarness.RunProbe(source));
        }

        /// <summary>A mapper with an error is not written, so it registers nothing either, and what calls for its map finds none.</summary>
        [Fact]
        public void A_map_that_is_withheld_is_not_provided()
        {
            var source = Program("public class Coded { public System.Guid V { get; set; } } [DwarfMapper][GenerateMap<Doc, Coded>] public partial class M { }", "Doc", "new()", "Coded");

            Assert.Equal(["DWARF005", "DWARF061"], GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal));
        }

        [Fact]
        public void A_value_passed_as_its_base_type_says_that_the_map_of_the_base_is_meant()
        {
            var source = Program(One, "Sub", "new()", "Model", "Map<@>((Doc)Argument)");

            Assert.Empty(Missing(GeneratorTestHarness.Run(source).Diagnostics));
            Assert.Equal("starts, maps", GeneratorTestHarness.RunProbe(source));
        }

        [Fact]
        public void Two_destinations_of_one_source_are_two_maps()
        {
            var source = Program(One, "List<Doc>", "new()", "HashSet<Model>", "Map<@>(Argument) is null || DwarfMapperFacade.Instance.Map<Queue<Model>>(Argument)");

            Assert.Equal(2, Missing(GeneratorTestHarness.Run(source).Diagnostics).Count());
        }

        // ── More than one assembly ───────────────────────────────────────────────────────────────────────

        private const string Provider = """
                                        using System.Collections.Generic; using DwarfMapper;
                                        namespace Prov;
                                        public class Doc { public int V { get; set; } }
                                        public class Model { public int V { get; set; } }
                                        """;

        private const string Mapper = "[DwarfMapper][GenerateMap<Doc, Model>] public partial class M { }";

        private static PortableExecutableReference Compile(string name, string source, params MetadataReference[] references)
        {
            CSharpGeneratorDriver.Create(new DwarfGenerator()).RunGeneratorsAndUpdateCompilation(
                GeneratorTestHarness.BuildCompilation(name, source).AddReferences(references), out var output, out _);
            using var stream = new MemoryStream();
            var result = output.Emit(stream);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return MetadataReference.CreateFromImage(stream.ToArray());
        }

        private static (ImmutableArray<Diagnostic> Diagnostics, string Validate) Root(string source, params MetadataReference[] references)
        {
            var driver = CSharpGeneratorDriver.Create(new DwarfGenerator()).RunGeneratorsAndUpdateCompilation(
                GeneratorTestHarness.BuildCompilation("Root", "[assembly: DwarfMapper.DwarfMapperValidationRoot]\n" + source).AddReferences(references), out _, out var diagnostics);
            return (diagnostics, driver.GetRunResult().Results[0].GeneratedSources.SingleOrDefault(s => s.HintName == "DwarfMapper.Validate.g.cs").SourceText?.ToString() ?? "");
        }

        private const string ListCall = "public class Use { public System.Collections.Generic.ICollection<Prov.Model> Convert(DwarfMapper.IDwarfMapper m, System.Collections.Generic.List<Prov.Doc> d) => m.Map<System.Collections.Generic.ICollection<Prov.Model>>(d); }";

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_list_is_provided_by_the_shapes_in_the_manifest_of_another_assembly(bool consumedByTheRoot)
        {
            var provider = Compile("Prov", Provider + Mapper);
            var (diagnostics, validate) = consumedByTheRoot
                ? Root(ListCall, provider)
                : Root("", provider, Compile("Consumer", ListCall, provider));

            Assert.Empty(Missing(diagnostics));
            // The start checks the entry that serves the call, and names the call where it is missing.
            Assert.Contains(
                "if (!global::DwarfMapper.DwarfMapperRegistry.IsProvided(typeof(global::System.Collections.Generic.IEnumerable<global::Prov.Doc>), " +
                "typeof(global::System.Collections.Generic.ICollection<global::Prov.Model>))) __missing.Add(\"global::System.Collections.Generic.List<global::Prov.Doc> -> " +
                "global::System.Collections.Generic.ICollection<global::Prov.Model>\");",
                validate, StringComparison.Ordinal);
        }

        [Fact]
        public void A_list_that_no_assembly_provides_is_reported_by_the_types_of_the_call()
        {
            // Once, though the root and another assembly both call for it.
            var provider = Compile("Prov", Provider);
            var (diagnostics, validate) = Root(ListCall, provider, Compile("Consumer", ListCall, provider));

            Assert.Contains("'global::System.Collections.Generic.List<global::Prov.Doc>' -> 'global::System.Collections.Generic.ICollection<global::Prov.Model>'",
                Assert.Single(Missing(diagnostics)), StringComparison.Ordinal);
            Assert.Contains("IsProvided(typeof(global::System.Collections.Generic.List<global::Prov.Doc>), ", validate, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("[DwarfMapper.DwarfMapper][DwarfMapper.GenerateMap<Prov.Doc, Prov.Model>] public partial class Own { }")]
        [InlineData("[DwarfMapper.DwarfMapper] public partial class Own { [DwarfMapper.ProvidesMap] public static Prov.Model Provide(Prov.Doc d) => new(); }")]
        public void A_pair_that_the_root_and_another_assembly_provide_is_reported_once(string own)
        {
            // Once for the pair, and not again for each of its collection shapes. The two are one map to the lookup.
            var (diagnostics, _) = Root(own + ListCall, Compile("Prov", Provider + Mapper));

            Assert.Empty(Missing(diagnostics));
            Assert.Contains("'global::Prov.Doc' -> 'global::Prov.Model'",
                Assert.Single(diagnostics, d => d.Id == "DWARF063").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }
}
