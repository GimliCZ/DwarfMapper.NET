// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>One collection helper per container the generator builds, not per destination type it is assigned to.</b>
    ///     A <c>List&lt;int&gt;</c> source mapped to <c>List&lt;int&gt;</c>, <c>IList&lt;int&gt;</c>,
    ///     <c>ICollection&lt;int&gt;</c>, <c>IReadOnlyList&lt;int&gt;</c> and <c>IReadOnlyCollection&lt;int&gt;</c> got
    ///     five helpers with the same body - each fills and returns a <c>List&lt;int&gt;</c> - because the helper's name
    ///     was keyed on the DECLARED destination. Likewise the three set kinds, which all build a <c>HashSet</c>, and
    ///     each immutable interface beside its concrete type.
    /// </summary>
    /// <remarks>
    ///     Found by the generated-code complexity pass (2026-11-16): seven duplicate helpers in this repository's
    ///     IntegrationTests. The dictionary helpers were never affected: they are keyed on the dictionary type they
    ///     return. This test counts helper declarations rather than naming them, because a name is a hash of its key.
    /// </remarks>
    public class CollectionHelperPerEmittedShapeTests
    {
        private const string Members = "L, IL, IC, IRL, IRC, HS, IS, IRS, ImL, IImL, ImS, IImS, E, Arr";

        private static readonly Regex HelperDeclaration = new(@"private (?:static )?\S+ (?<name>__DwarfMapColl\w*)\(",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        private static readonly Regex MemberCall = new(@"\b(?<member>\w+) = (?<helper>__DwarfMapColl\w*)\(",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

        /// <summary>Every destination kind from one <c>List&lt;int&gt;</c> source member each, grouped below by what is built.</summary>
        private static string Source(string mapperAttribute)
        {
            return """
                   #nullable enable
                   using System.Collections.Generic;
                   using System.Collections.Immutable;
                   using DwarfMapper;
                   namespace Demo;
                   public class Src
                   {
                   """ + "\n" + string.Join("\n", Members.Split(", ").Select(m => $"    public List<int> {m} {{ get; set; }} = new();")) + "\n" + """
                   }
                   public class Dst
                   {
                       public List<int> L { get; set; } = new();
                       public IList<int> IL { get; set; } = new List<int>();
                       public ICollection<int> IC { get; set; } = new List<int>();
                       public IReadOnlyList<int> IRL { get; set; } = new List<int>();
                       public IReadOnlyCollection<int> IRC { get; set; } = new List<int>();
                       public HashSet<int> HS { get; set; } = new();
                       public ISet<int> IS { get; set; } = new HashSet<int>();
                       public IReadOnlySet<int> IRS { get; set; } = new HashSet<int>();
                       public ImmutableList<int> ImL { get; set; } = ImmutableList<int>.Empty;
                       public IImmutableList<int> IImL { get; set; } = ImmutableList<int>.Empty;
                       public ImmutableHashSet<int> ImS { get; set; } = ImmutableHashSet<int>.Empty;
                       public IImmutableSet<int> IImS { get; set; } = ImmutableHashSet<int>.Empty;
                       public IEnumerable<int> E { get; set; } = new List<int>();
                       public int[] Arr { get; set; } = [];
                   }
                   """ + "\n" + mapperAttribute + "\npublic partial class M { public partial Dst Map(Src s); }\n";
        }

        /// <summary>
        ///     Under <c>NullCollections = AsNull</c> a null stays null in a member that can hold one and is an empty collection in a
        ///     member that cannot. So one mapper needs two helpers for one pair of types, whichever of the members comes first.
        /// </summary>
        [Theory]
        [InlineData("List<int>", "List<long>")]
        [InlineData("List<int>", "long[]")]
        [InlineData("List<int>", "HashSet<long>")]
        [InlineData("List<int>", "IReadOnlyList<long>")]
        [InlineData("int[]", "List<long>")]
        [InlineData("Dictionary<string, int>", "Dictionary<string, long>")]
        public void A_null_that_stays_and_one_that_becomes_empty_go_through_two_helpers(string source, string destination)
        {
            Assert.Equal("0|null", Mapped("", "?"));
            Assert.Equal("null|0", Mapped("?", ""));

            object? Mapped(string first, string second)
            {
                var (_, _, assembly, errors) = GeneratorTestHarness.RunAndEmit($$"""
                    #nullable enable
                    using System.Collections.Generic;
                    using System.Linq;
                    using DwarfMapper;
                    namespace Demo;
                    public class Src { public {{source}}? A { get; set; } public {{source}}? B { get; set; } }
                    public class Dst { public {{destination}}{{first}} A { get; set; } = null!; public {{destination}}{{second}} B { get; set; } = null!; }
                    [DwarfMapper(NullCollections = NullCollectionStrategy.AsNull)]
                    public partial class M { public partial Dst Map(Src s); }
                    public static class Probe
                    {
                        public static string Run()
                        {
                            var d = new M().Map(new Src());
                            return $"{(d.A is null ? "null" : d.A.Count())}|{(d.B is null ? "null" : d.B.Count())}";
                        }
                    }
                    """);
                Assert.Empty(errors);
                return assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null);
            }
        }

        public static TheoryData<string> Mappers =>
            new()
            {
                "[DwarfMapper]",
                "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]"
            };

        [Theory]
        [MemberData(nameof(Mappers))]
        public void Each_container_built_gets_one_helper(string mapperAttribute)
        {
            var generated = GeneratorAssert.CompilesClean(Source(mapperAttribute), NullableContextOptions.Enable);
            var declared = HelperDeclaration.Matches(generated).Select(m => m.Groups["name"].Value).ToList();

            // List, HashSet, ImmutableList, ImmutableHashSet, the lazy IEnumerable and the array: six bodies, each once.
            Assert.True(declared.Count == 6 && declared.Distinct(StringComparer.Ordinal).Count() == 6,
                "expected six collection helpers, one per container built; declared: " + string.Join(", ", declared) + "\n--- generated ---\n" + generated);
        }

        [Theory]
        [MemberData(nameof(Mappers))]
        public void Destinations_that_get_the_same_container_call_the_same_helper(string mapperAttribute)
        {
            var generated = GeneratorAssert.CompilesClean(Source(mapperAttribute), NullableContextOptions.Enable);
            var helperOf = MemberCall.Matches(generated)
                .GroupBy(m => m.Groups["member"].Value, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(m => m.Groups["helper"].Value).Distinct(StringComparer.Ordinal).Single(), StringComparer.Ordinal);

            foreach (var family in new[] { new[] { "L", "IL", "IC", "IRL", "IRC" }, new[] { "HS", "IS", "IRS" }, new[] { "ImL", "IImL" }, new[] { "ImS", "IImS" } })
            {
                var helpers = family.Select(member => helperOf.TryGetValue(member, out var helper) ? helper : "(no helper call for " + member + ")").Distinct(StringComparer.Ordinal).ToList();
                Assert.True(helpers.Count == 1, string.Join("/", family) + " call " + string.Join(", ", helpers) + "\n--- generated ---\n" + generated);
            }

            // The lazy IEnumerable and the array are bodies of their own, apart from every family above and each other.
            Assert.Equal(6, new[] { "L", "HS", "ImL", "ImS", "E", "Arr" }.Select(member => helperOf[member]).Distinct(StringComparer.Ordinal).Count());
        }

        [Fact]
        public void Every_destination_still_receives_its_elements_in_the_container_it_always_got()
        {
            var (assembly, errors) = GeneratorTestHarness.EmitAssembly(Source("[DwarfMapper]"));
            Assert.True(assembly is not null, "did not emit: " + string.Join(", ", errors.Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));

            var src = Instance(assembly, "Demo.Src");
            foreach (var member in Members.Split(", "))
                Property(src, member).SetValue(src, new List<int> { 3, 1, 2 });
            var mapper = Instance(assembly, "Demo.M");
            var map = mapper.GetType().GetMethod("Map");
            Assert.NotNull(map);
            var dst = map.Invoke(mapper, [src]);
            Assert.NotNull(dst);

            foreach (var (member, built) in new[]
                     {
                         ("L", typeof(List<int>)), ("IL", typeof(List<int>)), ("IC", typeof(List<int>)), ("IRL", typeof(List<int>)), ("IRC", typeof(List<int>)),
                         ("HS", typeof(HashSet<int>)), ("IS", typeof(HashSet<int>)), ("IRS", typeof(HashSet<int>)), ("Arr", typeof(int[]))
                     })
            {
                var value = Property(dst, member).GetValue(dst);
                Assert.NotNull(value);
                Assert.True(value.GetType() == built, member + " holds " + value.GetType().Name + ", expected " + built.Name);
                Assert.Equal(new[] { 1, 2, 3 }, ((IEnumerable)value).Cast<int>().Order());
            }

            foreach (var member in new[] { "ImL", "IImL", "ImS", "IImS", "E" })
            {
                var value = Assert.IsAssignableFrom<IEnumerable<int>>(Property(dst, member).GetValue(dst));
                Assert.Equal(new[] { 1, 2, 3 }, value.Order());
            }
        }

        private static PropertyInfo Property(object target, string member)
        {
            var property = target.GetType().GetProperty(member);
            Assert.NotNull(property);
            return property;
        }

        private static object Instance(Assembly assembly, string typeName)
        {
            var type = assembly.GetType(typeName);
            Assert.NotNull(type);
            var instance = Activator.CreateInstance(type);
            Assert.NotNull(instance);
            return instance;
        }
    }
}
