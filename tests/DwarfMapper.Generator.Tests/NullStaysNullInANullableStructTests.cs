// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     Round 37, C-16. A null source into a nullable destination is documented as null in, null out. A member's lift
    ///     was written <c>s.Id is null ? null : Conv(s.Id)</c>, whose only typed arm is the converter's struct, so C# gave
    ///     the conditional that type and converted the bare <c>null</c> to it - through any implicit operator of the struct
    ///     that takes a reference or a <c>Nullable&lt;T&gt;</c>. <c>struct UserId</c> with
    ///     <c>implicit operator UserId(string)</c> answered a null <c>string?</c> with <c>UserId(null)</c>, with no
    ///     diagnostic. Collection and dictionary elements and projections name the destination's type there; members, on
    ///     every route below, and the nodes of a flattened graph did not.
    /// </summary>
    public class NullStaysNullInANullableStructTests
    {
        /// <summary>
        ///     One route: the classes, the mapper's attributes and members, and the statements of <c>Probe.Run</c>, which
        ///     map a null and then a value and return both, as <c>null/u7</c> or <c>null/7</c>.
        /// </summary>
        private sealed record Route(string Classes, string Attributes, string Members, string Probe, string Expected = "null/u7");

        private const string Types = """
                                     #nullable enable
                                     using System.Collections.Generic;
                                     using DwarfMapper;
                                     namespace Demo;
                                     public struct UserId
                                     {
                                         public string Text;
                                         public static implicit operator UserId(string text) => new UserId { Text = text ?? "made from null" };
                                     }
                                     public struct Money { public int Cents { get; set; } }
                                     // Its operator has nothing to do with Money, and a null beside a Price still went through it.
                                     public struct Price
                                     {
                                         public int Cents { get; set; }
                                         public static implicit operator Price(string text) => new Price { Cents = text is null ? -1 : text.Length };
                                     }
                                     // The struct's own type argument carries a `?`, which the type the lift names has to keep.
                                     public struct Tag<T>
                                     {
                                         public T Value { get; set; }
                                         public static implicit operator Tag<T>(string text) => new Tag<T> { Value = default! };
                                     }
                                     public static class Show
                                     {
                                         public static string Of(UserId? v) => v is { } x ? x.Text : "null";
                                         public static string Of(Price? v) => v is { } x ? x.Cents.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null";
                                         public static string Of(Tag<string?>? v) => v is { } x ? x.Value ?? "a tag of null" : "null";
                                     }
                                     public class C { public string? Id { get; set; } public Money? Cost { get; set; } }

                                     """;

        private const string Plain = "[DwarfMapper]";
        private const string IdOnly = "public class D { public UserId? Id { get; set; } }";
        private const string MapBoth = "return Show.Of(new M().Map(new C()).Id) + \"/\" + Show.Of(new M().Map(new C { Id = \"u7\" }).Id);";
        private const string MapBothKeys = "return Show.Of(new M().Map(new C()).Key) + \"/\" + Show.Of(new M().Map(new C { Id = \"u7\" }).Key);";

        private const string Graph = """
                                     public class Node { public string? Id { get; set; } public Money? Cost { get; set; } public Node? Next { get; set; } }
                                     public class Root { public List<Node> Entries { get; set; } = new(); }
                                     public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }

                                     """;

        private const string DerivedGraph = """
                                            public abstract class Node { public string? Id { get; set; } public Money? Cost { get; set; } }
                                            public class Leaf : Node { public Node? Next { get; set; } }
                                            public abstract class NodeDto { public UserId? Id { get; set; } public Price? Cost { get; set; } }
                                            public class LeafDto : NodeDto { }
                                            public class Root { public List<Node> Entries { get; set; } = new(); }
                                            public class RootDto { public List<NodeDto> Nodes { get; set; } = new(); }

                                            """;

        private static readonly Dictionary<string, Route> Routes = new(StringComparer.Ordinal)
        {
            ["a member"] = new(IdOnly, Plain, "public partial D Map(C c);", MapBoth),
            ["a member lifted from a nullable struct"] = new("public class D { public Price? Cost { get; set; } }", Plain,
                "public partial D Map(C c);",
                "return Show.Of(new M().Map(new C()).Cost) + \"/\" + Show.Of(new M().Map(new C { Cost = new Money { Cents = 7 } }).Cost);",
                "null/7"),
            ["a member named by [MapProperty]"] = new("public class D { public UserId? Key { get; set; } }", Plain,
                "[MapProperty(\"Id\", \"Key\")] public partial D Map(C c);", MapBothKeys),
            ["a constructor parameter"] = new("public record D(UserId? Id);", Plain, "public partial D Map(C c);", MapBoth),
            ["a constructor parameter named by [MapProperty]"] = new("public record D(UserId? Key);", Plain,
                "[MapProperty(\"Id\", \"Key\")] public partial D Map(C c);", MapBothKeys),
            ["a mapping parameter"] = new(
                "public class E { public int N { get; set; } } public class D { public int N { get; set; } public UserId? Id { get; set; } }", Plain,
                "public partial D Map(E e, string? id);",
                "return Show.Of(new M().Map(new E(), null).Id) + \"/\" + Show.Of(new M().Map(new E(), \"u7\").Id);"),
            ["a flattened member"] = new("public class Owned { public C Owner { get; set; } = new(); } " + IdOnly, Plain,
                "[Flatten(\"Owner\")] public partial D Map(Owned o);",
                "return Show.Of(new M().Map(new Owned()).Id) + \"/\" + Show.Of(new M().Map(new Owned { Owner = new C { Id = \"u7\" } }).Id);"),
            ["an unflattened member"] = new("public class O { public UserId? Id { get; set; } } public class D { public O Owner { get; set; } = new(); }", Plain,
                "[MapProperty(\"Id\", \"Owner.Id\")] public partial D Map(C c);",
                "return Show.Of(new M().Map(new C()).Owner.Id) + \"/\" + Show.Of(new M().Map(new C { Id = \"u7\" }).Owner.Id);"),
            ["a member of an update-into map"] = new(IdOnly, Plain, "public partial void Map(C c, D d);",
                "var d = new D { Id = \"old\" }; new M().Map(new C(), d); var none = Show.Of(d.Id); new M().Map(new C { Id = \"u7\" }, d); return none + \"/\" + Show.Of(d.Id);"),
            ["a member under Preserve"] = new(IdOnly, "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]",
                "public partial D Map(C c);", MapBoth),
            ["a member under SetNull"] = new(IdOnly, "[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]", "public partial D Map(C c);", MapBoth),
            ["a member of a [GenerateMap] pair"] = new(IdOnly, Plain + " [GenerateMap<C, D>]", "", MapBoth),
            ["a node of a flattened graph"] = new(Graph + "public class NodeDto { public UserId? Id { get; set; } }", Plain,
                "[FlattenGraph(\"Entries\", \"Nodes\")] public partial RootDto Map(Root r);",
                "var n = new M().Map(new Root { Entries = { new Node { Next = new Node { Id = \"u7\" } } } }).Nodes; return Show.Of(n[0].Id) + \"/\" + Show.Of(n[1].Id);"),
            ["a node of a flattened graph, lifted from a nullable struct"] = new(Graph + "public class NodeDto { public Price? Cost { get; set; } }", Plain,
                "[FlattenGraph(\"Entries\", \"Nodes\")] public partial RootDto Map(Root r);",
                "var n = new M().Map(new Root { Entries = { new Node { Next = new Node { Cost = new Money { Cents = 7 } } } } }).Nodes; return Show.Of(n[0].Cost) + \"/\" + Show.Of(n[1].Cost);",
                "null/7"),
            ["a derived node of a flattened graph"] = new(DerivedGraph, Plain,
                "[FlattenGraph(\"Entries\", \"Nodes\")] [MapDerivedType<Leaf, LeafDto>] public partial RootDto Map(Root r);",
                "var n = new M().Map(new Root { Entries = { new Leaf { Next = new Leaf { Id = \"u7\", Cost = new Money { Cents = 7 } } } } }).Nodes; " +
                "return Show.Of(n[0].Id) + \"/\" + Show.Of(n[1].Id) + \" \" + Show.Of(n[0].Cost) + \"/\" + Show.Of(n[1].Cost);",
                "null/u7 null/7")
        };

        public static TheoryData<string> RouteNames()
        {
            var data = new TheoryData<string>();
            foreach (var name in Routes.Keys) data.Add(name);
            return data;
        }

        [Theory]
        [MemberData(nameof(RouteNames))]
        public void A_null_stays_null(string route)
        {
            var r = Routes[route];
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit(Source(r));
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(" | ", diagnostics.Concat(errors).Select(d => d.Id + " " + d.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Equal(r.Expected, Run(assembly));
        }

        /// <summary>
        ///     The type the lift names is the destination's as it is declared: named without the <c>?</c> of its type
        ///     argument, the converter's result would not fit it, and the consumer would get a CS8619 in a generated file.
        /// </summary>
        [Theory]
        [InlineData("Id")]
        [InlineData("Cost")]
        public void The_lift_names_the_destination_as_it_is_declared(string member)
        {
            var source = Source(new Route("public class D { public Tag<string?>? " + member + " { get; set; } }", Plain,
                "public partial D Map(C c); private static Tag<string?> OfId(string id) => new() { Value = id }; private static Tag<string?> OfCost(Money m) => new() { Value = \"m\" + m.Cents };",
                "var some = new M().Map(new C { Id = \"u7\", Cost = new Money { Cents = 7 } }); return Show.Of(new M().Map(new C())." + member + ") + \"/\" + Show.Of(some." + member + ");"));

            var warnings = GeneratorTestHarness.GeneratedCodeWarnings(source);
            Assert.True(warnings.IsEmpty,
                "Warnings in generated code:\n  " + string.Join("\n  ", warnings.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))));
            var (assembly, errors) = GeneratorTestHarness.EmitAssembly(source);
            Assert.True(assembly is not null, "did not emit: " + string.Join(" | ", errors.Select(d => d.GetMessage(CultureInfo.InvariantCulture))));
            Assert.Equal(member == "Id" ? "null/u7" : "null/m7", Run(assembly));
        }

        private static string Source(Route r) =>
            Types + r.Classes + "\n" + r.Attributes + "\npublic partial class M { " + r.Members + " }\n" +
            "public static class Probe { public static string Run() { " + r.Probe + " } }\n";

        private static string? Run(Assembly assembly) =>
            (string?)assembly.GetType("Demo.Probe")!.GetMethod("Run")!.Invoke(null, null);
    }
}
