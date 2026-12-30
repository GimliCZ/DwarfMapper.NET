// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Two <c>[MapTo]</c> sources of one simple name (round 37, R-01): the same entity in two namespaces that map to each
    ///     other, two classes that each hold an <c>Item</c>. The file generated for a source was named after the simple name
    ///     alone, and a second file of that name ends the generator (CS8785, a warning): no <c>[MapTo]</c> of the project had an
    ///     extension any more.
    /// </summary>
    public class MapToSourcesOfOneNameTests
    {
        private const string Dto = "public class Dto { public int Id { get; set; } }";

        private static string Item(int id, string name = "Item")
        {
            return $"[MapTo(typeof(Dto))] public class {name} {{ public int Id {{ get; set; }} = {id}; }}";
        }

        [Fact]
        public void One_name_in_two_namespaces_that_map_to_each_other()
        {
            Assert.Equal("12", GeneratorTestHarness.RunProbe("""
                                                             using DwarfMapper;
                                                             namespace Domain { [MapTo(typeof(Contracts.Customer))] public class Customer { public int Id { get; set; } = 1; } }
                                                             namespace Contracts { [MapTo(typeof(Domain.Customer))] public class Customer { public int Id { get; set; } = 2; } }
                                                             namespace Demo
                                                             {
                                                                 using Contracts; using Domain;
                                                                 public static class Probe { public static string Run() => "" + new Domain.Customer().ToCustomer().Id + new Contracts.Customer().ToCustomer().Id; }
                                                             }
                                                             """));
        }

        [Theory]
        [InlineData("public class A { @1 } public class B { @2 }", "A.Item", "B.Item")]
        [InlineData("@1 public class B { @2 }", "Item", "B.Item")]
        [InlineData("public class A { @1 public class C { @2 } }", "A.Item", "A.C.Item")]
        [InlineData("@1 @3", "Item", "item")]
        [InlineData("public class A { @1 @3 }", "A.Item", "A.item")]
        [InlineData("public class A_B { @1 } public class A { public class B { @2 } }", "A_B.Item", "A.B.Item")]
        public void One_name_in_two_places_or_in_two_spellings(string places, string first, string second)
        {
            var types = $"{places} {Dto}".Replace("@1", Item(1), StringComparison.Ordinal).Replace("@2", Item(2), StringComparison.Ordinal).Replace("@3", Item(2, "item"), StringComparison.Ordinal);
            var code = $"using DwarfMapper; namespace Demo; {types} public static class Probe {{ public static string Run() => \"\" + new {first}().ToDto().Id + new {second}().ToDto().Id; }}";

            Assert.Equal("12", GeneratorTestHarness.RunProbe(code));
        }

        [Fact]
        public void The_class_of_a_top_level_source_keeps_its_name()
        {
            // It is part of the assembly's metadata, and of the public surface where the extensions are public.
            var (_, generated) = GeneratorTestHarness.RunAll($"using DwarfMapper; namespace Demo; {Item(1)} public class A {{ {Item(2)} }} {Dto}");

            Assert.Contains("internal static class __DwarfRegistry_Item\n", generated, StringComparison.Ordinal);
            Assert.Single(CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>(),
                c => c.Identifier.Text.StartsWith("__DwarfRegistry_Item_", StringComparison.Ordinal));
        }
    }
}
