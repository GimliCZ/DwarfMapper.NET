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
        private static string ThereAndBack(string form, string type, string value, string declaration = "")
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
                {{declaration}}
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

        // ── Types that keep the two methods to themselves ──────────────────────────────────────────────────────────

        private const string ToText = "string System.IFormattable.ToString(string? format, System.IFormatProvider? provider) => \"id\" + Number.ToString(format, provider); ";

        private const string ToValue = "static Id System.IParsable<Id>.Parse(string text, System.IFormatProvider? provider) => new() { Number = int.Parse(text.Substring(2), provider) }; " +
                                       "static bool System.IParsable<Id>.TryParse(string? text, System.IFormatProvider? provider, out Id result) { result = new(); return false; } ";

        private const string OpenToText = "public string ToString(string? format, System.IFormatProvider? provider) => \"id\" + Number.ToString(format, provider); ";

        private const string OpenToValue = "public static Id Parse(string text, System.IFormatProvider? provider) => new() { Number = int.Parse(text.Substring(2), provider) }; " +
                                           "public static bool TryParse(string? text, System.IFormatProvider? provider, out Id result) { result = new(); return false; } ";

        /// <summary>
        ///     Declarations of <c>Id</c>, which is written as <c>id5</c>. But for the ones in the open, C# finds no method for the call
        ///     that gives the text or the value: a type may implement the interface explicitly, and what it has under the same name may
        ///     be something else.
        /// </summary>
        private static readonly Dictionary<string, string> Ids = new(StringComparer.Ordinal)
        {
            ["struct"] = "public struct Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue + "}",
            ["class"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue + "}",
            ["abstract class"] = "public abstract record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText +
                                 "static Id System.IParsable<Id>.Parse(string text, System.IFormatProvider? provider) => new Five(); " +
                                 "static bool System.IParsable<Id>.TryParse(string? text, System.IFormatProvider? provider, out Id result) { result = new Five(); return false; } } " +
                                 "public record Five : Id { public Five() { Number = 5; } }",
            ["methods in the open"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + OpenToText + OpenToValue + "}",
            ["methods of a base class"] = "public record Base { public int Number { get; init; } " + OpenToText + OpenToValue + "} public record Id : Base, System.IFormattable, System.IParsable<Id>;",
            ["a base class that is parsable itself"] = "public record Base : System.IParsable<Base> { public static Base Parse(string text, System.IFormatProvider? provider) => new(); " +
                                                       "public static bool TryParse(string? text, System.IFormatProvider? provider, out Base result) { result = new(); return false; } } " +
                                                       "public record Id : Base, System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue + "}",
            ["methods that are retired"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " +
                                           "[System.Obsolete(\"another\")] " + OpenToText + "[System.Obsolete(\"another\")] " + OpenToValue + "}",
            ["a method that says a retired one anew"] = "public abstract record Base { [System.Obsolete(\"another\")] public virtual string ToString(string? format, System.IFormatProvider? provider) => \"another\"; } " +
                                                        "public abstract record Middle : Base { public override string ToString(string? format, System.IFormatProvider? provider) => \"another\"; } " +
                                                        "public record Id : Middle, System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + OpenToText.Replace("public string", "public override string", StringComparison.Ordinal) + OpenToValue + "}",
            ["methods that take less"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue +
                                         "public string ToString(string? format) => \"another\"; public static Id Parse(string text) => new(); }",
            ["methods that nobody else can call"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue +
                                                    "string ToString(string? format, System.IFormatProvider? provider) => \"another\"; static Id Parse(string text, System.IFormatProvider? provider) => new(); }",
            ["two methods that are equally close"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + OpenToText + OpenToValue +
                                                     "public string ToString(object? format, System.Globalization.CultureInfo culture) => \"another\"; public static Id Parse(object text, System.Globalization.CultureInfo culture) => new(); }",
            ["a closer method with another result"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + OpenToText + OpenToValue +
                                                      "public int ToString(string? format, System.Globalization.CultureInfo culture) => 7; public static int Parse(string text, System.Globalization.CultureInfo culture) => 7; }",
            ["a method with another result"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue +
                                               "public int ToString(string? format, System.IFormatProvider? provider) => 7; public static int Parse(string text, System.IFormatProvider? provider) => 7; }",
            ["methods of the other kind"] = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue +
                                            "public static string ToString(string? format, System.IFormatProvider? provider) => \"another\"; public Id Parse(string text, System.IFormatProvider? provider) => new(); }"
        };

        public static TheoryData<string, string> EveryIdInEveryForm()
        {
            var data = new TheoryData<string, string>();
            foreach (var declaration in Ids.Keys)
                foreach (var form in Forms)
                    data.Add(declaration, form);
            return data;
        }

        private static string OfId(string declaration, string form)
        {
            return ThereAndBack(form, "Demo.Id", declaration == "abstract class" ? "new Five()" : "new() { Number = 5 }", Ids[declaration]);
        }

        /// <summary>A type that implements IFormattable or IParsable explicitly did not compile (CS1501, CS0117; round 37, V-05).</summary>
        [Theory]
        [MemberData(nameof(EveryIdInEveryForm))]
        public void What_the_interface_promises_is_what_is_called(string declaration, string form)
        {
            Assert.Equal("id5 True", GeneratorTestHarness.RunProbe(OfId(declaration, form)));
        }

        [Theory]
        [MemberData(nameof(EveryIdInEveryForm))]
        public void The_call_gives_no_warning_in_a_file_that_nobody_can_change(string declaration, string form)
        {
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(OfId(declaration, form), includeRegistry: true));
        }

        /// <summary>
        ///     What C# finds under the name is called, as it was before any type was asked through the interface, although the type
        ///     implements the interface by another method.
        /// </summary>
        [Theory]
        [InlineData("public string ToString(string? format, System.IFormatProvider? provider) => \"own\"; public static Id Parse(string text, System.IFormatProvider? provider) => new();", "own False")]
        [InlineData("public string ToString(string? format, System.Globalization.CultureInfo culture) => \"own\"; public static Id Parse(string text, System.Globalization.CultureInfo culture) => new();", "own False")]
        [InlineData("public string ToString(string? format, System.IFormatProvider? provider, bool full = true) => \"own\"; public static Id Parse(string text, params object[] others) => new();", "own False")]
        [InlineData("internal string ToString(string? format, System.IFormatProvider? provider) => \"own\"; internal static Id Parse(string text, System.IFormatProvider? provider) => new();", "own False")]
        [InlineData("public static Id Parse(System.ReadOnlySpan<char> text, System.IFormatProvider? provider) => new();", "id5 False")]
        [InlineData("public static Five Parse(string text, System.IFormatProvider? provider) => new();", "id5 False")]
        public void A_method_of_its_own_that_CSharp_finds_is_called(string own, string expected)
        {
            var declaration = "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " + ToText + ToValue + own + " } public record Five : Id;";
            foreach (var form in Forms)
                Assert.Equal((form, expected), (form, GeneratorTestHarness.RunProbe(ThereAndBack(form, "Demo.Id", "new() { Number = 5 }", declaration))));
        }

        /// <summary>A type with two methods of its own, beside the ones that implement the interfaces and give another text and another value.</summary>
        private static string Twofold(string name, string own = "public")
        {
            return $"class {name} : System.IFormattable, System.IParsable<{name}> {{ public string From = \"new\"; " +
                   $"{own} string ToString(string? format, System.IFormatProvider? provider) => \"own\"; {own} static {name} Parse(string text, System.IFormatProvider? provider) => new() {{ From = \"own\" }}; " +
                   $"string System.IFormattable.ToString(string? format, System.IFormatProvider? provider) => \"interface\"; static {name} System.IParsable<{name}>.Parse(string text, System.IFormatProvider? provider) => new() {{ From = \"interface\" }}; " +
                   $"static bool System.IParsable<{name}>.TryParse(string? text, System.IFormatProvider? provider, out {name} result) {{ result = new(); return false; }} }}";
        }

        private static readonly Dictionary<string, (string Types, string Id)> OnlyTheMapperSees = new(StringComparer.Ordinal)
        {
            ["a type that is hidden in the one around it"] = ("public partial class Outer { private " + Twofold("Id") + " }", "Id"),
            ["a type that is hidden in a base class of that one"] = ("public partial class Outer : Base { } public class Base { protected " + Twofold("Id") + " }", "Id"),
            ["a type made of a hidden one"] = ("public partial class Outer { private class Key { } } public " + Twofold("Id<T>"), "Id<Key>"),
            ["methods that are hidden in the type around it"] = ("public partial " + Twofold("Outer", "private"), "Outer")
        };

        public static TheoryData<string> WhatOnlyTheMapperSees()
        {
            var data = new TheoryData<string>();
            foreach (var what in OnlyTheMapperSees.Keys)
                data.Add(what);
            return data;
        }

        /// <summary>
        ///     C# is asked where the generated code will stand. At the start of a file, where it was asked, nothing is seen of what a
        ///     type hides, so the interface was called for a type that is <c>private</c> in the one around the mapper.
        /// </summary>
        [Theory]
        [MemberData(nameof(WhatOnlyTheMapperSees))]
        public void What_only_the_mapper_sees_is_called_too(string what)
        {
            var (types, id) = OnlyTheMapperSees[what];
            foreach (var mapper in new[]
                     {
                         "[DwarfMapper][GenerateMap<Src, Dst>][GenerateMap<Dst, Src>] private partial class M;",
                         "[DwarfMapper][GenerateMap<Dst, Src>] private partial class M { [MapProperty(\"Value\", \"Value\", StringFormat = \"F\")] public partial Dst Map(Src s); }"
                     })
                Assert.Equal((mapper, "own own"), (mapper, GeneratorTestHarness.RunProbe($$"""
                    #nullable enable
                    using DwarfMapper;
                    namespace Demo;
                    {{types}}
                    public partial class Outer
                    {
                        private class Src { public {{id}} Value { get; set; } = new(); }
                        private class Dst { public string Value { get; set; } = ""; }
                        {{mapper}}
                        public static string Run() { var there = new M().Map(new Src()); return there.Value + " " + new M().Map(there).Value.From; }
                    }
                    public static class Probe { public static string Run() => Outer.Run(); }
                    """)));
        }

        /// <summary>What the mapper itself hides is seen from every part of it, one without a body included.</summary>
        [Fact]
        public void What_the_mapper_hides_itself_is_called()
        {
            Assert.Equal("own own", GeneratorTestHarness.RunProbe($$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                [DwarfMapper] public partial class M;
                public partial class M
                {
                    private {{Twofold("Id")}}
                    private class Src { public Id Value { get; set; } = new(); }
                    private class Dst { public string Value { get; set; } = ""; }
                    private partial Dst There(Src s);
                    private partial Src Back(Dst d);
                    public string Run() { var there = There(new Src()); return there.Value + " " + Back(there).Value.From; }
                }
                public static class Probe { public static string Run() => new M().Run(); }
                """));
        }

        /// <summary>
        ///     The mapper of a type that hosts its maps is another class, beside it, and sees nothing that the type hides. That holds
        ///     where the type is the first thing in its file too.
        /// </summary>
        [Theory]
        [InlineData("")]
        [InlineData("#nullable enable\n")]
        public void What_a_host_hides_is_not_called(string start)
        {
            Assert.Equal("interface interface", GeneratorTestHarness.RunProbe(start + $$"""
                [DwarfMapper.GenerateMap<Src, Dst>][DwarfMapper.GenerateMap<Dst, Src>] public {{Twofold("Id", "private")}}
                public class Src { public Id Value { get; set; } = new(); }
                public class Dst { public string Value { get; set; } = ""; }
                namespace Demo
                {
                    public static class Probe { public static string Run() { var there = new IdMapper().Map(new Src()); return there.Value + " " + new IdMapper().Map(there).Value.From; } }
                }
                """));
        }

        /// <summary>An extension method is none of the type's own: the generated file does not see what the user's imports.</summary>
        [Fact]
        public void An_extension_method_that_is_imported_is_not_called()
        {
            Assert.Equal("id5", GeneratorTestHarness.RunProbe($$"""
                #nullable enable
                using Others;
                namespace Others
                {
                    public static class Extensions { public static string ToString(this System.IFormattable it, string? format, System.IFormatProvider? provider) => "another"; }
                }
                namespace Demo
                {
                    {{Ids["class"]}}
                    public class Src { public Id Value { get; set; } = new() { Number = 5 }; }
                    public class Dst { public string Value { get; set; } = ""; }
                    [DwarfMapper.DwarfMapper] public partial class M { public partial Dst Map(Src s); }
                    public static class Probe { public static string Run() => new M().Map(new Src()).Value; }
                }
                """));
        }

        /// <summary>Four types of .NET that implement IFormattable explicitly. Three of them cannot be parsed through IParsable.</summary>
        [Theory]
        [InlineData("System.Uri", "new(\"https://example.org/a?b=1\")", "https://example.org/a?b=1")]
        [InlineData("System.Version", "new(1, 2, 3)", "1.2.3")]
        [InlineData("System.Text.Rune", "new('\\u017e')", "\u017e")]
        [InlineData("System.Net.IPAddress", "System.Net.IPAddress.Loopback", "127.0.0.1")]
        public void A_type_of_dotnet_that_implements_it_explicitly_is_written_too(string type, string value, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe($$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Src { public {{type}} Value { get; set; } = {{value}}; }
                public class Dst { public string Value { get; set; } = ""; }
                [DwarfMapper] public partial class M { public partial Dst Map(Src s); }
                public static class Probe { public static string Run() => new M().Map(new Src()).Value; }
                """));
        }

        /// <summary>The text must not depend on where it is written or read.</summary>
        [Fact]
        public void The_interface_is_handed_the_invariant_culture()
        {
            Assert.Equal("invariant True", GeneratorTestHarness.RunProbe(ThereAndBack("member", "Demo.Id", "new() { Number = 1 }",
                "public record Id : System.IFormattable, System.IParsable<Id> { public int Number { get; init; } " +
                "static bool Is(System.IFormatProvider? provider) => ReferenceEquals(provider, System.Globalization.CultureInfo.InvariantCulture); " +
                "string System.IFormattable.ToString(string? format, System.IFormatProvider? provider) => Is(provider) ? \"invariant\" : \"another\"; " +
                "static Id System.IParsable<Id>.Parse(string text, System.IFormatProvider? provider) => new() { Number = Is(provider) ? 1 : 2 }; " +
                "static bool System.IParsable<Id>.TryParse(string? text, System.IFormatProvider? provider, out Id result) { result = new(); return false; } }")));
        }

        /// <summary>
        ///     The two that no culture changes implement the interfaces explicitly, and have a method that takes the text alone and one
        ///     that takes nothing.
        /// </summary>
        [Theory]
        [InlineData("bool", "true")]
        [InlineData("char", "'x'")]
        public void A_truth_value_and_a_character_are_called_by_name(string type, string value)
        {
            var (_, generated) = GeneratorTestHarness.Run(ThereAndBack("member", type, value));
            Assert.Contains($" => {type}.Parse(v);", generated, StringComparison.Ordinal);
            Assert.Contains($"({type} v) => v.ToString();", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("__Parse", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("__Format", generated, StringComparison.Ordinal);
        }

        /// <summary>Only the date and the time of .NET are known to understand "o".</summary>
        [Fact]
        public void A_type_that_shares_its_name_with_one_of_dotnet_keeps_its_own_format()
        {
            Assert.Equal("standard", GeneratorTestHarness.RunProbe(Formatted("TimeOnly", "default", "F",
                    "public readonly struct TimeOnly : System.IFormattable { public string ToString(string? format, System.IFormatProvider? provider) => format ?? \"standard\"; }")
                .Replace("[MapProperty(\"Value\", \"Value\", StringFormat = \"F\")] ", "", StringComparison.Ordinal)));
        }

        /// <summary>
        ///     An interface that is itself an IFormattable has nothing that implements it. Where it says <c>ToString</c> anew, that is
        ///     what C# finds, and where it inherits a second one, C# finds neither (CS0121).
        /// </summary>
        [Theory]
        [InlineData("public interface IShown : System.IFormattable { }", "id5")]
        [InlineData("public interface IShown : System.IFormattable { new string ToString(string? format, System.IFormatProvider? provider) => \"own\"; }", "own")]
        [InlineData("public interface IOther { string ToString(string? format, System.IFormatProvider? provider) => \"another\"; } public interface IShown : IOther, System.IFormattable { }", "id5")]
        public void A_value_that_is_only_known_as_an_interface_is_written_too(string shown, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe($$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                {{shown}}
                {{Ids["class"].Replace("System.IFormattable, System.IParsable<Id>", "IShown, System.IParsable<Id>", StringComparison.Ordinal)}}
                public class Src { public IShown Value { get; set; } = new Id { Number = 5 }; }
                public class Dst { public string Value { get; set; } = ""; }
                [DwarfMapper] public partial class M { public partial Dst Map(Src s); }
                public static class Probe { public static string Run() => new M().Map(new Src()).Value; }
                """));
        }

        [Fact]
        public void An_address_is_parsed()
        {
            Assert.Equal("::1 True", GeneratorTestHarness.RunProbe(ThereAndBack("member", "System.Net.IPAddress", "System.Net.IPAddress.IPv6Loopback").Replace("T Value { get; set; }", "T Value { get; set; } = System.Net.IPAddress.None;", StringComparison.Ordinal)));
        }

        // ── StringFormat on them ───────────────────────────────────────────────────────────────────────────────────

        private static string Formatted(string type, string value, string format, string declaration = "")
        {
            return $$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                {{declaration}}
                public class Src { public {{type}} Value { get; set; } = {{value}}; }
                public class Dst { public string Value { get; set; } = ""; }
                [DwarfMapper] public partial class M { [MapProperty("Value", "Value", StringFormat = "{{format}}")] public partial Dst Map(Src s); }
                public static class Probe { public static string Run() => new M().Map(new Src()).Value; }
                """;
        }

        [Fact]
        public void A_format_reaches_the_method_of_the_interface()
        {
            foreach (var (name, declaration) in Ids)
                Assert.Equal((name, "id005"), (name, GeneratorTestHarness.RunProbe(Formatted("Id", name == "abstract class" ? "new Five()" : "new() { Number = 5 }", "D3", declaration))));
        }

        /// <summary><c>Enum.ToString(string, IFormatProvider)</c> is retired, so an enum gave CS0618 in the generated file.</summary>
        [Theory]
        [InlineData("Level", "D", "5")]
        [InlineData("Level", "X", "00000005")]
        [InlineData("Level", "G", "High")]
        [InlineData("System.Enum", "D", "5")]
        public void An_enum_takes_a_format_without_a_warning(string type, string format, string expected)
        {
            var source = Formatted(type, "Level.High", format, "public enum Level { Low, High = 5 }");
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        /// <summary>
        ///     A <c>char</c> is an IFormattable that takes no notice of the format. It was not refused as a <c>bool</c> is, and the
        ///     generated code did not compile (CS1501).
        /// </summary>
        [Theory]
        [InlineData("char", "'a'")]
        [InlineData("bool", "true")]
        [InlineData("string", "\"a\"")]
        [InlineData("int?", "5")]
        public void A_type_that_takes_no_format_is_refused(string type, string value)
        {
            var report = Assert.Single(GeneratorAssert.Reports(Formatted(type, value, "D3"), "DWARF073"));
            Assert.Contains($"for 'Value' needs a source that takes a format (IFormattable); '{type}' does not", report.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }
}
