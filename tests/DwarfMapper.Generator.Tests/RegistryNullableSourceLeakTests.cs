// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     The <c>[MapTo]</c> registry wrote a nullable reference straight into a non-nullable one —
    ///     <c>Name = source.Name,</c> for <c>string? Name</c> into <c>string Name</c> — so the consumer's build got
    ///     <c>CS8601</c> (and <c>CS8604</c> for a collection element) from inside <c>__DwarfRegistry_*.g.cs</c>, a file
    ///     they cannot edit, and no DwarfMapper diagnostic said anything. The only way out was a project-wide
    ///     <c>&lt;NoWarn&gt;CS8601&lt;/NoWarn&gt;</c>, which silences every real CS8601 in the project too.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Found 2026-10-11 while deciding whether <c>[MapProperty(AllowNull = true)]</c> has anything to accept
    ///         at the registry. It hid behind a corpus hole: <c>GeneratedCodeIsWarningFreeTests</c> runs the registry
    ///         only where a test opts in (<c>includeRegistry</c>), and the one registry case there maps
    ///         <c>Child?</c> into <c>ChildDto?</c> — nullable into nullable, the one combination that cannot leak.
    ///     </para>
    ///     <para>
    ///         The fix is the class model's rule for a raw assignment (<c>MemberMap.NullRefIntoNonNullable</c>):
    ///         null-forgive the access so the generated file compiles clean, and say so in DwarfMapper's own voice -
    ///         <c>DWARFR15</c>, the registry twin of <c>DWARF070</c>, with remedies that exist at this front door.
    ///         A nested object goes through a synthesized helper that is null-TOLERANT, which is the class model's
    ///         recorded exception too, so it is pinned here as unchanged rather than reported.
    ///     </para>
    /// </remarks>
    public class RegistryNullableSourceLeakTests
    {
        private const string Member = """
                                      using DwarfMapper;
                                      namespace T;
                                      [MapTo(typeof(Dst))] public class Src { public string? Name { get; set; } public int Id { get; set; } }
                                      public class Dst { public string Name { get; set; } = ""; public int Id { get; set; } }
                                      """;

        private const string ListElement = """
                                           using System.Collections.Generic;
                                           using DwarfMapper;
                                           namespace T;
                                           [MapTo(typeof(Dst))] public class Src { public List<string?> Tags { get; set; } = new(); }
                                           public class Dst { public List<string> Tags { get; set; } = new(); }
                                           """;

        private const string ArrayElement = """
                                            using DwarfMapper;
                                            namespace T;
                                            [MapTo(typeof(Dst))] public class Src { public string?[] Tags { get; set; } = new string?[2]; }
                                            public class Dst { public string[] Tags { get; set; } = System.Array.Empty<string>(); }
                                            """;

        private const string NestedMember = """
                                            using DwarfMapper;
                                            namespace T;
                                            [MapTo(typeof(Dst))] public class Src { public Child Child { get; set; } = new(); }
                                            public class Child { public string? Name { get; set; } }
                                            public class Dst { public ChildDto Child { get; set; } = new(); }
                                            public class ChildDto { public string Name { get; set; } = ""; }
                                            """;

        private const string ImplicitToObject = """
                                                using DwarfMapper;
                                                namespace T;
                                                [MapTo(typeof(Dst))] public class Src { public string? Name { get; set; } }
                                                public class Dst { public object Name { get; set; } = ""; }
                                                """;

        private const string DictionaryValue = """
                                               using System.Collections.Generic;
                                               using DwarfMapper;
                                               namespace T;
                                               [MapTo(typeof(Dst))] public class Src { public Dictionary<string, string?> Lookup { get; set; } = new(); }
                                               public class Dst { public Dictionary<string, string> Lookup { get; set; } = new(); }
                                               """;

        private const string InterfaceView = """
                                             using System.Collections.Generic;
                                             using DwarfMapper;
                                             namespace T;
                                             [MapTo(typeof(Dst))] public class Src { public List<string?> Tags { get; set; } = new(); }
                                             public class Dst { public IReadOnlyList<string> Tags { get; set; } = new List<string>(); }
                                             """;

        // No null can land - what the source holds is non-null - but Lazy<T> is invariant, so C# still warns
        // (CS8619) about the annotation mismatch. Forgiven, and NOT reported: there is no risk to report.
        private const string InvariantWidening = """
                                                 using System;
                                                 using DwarfMapper;
                                                 namespace T;
                                                 [MapTo(typeof(Dst))] public class Src { public Lazy<string> Tag { get; set; } = new(""); }
                                                 public class Dst { public Lazy<string?> Tag { get; set; } = new(); }
                                                 """;

        // Collections that C# would assign, or warn about (CS8619, CS8620), are built again since round 37 (R-04): the
        // element, the key and the comparer each meet the annotation on their own.
        private const string WidenedCollections = """
                                                  using System.Collections.Generic;
                                                  using System.Collections.Immutable;
                                                  using DwarfMapper;
                                                  namespace T;
                                                  [MapTo(typeof(Dst))]
                                                  public class Src
                                                  {
                                                      public List<string> Tags { get; set; } = new();
                                                      public HashSet<string> Codes { get; set; } = new();
                                                      public ImmutableHashSet<string> Marks { get; set; } = ImmutableHashSet<string>.Empty;
                                                      public ImmutableList<string> Names { get; set; } = ImmutableList<string>.Empty;
                                                      public ImmutableArray<string> Parts { get; set; }
                                                      public ImmutableArray<string> Places { get; set; }
                                                      public KeyValuePair<string, string> Pair { get; set; }
                                                      public Dictionary<string, string> Lookup { get; set; } = new();
                                                  }
                                                  public class Dst
                                                  {
                                                      public List<string?> Tags { get; set; } = new();
                                                      public HashSet<string?> Codes { get; set; } = new();
                                                      public HashSet<string?> Marks { get; set; } = new();
                                                      public ImmutableList<string?> Names { get; set; } = ImmutableList<string?>.Empty;
                                                      public ImmutableArray<string?> Parts { get; set; }
                                                      public ImmutableArray<string?>? Places { get; set; }
                                                      public KeyValuePair<string, string?>? Pair { get; set; }
                                                      public Dictionary<string, string?> Lookup { get; set; } = new();
                                                  }
                                                  """;

        // The other way round a null can land in each of them, in the one that is handed over as in the one that is built,
        // and in a struct that goes into a nullable one of its type.
        private const string NarrowedCollections = """
                                                   using System.Collections.Generic;
                                                   using System.Collections.Immutable;
                                                   using DwarfMapper;
                                                   namespace T;
                                                   [MapTo(typeof(Dst))]
                                                   public class Src
                                                   {
                                                       public HashSet<string?> Codes { get; set; } = new();
                                                       public ImmutableList<string?> Names { get; set; } = ImmutableList<string?>.Empty;
                                                       public ImmutableArray<string?> Parts { get; set; }
                                                       public ImmutableArray<string?> Places { get; set; }
                                                       public ImmutableArray<string?>? Turns { get; set; }
                                                       public KeyValuePair<string, string?> Pair { get; set; }
                                                       public Dictionary<string, List<string?>> Lookup { get; set; } = new();
                                                   }
                                                   public class Dst
                                                   {
                                                       public HashSet<string> Codes { get; set; } = new();
                                                       public ImmutableList<string> Names { get; set; } = ImmutableList<string>.Empty;
                                                       public ImmutableArray<string> Parts { get; set; }
                                                       public ImmutableArray<string>? Places { get; set; }
                                                       public ImmutableArray<string>? Turns { get; set; }
                                                       public KeyValuePair<string, string>? Pair { get; set; }
                                                       public Dictionary<string, List<string>> Lookup { get; set; } = new();
                                                   }
                                                   """;

        // A null two type arguments deep lands exactly as one does: reported as the member's element, the position the
        // consumer edits.
        private const string NestedElement = """
                                             using System.Collections.Generic;
                                             using DwarfMapper;
                                             namespace T;
                                             [MapTo(typeof(Dst))] public class Src { public List<List<string?>> Tags { get; set; } = new(); }
                                             public class Dst { public List<List<string>> Tags { get; set; } = new(); }
                                             """;

        // The destination IS the dictionary interface, not a type implementing it.
        private const string DictionaryInterfaceValue = """
                                                        using System.Collections.Generic;
                                                        using DwarfMapper;
                                                        namespace T;
                                                        [MapTo(typeof(Dst))] public class Src { public Dictionary<string, string?> Lookup { get; set; } = new(); }
                                                        public class Dst { public IReadOnlyDictionary<string, string> Lookup { get; set; } = new Dictionary<string, string>(); }
                                                        """;

        // A null collection stays one where the destination can hold it and the assembly wants it to.
        private const string KeptNulls = """
                                         using System.Collections.Generic;
                                         using System.Collections.Immutable;
                                         using DwarfMapper;
                                         [assembly: DwarfMapperDefaults(NullCollections = NullCollectionStrategy.AsNull)]
                                         namespace T;
                                         [MapTo(typeof(Dst))]
                                         public class Src
                                         {
                                             public List<string>? Tags { get; set; }
                                             public Dictionary<string, List<string>?>? Lookup { get; set; }
                                             public ImmutableList<string>? Names { get; set; }
                                             public ImmutableArray<string> Parts { get; set; }
                                             public ImmutableArray<string>? Places { get; set; }
                                             public ImmutableArray<string> Codes { get; set; }
                                         }
                                         public class Dst
                                         {
                                             public List<string>? Tags { get; set; }
                                             public Dictionary<string, List<string>?>? Lookup { get; set; }
                                             public ImmutableList<string>? Names { get; set; }
                                             public ImmutableArray<string>? Parts { get; set; }
                                             public ImmutableArray<string>? Places { get; set; }
                                             public ImmutableArray<string?>? Codes { get; set; }
                                         }
                                         """;

        // A contravariant (in) argument consumes values instead of holding them: a comparer that accepts null is a
        // comparer of non-null strings, so nothing lands and C# has nothing to say.
        private const string Contravariant = """
                                             using System.Collections.Generic;
                                             using DwarfMapper;
                                             namespace T;
                                             [MapTo(typeof(Dst))] public class Src { public IComparer<string?> Order { get; set; } = Comparer<string?>.Default; }
                                             public class Dst { public IComparer<string> Order { get; set; } = Comparer<string>.Default; }
                                             """;

        // Value-type arguments carry no reference annotation at all.
        private const string ValueTypeArguments = """
                                                  using System;
                                                  using DwarfMapper;
                                                  namespace T;
                                                  [MapTo(typeof(Dst))] public class Src { public Tuple<int, int?> Counts { get; set; } = new(1, null); }
                                                  public class Dst { public Tuple<int, int?> Counts { get; set; } = new(1, null); }
                                                  """;

        public static TheoryData<string, string> LeakingShapes() => new()
        {
            { "member", Member },
            { "List element", ListElement },
            { "array element", ArrayElement },
            { "nested member", NestedMember },
            { "implicit reference conversion", ImplicitToObject },
            { "dictionary value", DictionaryValue },
            { "interface view of a List", InterfaceView },
            { "invariant widening", InvariantWidening },
            { "widened collections", WidenedCollections },
            { "narrowed collections", NarrowedCollections },
            { "null collections that stay null", KeptNulls },
            { "element of an element", NestedElement },
            { "dictionary interface value", DictionaryInterfaceValue },
            { "contravariant argument", Contravariant },
            { "value-type arguments", ValueTypeArguments }
        };

        [Theory]
        [MemberData(nameof(LeakingShapes))]
        public void Registry_generated_code_leaks_no_nullable_warning(string shape, string source)
        {
            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true);

            Assert.True(warnings.Length == 0,
                $"[MapTo] {shape}: the registry's generated file warns, and the consumer cannot edit it:\n  " +
                string.Join("\n  ", warnings.Select(w => w.Id + " " + w.GetMessage(CultureInfo.InvariantCulture))));
        }

        /// <summary>
        ///     A target that is declared in a file without annotations forbids no null, so there is none to report. The helper that
        ///     builds a collection for it stands in a file with them all the same, where a <c>List&lt;string&gt;</c> takes no null
        ///     and is no <c>List&lt;string?&gt;</c> either: a source without annotations is the other side of it. And where both have
        ///     them, a target that takes a null which the source never holds.
        /// </summary>
        [Theory]
        [InlineData("string?", "string", "Dst")]
        [InlineData("string?", "object", "Dst")]
        [InlineData("string?", "System.Net.IPAddress", "Dst")]
        [InlineData("System.Uri?", "string", "Dst")]
        [InlineData("Doc?", "Doc", "Dst")]
        [InlineData("Doc?", "DocDto", "Dst")]
        [InlineData("List<string?>", "List<string>", "Dst")]
        [InlineData("ImmutableList<string?>", "ImmutableList<string>", "Dst")]
        [InlineData("IEqualityComparer<string?>", "IEqualityComparer<string>", "Dst")]
        [InlineData("KeyValuePair<int, string?>", "KeyValuePair<int, string>", "Dst")]
        [InlineData("ImmutableArray<string?>?", "ImmutableArray<string>?", "Dst")]
        [InlineData("System.Func<string?[]>", "System.Func<string[]>", "Dst")]
        [InlineData("Out<string?>.In", "Out<string>.In", "Dst")]
        [InlineData("string", "string?", "Src")]
        [InlineData("string", "object?", "Src")]
        [InlineData("string", "System.Net.IPAddress?", "Src")]
        [InlineData("System.Uri", "string?", "Src")]
        [InlineData("Doc", "Doc?", "Src")]
        [InlineData("Doc", "DocDto?", "Src")]
        [InlineData("List<string>", "List<string?>", "Src")]
        [InlineData("ImmutableList<string>", "ImmutableList<string?>", "Src")]
        [InlineData("IEqualityComparer<string>", "IEqualityComparer<string?>", "Src")]
        [InlineData("KeyValuePair<int, string>", "KeyValuePair<int, string?>", "Src")]
        [InlineData("ImmutableArray<string>?", "ImmutableArray<string?>?", "Src")]
        [InlineData("System.Func<string[]>", "System.Func<string?[]>", "Src")]
        [InlineData("Out<string>.In", "Out<string?>.In", "Src")]
        [InlineData("string", "string?", "")]
        [InlineData("Doc", "DocDto?", "")]
        [InlineData("List<string>", "List<string?>", "")]
        [InlineData("ImmutableList<string>", "ImmutableList<string?>", "")]
        [InlineData("KeyValuePair<int, string>", "KeyValuePair<int, string?>", "")]
        [InlineData("Out<string>.In", "Out<string?>.In", "")]
        public void Where_no_null_is_forbidden_nothing_warns_and_nothing_is_reported(string from, string to, string without)
        {
            (string From, string To)[] shapes =
            [
                .. new[]
                {
                    "@", "@[]", "List<@>", "IEnumerable<@>", "IReadOnlyList<@>", "HashSet<@>", "Queue<@>", "Stack<@>", "ImmutableArray<@>", "ImmutableList<@>", "ImmutableHashSet<@>",
                    "Dictionary<int, @>", "IReadOnlyDictionary<int, @>", "ImmutableDictionary<int, @>", "List<List<@>>", "ImmutableList<ImmutableList<@>>", "Dictionary<int, @[]>"
                }.Select(shape => (shape, shape)),
                ("HashSet<@>", "ImmutableHashSet<@>"), ("ImmutableHashSet<@>", "HashSet<@>"), ("List<@>", "ImmutableHashSet<@>"), ("Dictionary<int, @>", "ImmutableDictionary<int, @>"),
                ("Dictionary<string, @>", "Dictionary<string, @>"), ("Dictionary<ImmutableList<@>, int>", "Dictionary<ImmutableList<@>, int>")
            ];
            var source = $$"""
                using System.Collections.Generic;
                using System.Collections.Immutable;
                using DwarfMapper;
                namespace T;
                public class Doc { public int N { get; set; } }
                public class DocDto { public int N { get; set; } }
                public class Out<TValue> { public class In { } }
                {{Without("Src")}}
                [MapTo(typeof(Dst))] public class Src { {{Members(from, shape => shape.From)}} }
                {{Without("Dst")}}
                public class Dst { {{Members(to, shape => shape.To)}} }
                """;

            Assert.Empty(GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable).Item1.Select(d => d.GetMessage(CultureInfo.InvariantCulture)));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true).Select(w => w.Id + " " + w.Location.SourceTree!.GetText().Lines[w.Location.GetLineSpan().StartLinePosition.Line]));

            string Without(string type) => type == without ? "#nullable disable" : "#nullable enable";
            string Members(string element, Func<(string From, string To), string> side) =>
                string.Join(" ", shapes.Select((shape, i) => $"public {side(shape).Replace("@", element, StringComparison.Ordinal)} M{i} {{ get; set; }} = default!;"));
        }

        [Fact]
        public void A_nullable_member_is_null_forgiven_and_reported_as_DWARFR15()
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(Member, NullableContextOptions.Enable);

            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR15");
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.StartsWith("Source member 'Name' is a nullable reference", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("Name = source.Name!,", generated, StringComparison.Ordinal);
            // Only the edge that can carry a null: the int beside it is written exactly as before.
            Assert.Contains("Id = source.Id,", generated, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("List", ListElement)]
        [InlineData("array", ArrayElement)]
        [InlineData("interface view", InterfaceView)]
        [InlineData("element of an element", NestedElement)]
        public void A_nullable_element_is_reported_against_the_element_not_the_member(string shape, string source)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR15");
            Assert.True(d.GetMessage(CultureInfo.InvariantCulture)
                    .StartsWith("The source element mapped into 'Tags' is a nullable reference", StringComparison.Ordinal),
                shape + ": " + d.GetMessage(CultureInfo.InvariantCulture));
            // The list is built again in a helper, so it is the element that is forgiven.
            Assert.Contains("(source.Tags),", generated, StringComparison.Ordinal);
            Assert.Contains("__item!", generated, StringComparison.Ordinal);
        }

        /// <summary>What nobody can change, and what is no collection, is assigned whole. The report names the outermost place in it.</summary>
        [Theory]
        [InlineData("Lazy<@[]>", "element")]
        [InlineData("Lazy<FrozenDictionary<string, @>>", "element")]
        [InlineData("FrozenDictionary<string, @>", "value")]
        [InlineData("FrozenDictionary<string, ImmutableList<@>>", "value")]
        [InlineData("Func<int, @>", "element")]
        [InlineData("ImmutableList<@>.Enumerator", "element")]
        [InlineData("Lazy<ImmutableList<@>.Builder>", "element")]
        public void A_null_inside_what_is_assigned_whole_is_reported_where_it_stands(string type, string place)
        {
            ArgumentNullException.ThrowIfNull(type);
            var source = "using System;\nusing System.Collections.Frozen;\nusing System.Collections.Immutable;\nusing DwarfMapper;\nnamespace T;\n" +
                         "[MapTo(typeof(Dst))] public class Src { public " + type.Replace("@", "string?", StringComparison.Ordinal) + " Tag { get; set; } = default!; }\n" +
                         "public class Dst { public " + type.Replace("@", "string", StringComparison.Ordinal) + " Tag { get; set; } = default!; }\n";

            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            Assert.StartsWith("The source " + place + " mapped into 'Tag' is a nullable reference",
                Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("source.Tag", generated, StringComparison.Ordinal);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
        }

        [Theory]
        [InlineData(DictionaryValue)]
        [InlineData(DictionaryInterfaceValue)]
        public void A_nullable_dictionary_value_is_reported_against_the_value(string source)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR15");
            Assert.StartsWith("The source value mapped into 'Lookup' is a nullable reference",
                d.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
            Assert.Contains("(source.Lookup),", generated, StringComparison.Ordinal);
            Assert.Contains("__kv.Value!", generated, StringComparison.Ordinal);
        }

        /// <summary>An operator of the user's makes a struct of it, which is no null that lands anywhere.</summary>
        [Fact]
        public void A_null_that_an_operator_takes_is_handed_to_it()
        {
            const string source = """
                                  using DwarfMapper;
                                  namespace Demo;
                                  public struct Name { public string Text { get; set; } public static implicit operator Name(string? text) => new() { Text = text ?? "none" }; }
                                  [MapTo(typeof(Dst))] public class Src { public string? Tag { get; set; } }
                                  public class Dst { public Name Tag { get; set; } }
                                  public static class Probe { public static string Run() => new Src().ToDst().Tag.Text; }
                                  """;

            Assert.Empty(GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
            Assert.Equal("none", GeneratorTestHarness.RunProbe(source));
        }

        [Fact]
        public void Each_collection_a_null_can_land_in_is_reported_once()
        {
            var (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource(NarrowedCollections, NullableContextOptions.Enable);

            Assert.Equal(["'Codes'", "'Names'", "'Parts'", "'Places'", "'Turns'", "'Pair'", "'Lookup'"],
                diagnostics.Where(x => x.Id == "DWARFR15").Select(x => x.GetMessage(CultureInfo.InvariantCulture).Split(' ')[5]));
        }

        [Fact]
        public void An_invariant_widening_is_forgiven_but_not_reported_because_no_null_can_land()
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(InvariantWidening, NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, x => x.Id == "DWARFR15");
            Assert.Contains("Tag = source.Tag!,", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_covariant_widening_needs_neither_the_forgiveness_nor_the_report()
        {
            // Func<string> into Func<string?>: covariant in nullability, so C# has nothing to say and neither do we. An
            // array is covariant too, inside another type as well, and what is cloned of it needs nothing either.
            const string source = """
                                  using System;
                                  using DwarfMapper;
                                  namespace T;
                                  [MapTo(typeof(Dst))]
                                  public class Src
                                  {
                                      public Func<string> Tag { get; set; } = () => "";
                                      public Func<string[]> Names { get; set; } = Array.Empty<string>;
                                      public string[] Tags { get; set; } = Array.Empty<string>();
                                  }
                                  public class Dst
                                  {
                                      public Func<string?> Tag { get; set; } = () => "";
                                      public Func<string?[]> Names { get; set; } = Array.Empty<string?>;
                                      public string?[] Tags { get; set; } = Array.Empty<string?>();
                                  }
                                  """;

            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, x => x.Id == "DWARFR15");
            Assert.Contains("Tag = source.Tag,", generated, StringComparison.Ordinal);
            Assert.Contains("Names = source.Names,", generated, StringComparison.Ordinal);
            Assert.Contains("(string?[])src.Clone();", generated, StringComparison.Ordinal);
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source, includeRegistry: true));
        }

        [Theory]
        [InlineData(Contravariant, "Order = source.Order,")]
        [InlineData(ValueTypeArguments, "Counts = source.Counts,")]
        public void Where_no_null_can_land_the_assignment_is_neither_forgiven_nor_reported(string source, string assignment)
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, x => x.Id == "DWARFR15");
            Assert.Contains(assignment, generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_nullable_member_of_a_nested_object_names_the_nested_type()
        {
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(NestedMember, NullableContextOptions.Enable);

            var d = Assert.Single(diagnostics, x => x.Id == "DWARFR15");
            Assert.StartsWith("Member 'Name' of nested type 'Child' is a nullable reference",
                d.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
            // It is followed there too (MembersOfANestedRegistryTypeTests), so it is advised as on the [MapTo] source.
            Assert.Contains("[MapProperty(\"Name\", AllowNull = true)] on the source member accepts it", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("Name = s.Name!", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_non_nullable_source_is_untouched()
        {
            var source = Member.Replace("string? Name", "string Name { get; set; } = \"\"; public string Unused", StringComparison.Ordinal);

            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, x => x.Id == "DWARFR15");
            Assert.Contains("Name = source.Name,", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_nullable_destination_is_untouched()
        {
            var source = Member.Replace("public string Name { get; set; } = \"\";", "public string? Name { get; set; }", StringComparison.Ordinal);

            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, x => x.Id == "DWARFR15");
            Assert.Contains("Name = source.Name,", generated, StringComparison.Ordinal);
        }

        [Fact]
        public void A_nullable_nested_object_keeps_the_null_tolerant_helper_unreported()
        {
            // The helper returns null for a null source, exactly as the class model's synthesized helpers do - the
            // recorded class-wide exception (round 29 T2.6-T2.9). Pinned so this fix does not quietly widen into it.
            const string source = """
                                  using DwarfMapper;
                                  namespace T;
                                  [MapTo(typeof(Dst))] public class Src { public Child? Child { get; set; } }
                                  public class Child { public int V { get; set; } }
                                  public class Dst { public ChildDto Child { get; set; } = new(); }
                                  public class ChildDto { public int V { get; set; } }
                                  """;

            var (diagnostics, _) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);

            Assert.DoesNotContain(diagnostics, x => x.Id == "DWARFR15");
        }
    }
}
