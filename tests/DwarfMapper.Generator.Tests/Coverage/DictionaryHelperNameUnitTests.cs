// SPDX-License-Identifier: GPL-2.0-only

// Covers: DictionaryConverter.Synthesize — helpers for one pair of dictionaries that do not take the same context
using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Model;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Xunit;

// A dictionary helper is found again by its name, so what it does with the context is part of the name. In one mapper only the
// leaves of a flattened node are resolved in another mode than the rest, and the two meet there; the names are asked for here.
namespace DwarfMapper.Generator.Tests.Coverage
{
    public class DictionaryHelperNameUnitTests
    {
        private const string Source = """
                                      using System.Collections.Generic;
                                      namespace T
                                      {
                                          public class Item { }
                                          public class ItemDto { }
                                          public class Holder { public Dictionary<int, Item> From; public Dictionary<int, ItemDto> To; }
                                      }
                                      """;

        [Theory]
        [InlineData(false, "none", "hands it on", 2)]
        [InlineData(false, "none", "registers", 2)]
        [InlineData(false, "hands it on", "registers and hands it on", 2)]
        [InlineData(false, "registers", "registers", 1)]
        [InlineData(true, "none", "hands it on", 2)]
        [InlineData(true, "none", "registers", 1)] // a dictionary that cannot change is complete when it is made: nothing to register
        public void What_a_helper_does_with_the_context_is_in_its_name(bool immutable, string first, string second, int helpers)
        {
            var holder = GeneratorTestHarness.BuildCompilation("DictionaryHelperName", Source, NullableContextOptions.Disable).GetTypeByMetadataName("T.Holder")!;
            var from = ((IFieldSymbol)holder.GetMembers("From").Single()).Type;
            var to = (INamedTypeSymbol)((IFieldSymbol)holder.GetMembers("To").Single()).Type;
            var kind = immutable ? DictionaryConverter.DictTargetKind.ImmutableDictionary : DictionaryConverter.DictTargetKind.Dictionary;
            var written = new Dictionary<string, SynthesizedMethod>(StringComparer.Ordinal);

            var names = new[] { first, second }.Select(what => DictionaryConverter.Synthesize(written, from, to.TypeArguments[0], to.TypeArguments[1], true, kind,
                null, NullHandling.None,
                new ConverterCall("Convert", null, what.EndsWith("hands it on", StringComparison.Ordinal), false, false), NullHandling.None,
                false, what.StartsWith("registers", StringComparison.Ordinal))).ToList();

            Assert.Equal(helpers, names.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(helpers, written.Count);
        }
    }
}
