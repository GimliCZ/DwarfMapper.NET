// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A value that is mapped to a string and back is the value that it was. A <c>TimeOnly</c> lost its seconds: its standard
    ///     format is the short time of the invariant culture (round 37, V-03).
    /// </summary>
    public class ValuesAsTextTests
    {
        /// <summary>A value of each type that a string can be made of and parsed to, one that a short format would cut.</summary>
        private static readonly Dictionary<string, string> Values = new(StringComparer.Ordinal)
        {
            ["bool"] = "true",
            ["char"] = "'\\u017e'",
            ["sbyte"] = "sbyte.MinValue",
            ["ulong"] = "ulong.MaxValue",
            ["float"] = "1f / 3f",
            ["double"] = "0.1 + 0.2",
            ["decimal"] = "1234567.8900m",
            ["System.Half"] = "(System.Half)0.1",
            ["System.Int128"] = "System.Int128.MinValue",
            ["System.Numerics.BigInteger"] = "System.Numerics.BigInteger.Pow(-7, 45)",
            ["System.Guid"] = "new(\"5f7a9b10-2c3d-4e5f-8a9b-0c1d2e3f4a5b\")",
            ["System.TimeSpan"] = "new(-3, 4, 5, 6, 7, 800)",
            ["System.DateTime"] = "new System.DateTime(2026, 12, 4, 14, 35, 59, 123, 456, System.DateTimeKind.Utc)",
            ["System.DateTimeOffset"] = "new(2026, 12, 4, 14, 35, 59, 123, 456, System.TimeSpan.FromMinutes(-570))",
            ["System.DateOnly"] = "new(2026, 12, 4)",
            ["System.TimeOnly"] = "new(14, 35, 59, 123, 456)"
        };

        private static readonly string[] Forms = ["member", "nullable", "element", "key", "constructor", "registry"];

        public static TheoryData<string, string> EveryTypeInEveryForm()
        {
            var data = new TheoryData<string, string>();
            foreach (var type in Values.Keys)
                foreach (var form in Forms)
                    data.Add(type, form);
            return data;
        }

        /// <summary>
        ///     A mapper that writes <paramref name="value" /> as a string and reads it again, by the way that <paramref name="form" />
        ///     names. <c>Probe.Run</c> answers the text and whether the value is the one that was given.
        /// </summary>
        private static string ThereAndBack(string form, string type, string value)
        {
            const string maps = "[DwarfMapper] public partial class M { public partial Dst There(Src s); public partial Src Back(Dst d); }";
            var (types, mapper, there, back, read, text) = form switch
            {
                "member" => ("public class Src { public T Value { get; set; } } public class Dst { public string Value { get; set; } = \"\"; }",
                    maps, "new M().There(new Src { Value = value })", "new M().Back(there)", "Value", "Value"),
                "nullable" => ("public class Src { public T? Value { get; set; } } public class Dst { public string? Value { get; set; } }",
                    maps, "new M().There(new Src { Value = value })", "new M().Back(there)", "Value", "Value"),
                "element" => ("public class Src { public List<T> Value { get; set; } = new(); } public class Dst { public List<string> Value { get; set; } = new(); }",
                    maps, "new M().There(new Src { Value = { value } })", "new M().Back(there)", "Value[0]", "Value[0]"),
                "key" => ("public class Src { public Dictionary<T, int> Value { get; set; } = new(); } public class Dst { public Dictionary<string, int> Value { get; set; } = new(); }",
                    maps, "new M().There(new Src { Value = { [value] = 1 } })", "new M().Back(there)", "Value.Keys.First()", "Value.Keys.First()"),
                "constructor" => ("public record Src(T Value); public record Dst(string Value);",
                    maps, "new M().There(new Src(value))", "new M().Back(there)", "Value", "Value"),
                "registry" => ("[MapTo(typeof(Dst))] public class Src { public T Value { get; set; } } [MapTo(typeof(Src))] public class Dst { public string Value { get; set; } = \"\"; }",
                    "", "new Src { Value = value }.ToDst()", "there.ToSrc()", "Value", "Value"),
                _ => throw new ArgumentOutOfRangeException(nameof(form), form, null)
            };
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using System.Linq;
                using DwarfMapper;
                using T = {{type}};
                namespace Demo;
                {{types}}
                {{mapper}}
                public static class Probe
                {
                    public static string Run()
                    {
                        T value = {{value}};
                        var there = {{there}};
                        return there.{{text}} + " " + value.Equals({{back}}.{{read}});
                    }
                }
                """;
        }

        [Theory]
        [MemberData(nameof(EveryTypeInEveryForm))]
        public void A_value_comes_back_from_its_text_as_it_was(string type, string form)
        {
            Assert.EndsWith(" True", GeneratorTestHarness.RunProbe(ThereAndBack(form, type, Values[type])), StringComparison.Ordinal);
        }

        /// <summary>The text is the one of ISO 8601, as it is for a <c>DateTime</c>.</summary>
        [Theory]
        [InlineData("System.TimeOnly", "14:35:59.1234560 True")]
        [InlineData("System.DateOnly", "2026-12-04 True")]
        [InlineData("System.DateTime", "2026-12-04T14:35:59.1234560Z True")]
        [InlineData("System.DateTimeOffset", "2026-12-04T14:35:59.1234560-09:30 True")]
        [InlineData("System.TimeSpan", "-2.19:54:53.9922000 True")]
        public void A_date_and_a_time_are_written_in_full(string type, string expected)
        {
            foreach (var form in Forms)
                Assert.Equal(expected, GeneratorTestHarness.RunProbe(ThereAndBack(form, type, Values[type])));
        }
    }
}
