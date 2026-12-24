// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;
using static DwarfMapper.Generator.Tests.ConstructorSetMemberDirectiveTests;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A text that the user writes into an attribute stands in the generated code as a literal. Only a backslash and a quote were
    ///     escaped, so whatever C# takes for the end of a line ended the literal too (CS1010, round 37, V-06).
    /// </summary>
    public class UserTextInGeneratedCodeTests
    {
        private static readonly Dictionary<string, string> Texts = new(StringComparer.Ordinal)
        {
            ["line feed"] = "a\nb",
            ["carriage return"] = "a\rb",
            ["next line"] = "a\u0085b",
            ["line separator"] = "a\u2028b",
            ["paragraph separator"] = "a\u2029b",
            ["tab"] = "a\tb",
            ["null character"] = "a\0b",
            ["backslash"] = "a\\nb",
            ["quote"] = "a\"b",
            ["emoji"] = "a\ud83d\ude00b"
        };

        public static TheoryData<string> EveryText()
        {
            var data = new TheoryData<string>();
            foreach (var text in Texts.Keys)
                data.Add(text);
            return data;
        }

        /// <summary>Every character by its number, so that the source does not depend on the escaping that is tested.</summary>
        private static string Literal(string text)
        {
            return "\"" + string.Concat(text.Select(c => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture))) + "\"";
        }

        [Theory]
        [MemberData(nameof(EveryText))]
        public void A_format_reaches_the_value_as_it_was_written(string text)
        {
            Assert.Equal(Texts[text], Run($$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public struct Echo : System.IFormattable { public string ToString(string? format, System.IFormatProvider? provider) => format ?? "none"; }
                public class Src { public Echo Value { get; set; } }
                public class Dst { public string Value { get; set; } = ""; }
                [DwarfMapper]
                public partial class M { [MapProperty("Value", "Value", StringFormat = {{Literal(Texts[text])}})] public partial Dst Map(Src s); }
                public static class Probe { public static string Run() => new M().Map(new Src()).Value; }
                """));
        }

        [Theory]
        [MemberData(nameof(EveryText))]
        public void So_does_the_name_of_an_enum_member_there_and_back(string text)
        {
            foreach (var name in new[] { "System.ComponentModel.Description({0})", "System.Runtime.Serialization.EnumMember(Value = {0})" })
                Assert.Equal(Texts[text] + " Second", Run($$"""
                    #nullable enable
                    using DwarfMapper;
                    namespace Demo;
                    public enum Level { First, [{{name.Replace("{0}", Literal(Texts[text]), StringComparison.Ordinal)}}] Second }
                    public class Src { public Level Value { get; set; } = Level.Second; }
                    public class Dst { public string Value { get; set; } = ""; }
                    [DwarfMapper]
                    public partial class M { public partial Dst Map(Src s); public partial Src Back(Dst d); }
                    public static class Probe { public static string Run() { var m = new M(); var there = m.Map(new Src()); return there.Value + " " + m.Back(there).Value; } }
                    """));
        }
    }
}
