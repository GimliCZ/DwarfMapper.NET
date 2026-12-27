// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A map is registered where both of its types are public, for other assemblies to ask for. One of an <c>internal</c> type asked
    ///     for through the facade is never there (round 37, M-69): the call compiled, was left out of what a root checks, and threw when it
    ///     ran, also beside a map of the very types.
    /// </summary>
    public class FacadeCallsForTypesThatAreNotPublicTests
    {
        private const string Types = """
                                     #nullable enable
                                     using System;
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     using static DwarfMapper.Dwarf;
                                     ASSEMBLY
                                     namespace Demo;
                                     public class Open { public string Name { get; set; } = "n"; }
                                     public class OpenDto { public string Name { get; set; } = ""; }
                                     internal class Lone { public string Name { get; set; } = "n"; }
                                     internal class LoneDto { public string Name { get; set; } = ""; }
                                     internal static class Den { public class Kept { public string Name { get; set; } = "n"; } }
                                     public interface INamed { string Name { get; } }
                                     internal class Derived : Open { }
                                     internal class Further : Derived { }
                                     internal struct Dot : INamed { public string Name { get; set; } }
                                     internal class Named : INamed { public string Name { get; set; } = "n"; }

                                     """;

        private const string NotRegistered = "DWARF125 Warning: this asks for a registered map of 'Lone' to 'LoneDto', and no mapper registers one: only maps between public types are registered, " +
                                             "and 'Lone' and 'LoneDto' are not public. Call the mapper itself, or make them public.";

        [Theory]
        [InlineData("the static call", "", "", "Dwarf.Map<Lone, LoneDto>(new Lone())")]
        [InlineData("the static call without its class", "", "", "Map<Lone, LoneDto>(new Lone())")]
        [InlineData("the facade, by the target", "", "", "DwarfMapperFacade.Instance.Map<LoneDto>(new Lone())")]
        [InlineData("the facade, by both", "", "", "DwarfMapperFacade.Instance.Map<Lone, LoneDto>(new Lone())")]
        [InlineData("a declared use", "", "[UsesMap<Lone, LoneDto>]", "")]
        [InlineData("a declared use by types", "", "[UsesMap(typeof(Lone), typeof(LoneDto))]", "")]
        [InlineData("a declared use of the assembly", "[assembly: UsesMap(typeof(Demo.Lone), typeof(Demo.LoneDto))]", "", "")]
        [InlineData("a declared use of the assembly, generic", "[assembly: UsesMap<Demo.Lone, Demo.LoneDto>]", "", "")]
        public void Each_way_to_ask_for_one_is_reported_where_it_stands(string what, string onTheAssembly, string onTheClass, string call)
        {
            ArgumentNullException.ThrowIfNull(call);
            ArgumentNullException.ThrowIfNull(onTheClass);
            ArgumentNullException.ThrowIfNull(onTheAssembly);
            var source = Types.Replace("ASSEMBLY", onTheAssembly, StringComparison.Ordinal) +
                         $"[DwarfMapper] [GenerateMap<Lone, LoneDto>] internal partial class M {{ }}\n{onTheClass} internal static class User {{ public static object? Use() => {(call.Length > 0 ? call : "null")}; }}";

            var said = Assert.Single(Reports(source));
            Assert.Equal((what, NotRegistered), (what, Text(said)));
            // At the name of the call, or at the attribute.
            var written = call.Length > 0 ? call[call.IndexOf("Map<", StringComparison.Ordinal)..] : (onTheClass + onTheAssembly).Replace("[assembly: ", "", StringComparison.Ordinal).TrimStart('[');
            Assert.StartsWith(written, source[said.Location.SourceSpan.Start..], StringComparison.Ordinal);
        }

        /// <summary>Both ways out are taken: the mapper itself is called, and the types are made public. Then nothing is reported and the map runs.</summary>
        [Theory]
        [InlineData("the mapper itself", "internal", "new M().Map(new Lone()).Name")]
        [InlineData("public types", "public", "DwarfMapperFacade.Instance.Map<LoneDto>(new Lone()).Name")]
        public void What_the_report_says_helps(string what, string access, string call)
        {
            var source = Types.Replace("ASSEMBLY", "", StringComparison.Ordinal).Replace("internal class Lone", access + " class Lone", StringComparison.Ordinal) +
                         $"[DwarfMapper] [GenerateMap<Lone, LoneDto>] {access} partial class M {{ }}\npublic static class Probe {{ public static string Run() => {call}; }}";
            Assert.Equal((what, ""), (what, string.Join("; ", Reports(source).Select(Text))));
            Assert.Equal((what, "n"), (what, GeneratorTestHarness.RunProbe(source)));
        }

        /// <summary>Whatever is not public is named, once, also deep inside, and whether or not the other type is known.</summary>
        [Theory]
        [InlineData("Map<Lone, OpenDto>(new Lone())", "'Lone' to 'OpenDto'", "'Lone' is", "it")]
        [InlineData("Map<Open, LoneDto>(new Open())", "'Open' to 'LoneDto'", "'LoneDto' is", "it")]
        [InlineData("Map<Lone, Lone>(new Lone())", "'Lone' to 'Lone'", "'Lone' is", "it")]
        [InlineData("Map<Den.Kept, OpenDto>(new Den.Kept())", "'Kept' to 'OpenDto'", "'Den' is", "it")]
        [InlineData("Map<Dot, OpenDto>(new Dot())", "'Dot' to 'OpenDto'", "'Dot' is", "it")]
        [InlineData("Map<Derived, LoneDto>(new Derived())", "'Derived' to 'LoneDto'", "'Derived' and 'LoneDto' are", "them")]
        [InlineData("Map<Lone[], List<LoneDto>>(new Lone[0])", "'Lone[]' to 'List<LoneDto>'", "'Lone' and 'LoneDto' are", "them")]
        [InlineData("Map<Dictionary<string, Lone>, OpenDto>(new())", "'Dictionary<string, Lone>' to 'OpenDto'", "'Lone' is", "it")]
        [InlineData("DwarfMapperFacade.Instance.Map<LoneDto>((object)new Open())", "'object' to 'LoneDto'", "'LoneDto' is", "it")]
        public void What_is_not_public_is_named(string call, string pair, string named, string them)
        {
            Assert.Equal((call, $"DWARF125 Warning: this asks for a registered map of {pair}, and no mapper registers one: only maps between public types are registered, and {named} not public. " +
                                $"Call the mapper itself, or make {them} public."),
                (call, Text(Assert.Single(Reports(Calling(call))))));
        }

        /// <summary>Of a type that nobody can write down there is another way out.</summary>
        [Fact]
        public void An_anonymous_type_cannot_be_made_public()
        {
            Assert.EndsWith("'<anonymous type: string Name>' is not public. Map from a type of your own that is.",
                Text(Assert.Single(Reports(Calling("DwarfMapperFacade.Instance.Map<OpenDto>(new { Name = \"n\" })")))), StringComparison.Ordinal);
        }

        /// <summary>
        ///     When it runs, the map of a base type or an interface takes the object, without the members that only its own type has. To ask for
        ///     that map is a way out as well, and what the report writes down is applied.
        /// </summary>
        [Theory]
        [InlineData("Derived", "Open")]
        [InlineData("Further", "Open")]
        [InlineData("Named", "INamed")]
        public void A_map_of_a_public_base_type_can_be_asked_for(string type, string asked)
        {
            var one = Types.Replace("ASSEMBLY", "", StringComparison.Ordinal) + $"[DwarfMapper] [GenerateMap<{asked}, OpenDto>] public partial class M {{ }}\npublic static class Probe {{ public static string Run() => ";
            Assert.EndsWith($"and '{type}' is not public. Call the mapper itself, make it public, or, where one of '{asked}' is registered, ask for that: it is one as well.",
                Text(Assert.Single(Reports(one + $"DwarfMapperFacade.Instance.Map<{type}, OpenDto>(new {type}()).Name; }}"))), StringComparison.Ordinal);
            var followed = one + $"DwarfMapperFacade.Instance.Map<{asked}, OpenDto>(new {type}()).Name; }}";
            Assert.Empty(Reports(followed));
            Assert.Equal("n", GeneratorTestHarness.RunProbe(followed));
        }

        /// <summary>
        ///     The registry goes by the type that the object has when the call runs. That is never an interface, so of a call by one nothing is
        ///     known, and the map of the object's own type serves it. A declared use names the pair itself, and there is none of that.
        /// </summary>
        [Fact]
        public void An_object_behind_an_interface_has_a_type_of_its_own()
        {
            var source = Types.Replace("ASSEMBLY", "", StringComparison.Ordinal) + """
                internal interface IHave { string Name { get; } }
                public class Src : IHave { public string Name { get; set; } = "s"; }
                [DwarfMapper] [GenerateMap<Src, OpenDto>] public partial class M { }
                public static class Probe { public static string Run() { IHave one = new Src(); return DwarfMapperFacade.Instance.Map<OpenDto>(one).Name + DwarfMapperFacade.Instance.Map<IHave, OpenDto>(one).Name; } }
                """;
            Assert.Empty(Reports(source));
            Assert.Equal("ss", GeneratorTestHarness.RunProbe(source));

            Assert.Contains("and 'IHave' is not public", Text(Assert.Single(Reports(source + "\n[UsesMap<IHave, OpenDto>] internal static class User { }"))), StringComparison.Ordinal);
            Assert.Contains("a registered map of 'IHave' to 'LoneDto'",
                Text(Assert.Single(Reports(source + "\ninternal static class User { public static object Use(IHave one) => DwarfMapperFacade.Instance.Map<LoneDto>(one); }"))), StringComparison.Ordinal);
            Assert.Contains("and 'Lone' is not public",
                Text(Assert.Single(Reports(source + "\ninternal static class User { public static object Use(IEnumerable<Lone> many) => DwarfMapperFacade.Instance.Map<List<OpenDto>>(many); }"))), StringComparison.Ordinal);
        }

        /// <summary>What is public is asked for as it is, an interface and a text as well: a root says so when nothing maps it.</summary>
        [Theory]
        [InlineData("DwarfMapperFacade.Instance.Map<OpenDto>((INamed)new Named())", "global::Demo.INamed")]
        [InlineData("DwarfMapperFacade.Instance.Map<List<char>>(\"text\")", "string")]
        public void What_is_public_is_asked_for_as_it_is(string call, string asked)
        {
            Assert.Contains($"DWARF061: the map '{asked}' -> ",
                Text(Assert.Single(Reports(Calling(call).Replace("namespace Demo;", "[assembly: DwarfMapperValidationRoot]\nnamespace Demo;", StringComparison.Ordinal)))), StringComparison.Ordinal);
        }

        /// <summary>What stands for a type is of one that is known when the call runs, whatever it is said to be: a root has nothing to look for.</summary>
        [Theory]
        [InlineData("public static object? Use<S>(S many) where S : class, IEnumerable<Open> => Dwarf.Map<S, List<OpenDto>>(many);")]
        [InlineData("public static object? Use<S>(S many) where S : List<Open> => DwarfMapperFacade.Instance.Map<List<OpenDto>>(many);")]
        public void What_stands_for_a_collection_is_not_asked_for(string member)
        {
            var source = Types.Replace("ASSEMBLY", "[assembly: DwarfMapperValidationRoot]", StringComparison.Ordinal) + "internal static class User { " + member + " }";
            Assert.Equal((member, ""), (member, string.Join("; ", Reports(source).Select(Text))));
        }

        /// <summary>
        ///     All that a collection of one's own holds is there through its public base type or interface as well, and that one's map serves
        ///     the call. So it is asked for, and looked for by a root. An object that is made of it has a place for its other members, and a
        ///     collection of other elements leaves out what only those have.
        /// </summary>
        [Theory]
        [InlineData("a list", "class Bag : List<Open> { }", "new Bag { new Open() }", "global::System.Collections.Generic.List<global::Demo.Open>")]
        [InlineData("a list, further up", "class Bag : Sack { } internal class Sack : List<Open> { }", "new Bag { new Open() }", "global::System.Collections.Generic.List<global::Demo.Open>")]
        [InlineData("what can only be enumerated", "class Bag : IEnumerable<Open> { public IEnumerator<Open> GetEnumerator() { yield return new Open(); } System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); }",
            "new Bag()", "global::System.Collections.Generic.IEnumerable<global::Demo.Open>")]
        public void A_collection_of_ones_own_is_asked_for_as_the_public_one_it_is(string what, string bag, string made, string asked)
        {
            string With(string assembly, string mapper) => Types.Replace("ASSEMBLY", assembly, StringComparison.Ordinal) + $$"""
                internal {{bag}}
                {{mapper}}
                public static class Probe { public static string Run() => DwarfMapperFacade.Instance.Map<List<OpenDto>>({{made}})[0].Name; }
                """;
            const string Mapper = "[DwarfMapper] [GenerateMap<Open, OpenDto>] public partial class M { }";
            foreach (var assembly in new[] { "", "[assembly: DwarfMapperValidationRoot]" })
            {
                Assert.Equal((what, assembly, ""), (what, assembly, string.Join("; ", Reports(With(assembly, Mapper)).Select(Text))));
                Assert.Equal((what, assembly, "n"), (what, assembly, GeneratorTestHarness.RunProbe(With(assembly, Mapper))));
            }

            Assert.Contains($"DWARF061: the map '{asked}' -> 'global::System.Collections.Generic.List<global::Demo.OpenDto>'",
                Text(Assert.Single(Reports(With("[assembly: DwarfMapperValidationRoot]", "")))), StringComparison.Ordinal);
            Assert.Contains("a registered map of 'Bag' to 'OpenDto'", Text(Assert.Single(Reports(With("", Mapper).Replace("Map<List<OpenDto>>", "Map<OpenDto>", StringComparison.Ordinal).Replace(")[0]", ")", StringComparison.Ordinal)))),
                StringComparison.Ordinal);
            Assert.Contains("a registered map of 'Bag' to 'List<OpenDto>'",
                Text(Assert.Single(Reports(With("", Mapper).Replace("<Open>", "<Derived>", StringComparison.Ordinal).Replace("new Open()", "new Derived()", StringComparison.Ordinal)))), StringComparison.Ordinal);
        }

        /// <summary>
        ///     A map that the project registers by hand is for any types, and serves the call. Which types those are is known when it runs, so
        ///     such a project is told nothing.
        /// </summary>
        [Theory]
        [InlineData("DwarfMapperRegistry.Register(typeof(Lone), typeof(LoneDto), one => new LoneDto { Name = ((Lone)one).Name + \"!\" })", "n!")]
        [InlineData("Register(typeof(Lone), typeof(LoneDto), one => new LoneDto { Name = ((Lone)one).Name + \"!\" })", "n!")]
        [InlineData("DwarfMapperRegistry.RegisterMany([(typeof(Lone), typeof(LoneDto), one => new LoneDto { Name = ((Lone)one).Name + \"!\" })])", "n!")]
        [InlineData("Other.Register(typeof(Lone), typeof(LoneDto), one => new LoneDto())", "reported")]
        [InlineData("((dynamic)\"\").Register(typeof(Lone), typeof(LoneDto))", "reported")]
        [InlineData("DwarfMapperRegistry.IsProvided(typeof(Lone), typeof(LoneDto)).ToString()", "reported")]
        public void A_map_registered_by_hand_serves_the_call(string registered, string expected)
        {
            var source = Types.Replace("ASSEMBLY", "using static DwarfMapper.DwarfMapperRegistry;", StringComparison.Ordinal) +
                         "internal static class Other { public static void Register(Type s, Type d, Func<object, object> map) { } }\n" +
                         "public static class Probe { public static string Run() { " + registered + "; return DwarfMapperFacade.Instance.Map<LoneDto>(new Lone()).Name; } }";
            Assert.Equal((registered, expected == "reported" ? NotRegistered : ""), (registered, string.Join("; ", Reports(source).Select(Text))));
            if (expected != "reported")
            {
                Assert.Equal((registered, expected), (registered, GeneratorTestHarness.RunProbe(source)));
            }
        }

        /// <summary>The same for a map that updates an object, which is asked for and registered in ways of its own.</summary>
        [Theory]
        [InlineData("DwarfMapperRegistry.RegisterUpdate(typeof(Lone), typeof(LoneDto), (one, into) => ((LoneDto)into).Name = ((Lone)one).Name + \"!\");", "")]
        [InlineData("", NotRegistered)]
        public void An_update_is_asked_for_in_the_same_way(string registered, string expected)
        {
            var source = Types.Replace("ASSEMBLY", "", StringComparison.Ordinal) + "public static class Probe { public static string Run() { " + registered +
                         " var into = new LoneDto(); DwarfMapperFacade.Instance.Map<Lone, LoneDto>(new Lone(), into); return into.Name; } }";
            Assert.Equal(expected, string.Join("; ", Reports(source).Select(Text)));
            if (string.IsNullOrEmpty(expected))
            {
                Assert.Equal("n!", GeneratorTestHarness.RunProbe(source));
            }
        }

        /// <summary>Types that are public are looked for by the root, and of one that is not told nothing is known.</summary>
        [Theory]
        [InlineData("public static object? Use() => Dwarf.Map<Open, OpenDto>(new Open());")]
        [InlineData("public static object? Use(object any) => DwarfMapperFacade.Instance.Map<OpenDto>(any);")]
        [InlineData("public static object? Use(dynamic any) => DwarfMapperFacade.Instance.Map<OpenDto>((object)any);")]
        [InlineData("public static object? Use<S, D>(S one) where S : class where D : class => Dwarf.Map<S, D>(one);")]
        [InlineData("public static object? Use<S>(List<S> many) => Dwarf.Map<List<S>, OpenDto>(many);")]
        [InlineData("public static object? Use() => Other.Map<LoneDto>(new Lone()); private static class Other { public static T? Map<T>(object o) => default; }")]
        public void Nothing_is_said_of_other_calls(string member)
        {
            Assert.Equal((member, ""), (member, string.Join("; ", Reports(Types.Replace("ASSEMBLY", "", StringComparison.Ordinal) + "internal static class User { " + member + " }").Select(Text))));
        }

        private static string Calling(string call)
        {
            return Types.Replace("ASSEMBLY", "", StringComparison.Ordinal) + $"internal static class User {{ public static object? Use() => {call}; }}";
        }

        private static Diagnostic[] Reports(string source)
        {
            return [.. GeneratorTestHarness.Run(source).Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning)];
        }

        private static string Text(Diagnostic said)
        {
            return said.Id + " " + said.Severity + ": " + said.GetMessage(CultureInfo.InvariantCulture);
        }
    }
}
