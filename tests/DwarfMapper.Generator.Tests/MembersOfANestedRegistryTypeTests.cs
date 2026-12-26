// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using DwarfMapper.Generator.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     What stands on the members of a type holds wherever the <c>[MapTo]</c> registry reads that type: at its own
    ///     <c>[MapTo]</c>, and as the member or the element of another one. The registry read the directives of the type a
    ///     map begins at and of no type inside it, so a member left out there was mapped all the same, a member sent
    ///     elsewhere was not, and nothing said so (round 37).
    /// </summary>
    public class MembersOfANestedRegistryTypeTests
    {
        private const string Head = """
                                    #nullable enable
                                    using System;
                                    using System.Collections.Generic;
                                    using DwarfMapper;
                                    namespace Demo;
                                    public class Shelf { public Item Kept { get; set; } = new(); }
                                    public class ShelfDto { public ItemDto Kept { get; set; } = new(); }

                                    """;

        // Where the registry meets an Item inside another type: what holds it, what it goes into, and how it is read back.
        private static readonly Dictionary<string, (string Holds, string Takes, string Read)> Places = new(StringComparer.Ordinal)
        {
            ["member"] = ("Item Held { get; set; } = new();", "ItemDto Held { get; set; } = new();", "made.Held"),
            ["nullable member"] = ("Item? Held { get; set; } = new();", "ItemDto? Held { get; set; }", "made.Held!"),
            ["list"] = ("List<Item> Held { get; set; } = new() { new() };", "List<ItemDto> Held { get; set; } = new();", "made.Held[0]"),
            ["array"] = ("Item[] Held { get; set; } = { new() };", "ItemDto[] Held { get; set; } = { };", "made.Held[0]"),
            ["list of arrays"] = ("List<Item[]> Held { get; set; } = new() { new Item[] { new() } };", "List<ItemDto[]> Held { get; set; } = new();", "made.Held[0][0]"),
            ["member of a member"] = ("Shelf Held { get; set; } = new();", "ShelfDto Held { get; set; } = new();", "made.Held.Kept")
        };

        public static TheoryData<string> EveryPlace()
        {
            var data = new TheoryData<string>();
            foreach (var place in Places.Keys) data.Add(place);
            return data;
        }

        [Theory]
        [MemberData(nameof(EveryPlace))]
        public void A_member_left_out_is_not_mapped(string place)
        {
            // As at the type's own [MapTo]: nothing gives the destination's member a value, so the pair is not complete.
            var (diagnostics, generated) = Report(place,
                "public class Item { public int Id { get; set; } = 1; [MapIgnore] public int Dropped { get; set; } = 5; }",
                "public class ItemDto { public int Id { get; set; } public int Dropped { get; set; } }");

            Assert.Equal(["DWARFR02: Destination member 'Dropped' on 'ItemDto' has no source member (add a source member, a [MapProperty] binding, or remove it)"], diagnostics);
            Assert.Empty(generated);
        }

        [Theory]
        [MemberData(nameof(EveryPlace))]
        public void A_member_goes_where_its_directive_sends_it(string place)
        {
            Assert.Equal("1 7", Run(place,
                "public class Item { public int Id { get; set; } = 1; [MapIgnore] public int Dropped { get; set; } = 5; [MapProperty(\"Dropped\")] public int Real { get; set; } = 7; }",
                "public class ItemDto { public int Id { get; set; } public int Dropped { get; set; } }",
                "item.Id + \" \" + item.Dropped"));
        }

        [Theory]
        // The type is a value, the destination is one, and the directive stands on a member a base class declares.
        [InlineData("public struct Item { public Item() { } [MapIgnore] public int Dropped { get; set; } = 5; [MapProperty(\"Dropped\")] public int Real { get; set; } = 7; }",
            "public class ItemDto { public int Dropped { get; set; } }")]
        [InlineData("public class Item { [MapIgnore] public int Dropped { get; set; } = 5; [MapProperty(\"Dropped\")] public int Real { get; set; } = 7; }",
            "public struct ItemDto { public int Dropped { get; set; } }")]
        [InlineData("public class Kin { [MapIgnore] public int Dropped { get; set; } = 5; [MapProperty(\"Dropped\")] public int Real { get; set; } = 7; } public class Item : Kin { }",
            "public class ItemDto { public int Dropped { get; set; } }")]
        [InlineData("public class Item { [MapIgnore] public int Dropped = 5; [MapProperty(\"Dropped\")] public int Real = 7; }",
            "public class ItemDto { public int Dropped; }")]
        public void The_kind_of_type_and_of_member_makes_no_difference(string item, string itemDto)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(itemDto);
            Assert.Equal(("7", "7"), (Run("list", item, itemDto, "item.Dropped + \"\""), Run("list", item, itemDto, "item.Dropped + \"\"", true)));
        }

        /// <summary>
        ///     Stacked directives go with the targets of the type's own <c>[MapTo]</c>, one each, in order, and a nested pair
        ///     is one of those where the list names its target.
        /// </summary>
        [Theory]
        [InlineData("typeof(ItemDto), typeof(Other)", "5")]
        [InlineData("typeof(Other), typeof(ItemDto)", "7")]
        public void Stacked_directives_go_by_the_targets_of_the_type(string targets, string expected)
        {
            Assert.Equal(expected, Run("member",
                "[MapTo(" + targets + ")] public class Item { [MapProperty(\"Dropped\")] [MapIgnore] public int First { get; set; } = 5; [MapIgnore] [MapProperty(\"Dropped\")] public int Second { get; set; } = 7; }",
                "public class ItemDto { public int Dropped { get; set; } } public class Other { public int Dropped { get; set; } }",
                "item.Dropped + \"\""));
        }

        /// <summary>
        ///     A target the type's own <c>[MapTo]</c> does not name: one directive holds for every target, and a name that this
        ///     one has no member for is meant for the others.
        /// </summary>
        [Theory]
        [InlineData("[MapProperty(\"Dropped\")] public int Real { get; set; } = 7;", "public int Dropped { get; set; }", "item.Dropped")]
        [InlineData("[MapProperty(\"Title\")] public int Real { get; set; } = 7;", "public int Real { get; set; }", "item.Real")]
        [InlineData("[MapProperty(\"Title\")] [MapProperty(\"Name\")] public int Real { get; set; } = 7;", "public int Real { get; set; }", "item.Real")]
        [InlineData("[MapIgnore] public int Real { get; set; } = 7; public int Kept { get; set; } = 7;", "public int Kept { get; set; }", "item.Kept")]
        public void A_target_the_type_does_not_list_is_mapped_by_what_holds_for_every_target(string member, string destination, string read)
        {
            ArgumentNullException.ThrowIfNull(member);
            ArgumentNullException.ThrowIfNull(destination);
            var targets = member.Contains("[MapProperty(\"Name\")]", StringComparison.Ordinal) ? "typeof(Other), typeof(Third)" : "typeof(Other)";

            Assert.Equal("7", Run("member",
                "[MapTo(" + targets + ")] public class Item { " + member + " }",
                "public class ItemDto { " + destination + " }",
                read + " + \"\""));
        }

        [Fact]
        public void A_member_left_out_is_left_out_for_a_target_the_type_does_not_list()
        {
            var (diagnostics, _) = Report("member",
                "[MapTo(typeof(Other))] public class Item { public int Id { get; set; } [MapIgnore] public int Dropped { get; set; } = 5; }",
                "public class ItemDto { public int Id { get; set; } public int Dropped { get; set; } } public class Other { public int Id { get; set; } }");

            Assert.Equal(["DWARFR02: Destination member 'Dropped' on 'ItemDto' has no source member (add a source member, a [MapProperty] binding, or remove it)"], diagnostics);
        }

        /// <summary>Which of several is meant cannot be told where the list does not name the target, and one of them leaves the member out.</summary>
        [Theory]
        [InlineData("[MapTo(typeof(Other), typeof(Third))] ", "[MapProperty(\"Name\")] [MapIgnore]")]
        [InlineData("[MapTo(typeof(Other), typeof(Third))] ", "[MapIgnore] [MapProperty(\"Name\")]")]
        // No list at all: there is nothing for them to go by, whatever they say.
        [InlineData("", "[MapProperty(\"Name\")] [MapIgnore]")]
        [InlineData("", "[MapProperty(\"Name\")] [MapProperty(\"Title\")]")]
        public void Stacked_directives_that_go_with_no_target_are_refused(string mapTo, string directives)
        {
            ArgumentNullException.ThrowIfNull(directives);
            var source = Source("member",
                mapTo + "public class Item { " + directives + " public int Dropped { get; set; } = 5; }",
                "public class ItemDto { public int Dropped { get; set; } } public class Other { public int Name { get; set; } } public class Third { public int Title { get; set; } }",
                "\"\"");

            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);
            var refusal = Assert.Single(diagnostics, d => d.Id == "DWARFR04");
            Assert.DoesNotContain("ToBoxDto", generated, StringComparison.Ordinal);
            Assert.Equal("The directives on 'Dropped' of nested type 'Item' are stacked, one for each target of the type's own [MapTo], and 'ItemDto' " +
                         "is not one of its targets: name it there, with a directive of its own, or keep one directive, which holds for every target.",
                refusal.GetMessage(CultureInfo.InvariantCulture));
            Assert.StartsWith(directives[1..directives.IndexOf(']', StringComparison.Ordinal)], At(source, refusal), StringComparison.Ordinal);
        }

        [Fact]
        public void The_class_models_form_of_a_directive_is_refused_there_as_well()
        {
            var source = Source("list",
                "public class Item { [MapProperty(\"Dropped\", \"Number\")] public int Dropped { get; set; } = 5; }",
                "public class ItemDto { public int Dropped { get; set; } }",
                "\"\"");

            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(source, NullableContextOptions.Enable);
            var refusal = Assert.Single(diagnostics);
            Assert.Equal("DWARFR04", refusal.Id);
            Assert.Empty(generated);
            Assert.Equal("[MapProperty] on 'Dropped' of nested type 'Item' uses the [DwarfMapper] class model's two-argument method form; the registry's member form takes only the single " +
                         "destination name this member supplies — drop the first argument.", refusal.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal("MapProperty(\"Dropped\", \"Number\")", At(source, refusal));
        }

        [Fact]
        public void A_name_the_destination_does_not_have_is_reported_at_the_directive()
        {
            var source = Source("list",
                "public class Item { [MapProperty(\"Nmae\")] public int Name { get; set; } = 5; }",
                "public class ItemDto { public int Name { get; set; } }",
                "\"\"");

            var diagnostics = GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable);
            Assert.Equal(["DWARFR02", "DWARFR17"], diagnostics.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal));
            var unknown = Assert.Single(diagnostics, d => d.Id == "DWARFR17");
            Assert.StartsWith("[MapProperty] destination member 'Nmae' on 'ItemDto' does not exist", unknown.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal("MapProperty(\"Nmae\")", At(source, unknown));
        }

        /// <summary>A name that a target of the type's own list lacks is wrong for that target, inside another type as well.</summary>
        [Fact]
        public void A_name_that_a_listed_target_does_not_have_is_an_error_for_both_maps()
        {
            var diagnostics = GeneratorTestHarness.RunMapTo(Source("member",
                "[MapTo(typeof(ItemDto))] public class Item { [MapProperty(\"Nmae\")] public int Name { get; set; } = 5; }",
                "public class ItemDto { public int Name { get; set; } }",
                "\"\""), NullableContextOptions.Enable);

            Assert.Equal(2, diagnostics.Count(d => d.Id == "DWARFR17"));
        }

        /// <summary>
        ///     One directive holds for every type that its own is mapped to. Where the name is meant for another of them, the report says how each
        ///     gets one, and that it is so.
        /// </summary>
        [Fact]
        public void A_name_that_is_meant_for_another_destination_comes_with_the_way_to_give_each_its_own()
        {
            const string boxes = "[MapTo(typeof(LeftBox), typeof(RightBox))] public class Box { public Item Held { get; set; } = new(); } public class LeftBox { public LeftItem Held { get; set; } = new(); } public class RightBox { public RightItem Held { get; set; } = new(); }\n" +
                                 "public class LeftItem { public int Left { get; set; } } public class RightItem { public int Right { get; set; } }\n" +
                                 "public static class Probe { public static string Run() => new Box().ToLeftBox().Held.Left + \" \" + new Box().ToRightBox().Held.Right; }";
            const string unknown = "DWARFR17: [MapProperty] destination member 'Left' on 'RightItem' does not exist or is not writable (names match exactly, including case)";
            const string meant = "; where it is meant for another type that 'Item' is mapped to, ";

            Assert.Equal([unknown + meant + "list the types in a [MapTo] on 'Item' and give the member one directive for each, in the order of the list"], Unknown("", "[MapProperty(\"Left\")]"));
            Assert.Equal(Enumerable.Repeat(unknown + meant + "give the member one directive for each, in the order of the list", 2), Unknown("[MapTo(typeof(LeftItem), typeof(RightItem))]", "[MapProperty(\"Left\")]"));

            var advised = Of("[MapTo(typeof(LeftItem), typeof(RightItem))]", "[MapProperty(\"Left\")] [MapProperty(\"Right\")]");
            Assert.Equal(("", "5 5"), (Told(advised), GeneratorTestHarness.RunProbe(advised)));

            // Beside a list that lacks a type the name is not meant for that one.
            Assert.Equal("DWARFR02: Destination member 'Right' on 'RightItem' has no source member (add a source member, a [MapProperty] binding, or remove it)", Told(Of("[MapTo(typeof(LeftItem))]", "[MapProperty(\"Left\")]")));

            // Each has its own, or there is no other: what is left is a wrong name.
            Assert.Equal(Enumerable.Repeat(unknown, 2), Unknown("[MapTo(typeof(LeftItem), typeof(RightItem))]", "[MapProperty(\"Left\")] [MapProperty(\"Left\")]"));
            Assert.Equal(["DWARFR17: [MapProperty] destination member 'Nmae' on 'ItemDto' does not exist or is not writable (names match exactly, including case)"],
                Told(Head + "[MapTo(typeof(ItemDto))] public class Item { public int Name { get; set; } [MapProperty(\"Nmae\")] public int Other { get; set; } } public class ItemDto { public int Name { get; set; } }").Split('\n'));

            static string Of(string onItem, string onMember) => Head.Replace("ItemDto", "LeftItem", StringComparison.Ordinal) + $"{onItem} public class Item {{ {onMember} public int Number {{ get; set; }} = 5; }}\n" + boxes;

            static string[] Unknown(string onItem, string onMember) => Told(Of(onItem, onMember)).Split('\n').Where(d => d.StartsWith("DWARFR17", StringComparison.Ordinal)).ToArray();
        }

        /// <summary>
        ///     Two directives for three targets go with none of them. It is said at the type itself, and once for the map that
        ///     meets the type, however many of the targets that map needs. One goes with all of them, and so do three.
        /// </summary>
        [Fact]
        public void As_many_directives_as_targets_or_one()
        {
            const string one = "[MapProperty(\"Name\")] ";
            var source = Head + "[MapTo(typeof(ItemDto), typeof(Other), typeof(Third))] public class Item { § public int Dropped { get; set; } }\n" +
                         "public class ItemDto { public int Name { get; set; } } public class Other { public int Name { get; set; } } public class Third { public int Name { get; set; } }\n" +
                         "[MapTo(typeof(BoxDto))] public class Box { public Item One { get; set; } = new(); public Item Two { get; set; } = new(); }\n" +
                         "public class BoxDto { public ItemDto One { get; set; } = new(); public Other Two { get; set; } = new(); }\n";

            Assert.Equal(["[MapProperty] on 'Dropped' must have either one value (all targets) or exactly one value per [MapTo] target, in order.",
                    "[MapProperty] on 'Dropped' of nested type 'Item' must have either one value (all targets) or exactly one value per [MapTo] target, in order."],
                Told(one + one).Where(d => d.Id == "DWARFR04").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).OrderBy(text => text.Length));
            Assert.Empty(Told(one));
            Assert.Empty(Told(one + one + one));

            IReadOnlyList<Diagnostic> Told(string directives) =>
                GeneratorTestHarness.RunMapTo(source.Replace("§", directives, StringComparison.Ordinal), NullableContextOptions.Enable);
        }

        /// <summary>One mistake does not hide the next.</summary>
        [Fact]
        public void What_else_is_wrong_with_the_type_is_said_beside_a_directive_that_cannot_be_followed()
        {
            var (diagnostics, _) = Report("member",
                "public class Item { [MapProperty(\"Dropped\", \"Number\")] public int Dropped { get; set; } }",
                "public class ItemDto { public int Dropped { get; set; } public int Absent { get; set; } }");

            Assert.Equal(["DWARFR02", "DWARFR04"], diagnostics.Select(d => d.Split(':')[0]).OrderBy(id => id, StringComparer.Ordinal));
        }

        [Fact]
        public void Two_members_sent_to_one_destination_are_reported()
        {
            var (diagnostics, _) = Report("member",
                "public class Item { public int Name { get; set; } [MapProperty(\"Name\")] public int Title { get; set; } }",
                "public class ItemDto { public int Name { get; set; } }");

            Assert.Equal(["DWARFR03: Destination member 'Name' on 'ItemDto' is claimed by more than one source member — give them distinct positional [MapProperty] names"], diagnostics);
        }

        /// <summary>
        ///     An argument the registry does not read is reported once, however many pairs read the type, and by the type's own
        ///     <c>[MapTo]</c> where it has one.
        /// </summary>
        [Theory]
        [InlineData("", "[MapIgnore(\"Text\")]", "DWARFR12", "[MapIgnore(\"Text\")] on 'Dropped' of nested type 'Item' carries an argument the [MapTo] registry does not read")]
        [InlineData("", "[MapProperty(\"Number\", When = \"Never\")]", "DWARFR16", "[MapProperty(\"Number\", …)] on 'Dropped' of nested type 'Item' sets When, which the [MapTo] registry does not read")]
        [InlineData("[MapTo(typeof(Other))] ", "[MapIgnore(\"Text\")]", "DWARFR12", "[MapIgnore(\"Text\")] on 'Dropped' carries an argument the [MapTo] registry does not read")]
        [InlineData("[MapTo(typeof(Other))] ", "[MapProperty(\"Number\", When = \"Never\")]", "DWARFR16", "[MapProperty(\"Number\", …)] on 'Dropped' sets When, which the [MapTo] registry does not read")]
        public void An_argument_that_is_not_read_is_reported_once(string mapTo, string directive, string id, string text)
        {
            ArgumentNullException.ThrowIfNull(directive);
            var member = directive.StartsWith("[MapIgnore", StringComparison.Ordinal) ? "" : " public int Number { get; set; }";
            var source = Head + mapTo + "public class Item { public int Id { get; set; } " + directive + " public int Dropped { get; set; } }\n" +
                         "public class ItemDto { public int Id { get; set; }" + member + " }\n" +
                         "public class Other { public int Id { get; set; }" + member + " }\n" +
                         "[MapTo(typeof(BoxDto))] public class Box { public Item One { get; set; } = new(); public Item Two { get; set; } = new(); }\n" +
                         "public class BoxDto { public ItemDto One { get; set; } = new(); public Other Two { get; set; } = new(); }\n";

            var report = Assert.Single(GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable));
            var advice = id == "DWARFR12"
                ? ": the registry's member form ignores the ANNOTATED source member itself, so the argument names nothing here (the member is still ignored). Write the bare [MapIgnore], or map the " +
                  "pair with the [DwarfMapper] class model, where [MapIgnore(\"Member\")] names a destination member to exclude."
                : ": the member is mapped as if it were not written. Map the pair with the [DwarfMapper] class model, where [MapProperty] honours it, or remove it.";
            Assert.Equal((id, text + advice), (report.Id, report.GetMessage(CultureInfo.InvariantCulture)));
            Assert.Equal(directive, "[" + At(source, report) + "]");
        }

        [Fact]
        public void A_value_the_destination_cannot_take_can_be_left_out()
        {
            const string itemDto = "public class ItemDto { public int Id { get; set; } public string Note { get; } = \"kept\"; }";

            var (lost, _) = Report("member", "public class Item { public int Id { get; set; } public string Note { get; set; } = \"lost\"; }", itemDto);
            Assert.Equal(["DWARFR18: Destination member 'Note' on 'ItemDto' is read-only; a matching source value cannot be assigned and would be lost (make it settable, or write " +
                          "[MapIgnore] on 'Note' of nested type 'Item' if that is intentional)"], lost);

            Assert.Equal("kept", Run("member", "public class Item { public int Id { get; set; } [MapIgnore] public string Note { get; set; } = \"lost\"; }", itemDto, "item.Note"));
        }

        [Fact]
        public void A_null_that_is_meant_can_be_accepted()
        {
            const string itemDto = "public class ItemDto { public string Note { get; set; } = \"\"; }";

            var (reported, _) = Report("member", "public class Item { public string? Note { get; set; } }", itemDto);
            var warning = Assert.Single(reported);
            Assert.StartsWith("DWARFR15: Member 'Note' of nested type 'Item' is a nullable reference", warning, StringComparison.Ordinal);
            Assert.Contains("[MapProperty(\"Note\", AllowNull = true)] on the source member accepts it for this member alone", warning, StringComparison.Ordinal);

            Assert.Equal("null", Run("member", "public class Item { [MapProperty(\"Note\", AllowNull = true)] public string? Note { get; set; } }", itemDto, "item.Note ?? \"null\""));

            // One that no null reaches accepts nothing, and that is said where it is written.
            var source = Source("member", "public class Item { [MapProperty(\"Note\", AllowNull = true)] public string Note { get; set; } = \"\"; }", itemDto, "\"\"");
            var stale = Assert.Single(GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable));
            Assert.Equal("DWARF116", stale.Id);
            Assert.StartsWith("[MapProperty(AllowNull = true)] on 'Note' accepts a null that ", stale.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal("MapProperty(\"Note\", AllowNull = true)", At(source, stale));
        }

        /// <summary>
        ///     A statement about a member is judged by the null that member itself may hold. What is accepted inside the object
        ///     is said there, and is no reason to believe the one that led to it.
        /// </summary>
        [Theory]
        [InlineData("Item Held { get; set; } = new();", "ItemDto Held { get; set; } = new();")]
        [InlineData("List<Item> Held { get; set; } = new();", "List<ItemDto> Held { get; set; } = new();")]
        public void A_statement_inside_an_object_says_nothing_of_the_member_that_holds_it(string holds, string takes)
        {
            var source = Head + "public class Item { [MapProperty(\"Note\", AllowNull = true)] public string? Note { get; set; } }\n" +
                         "public class ItemDto { public string Note { get; set; } = \"\"; }\n" +
                         "[MapTo(typeof(BoxDto))] public class Box { [MapProperty(\"Held\", AllowNull = true)] public " + holds + " }\n" +
                         "public class BoxDto { public " + takes + " }\n";

            var stale = Assert.Single(GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable));
            Assert.Equal("DWARF116", stale.Id);
            Assert.Equal("MapProperty(\"Held\", AllowNull = true)", At(source, stale));
        }

        /// <summary>Two pairs read the type, and each of them is refused for the one directive: that is said once.</summary>
        [Fact]
        public void A_directive_that_cannot_be_followed_is_reported_once_for_the_pairs_that_meet_it()
        {
            var source = Head + "public class Item { [MapProperty(\"Dropped\", \"Number\")] public int Dropped { get; set; } }\n" +
                         "public class ItemDto { public int Dropped { get; set; } } public class Other { public int Dropped { get; set; } }\n" +
                         "[MapTo(typeof(BoxDto))] public class Box { public Item One { get; set; } = new(); public Item Two { get; set; } = new(); }\n" +
                         "public class BoxDto { public ItemDto One { get; set; } = new(); public Other Two { get; set; } = new(); }\n";

            Assert.Equal("DWARFR04", Assert.Single(GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable)).Id);
        }

        /// <summary>
        ///     The members of a type that declares a <c>[GenerateMap]</c> for itself say how IT is filled: the name there is the
        ///     source's. A type with a <c>[MapTo]</c> of its own is read as that reads it, whatever else it declares.
        /// </summary>
        [Theory]
        [InlineData("", "[MapProperty(\"Full\")]", "5")]
        [InlineData("", "[MapIgnore]", "5")]
        [InlineData("[MapTo(typeof(ItemDto))] ", "[MapProperty(\"Full\")]", "0")]
        public void What_a_type_says_of_the_map_into_itself_is_not_said_of_this_one(string mapTo, string directive, string expected)
        {
            ArgumentNullException.ThrowIfNull(mapTo);
            var full = mapTo.Length == 0 ? "" : " public int Full { get; set; }";

            Assert.Equal(expected, Run("member",
                "public class Raw { public int Full { get; set; } }\n" +
                mapTo + "[GenerateMap<Raw, Item>] public class Item { " + directive + " public int Name { get; set; } = 5;" + (mapTo.Length == 0 ? "" : " [MapProperty(\"Name\")] public int Zero { get; set; }") + " }",
                "public class ItemDto { public int Name { get; set; }" + full + " }",
                "item.Name + \"\""));
        }

        /// <summary>A map that a type declares for two others says nothing of its own members.</summary>
        [Fact]
        public void A_type_that_hosts_the_map_of_two_others_is_read_as_any_type_is()
        {
            Assert.Equal("7", Run("member",
                "public class Raw { public int Full { get; set; } } public class RawDto { public int Full { get; set; } }\n" +
                "[GenerateMap<Raw, RawDto>] public class Item { [MapIgnore] public int Dropped { get; set; } = 5; [MapProperty(\"Dropped\")] public int Real { get; set; } = 7; }",
                "public class ItemDto { public int Dropped { get; set; } }",
                "item.Dropped + \"\""));
        }

        /// <summary>What is not read is not offered either: a null there is a matter for the declaration, or for the class model.</summary>
        [Fact]
        public void A_type_that_hosts_its_map_is_not_offered_a_statement_that_is_not_read()
        {
            var (diagnostics, _) = Report("member",
                "public class Raw { public string? Note { get; set; } }\n[GenerateMap<Raw, Item>] public class Item { public string? Note { get; set; } }",
                "public class ItemDto { public string Note { get; set; } = \"\"; }");

            var warning = Assert.Single(diagnostics);
            Assert.StartsWith("DWARFR15: Member 'Note' of nested type 'Item' is a nullable reference", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("AllowNull", warning, StringComparison.Ordinal);
        }

        [Fact]
        public void A_member_inherited_from_a_type_that_hosts_its_map_is_not_read_either()
        {
            Assert.Equal("5", Run("member",
                "public class Raw { public int Full { get; set; } }\n" +
                "[GenerateMap<Raw, Kin>] public class Kin { [MapProperty(\"Full\")] public int Name { get; set; } = 5; } public class Item : Kin { }",
                "public class ItemDto { public int Name { get; set; } }",
                "item.Name + \"\""));
        }

        /// <summary>A read-only member behind such a type keeps the way out that exists there: the class model.</summary>
        [Fact]
        public void A_type_that_hosts_its_map_is_sent_to_the_class_model_for_a_lost_value()
        {
            var (diagnostics, _) = Report("member",
                "public class Raw { public string Note { get; set; } = \"\"; }\n[GenerateMap<Raw, Item>] public class Item { public string Note { get; set; } = \"\"; }",
                "public class ItemDto { public string Note { get; } = \"kept\"; }");

            Assert.Equal(["DWARFR18: Destination member 'Note' on 'ItemDto' is read-only; a matching source value cannot be assigned and would be lost (make it settable, or map the pair with " +
                          "the [DwarfMapper] class model, where [MapIgnore<ItemDto>(\"Note\")] states that losing it is intentional)"], diagnostics);
        }

        // ── An assembly in which nothing is matched by name ───────────────────────────────────────────────────────

        private const string Plain = "public class ItemDto { public int Id { get; set; } public int Dropped { get; set; } }";

        /// <summary>
        ///     With <c>AutoMatchMembers = false</c> a name decides nothing, inside another type as at the type a map begins at. The
        ///     objects inside were filled by name all the same (round 37, S-01).
        /// </summary>
        [Theory]
        [MemberData(nameof(EveryPlace))]
        public void Nothing_inside_is_matched_by_name_where_the_assembly_asks_for_names(string place)
        {
            var (refused, generated) = Report(place, "public class Item { public int Id { get; set; } = 1; public int Dropped { get; set; } = 5; }", Plain, true);
            Assert.Equal([Unnamed("Id"), Unnamed("Dropped")], refused);
            Assert.Empty(generated);

            Assert.Equal([Unnamed("Dropped")], Report(place, "public class Item { [MapProperty(\"Id\")] public int Id { get; set; } = 1; public int Dropped { get; set; } = 5; }", Plain, true).Diagnostics);

            Assert.Equal("1 7", Run(place,
                "public class Item { [MapProperty(\"Id\")] public int Id { get; set; } = 1; [MapIgnore] public int Dropped { get; set; } = 5; [MapProperty(\"Dropped\")] public int Real { get; set; } = 7; }",
                Plain, "item.Id + \" \" + item.Dropped", true));

            static string Unnamed(string member)
            {
                return WouldBeWired(member, "ItemDto", $"Name the destination deliberately with [MapProperty(\"{member}\")] on '{member}' of nested type 'Item'; one that has to stay unwritten goes from 'ItemDto', " +
                                                       $"or the pair to the [DwarfMapper] class model, where [MapIgnore<ItemDto>(\"{member}\")] leaves it out.");
            }
        }

        /// <summary>What stands on the members of a type that hosts the map into itself is about that map, so it is not offered as an answer for this one.</summary>
        [Theory]
        [InlineData("[GenerateMap<Raw, Item>] public class Item { [MapProperty(\"Id\")] public int Id { get; set; } = 1; }")]
        [InlineData("[GenerateMap<Raw, Kin>] public class Kin { [MapProperty(\"Id\")] public int Id { get; set; } = 1; } public class Item : Kin { }")]
        public void A_type_that_hosts_its_map_is_sent_to_the_class_model_for_names(string item)
        {
            var (refused, generated) = Report("member", "public class Raw { public int Id { get; set; } } " + item, "public class ItemDto { public int Id { get; set; } }", true);

            Assert.Equal([WouldBeWired("Id", "ItemDto", "Map the pair with the [DwarfMapper] class model, where [MapProperty<Item, ItemDto>(\"Id\", \"Id\")] names it and [MapIgnore<ItemDto>(\"Id\")] leaves it out: " +
                                                         "a directive on 'Id' of nested type 'Item' is about the map that the type hosts.")], refused);
            Assert.Empty(generated);
        }

        /// <summary>An object of the type that the destination asks for is handed over whole. No member of it is matched, by name or otherwise.</summary>
        [Fact]
        public void An_object_that_is_handed_over_needs_no_names()
        {
            var source = Explicit(Head + "public class Item { public int Id { get; set; } = 1; }\n" +
                                  "[MapTo(typeof(BoxDto))] public class Box { [MapProperty(\"One\")] public Item One { get; set; } = new(); [MapProperty(\"All\")] public List<Item> All { get; set; } = new() { new() }; }\n" +
                                  "public class BoxDto { public Item One { get; set; } = new(); public List<Item> All { get; set; } = new(); }\n");

            Assert.Empty(GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable));
        }

        /// <summary>
        ///     Where a name has to be stated, a type that goes into two others states the name of a member for both of them. The one that has no
        ///     such member leaves it unread, as it does where names are matched.
        /// </summary>
        [Fact]
        public void The_name_of_a_member_itself_is_for_the_destinations_that_have_it()
        {
            const string item = "public class Item { [MapProperty(\"Id\")] public int Id { get; set; } = 1; [MapProperty(\"Dropped\")] public int Dropped { get; set; } = 5; }\n" +
                                "public class Slim { public int Id { get; set; } }\n" + Plain + "\n";
            const string nested = Head + item +
                                  "[MapTo(typeof(BoxDto))] public class Box { public Item Held { get; set; } = new(); } public class BoxDto { public ItemDto Held { get; set; } = new(); }\n" +
                                  "[MapTo(typeof(CrateDto))] public class Crate { [MapProperty(\"Held\")] public Item Held { get; set; } = new(); } public class CrateDto { public Slim Held { get; set; } = new(); }\n" +
                                  "public static class Probe { public static string Run() => new Box().ToBoxDto().Held.Dropped + \" \" + new Crate().ToCrateDto().Held.Id; }";
            var atTheRoot = Head + item.Replace("public class Item {", "[MapTo(typeof(ItemDto), typeof(Slim))] public class Item {", StringComparison.Ordinal) +
                            "public static class Probe { public static string Run() => new Item().ToItemDto().Dropped + \" \" + new Item().ToSlim().Id; }";

            Assert.Equal(("", "5 1"), (Told(Explicit(nested)), GeneratorTestHarness.RunProbe(Explicit(nested))));
            Assert.Equal(("", "5 1"), (Told(Explicit(atTheRoot)), GeneratorTestHarness.RunProbe(Explicit(atTheRoot))));

            // Where names are matched it need not be stated, and one that is stated is meant for every destination.
            Assert.StartsWith("DWARFR17: [MapProperty] destination member 'Dropped' on 'Slim' does not exist or is not writable", Told(atTheRoot), StringComparison.Ordinal);

            // The name of another member is no way to say the same, and a value that would be lost is reported as ever.
            var renamed = atTheRoot.Replace("public int Dropped { get; set; } = 5;", "public int Real { get; set; } = 5;", StringComparison.Ordinal);
            Assert.StartsWith("DWARFR17: [MapProperty] destination member 'Dropped' on 'Slim' does not exist or is not writable", Told(Explicit(renamed)), StringComparison.Ordinal);
            var readOnly = atTheRoot.Replace("Slim { ", "Slim { public int Dropped { get; } = 9; ", StringComparison.Ordinal);
            Assert.Equal("DWARFR18: Destination member 'Dropped' on 'Slim' is read-only; a matching source value cannot be assigned and would be lost (make it settable, or write [MapIgnore] on the source member if that is intentional)",
                Told(Explicit(readOnly)));
        }

        private static string Told(string source)
        {
            return string.Join("\n", GeneratorTestHarness.RunMapTo(source, NullableContextOptions.Enable).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)));
        }

        private static string WouldBeWired(string member, string type, string remedy)
        {
            return $"DWARFR10: Destination member '{member}' on '{type}' would be wired from a same-named source member, but this assembly is explicit-only ([assembly: DwarfMapperDefaults(AutoMatchMembers = false)]) " +
                   $"so nothing is auto-wired across the trust boundary. {remedy} This is what stops an untrusted same-named member (e.g. IsAdmin) from silently over-posting onto a protected one.";
        }

        /// <summary>The same source in an assembly that maps nothing by name, where what leads to the item is named.</summary>
        private static string Explicit(string source)
        {
            return source.Replace("namespace Demo;", "[assembly: DwarfMapperDefaults(AutoMatchMembers = false)]\nnamespace Demo;", StringComparison.Ordinal)
                         .Replace("public class Shelf { public ", "public class Shelf { [MapProperty(\"Kept\")] public ", StringComparison.Ordinal)
                         .Replace("public class Box { public ", "public class Box { [MapProperty(\"Held\")] public ", StringComparison.Ordinal);
        }

        private static string Source(string place, string item, string itemDto, string read)
        {
            var (holds, takes, held) = Places[place];
            return Head + item + "\n" + itemDto + "\n" +
                   "[MapTo(typeof(BoxDto))] public class Box { public " + holds + " }\n" +
                   "public class BoxDto { public " + takes + " }\n" +
                   "public static class Probe { public static string Run() { var made = new Box().ToBoxDto(); var item = " + held + "; return " + read + "; } }";
        }

        private static (IReadOnlyList<string> Diagnostics, string Generated) Report(string place, string item, string itemDto, bool explicitOnly = false)
        {
            var source = Source(place, item, itemDto, "\"\"");
            var (diagnostics, generated) = GeneratorTestHarness.RunMapToWithSource(explicitOnly ? Explicit(source) : source, NullableContextOptions.Enable);
            return (diagnostics.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)).ToArray(), generated);
        }

        private static string? Run(string place, string item, string itemDto, string read, bool explicitOnly = false)
        {
            var third = item.Contains("typeof(Third)", StringComparison.Ordinal) ? "public class Third { public int Name { get; set; } }\n" : "";
            var other = item.Contains("typeof(Other)", StringComparison.Ordinal) && !itemDto.Contains("class Other", StringComparison.Ordinal)
                ? "public class Other { public int " + (item.Contains("\"Dropped\"", StringComparison.Ordinal) ? "Dropped" : item.Contains("\"Title\"", StringComparison.Ordinal) ? "Title" : "Kept") + " { get; set; } }\n"
                : "";
            var source = Source(place, item, itemDto + "\n" + other + third, read);
            var compilation = GeneratorTestHarness.BuildCompilation("NestedRegistryType_" + Guid.NewGuid().ToString("N"),
                explicitOnly ? Explicit(source) : source, NullableContextOptions.Enable);
            CSharpGeneratorDriver.Create(new MapToGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            Assert.True(diagnostics.IsEmpty, string.Join("\n", diagnostics));
            using var image = new MemoryStream();
            var emitted = output.Emit(image);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            return Convert.ToString(Assembly.Load(image.ToArray()).GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null), CultureInfo.InvariantCulture);
        }

        /// <summary>The text a diagnostic stands at.</summary>
        private static string At(string source, Diagnostic diagnostic)
        {
            var span = diagnostic.Location.SourceSpan;
            return source[span.Start..span.End];
        }
    }
}
