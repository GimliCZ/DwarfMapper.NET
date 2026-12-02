// SPDX-License-Identifier: GPL-2.0-only

using System;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    public class EnumStringTests
    {
        [Fact]
        public void Enum_to_string_maps()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public enum Color { Red, Green }
                               public class A { public Color V { get; set; } }
                               public class B { public string V { get; set; } = ""; }
                               [DwarfMapper]
                               public partial class M { public partial B Map(A a); }
                               """;
            var generated = GeneratorAssert.CompilesClean(src);
            Assert.Contains("\"Red\"", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void String_to_enum_maps()
        {
            const string src = """
                               using DwarfMapper;
                               namespace Demo;
                               public enum Color { Red, Green }
                               public class A { public string V { get; set; } = ""; }
                               public class B { public Color V { get; set; } }
                               [DwarfMapper]
                               public partial class M { public partial B Map(A a); }
                               """;
            var generated = GeneratorAssert.CompilesClean(src);
            Assert.Contains("\"Red\" =>", generated, StringComparison.Ordinal);
        }
    }
}
