// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A null that meets the conversion between an object and its text (round 37, V-07). A member that can hold a null got a
    ///     NullReferenceException out of the generated file, where <c>string?</c> to <c>int?</c>, a nested object and a converter
    ///     of the mapper keep the null.
    /// </summary>
    public class NullsBesideTextTests
    {
        private const string Declarations = """
            public record Money : System.IFormattable { public int Number { get; init; } = 5; public string ToString(string? format, System.IFormatProvider? provider) => "m" + Number.ToString(format, provider); }
            public record Tag : System.IParsable<Tag>
            {
                public string Text { get; init; } = "";
                public static Tag Parse(string text, System.IFormatProvider? provider) => new() { Text = text.Trim() };
                public static bool TryParse(string? text, System.IFormatProvider? provider, out Tag result) { result = new(); return false; }
                public override string ToString() => Text;
            }
            public enum Level { Low, High }
            """;

        private static string Source(string place, string from, string to, string value)
        {
            return ValuePlaces.Program(place, from, to, value, to switch { "string" or "string?" => "\"old\"", "Tag" or "Tag?" => "new Tag { Text = \"old\" }", _ => "default" }, Declarations);
        }

        public static TheoryData<string, string, string, string, string> EveryNull()
        {
            var data = new TheoryData<string, string, string, string, string>();
            foreach (var place in ValuePlaces.InAMapper.Concat(ValuePlaces.InTheRegistry))
            {
                // The target can hold it.
                data.Add(place, "Money?", "string?", "null", "null");
                data.Add(place, "Money", "string?", "null!", "null");
                data.Add(place, "string?", "Tag?", "null", "null");
                data.Add(place, "string", "Tag?", "null!", "null");
                // Neither type says that there is one, and a nested object and a converter keep it.
                data.Add(place, "Money", "string", "null!", "null");
                data.Add(place, "string", "Tag", "null!", "null");
                // The target says that it holds none: loud, as a null for an int is.
                data.Add(place, "Money?", "string", "null", nameof(NullReferenceException));
                data.Add(place, "string?", "Tag", "null", nameof(NullReferenceException));
                data.Add(place, "string?", "int", "null", nameof(ArgumentNullException));
                data.Add(place, "string?", "Level", "null", nameof(ArgumentOutOfRangeException));
                // What is there is converted.
                data.Add(place, "Money?", "string?", "new()", "m5");
                data.Add(place, "string?", "Tag?", "\" a \"", "a");
                data.Add(place, "Money", "string", "new()", "m5");
                data.Add(place, "string", "Tag", "\" a \"", "a");
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(EveryNull))]
        public void A_null_stays_a_null_where_the_target_can_hold_one(string place, string from, string to, string value, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(Source(place, from, to, value)));
        }

        /// <summary>The registry handed the value to a helper that takes no null as it was: CS8604 in the generated file.</summary>
        [Theory]
        [MemberData(nameof(EveryNull))]
        public void The_generated_file_has_no_warning_about_it(string place, string from, string to, string value, string expected)
        {
            Assert.NotEmpty(expected);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(Source(place, from, to, value), includeRegistry: true));
        }

        [Theory]
        [InlineData("Money?", "string?", "null", "null")]
        [InlineData("Money", "string", "null!", "null")]
        [InlineData("Money?", "string?", "new()", "m005")]
        public void A_format_keeps_the_null_too(string from, string to, string value, string expected)
        {
            var source = Source("member", from, to, value).Replace("public partial Dst Map", "[MapProperty(\"Value\", \"Value\", StringFormat = \"D3\")] public partial Dst Map", StringComparison.Ordinal);
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }
    }
}
