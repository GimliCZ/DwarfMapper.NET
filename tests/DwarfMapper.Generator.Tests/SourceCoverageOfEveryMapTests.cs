// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <c>RequiredMapping = Both</c> at every map a mapper declares. A map of objects answers for the members of its
    ///     source. One of a collection, and one that dispatches, reads no member itself: it answers for the maps of its
    ///     elements, keys and arms. A pair with a map of its own answers there, for whoever uses it.
    /// </summary>
    public class SourceCoverageOfEveryMapTests
    {
        private const string Default = "";

        private const string SetNull = "OnCycle = OnCycleStrategy.SetNull";

        private const string Preserve = "ReferenceHandling = ReferenceHandlingStrategy.Preserve";

        private const string Types = """
                                     #nullable enable
                                     using System; using System.Collections.Generic; using System.Linq; using DwarfMapper;
                                     namespace Demo;
                                     public class Item { public int N { get; set; } public int Extra { get; set; } }
                                     public class Big : Item { public int More { get; set; } }
                                     public class ItemDto { public int N { get; set; } }
                                     public class BigDto : ItemDto { }
                                     public record ItemRecord(int N);
                                     public struct Value { public int N { get; set; } public string Extra { get; set; } }
                                     public struct ValueDto { public long N { get; set; } }
                                     public class Holder { public Item One { get; set; } = new(); public List<Item> All { get; set; } = new(); }
                                     public class HolderDto { public ItemDto One { get; set; } = new(); public List<ItemDto> All { get; set; } = new(); }

                                     """;

        private const string Arms = "[MapDerivedType<Item, ItemDto>] [MapDerivedType<Big, BigDto>] ";

        private static string Mapper(string options, string onClass, string body, bool both = true)
        {
            var all = string.Join(", ", new[] { both ? "RequiredMapping = RequiredMappingStrategy.Both" : "", options }.Where(o => o.Length > 0));
            return Types + $"[DwarfMapper({all})] {onClass} public partial class M {{ {body} }}\n";
        }

        /// <summary>What is reported unread: the member, the type it is a member of, and what the report marks.</summary>
        private static List<string> Unread(string source)
        {
            var (diagnostics, _) = GeneratorTestHarness.Run(source, NullableContextOptions.Enable);
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            return diagnostics.Where(d => d.Id == "DWARF039")
                              .Select(d => string.Join(' ', d.GetMessage(CultureInfo.InvariantCulture).Split('\'').Where((_, i) => i is 1 or 3)) +
                                           " at " + source[d.Location.SourceSpan.Start..d.Location.SourceSpan.End])
                              .OrderBy(r => r, StringComparer.Ordinal)
                              .ToList();
        }

        private static IEnumerable<string> Declarations()
        {
            yield return "ItemDto Map(Item s)";
            yield return "ItemRecord Map(Item s)";
            yield return "void Map(Item s, ItemDto d)";
            yield return "List<ItemDto> Map(List<Item> s)";
            yield return "List<ItemRecord> Map(List<Item> s)";
            yield return "ItemDto[] Map(Item[] s)";
            yield return "List<List<ItemDto>> Map(List<List<Item>> s)";
            yield return "Dictionary<string, ItemDto> Map(Dictionary<string, Item> s)";
            yield return "Dictionary<ItemDto, int> Map(Dictionary<Item, int> s)";
            yield return "Dictionary<ItemDto, ItemDto> Map(Dictionary<Item, Item> s)";
            yield return "Dictionary<string, List<ItemDto>> Map(Dictionary<string, List<Item>> s)";
            yield return "void Map(ReadOnlySpan<Item> s, Span<ItemDto> d)";
            yield return "void Map(ReadOnlySpan<Item> s, Span<ItemRecord> d)";
            yield return "void Map(ReadOnlySpan<List<Item>> s, Span<List<ItemDto>> d)";
            yield return "IAsyncEnumerable<ItemDto> Map(IAsyncEnumerable<Item> s)";
            yield return "IAsyncEnumerable<ItemRecord> Map(IAsyncEnumerable<Item> s)";
            yield return "IAsyncEnumerable<List<ItemDto>> Map(IAsyncEnumerable<List<Item>> s)";
            yield return "IQueryable<ItemDto> Map(IQueryable<Item> s)";
            yield return "IQueryable<ItemRecord> Map(IQueryable<Item> s)";
            yield return "List<ValueDto> Map(List<Value> s)";
            yield return "List<ValueDto?> Map(List<Value?> s)";
        }

        public static TheoryData<string, string> DeclarationsInEveryMode()
        {
            var rows = new TheoryData<string, string>();
            foreach (var declaration in Declarations())
            {
                rows.Add(declaration, Default);
                rows.Add(declaration, SetNull);
                // A query cannot keep an identity map (DWARF028).
                if (!declaration.Contains("IQueryable", StringComparison.Ordinal))
                {
                    rows.Add(declaration, Preserve);
                }
            }

            return rows;
        }

        [Theory]
        [MemberData(nameof(DeclarationsInEveryMode))]
        public void A_method_answers_for_what_it_reads_or_its_elements_do(string declaration, string options)
        {
            ArgumentNullException.ThrowIfNull(declaration);
            var type = declaration.Contains("Value", StringComparison.Ordinal) ? "Demo.Value" : "Demo.Item";

            Assert.Equal([$"Extra {type} at Map"], Unread(Mapper(options, "", "public partial " + declaration + ";")));
            Assert.Empty(Unread(Mapper(options, "", "[MapIgnoreSource(\"Extra\")] public partial " + declaration + ";")));
            Assert.Empty(Unread(Mapper(options, "[MapIgnoreSource(\"Extra\")]", "public partial " + declaration + ";")));
            Assert.Empty(Unread(Mapper(options, "", "public partial " + declaration + ";", both: false)));
        }

        /// <summary>A member read under another name is read, and the one it stands in for is not.</summary>
        [Theory]
        [InlineData("ItemDto Map(Item s)")]
        [InlineData("ItemRecord Map(Item s)")]
        [InlineData("void Map(Item s, ItemDto d)")]
        [InlineData("IQueryable<ItemDto> Map(IQueryable<Item> s)")]
        [InlineData("IQueryable<ItemRecord> Map(IQueryable<Item> s)")]
        public void A_member_read_under_another_name_is_read(string declaration)
        {
            Assert.Equal(["N Demo.Item at Map"], Unread(Mapper(Default, "", "[MapProperty(\"Extra\", \"N\")] public partial " + declaration + ";")));
        }

        /// <summary>A member that a path leads through is read. One of the same name as what an object inside is given is not.</summary>
        [Theory]
        [InlineData("{0}Map({1} s)")]
        [InlineData("void Map({1} s, {0}d)")]
        [InlineData("IQueryable<{0}> Map(IQueryable<{1}> s)")]
        public void What_is_read_inside_a_member_is_read_of_that_member_alone(string declaration)
        {
            const string types = " public class Deep { public Item One { get; set; } = new(); public int N { get; set; } } public class DeepDto { public ItemDto One { get; set; } = new(); }";
            string Of(string directive, string made) => Mapper(Default, "", directive + " public partial " + string.Format(CultureInfo.InvariantCulture, declaration, made + " ", "Deep") + ";") + types;

            Assert.Equal(["N Demo.Deep at Map"], Unread(Of("[MapProperty(\"One.N\", \"N\")]", "ItemDto")));
            Assert.Equal(["N Demo.Deep at Map"], Unread(Of("", "DeepDto")));
        }

        /// <summary>Elements that go over as they are, and values, have no members to answer for.</summary>
        [Theory]
        [InlineData("void Map(ReadOnlySpan<int> s, Span<int> d)")]
        [InlineData("IAsyncEnumerable<int> Map(IAsyncEnumerable<int> s)")]
        [InlineData("List<Item> Map(Item[] s)")]
        [InlineData("List<long> Map(List<int> s)")]
        [InlineData("DayOfWeek? Map(string s)")]
        public void What_is_no_object_of_the_mapper_has_nothing_to_answer_for(string declaration)
        {
            Assert.Empty(Unread(Mapper(Default, "", "public partial " + declaration + ";")));
        }

        [Theory]
        [InlineData("[GenerateMap<Item, ItemDto>]")]
        [InlineData("[GenerateMap<Item, ItemRecord>]")]
        [InlineData("[GenerateMap<List<Item>, List<ItemDto>>]")]
        [InlineData("[GenerateMap<Item[], ItemRecord[]>]")]
        [InlineData("[GenerateMap<Dictionary<string, Item>, Dictionary<string, ItemDto>>]")]
        public void A_generated_pair_answers_as_a_method_does(string pair)
        {
            foreach (var options in new[] { Default, SetNull, Preserve })
            {
                Assert.Equal(["Extra Demo.Item at M"], Unread(Mapper(options, pair, "")));
                Assert.Empty(Unread(Mapper(options, pair + " [MapIgnoreSource(\"Extra\")]", "")));
                Assert.Empty(Unread(Mapper(options, pair, "", both: false)));
            }
        }

        [Fact]
        public void A_type_that_hosts_its_map_answers_for_it()
        {
            string Host(string ignore) =>
                $$"""
                  using DwarfMapper;
                  [assembly: DwarfMapperDefaults(RequiredMapping = RequiredMappingStrategy.Both)]
                  namespace Demo;
                  public class Item { public int N { get; set; } public int Extra { get; set; } }
                  [GenerateMap<Item, ItemDto>] {{ignore}} public class ItemDto { public int N { get; set; } }
                  """;

            Assert.Equal(["Extra Demo.Item at ItemDto"], Unread(Host("")));
            Assert.Empty(Unread(Host("[MapIgnoreSource(\"Extra\")]")));
        }

        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void A_dispatch_answers_for_its_arms(string options)
        {
            Assert.Equal(["Extra Demo.Big at Map", "Extra Demo.Item at Map", "More Demo.Big at Map"],
                Unread(Mapper(options, "", Arms + "public partial ItemDto Map(Item s);")));
            Assert.Equal(["More Demo.Big at Map"], Unread(Mapper(options, "", Arms + "[MapIgnoreSource(\"Extra\")] public partial ItemDto Map(Item s);")));
            Assert.Empty(Unread(Mapper(options, "", Arms + "public partial ItemDto Map(Item s);", both: false)));
        }

        /// <summary>It answers for them itself, and not again for a map that hands its elements to it.</summary>
        [Theory]
        [InlineData(Default)]
        [InlineData(SetNull)]
        [InlineData(Preserve)]
        public void A_dispatch_that_takes_the_elements_of_a_list_answers_for_its_arms(string options)
        {
            Assert.Equal(["Extra Demo.Big at Map", "Extra Demo.Item at Map", "More Demo.Big at Map"],
                Unread(Mapper(options, "", Arms + "public partial ItemDto Map(Item s); public partial List<ItemDto> All(List<Item> s);")));
        }

        /// <summary>What such a map accepts unread is accepted, and what it does not is said once, there.</summary>
        [Theory]
        [InlineData("public partial List<ItemDto> All(List<Item> s);", Default)]
        [InlineData("public partial List<ItemDto> All(List<Item> s);", SetNull)]
        [InlineData("public partial List<ItemDto> All(List<Item> s);", Preserve)]
        [InlineData("public partial void All(ReadOnlySpan<Item> s, Span<ItemDto> d);", Default)]
        [InlineData("public partial void All(ReadOnlySpan<Item> s, Span<ItemDto> d);", SetNull)]
        [InlineData("public partial void All(ReadOnlySpan<Item> s, Span<ItemDto> d);", Preserve)]
        [InlineData("[MapDerivedType<Item, ItemDto>] public partial object All(Item s);", Default)]
        [InlineData("[MapDerivedType<Item, ItemDto>] public partial object All(Item s);", SetNull)]
        [InlineData("[MapDerivedType<Item, ItemDto>] public partial object All(Item s);", Preserve)]
        public void A_pair_with_a_map_of_its_own_answers_there(string all, string options)
        {
            Assert.Equal(["Extra Demo.Item at One"], Unread(Mapper(options, "", all + " public partial ItemDto One(Item s);")));
            Assert.Empty(Unread(Mapper(options, "", all + " [MapIgnoreSource(\"Extra\")] public partial ItemDto One(Item s);")));
            Assert.Equal(["Extra Demo.Item at M"], Unread(Mapper(options, "[GenerateMap<Item, ItemDto>]", all)));
        }

        [Theory]
        [InlineData("public partial List<ItemDto> All(List<Item> s);")]
        [InlineData("[MapDerivedType<Item, ItemDto>] public partial object All(Item s);")]
        public void A_method_written_by_hand_answers_to_nobody(string all)
        {
            Assert.Empty(Unread(Mapper(Default, "", all + " private static ItemDto One(Item s) => new() { N = s.N };")));
        }

        /// <summary>
        ///     A method that updates an object, one that takes a further parameter and one that a member names with <c>Use</c>
        ///     are no maps of the list's elements, so what they accept or leave unread is theirs, and the list has its own.
        /// </summary>
        [Theory]
        [InlineData("[MapIgnoreSource(\"Extra\")] public partial void Other(Item s, ItemDto d);")]
        [InlineData("[MapIgnoreSource(\"Extra\")] public partial ItemDto Other(Item s, int further);")]
        [InlineData("[MapIgnoreSource(\"Extra\")] public partial ItemDto Other(Item s); [MapProperty(\"One\", \"One\", Use = nameof(Other))] public partial HolderDto Hold(Holder s);")]
        public void A_map_that_the_elements_do_not_go_to_answers_for_itself_alone(string other)
        {
            foreach (var options in new[] { Default, SetNull })
                Assert.Equal(["Extra Demo.Item at All"], Unread(Mapper(options, "", other + " public partial List<ItemDto> All(List<Item> s);")));
        }

        /// <summary>Each of two dispatches has the arm of its own pair mapped as it says itself.</summary>
        [Fact]
        public void The_second_of_two_dispatches_answers_for_its_own_arm()
        {
            const string first = "[MapDerivedType<Item, ItemDto>] [MapIgnoreSource(\"Extra\")] public partial ItemDto First(Item s);";
            const string second = "[MapDerivedType<Item, ItemDto>] [MapProperty(\"Extra\", \"N\")] public partial ItemDto Second(Item s);";

            Assert.Equal(["N Demo.Item at Second"], Unread(Mapper(Default, "", first + " " + second)));
        }

        /// <summary>Two arms that lead to one map are one place where the member is unread.</summary>
        [Fact]
        public void A_member_is_named_once_however_many_arms_lead_to_it()
        {
            const string arms = "[MapDerivedType<List<Item>, List<ItemDto>>] [MapDerivedType<Item, ItemDto>] ";

            Assert.Equal(["Extra Demo.Item at Map"], Unread(Mapper(Default, "", arms + "public partial object Map(object s);")));
        }

        /// <summary>An object inside the one that is mapped is asked about where a map is declared for it.</summary>
        [Theory]
        [InlineData("HolderDto Map(Holder s)")]
        [InlineData("List<HolderDto> Map(List<Holder> s)")]
        public void What_a_member_holds_is_not_part_of_it(string declaration)
        {
            Assert.Empty(Unread(Mapper(Default, "", "public partial " + declaration + ";")));
            Assert.Equal(["Extra Demo.Item at M"], Unread(Mapper(Default, "[GenerateMap<Item, ItemDto>]", "public partial " + declaration + ";")));
        }

        /// <summary>Asking says nothing about how an object is mapped.</summary>
        [Fact]
        public void The_generated_code_is_the_same()
        {
            const string body = Arms + "public partial ItemDto Map(Item s); public partial List<ItemRecord> All(List<Item> s);";
            const string pair = "[GenerateMap<Value, ValueDto>]";

            Assert.Equal(GeneratorTestHarness.Run(Mapper(Default, pair, body, both: false)).GeneratedSource,
                GeneratorTestHarness.Run(Mapper(Default, pair, body)).GeneratedSource);
        }
    }
}
