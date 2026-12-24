// SPDX-License-Identifier: GPL-2.0-only

using System;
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
            }
            public enum Level { Low, High }
            """;

        private const string OneMap = "[DwarfMapper] public partial class M { public partial Dst Map(Src s); } ";

        private static readonly string[] Forms =
        [
            "member", "element", "element of an array", "value of a dictionary", "constructor", "flattened", "nested", "update", "registry", "element in the registry"
        ];

        /// <summary>A map of <paramref name="from" /> to <paramref name="to" />, the expression that runs it and the one that finds the value again.</summary>
        private static (string Map, string Result, string Value) Shape(string form, string from, string to, string value, string old)
        {
            var target = $"public class Dst {{ public {to} Value {{ get; set; }} = {old}; }} ";
            return form switch
            {
                "member" => ($"public class Src {{ public {from} Value {{ get; set; }} = {value}; }} " + target + OneMap, "new M().Map(new Src())", "Value"),
                "element" => ($"public class Src {{ public List<{from}> Value {{ get; set; }} = new() {{ {value} }}; }} public class Dst {{ public List<{to}> Value {{ get; set; }} = new(); }} " + OneMap,
                    "new M().Map(new Src())", "Value[0]"),
                "element of an array" => ($"public class Src {{ public {from}[] Value {{ get; set; }} = new {from}[] {{ {value} }}; }} public class Dst {{ public {to}[] Value {{ get; set; }} = new {to}[0]; }} " + OneMap,
                    "new M().Map(new Src())", "Value[0]"),
                "value of a dictionary" => ($"public class Src {{ public Dictionary<int, {from}> Value {{ get; set; }} = new() {{ [1] = {value} }}; }} public class Dst {{ public Dictionary<int, {to}> Value {{ get; set; }} = new(); }} " + OneMap,
                    "new M().Map(new Src())", "Value[1]"),
                "constructor" => ($"public class Src {{ public {from} Value {{ get; set; }} = {value}; }} public record Dst({to} Value); " + OneMap, "new M().Map(new Src())", "Value"),
                "flattened" => ($"public class In {{ public {from} Value {{ get; set; }} = {value}; }} public class Src {{ public In In {{ get; set; }} = new(); }} " + target +
                                "[DwarfMapper] public partial class M { [MapProperty(\"In.Value\", \"Value\")] public partial Dst Map(Src s); }", "new M().Map(new Src())", "Value"),
                "nested" => ($"public class In {{ public {from} Value {{ get; set; }} = {value}; }} public class Src {{ public In In {{ get; set; }} = new(); }} " + target.Replace("Dst", "Out", StringComparison.Ordinal) +
                             "public class Dst { public Out In { get; set; } = new(); } " + OneMap, "new M().Map(new Src())", "In.Value"),
                "update" => ($"public class Src {{ public {from} Value {{ get; set; }} = {value}; }} " + target +
                             "[DwarfMapper] public partial class M { public partial void Map(Src s, Dst d); public Dst On(Dst d) { Map(new Src(), d); return d; } }", "new M().On(new Dst())", "Value"),
                "registry" => ($"[MapTo(typeof(Dst))] public class Src {{ public {from} Value {{ get; set; }} = {value}; }} " + target, "new Src().ToDst()", "Value"),
                "element in the registry" => ($"[MapTo(typeof(Dst))] public class Src {{ public List<{from}> Value {{ get; set; }} = new() {{ {value} }}; }} public class Dst {{ public List<{to}> Value {{ get; set; }} = new(); }} ",
                    "new Src().ToDst()", "Value[0]"),
                _ => throw new ArgumentOutOfRangeException(nameof(form), form, null)
            };
        }

        private static string Source(string form, string from, string to, string value)
        {
            // What stood in the member before, so that a map which leaves the member alone is not taken for one that sets it.
            var old = to switch { "string" or "string?" => "\"old\"", "Tag" or "Tag?" => "new Tag { Text = \"old\" }", _ => "default" };
            var (map, result, found) = Shape(form, from, to, value, old);
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using DwarfMapper;
                namespace Demo;
                {{Declarations}}
                {{map}}
                public static class Probe
                {
                    public static string Run()
                    {
                        try
                        {
                            object? value = {{result}}.{{found}};
                            return value is null ? "null" : value is Tag tag ? tag.Text : value.ToString()!;
                        }
                        catch (System.Exception e)
                        {
                            return e.GetType().Name;
                        }
                    }
                }
                """;
        }

        public static TheoryData<string, string, string, string, string> EveryNull()
        {
            var data = new TheoryData<string, string, string, string, string>();
            foreach (var form in Forms)
            {
                // The target can hold it.
                data.Add(form, "Money?", "string?", "null", "null");
                data.Add(form, "Money", "string?", "null!", "null");
                data.Add(form, "string?", "Tag?", "null", "null");
                data.Add(form, "string", "Tag?", "null!", "null");
                // Neither type says that there is one, and a nested object and a converter keep it.
                data.Add(form, "Money", "string", "null!", "null");
                data.Add(form, "string", "Tag", "null!", "null");
                // The target says that it holds none: loud, as a null for an int is.
                data.Add(form, "Money?", "string", "null", nameof(NullReferenceException));
                data.Add(form, "string?", "Tag", "null", nameof(NullReferenceException));
                data.Add(form, "string?", "int", "null", nameof(ArgumentNullException));
                data.Add(form, "string?", "Level", "null", nameof(ArgumentOutOfRangeException));
                // What is there is converted.
                data.Add(form, "Money?", "string?", "new()", "m5");
                data.Add(form, "string?", "Tag?", "\" a \"", "a");
                data.Add(form, "Money", "string", "new()", "m5");
                data.Add(form, "string", "Tag", "\" a \"", "a");
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(EveryNull))]
        public void A_null_stays_a_null_where_the_target_can_hold_one(string form, string from, string to, string value, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(Source(form, from, to, value)));
        }

        /// <summary>The registry handed the value to a helper that takes no null as it was: CS8604 in the generated file.</summary>
        [Theory]
        [MemberData(nameof(EveryNull))]
        public void The_generated_file_has_no_warning_about_it(string form, string from, string to, string value, string expected)
        {
            Assert.NotEmpty(expected);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(Source(form, from, to, value), includeRegistry: true));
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
