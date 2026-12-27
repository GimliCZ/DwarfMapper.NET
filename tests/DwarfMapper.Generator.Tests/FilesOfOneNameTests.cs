// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using DwarfMapper.Generator.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Two generated files that would have one name (round 37, M-71 and M-93). Roslyn compares the names without regard to case
    ///     and ends a generator that adds the second one (CS8785, a warning): no mapper of the project was generated, for code that
    ///     is in order. A type whose attribute stands on two of its parts is one type and gets one file with the maps of all parts;
    ///     mappers whose names differ by case alone get files that are told apart; and two types whose maps would be made in one and
    ///     the same class are told so (DWARF057), with everything else generated.
    /// </summary>
    public class FilesOfOneNameTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     using DwarfMapper.Extensions;
                                     namespace Demo;
                                     public class Town { public int Number { get; set; } = 7; }
                                     public class City { public int Number { get; set; } = 8; }
                                     public class TownDto { public int Number { get; set; } }
                                     public class CityDto { public int Number { get; set; } }
                                     [DwarfMapper] public partial class Beside { public partial TownDto Map(Town town); }

                                     """;

        // What stands beside the shape in question: a generator that ended would have nothing for it.
        private const string AndBeside = " + \"|\" + new Beside().Map(new Town()).Number";

        private static string Probe(string read)
        {
            return $"public static class Probe {{ public static string Run() => \"\" + ({read}){AndBeside}; }}";
        }

        [Theory]
        [InlineData("[MapTo], a target on each part",
            "[MapTo(typeof(TownDto))] public partial class Spot { public int Number { get; set; } = 1; } [MapTo(typeof(CityDto))] public partial class Spot { }",
            "new Spot().ToTownDto().Number + new Spot().ToCityDto().Number", "2|7")]
        [InlineData("[MapTo], a name for each target",
            "[MapTo(typeof(TownDto))] public partial class Spot { [MapProperty(\"Number\")] [MapProperty(\"Digits\")] public int Count { get; set; } = 1; } [MapTo(typeof(Digit))] public partial class Spot { } public class Digit { public int Digits { get; set; } }",
            "new Spot().ToTownDto().Number + new Spot().ToDigit().Digits", "2|7")]
        [InlineData("[GenerateMap], a pair on each part",
            "[GenerateMap<Town, Spot>] public partial class Spot { public int Number { get; set; } } [GenerateMap<City, Spot>] public partial class Spot { }",
            "new Town().ToSpot().Number + new City().ToSpot().Number", "15|7")]
        [InlineData("[GenerateMap] of a mapper, a pair on each part",
            "[DwarfMapper] [GenerateMap<Town, CityDto>] public partial class M { } [GenerateMap<City, CityDto>] public partial class M { }",
            "new M().Map(new Town()).Number + new M().Map(new City()).Number", "15|7")]
        public void The_parts_of_a_type_are_one_type(string what, string code, string read, string expected)
        {
            Assert.Equal((what, expected), (what, GeneratorTestHarness.RunProbe(Types + code + Probe(read))));
        }

        [Fact]
        public void A_target_that_both_parts_name_is_reported_as_one_that_a_part_names_twice()
        {
            var onOnePart = GeneratorTestHarness.RunMapTo(Types + "[MapTo(typeof(TownDto))] [MapTo(typeof(TownDto))] public partial class Spot { public int Number { get; set; } } public partial class Spot { }");
            var onBoth = GeneratorTestHarness.RunMapTo(Types + "[MapTo(typeof(TownDto))] public partial class Spot { public int Number { get; set; } } [MapTo(typeof(TownDto))] public partial class Spot { }");

            Assert.Equal("DWARFR08", Assert.Single(onOnePart).Id);
            Assert.Equal(Assert.Single(onOnePart).GetMessage(CultureInfo.InvariantCulture), Assert.Single(onBoth).GetMessage(CultureInfo.InvariantCulture));
        }

        [Theory]
        [InlineData("two mappers",
            "[DwarfMapper] public partial class CityMap { public partial CityDto Map(City city); } [DwarfMapper] public partial class Citymap { public partial TownDto Map(City city); }",
            "new CityMap().Map(new City()).Number + new Citymap().Map(new City()).Number", "16|7")]
        [InlineData("three mappers",
            "[DwarfMapper] public partial class CityMap { public partial CityDto Map(City city); } [DwarfMapper] public partial class Citymap { public partial TownDto Map(City city); } " +
            "[DwarfMapper] public partial class CITYMAP { public partial CityDto Map(Town town); }",
            "new CityMap().Map(new City()).Number + new Citymap().Map(new City()).Number + new CITYMAP().Map(new Town()).Number", "23|7")]
        [InlineData("two mappers in classes of two spellings",
            "public partial class One { [DwarfMapper] public partial class M { public partial CityDto Map(City city); } } public partial class ONE { [DwarfMapper] public partial class M { public partial TownDto Map(City city); } }",
            "new One.M().Map(new City()).Number + new ONE.M().Map(new City()).Number", "16|7")]
        [InlineData("two types with their maps",
            "[GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } [GenerateMap<Town, SPOT>] public class SPOT { public int Number { get; set; } }",
            "new Town().ToSpot().Number + new Town().ToSPOT().Number", "14|7")]
        [InlineData("a mapper and a type with its map",
            "[GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } [DwarfMapper] public partial class Spotmapper { public partial CityDto Map(City city); }",
            "new Town().ToSpot().Number + new Spotmapper().Map(new City()).Number", "15|7")]
        public void Names_that_differ_by_case_alone_are_two_names(string what, string code, string read, string expected)
        {
            Assert.Equal((what, expected), (what, GeneratorTestHarness.RunProbe(Types + code + Probe(read))));
        }

        [Theory]
        [InlineData("Interceptors")]
        [InlineData("AmbientRegistration")]
        [InlineData("ambientregistration")]
        public void A_mapper_may_be_called_as_a_file_of_the_assembly_is(string name)
        {
            // The files that are written once for an assembly are called DwarfMapper.<What>.
            var code = $"namespace DwarfMapper {{ [DwarfMapper] public partial class {name} {{ public partial Demo.CityDto Map(Demo.City city); }} }}";

            Assert.Equal("8|7", GeneratorTestHarness.RunProbe(Types.Replace("namespace Demo;", "namespace Demo {", StringComparison.Ordinal) + Probe($"new DwarfMapper.{name}().Map(new City()).Number") + "} " + code));
        }

        [Theory]
        [InlineData("two",
            "public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }\n" +
            "public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }",
            "0: One.Spot, Two.Spot", "1: Two.Spot, One.Spot")]
        [InlineData("three, in another order than that of their names",
            "public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }\n" +
            "public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }\n" +
            "public class Six { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }",
            "0: Two.Spot, One.Spot, Six.Spot", "1: One.Spot, Six.Spot, Two.Spot", "2: Six.Spot, One.Spot, Two.Spot")]
        [InlineData("three, one of them in no class",
            "public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }\n" +
            "[GenerateMap<City, Spot>] public class Spot { public int Number { get; set; } }\n" +
            "public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }",
            "0: One.Spot, Spot, Two.Spot", "1: Spot, One.Spot, Two.Spot", "2: Two.Spot, One.Spot, Spot")]
        [InlineData("two, and what is said of one of them besides",
            "public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } public int Extra { get; set; } } }\n" +
            "public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }",
            "0: One.Spot, Two.Spot", "1: Two.Spot, One.Spot")]
        public void Two_types_whose_maps_would_be_made_in_one_class_are_told_so(string what, string code, params string[] expected)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunAll(Types + code);

            Assert.Equal((what, string.Join("\n", expected.Select(Sentence))),
                (what, string.Join("\n", diagnostics.Where(d => d.Id == "DWARF057").OrderBy(LineOf).Select(d => LineOf(d) + ": " + d.GetMessage(CultureInfo.InvariantCulture)))));
            Assert.Contains("partial class Beside", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("SpotMapper", generated, StringComparison.Ordinal);
        }

        // "0: One.Spot, Two.Spot" is what is said in line 0 of the type One.Spot, which shares the name with Two.Spot.
        private static string Sentence(string row)
        {
            var types = row[3..].Split(", ");
            return row[..3] + $"the co-located mapping on 'Demo.{types[0]}' would generate a mapper named 'Demo.SpotMapper', and so would that on " +
                   string.Join(", ", types.Skip(1).Select(type => $"'Demo.{type}'")) + " — rename all but one of them, or declare a [DwarfMapper] mapper class instead";
        }

        private static int LineOf(Diagnostic diagnostic)
        {
            return diagnostic.Location.GetLineSpan().StartLinePosition.Line - Types.Count(c => c == '\n');
        }

        [Theory]
        [InlineData("renamed",
            "public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } } public class Two { [GenerateMap<Town, Place>] public class Place { public int Number { get; set; } } }",
            "new Town().ToSpot().Number + new Town().ToPlace().Number")]
        [InlineData("a mapper class instead",
            "public class One { public class Spot { public int Number { get; set; } } } public class Two { public class Spot { public int Number { get; set; } } } " +
            "[DwarfMapper] public partial class Spots { public partial One.Spot ToOne(Town town); public partial Two.Spot ToTwo(Town town); }",
            "new Spots().ToOne(new Town()).Number + new Spots().ToTwo(new Town()).Number")]
        public void What_the_report_advises_works(string what, string code, string read)
        {
            Assert.Equal((what, "14|7"), (what, GeneratorTestHarness.RunProbe(Types + code + Probe(read))));
        }

        [Fact]
        public void Each_is_told_of_those_that_have_its_own_name()
        {
            var (diagnostics, _) = GeneratorTestHarness.RunAll(Types + """
                                                                       public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } [GenerateMap<Town, Road>] public class Road { public int Number { get; set; } } }
                                                                       public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } [GenerateMap<Town, Road>] public class Road { public int Number { get; set; } } }
                                                                       """);

            Assert.Equal(new[] { "One.Road", "One.Spot", "Two.Road", "Two.Spot" }.Select(type => $"the co-located mapping on 'Demo.{type}' would generate a mapper named 'Demo.{type[4..]}Mapper', " +
                                                                                              $"and so would that on 'Demo.{(type.StartsWith("One", StringComparison.Ordinal) ? "Two" : "One")}.{type[4..]}' — rename all but one of them, or declare a [DwarfMapper] mapper class instead"),
                diagnostics.Where(d => d.Id == "DWARF057").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal));
        }

        /// <summary>The compiler refuses the second attribute (CS0579), and that is all there is to correct.</summary>
        [Fact]
        public void A_mapper_with_its_attribute_on_both_parts_is_generated_once()
        {
            var errors = GeneratorTestHarness.RunAndGetCompilationErrors(Types + "[DwarfMapper] public partial class M { public partial TownDto Map(City city); } [DwarfMapper] public partial class M { public partial CityDto Map(Town town); }");

            Assert.Equal(["CS0579"], errors.Select(e => e.Id));
        }

        [Fact]
        public void A_generic_type_is_refused_and_takes_no_name_from_another()
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunAll(Types + "public class One<T> { [GenerateMap<Town, TownDto>] public class Spot { } } " +
                                                                       "public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }");

            Assert.Equal(["DWARF054"], diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "DWARF078").Select(d => d.Id));
            Assert.Contains("class SpotMapper", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void Where_a_type_has_the_name_already_that_is_all_that_is_said()
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunAll(Types + "[DwarfMapper] public partial class SpotMapper { public partial CityDto Map(City city); } " +
                                                                       "public class One { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } } " +
                                                                       "public class Two { [GenerateMap<Town, Spot>] public class Spot { public int Number { get; set; } } }");

            Assert.Equal(Enumerable.Repeat("the co-located mapping on 'Spot' would generate a mapper named 'Demo.SpotMapper', but a type with that name already exists — rename the existing type, " +
                                           "or declare a [DwarfMapper] mapper class instead", 2),
                diagnostics.Where(d => d.Id == "DWARF057").Select(d => d.GetMessage(CultureInfo.InvariantCulture)));
            Assert.Contains("partial class SpotMapper", generated, StringComparison.Ordinal);
        }

        /// <summary>The part that a type is read by is looked for among the applications of the one attribute, on whatever part others stand.</summary>
        [Theory]
        [InlineData("[MapTo], after another library's",
            "[Other.MapTo] public partial class Spot { public int Number { get; set; } = 1; } [MapTo(typeof(TownDto))] public partial class Spot { }", "new Spot().ToTownDto().Number", "1|7")]
        [InlineData("[DwarfMapper], after one of the library's",
            "[MapIgnore<CityDto>(\"Number\")] public partial class M { } [DwarfMapper] public partial class M { public partial TownDto Map(City city); public partial CityDto Map(Town town); }",
            "new M().Map(new City()).Number", "8|7")]
        [InlineData("[GenerateMap], after one of the library's",
            "[Other.GenerateMap<Town, Spot>] [MapNullSkip<Town, Spot>] public partial class Spot { public int Number { get; set; } } [GenerateMap<Town, Spot>] public partial class Spot { }",
            "new Town().ToSpot().Number", "7|7")]
        public void Another_attribute_on_an_earlier_part_does_not_matter(string what, string code, string read, string expected)
        {
            const string others = " namespace Other { public class MapToAttribute : System.Attribute; [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)] public class GenerateMapAttribute<S, T> : System.Attribute; }";

            Assert.Equal((what, expected), (what, GeneratorTestHarness.RunProbe(Types.Replace("namespace Demo;", "namespace Demo {", StringComparison.Ordinal) + code + Probe(read) + "}" + others)));
        }

        // Two files, and what each kind of declaration leaves in them that no other file can name: the rest is generated all the same.
        [Theory]
        [InlineData("file-local sources", "[MapTo(typeof(TownDto))] file class Spot { public int Number { get; set; } }", "[MapTo(typeof(CityDto))] file class Spot { public int Number { get; set; } }")]
        [InlineData("file-local types with their maps", "[GenerateMap<Town, Spot>] file class Spot { public int Number { get; set; } }", "[GenerateMap<City, Spot>] file class Spot { public int Number { get; set; } }")]
        [InlineData("file-local mappers", "[DwarfMapper] file partial class M { }", "[DwarfMapper] file partial class M { }")]
        [InlineData("a class and a record", "[MapTo(typeof(TownDto))] public class Spot { public int Number { get; set; } }", "[MapTo(typeof(CityDto))] public record Spot { public int Number { get; set; } }")]
        [InlineData("a class and a struct", "[MapTo(typeof(TownDto))] public class Spot { public int Number { get; set; } }", "[MapTo(typeof(CityDto))] public struct Spot { public int Number { get; set; } }")]
        [InlineData("a class twice", "[MapTo(typeof(TownDto))] public class Spot { public int Number { get; set; } }", "[MapTo(typeof(CityDto))] public class Spot { public int Number { get; set; } }")]
        [InlineData("a mapper twice", "[DwarfMapper] public partial class M { public partial TownDto Map(City city); }", "[DwarfMapper] public partial class M { public partial TownDto Map(City city); }")]
        public void What_cannot_be_generated_takes_nothing_else_with_it(string what, string one, string two)
        {
            const string using_ = "using DwarfMapper; namespace Demo; ";
            var (_, output) = Generate([("a.cs", Types + "[MapTo(typeof(TownDto))] public class Road { public int Number { get; set; } }"), ("b.cs", using_ + one), ("c.cs", using_ + two)]);
            var generated = string.Join("\n", output.SyntaxTrees.Skip(3));

            Assert.Equal((what, true, true), (what, generated.Contains("partial class Beside", StringComparison.Ordinal), generated.Contains("ToTownDto(this global::Demo.Road", StringComparison.Ordinal)));
        }

        /// <summary>
        ///     A part in one file and a part in another, each with its attribute: a directive on a member names one of the targets, or
        ///     of the pairs, by its place among them, and the compiler gets the files in the order the file system has them in.
        /// </summary>
        [Theory]
        [InlineData("[MapTo]",
            "[MapTo(typeof(TownDto))] public partial class Spot { }",
            "[MapTo(typeof(Digit))] public partial class Spot { }",
            "public partial class Spot { [MapProperty(\"Number\")] [MapProperty(\"Digits\")] public int Count { get; set; } = 1; } public class Digit { public int Digits { get; set; } }",
            "new Spot().ToTownDto().Number + new Spot().ToDigit().Digits", "2")]
        [InlineData("[GenerateMap]",
            "[GenerateMap<Town, Spot>] public partial class Spot { }",
            "[GenerateMap<Digit, Spot>] public partial class Spot { }",
            "public partial class Spot { [MapProperty(\"Number\")] [MapProperty(\"Digits\")] public int Count { get; set; } } public class Digit { public int Digits { get; set; } = 1; }",
            "new Town().ToSpot().Count + new Digit().ToSpot().Count", "8")]
        [InlineData("[GenerateMap] of a mapper",
            "[GenerateMap<City, CityDto>] public partial class M { }",
            "[GenerateMap<Town, CityDto>] public partial class M { }",
            "[DwarfMapper] public partial class M { }",
            "new M().Map(new Town()).Number + new M().Map(new City()).Number", "15")]
        public void Parts_in_two_files_are_read_in_the_order_of_the_files_names(string what, string one, string two, string rest, string read, string expected)
        {
            const string using_ = "using DwarfMapper; using DwarfMapper.Extensions; namespace Demo; ";
            (string Path, string Text)[] files =
            [
                ("1.cs", using_ + one), ("2.cs", using_ + two),
                ("3.cs", Types + rest + Probe(read).Replace(AndBeside, "", StringComparison.Ordinal))
            ];

            var (_, first) = Generate(files);
            using var image = new MemoryStream();
            var emitted = first.Emit(image);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            Assert.Equal((what, expected), (what, Assembly.Load(image.ToArray()).GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null)));

            foreach (var order in new[] { new[] { 0, 2, 1 }, [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0] })
                Assert.Equal((what, Text(first)), (what, Text(Generate(Array.ConvertAll(order, i => files[i])).Output)));

            static string Text(Compilation output)
            {
                return string.Join("\n", output.SyntaxTrees.Skip(3).OrderBy(tree => tree.FilePath, StringComparer.Ordinal).Select(tree => tree.FilePath + "\n" + tree));
            }
        }

        private static (IReadOnlyList<Diagnostic> Diagnostics, Compilation Output) Generate((string Path, string Text)[] files)
        {
            var compilation = GeneratorTestHarness.BuildCompilation("FilesOfOneName",
                files.Select(file => CSharpSyntaxTree.ParseText(file.Text, path: file.Path)).ToArray());
            GeneratorTestHarness.Drive(CSharpGeneratorDriver.Create(new DwarfGenerator(), new MapToGenerator()), compilation, out var output, out var diagnostics);
            return (diagnostics, output);
        }
    }
}
