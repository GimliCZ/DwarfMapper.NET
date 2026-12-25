// SPDX-License-Identifier: GPL-2.0-only

// Covers: MapperExtractor.CollectFactoryExcludedMembers — interface base-walk to null, and readonly/const/required field arms
using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

// Coverage suite for MapperExtractor.Pairs.cs's CollectFactoryExcludedMembers: the destination members a
// [MapConstructor] factory owns, which the generator must not assign after it runs. Two shapes no fixture reached:
//   - an INTERFACE destination: its base-type walk ends on null rather than on System.Object, and its settable
//     member is still assigned after the factory;
//   - FIELDS on the destination: a readonly field and a const are construction-time only and are excluded exactly as
//     a get-only property is, while a required field is owned by the factory and reported (DWARF080).
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class FactoryExcludedMembersCoverageTests
    {
        [Fact]
        public void An_interface_destination_built_by_a_factory_still_gets_its_settable_members()
        {
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Inner { public int A { get; set; } }
                                  public interface IInnerDto { int A { get; set; } }
                                  public class InnerDto : IInnerDto { public int A { get; set; } }
                                  [DwarfMapper]
                                  [GenerateMap<Inner, IInnerDto>]
                                  [MapConstructor<Inner, IInnerDto>(nameof(Make))]
                                  public partial class M { private static IInnerDto Make(Inner i) => new InnerDto(); }
                                  """;

            var generated = GeneratorAssert.EmitsCompilableCode(source);

            Assert.Contains(GeneratorAssert.NormalizeLocals("var __dwarf_target = Make(src);"),
                GeneratorAssert.NormalizeLocals(generated), StringComparison.Ordinal);
            Assert.Contains(GeneratorAssert.NormalizeLocals("__dwarf_target.A = src.A;"),
                GeneratorAssert.NormalizeLocals(generated), StringComparison.Ordinal);
        }

        [Fact]
        public void Readonly_const_and_required_fields_on_a_factory_destination_are_left_to_the_factory()
        {
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public class Inner { public int A { get; set; } public int R; public int Q; public int C; }
                                  public class InnerDto { public int A { get; set; } public readonly int R; public required int Q; public const int C = 1; }
                                  [DwarfMapper]
                                  [GenerateMap<Inner, InnerDto>]
                                  [MapConstructor<Inner, InnerDto>(nameof(Make))]
                                  public partial class M { private static InnerDto Make(Inner i) => new InnerDto { Q = i.Q }; }
                                  """;

            var (diagnostics, generated) = GeneratorTestHarness.Run(source, NullableContextOptions.Enable);

            Assert.Contains(GeneratorAssert.NormalizeLocals("__dwarf_target.A = src.A;"),
                GeneratorAssert.NormalizeLocals(generated), StringComparison.Ordinal);
            Assert.DoesNotContain(GeneratorAssert.NormalizeLocals("__dwarf_target.R"),
                GeneratorAssert.NormalizeLocals(generated), StringComparison.Ordinal);
            Assert.DoesNotContain(GeneratorAssert.NormalizeLocals("__dwarf_target.Q"),
                GeneratorAssert.NormalizeLocals(generated), StringComparison.Ordinal);
            Assert.DoesNotContain(GeneratorAssert.NormalizeLocals("__dwarf_target.C"),
                GeneratorAssert.NormalizeLocals(generated), StringComparison.Ordinal);
            // Both fields lose the source's value to the factory; a constant holds none.
            var owned = diagnostics.Where(d => d.Id == "DWARF080").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(2, owned.Count);
            Assert.Single(owned, m => m.StartsWith("Destination member 'Q' can only be set while the object is built", StringComparison.Ordinal));
            Assert.Single(owned, m => m.StartsWith("Destination member 'R' can only be set while the object is built", StringComparison.Ordinal));
        }
    }
}
