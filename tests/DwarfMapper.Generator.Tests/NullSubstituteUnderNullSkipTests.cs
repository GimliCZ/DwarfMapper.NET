// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>A member's own <c>NullSubstitute</c> applies under the null skip.</b> <c>[MapNullSkip]</c>,
    ///     <c>[MapNullSkip&lt;S, T&gt;]</c>, <c>SkipNullSourceMembers</c> and its assembly default guarded a member that
    ///     also carried <c>[MapProperty(NullSubstitute = …)]</c> like any other:
    ///     <c>if (a.Note is not null) t.Note = a.Note ?? "n/a";</c>. The substitute could never run, a null source kept
    ///     the destination's value instead of becoming <c>"n/a"</c>, and nothing said so.
    /// </summary>
    /// <remarks>
    ///     Owner ruling 2026-12-06: the substitute wins. It is the more specific statement - it names one member and
    ///     says what a null becomes there - so the skip pass leaves the member alone, as it already leaves When= and
    ///     <c>[MapValue]</c> members. The rejected alternative kept the guard and reported the dead substitute as
    ///     DWARF116, the way <c>AllowNull</c> under the skip is reported; <c>AllowNull</c> states no value, so there
    ///     the guard contradicts nothing.
    /// </remarks>
    public class NullSubstituteUnderNullSkipTests
    {
        private const string Types = """
                                     #nullable enable
                                     using DwarfMapper;
                                     namespace Demo;
                                     public class A { public string? Note { get; set; } public string? Name { get; set; } }
                                     public class B { public string Note { get; set; } = "kept"; public string? Name { get; set; } = "kept"; }
                                     """;

        private const string Substitute = "[MapProperty(nameof(A.Note), nameof(B.Note), NullSubstitute = \"n/a\")]";

        /// <summary>The four ways the skip is switched on, each with the substitute written where that form reads it.</summary>
        public static TheoryData<string, string> SkipForms =>
            new()
            {
                {
                    "method-scoped [MapNullSkip]",
                    "[DwarfMapper] public partial class M { [MapNullSkip] " + Substitute + " public partial B Map(A a); }"
                },
                {
                    "pair-scoped [MapNullSkip<A, B>]",
                    "[DwarfMapper] [MapNullSkip<A, B>] public partial class M { " + Substitute + " public partial B Map(A a); }"
                },
                {
                    "SkipNullSourceMembers on the mapper",
                    "[DwarfMapper(SkipNullSourceMembers = true)] public partial class M { " + Substitute + " public partial B Map(A a); }"
                },
                {
                    "the assembly default",
                    "[assembly: DwarfMapperDefaults(SkipNullSourceMembers = true)]\n[DwarfMapper] public partial class M { " + Substitute + " public partial B Map(A a); }"
                }
            };

        private static string Source(string mapper)
        {
            // An assembly attribute must precede the namespace declaration, so it is lifted out of the mapper text.
            const string AssemblyLine = "[assembly: DwarfMapperDefaults(SkipNullSourceMembers = true)]\n";
            return mapper.StartsWith(AssemblyLine, StringComparison.Ordinal)
                ? Types.Replace("namespace Demo;", AssemblyLine + "namespace Demo;", StringComparison.Ordinal) + mapper[AssemblyLine.Length..]
                : Types + mapper;
        }

        [Theory]
        [MemberData(nameof(SkipForms))]
        public void The_substituted_member_is_not_guarded_and_its_neighbour_still_is(string form, string mapper)
        {
            ArgumentNullException.ThrowIfNull(mapper);
            var generated = GeneratorAssert.CompilesClean(Source(mapper), NullableContextOptions.Enable);

            Assert.True(generated.Contains("Note = a.Note ?? \"n/a\"", StringComparison.Ordinal), form + ": the substitute is not emitted\n" + generated);
            Assert.False(generated.Contains("if (a.Note is not null)", StringComparison.Ordinal), form + ": the substituted member is still guarded\n" + generated);
            Assert.True(generated.Contains("if (a.Name is not null)", StringComparison.Ordinal), form + ": the skip no longer guards the other member\n" + generated);
        }

        [Fact]
        public void A_null_source_becomes_the_substitute_and_its_neighbour_keeps_the_destination_value()
        {
            var mapped = MapAtRuntime(Types + "[DwarfMapper] public partial class M { [MapNullSkip] " + Substitute + " public partial B Map(A a); }",
                "Map",
                note: null,
                name: null);

            Assert.Equal("n/a", mapped.Note);
            Assert.Equal("kept", mapped.Name);
        }

        [Fact]
        public void An_update_into_overwrites_with_the_substitute_and_leaves_the_neighbour_alone()
        {
            // update-into reads its [MapProperty] from the method itself, so the substitute sits on Update.
            var mapped = MapAtRuntime(Types + "[DwarfMapper] public partial class M { [MapNullSkip] " + Substitute + " public partial void Update(A a, B b); }",
                "Update",
                note: null,
                name: null);

            Assert.Equal("n/a", mapped.Note);
            Assert.Equal("kept", mapped.Name);
        }

        [Fact]
        public void A_non_null_source_still_maps_over_the_destination_value()
        {
            var mapped = MapAtRuntime(Types + "[DwarfMapper] public partial class M { [MapNullSkip] " + Substitute + " public partial B Map(A a); }",
                "Map",
                note: "written",
                name: "written");

            Assert.Equal("written", mapped.Note);
            Assert.Equal("written", mapped.Name);
        }

        /// <summary>
        ///     Compiles <paramref name="source" />, maps an <c>A</c> holding the two values, and reads both members of the
        ///     <c>B</c> it produced: the returned one for a new-object map, the passed-in one (which starts at its own
        ///     defaults, "kept") for an update-into.
        /// </summary>
        private static (string? Note, string? Name) MapAtRuntime(string source, string method, string? note, string? name)
        {
            var (assembly, errors) = GeneratorTestHarness.EmitAssembly(source);
            Assert.True(assembly is not null, "did not emit: " + string.Join(", ", errors.Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));

            var a = Instance(assembly, "Demo.A");
            Set(a, "Note", note);
            Set(a, "Name", name);
            var mapper = Instance(assembly, "Demo.M");
            var map = mapper.GetType().GetMethod(method);
            Assert.NotNull(map);

            object? b;
            if (map.ReturnType == typeof(void))
            {
                b = Instance(assembly, "Demo.B");
                map.Invoke(mapper, [a, b]);
            }
            else
            {
                b = map.Invoke(mapper, [a]);
            }

            Assert.NotNull(b);
            return (Get(b, "Note"), Get(b, "Name"));
        }

        private static object Instance(Assembly assembly, string typeName)
        {
            var type = assembly.GetType(typeName);
            Assert.NotNull(type);
            var instance = Activator.CreateInstance(type);
            Assert.NotNull(instance);
            return instance;
        }

        private static void Set(object target, string property, string? value)
        {
            var p = target.GetType().GetProperty(property);
            Assert.NotNull(p);
            p.SetValue(target, value);
        }

        private static string? Get(object target, string property)
        {
            var p = target.GetType().GetProperty(property);
            Assert.NotNull(p);
            return (string?)p.GetValue(target);
        }
    }
}
