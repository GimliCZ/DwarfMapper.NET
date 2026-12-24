// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     DWARF071 — a concrete base class as an auto-nested source, when something in the compilation derives from it.
    ///     <para>
    ///         DWARF033 refuses an ABSTRACT/INTERFACE auto-nest source because it "silently drops members that exist only
    ///         on derived runtime types". A CONCRETE base carries the identical risk — an <c>Animal Pet</c> member can hold
    ///         a <c>Dog</c>, and the mapper, resolving members from the DECLARED type at compile time, copies the Animal
    ///         members and drops <c>Breed</c> — but it is instantiable, so it slips straight past the DWARF033 gate.
    ///     </para>
    ///     <para>
    ///         A diagnostic is only worth having if it is quiet when it should be, so most of these tests are the negative
    ///         cases. An Info that fires on every non-sealed DTO would be ambient noise, and ambient noise is how real
    ///         diagnostics get globally suppressed.
    ///     </para>
    /// </summary>
    public class PolymorphicDropDiagnosticTests
    {
        private static string Source(string animalModifiers, string extra = "")
        {
            return $$"""
                     using DwarfMapper;
                     namespace Demo;

                     public {{animalModifiers}} class Animal { public string Name { get; set; } = ""; }
                     public sealed class Dog : Animal { public string Breed { get; set; } = ""; }

                     public sealed class AnimalDto { public string Name { get; set; } = ""; }
                     public sealed class Src { public Animal Pet { get; set; } = new(); }
                     public sealed class Dst { public AnimalDto Pet { get; set; } = new(); }

                     [DwarfMapper]
                     {{extra}}
                     public partial class M { public partial Dst Map(Src s); }
                     """;
        }

        private static string[] Ids(string source)
        {
            return GeneratorTestHarness.Run(source).Diagnostics.Select(d => d.Id).ToArray();
        }

        [Fact]
        public void Concrete_base_with_a_derived_type_reports_DWARF071()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(""));

            var d = Assert.Single(diagnostics.Where(x => x.Id == "DWARF071"));
            Assert.Equal(DiagnosticSeverity.Info, d.Severity);
            Assert.Contains("Animal", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("namespace Elsewhere { public sealed class Dog : Demo.Animal; }", true)]
        [InlineData("namespace Elsewhere.Deeper { public sealed class Dog : Demo.Animal; }", true)]
        [InlineData("public sealed class Dog : Demo.Animal;", true)]
        [InlineData("namespace Demo { public static class Holder { public sealed class Dog : Animal; } }", true)]
        [InlineData("namespace Demo { public static class Holder { public static class Inner { public sealed class Dog : Animal; } } }", true)]
        [InlineData("namespace Demo { public static class Holder<T> { public sealed class Dog : Animal; } }", true)]
        [InlineData("namespace Demo { public class Between : Lone; public class Lone; }", false)]
        public void A_derived_type_is_found_wherever_the_assembly_declares_it(string declaration, bool reported)
        {
            var source = "using DwarfMapper;\n" +
                         "namespace Demo\n{\n" +
                         "    public class Animal { public string Name { get; set; } = \"\"; }\n" +
                         "    public sealed class AnimalDto { public string Name { get; set; } = \"\"; }\n" +
                         "    public sealed class Src { public Animal Pet { get; set; } = new(); }\n" +
                         "    public sealed class Dst { public AnimalDto Pet { get; set; } = new(); }\n" +
                         "    [DwarfMapper] public partial class M { public partial Dst Map(Src s); }\n}\n" +
                         declaration + "\n";

            Assert.Equal(reported, Ids(source).Contains("DWARF071"));
        }

        [Fact]
        public void Sealed_source_reports_nothing()
        {
            // A sealed type IS its runtime type. Nothing can be dropped, so nothing should be said. (Dog derives
            // from Animal in the fixture, so this variant simply removes the hierarchy by sealing the base — which
            // makes `Dog : Animal` illegal, hence the standalone source here.)
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public sealed class Animal { public string Name { get; set; } = ""; }
                                  public sealed class AnimalDto { public string Name { get; set; } = ""; }
                                  public sealed class Src { public Animal Pet { get; set; } = new(); }
                                  public sealed class Dst { public AnimalDto Pet { get; set; } = new(); }
                                  [DwarfMapper]
                                  public partial class M { public partial Dst Map(Src s); }
                                  """;

            Assert.DoesNotContain("DWARF071", Ids(source));
        }

        [Fact]
        public void Non_sealed_source_that_nobody_derives_from_reports_nothing()
        {
            // The risk is theoretical until a derived type actually exists. Firing on every non-sealed class would
            // fire on essentially every DTO ever written, and a diagnostic that always fires is one nobody reads.
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Animal { public string Name { get; set; } = ""; }
                                  public sealed class AnimalDto { public string Name { get; set; } = ""; }
                                  public sealed class Src { public Animal Pet { get; set; } = new(); }
                                  public sealed class Dst { public AnimalDto Pet { get; set; } = new(); }
                                  [DwarfMapper]
                                  public partial class M { public partial Dst Map(Src s); }
                                  """;

            Assert.DoesNotContain("DWARF071", Ids(source));
        }

        [Fact]
        public void MapDerivedType_dispatch_reports_nothing()
        {
            // The author has told the mapper how to dispatch on the runtime type — which is exactly the fix
            // DWARF071 recommends. Having applied it, they must not still be nagged. A concrete base needs an arm of
            // its own (DWARF119); without one the fixture was refused, and this test passed on the refusal.
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;

                                  public class Animal { public string Name { get; set; } = ""; }
                                  public sealed class Dog : Animal { public string Breed { get; set; } = ""; }

                                  public class AnimalDto { public string Name { get; set; } = ""; }
                                  public sealed class DogDto : AnimalDto { public string Breed { get; set; } = ""; }

                                  [DwarfMapper]
                                  public partial class M
                                  {
                                      [MapDerivedType<Dog, DogDto>]
                                      [MapDerivedType<Animal, AnimalDto>]
                                      public partial AnimalDto Map(Animal a);
                                  }
                                  """;

            var diagnostics = GeneratorTestHarness.Run(source).Diagnostics;
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF071" || d.Severity == DiagnosticSeverity.Error);
        }

        [Fact]
        public void DWARF071_is_Info_so_it_never_breaks_a_warnings_as_errors_build()
        {
            // Mapping base-only is frequently the intent, and an abstract source is NECESSARILY derived at run time
            // whereas a concrete one MAY genuinely be the base. That difference is why DWARF033 is an Error and
            // this is not: it is a footgun to surface, not a defect to refuse.
            var (diagnostics, _) = GeneratorTestHarness.Run(Source(""));

            Assert.DoesNotContain(diagnostics,
                d => d.Id == "DWARF071" && d.Severity >= DiagnosticSeverity.Warning);
        }

        // ── [FlattenGraph] nodes ───────────────────────────────────────────────────────────────────────────────────
        // A homogeneous walk builds every node from the DECLARED node type, so a derived node met on the way loses
        // everything declared below it: the drop above, inside a flattened graph. It was silent - the flat-node
        // helper is synthesized directly, never through the auto-nest arm that reports DWARF071 (FlattenGraph-
        // AdversarialTests.EdgeKind_InterfaceBaseEdge_traversed_homo pins the drop at run time).
        private static string FlattenSource(string derived, string attributes)
        {
            return $$"""
                     using DwarfMapper;
                     using System.Collections.Generic;
                     namespace Demo;

                     public class Node { public string Name { get; set; } = ""; public Node? Parent { get; set; } }
                     {{derived}}
                     public class NodeDto { public string Name { get; set; } = ""; }
                     public sealed class Root { public Node? Entry { get; set; } }
                     public sealed class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }

                     [DwarfMapper]
                     public partial class M
                     {
                         [FlattenGraph(nameof(Root.Entry), nameof(RootDto.Nodes))]{{attributes}}
                         public partial RootDto Map(Root r);
                     }
                     """;
        }

        private const string DerivedNode = "public sealed class Leaf : Node { public int Extra { get; set; } }";

        [Fact]
        public void Homogeneous_FlattenGraph_over_a_node_type_with_a_derived_type_reports_DWARF071()
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(FlattenSource(DerivedNode, ""));

            var d = Assert.Single(diagnostics.Where(x => x.Id == "DWARF071"));
            Assert.Equal(DiagnosticSeverity.Info, d.Severity);
            Assert.Contains("'Node'", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Fact]
        public void Homogeneous_FlattenGraph_over_a_node_type_nobody_derives_from_reports_nothing()
        {
            var (diagnostics, _, compilationErrors) =
                GeneratorTestHarness.RunWithCompilationErrors(FlattenSource("", ""), NullableContextOptions.Enable);

            // Quiet because the walk is safe - the fixture resolves and its mapper compiles - not because it was
            // refused for some other reason.
            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF071" || d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(compilationErrors);
        }

        [Fact]
        public void FlattenGraph_with_a_MapDerivedType_arm_dispatches_and_reports_nothing()
        {
            // The heterogeneous walk builds each node from its RUNTIME type - the remedy DWARF071 names, applied.
            var (diagnostics, generated, compilationErrors) = GeneratorTestHarness.RunWithCompilationErrors(
                FlattenSource(DerivedNode + "\npublic sealed class LeafDto : NodeDto { public int Extra { get; set; } }",
                    " [MapDerivedType<Leaf, LeafDto>] [MapDerivedType<Node, NodeDto>]"),
                NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, d => d.Id == "DWARF071" || d.Severity == DiagnosticSeverity.Error);
            Assert.Empty(compilationErrors);
            Assert.Contains("LeafDto", generated, StringComparison.Ordinal); // the derived arm is emitted
        }
    }
}
