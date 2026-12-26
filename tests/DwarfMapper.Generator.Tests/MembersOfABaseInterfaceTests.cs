// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     An object that a map reaches through an interface: the target of an update, and what a factory of
    ///     <c>[MapConstructor]</c> gives (round 37, U-01). Only the members that the interface declares itself were seen. One that it
    ///     inherits from another interface was called read-only where the source has it, and left out without a word where not.
    /// </summary>
    public class MembersOfABaseInterfaceTests
    {
        private const string Order = "public interface IEntity { int Id { get; set; } } public interface IOrder : IEntity { string Name { get; set; } } " +
                                     "public class Order : IOrder { public int Id { get; set; } = 1; public string Name { get; set; } = \"old\"; } ";

        private const string InheritedTwice = "is inherited from more than one interface";

        private static readonly string[] Forms = ["update", "update that returns", "factory"];

        public static TheoryData<string> EachForm()
        {
            var data = new TheoryData<string>();
            foreach (var form in Forms) data.Add(form);
            return data;
        }

        /// <summary>A program that maps <c>Src</c> onto <c>IOrder</c>, and whose <c>Demo.Probe.Run()</c> gives <c>Show</c> of the <c>Order</c> that has been written to.</summary>
        private static string Source(string form, string declarations, string directives = "", string options = "", string members = "")
        {
            var (ofTheClass, map, call) = form switch
            {
                "update" => ("", directives + " public partial void Map(Src s, IOrder t);", "var o = new Order(); new M().Map(new Src(), o);"),
                "update that returns" => ("", directives + " public partial IOrder Map(Src s, IOrder t);", "var o = (Order)new M().Map(new Src(), new Order());"),
                "factory" => ("[GenerateMap<Src, IOrder>] [MapConstructor<Src, IOrder>(nameof(Make))] " + $"{directives}".Replace("[MapIgnore(", "[MapIgnore<IOrder>(", StringComparison.Ordinal)
                        .Replace("[MapProperty(", "[MapProperty<Src, IOrder>(", StringComparison.Ordinal),
                    "private static IOrder Make(Src s) => new Order();", "var o = (Order)new M().Map(new Src());"),
                _ => throw new ArgumentOutOfRangeException(nameof(form), form, null)
            };
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using DwarfMapper;
                namespace Demo;
                {{declarations}}
                [DwarfMapper({{options}})] {{ofTheClass}} public partial class M { {{map}} {{members}} }
                public static class Probe { public static string Run() { {{call}} return Show(o); } private static string Show(Order o) => string.Join(" ", System.Linq.Enumerable.Select(typeof(Order).GetProperties(), p => p.GetValue(o))); }
                """;
        }

        public static TheoryData<string, string, string, string> Written()
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var form in Forms)
            {
                data.Add(form, Order + "public class Src { public int Id { get; set; } = 5; public string Name { get; set; } = \"new\"; }", "", "5 new");
                data.Add(form, Order + "public class Src { public int Key { get; set; } = 5; public string Name { get; set; } = \"new\"; }", "[MapProperty(\"Key\", \"Id\")]", "5 new");
                if (form != "factory")
                {
                    data.Add(form, Order + "public class Src { public string Name { get; set; } = \"new\"; }", "[MapValue(\"Id\", 9)]", "9 new");
                }

                data.Add(form, Order + "public class Src { public int Id { get; set; } = 5; public string Name { get; set; } = \"new\"; }", "[MapIgnore(\"Id\")]", "1 new");
                // More than one level, and one level by two ways.
                data.Add(form, "public interface IRoot { int R { get; set; } } public interface IA : IRoot { int A { get; set; } } public interface IB : IRoot { int B { get; set; } } public interface IOrder : IA, IB { int C { get; set; } } " +
                               "public class Order : IOrder { public int R { get; set; } public int A { get; set; } public int B { get; set; } public int C { get; set; } } " +
                               "public class Src { public int R { get; set; } = 1; public int A { get; set; } = 2; public int B { get; set; } = 3; public int C { get; set; } = 4; }", "", "1 2 3 4");
                data.Add(form, "public interface IEntity<T> { T Id { get; set; } } public interface IOrder : IEntity<long> { } public class Order : IOrder { public long Id { get; set; } } public class Src { public int Id { get; set; } = 5; }", "", "5");
                // The interface nearer to the target says what the name means.
                data.Add(form, "public interface IEntity { int Id { get; } } public interface IOrder : IEntity { new int Id { get; set; } } public class Order : IOrder { public int Id { get; set; } } public class Src { public int Id { get; set; } = 5; }", "", "5");
                data.Add(form, "public interface IEntity { string Id { get; set; } } public interface IBase : IEntity { new int Id { get; set; } } public interface IOther : IEntity { } public interface IOrder : IOther, IBase { } " +
                               "public class Order : IOrder { public int Id { get; set; } string IEntity.Id { get; set; } = \"\"; } public class Src { public int Id { get; set; } = 5; }", "", "5");
                // What is out of reach does not count.
                data.Add(form, "public interface IA { int Id { get; set; } } public interface IB { private int Id { get => 0; set { } } int N => Id; } public interface IOrder : IB, IA { } public class Order : IOrder { public int Id { get; set; } } public class Src { public int Id { get; set; } = 5; }", "", "5");
                data.Add(form, "public interface IA { int Id { get; set; } int Own { get => 0; internal set { } } static int Count { get; set; } int this[int i] { get => 0; set { } } } public interface IOrder : IA { } public class Order : IOrder { public int Id { get; set; } } public class Src { public int Id { get; set; } = 5; }", "", "5");
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(Written))]
        public void It_is_written(string form, string declarations, string directives, string expected)
        {
            var source = Source(form, declarations, directives);
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(source));
            Assert.Empty(GeneratorTestHarness.GeneratedCodeWarnings(source));
        }

        [Theory]
        [MemberData(nameof(EachForm))]
        public void One_that_the_source_does_not_have_is_reported(string form)
        {
            const string declarations = Order + "public class Src { public string Name { get; set; } = \"new\"; }";
            Assert.Contains("'Id'", Message(Assert.Single(GeneratorAssert.Reports(Source(form, declarations), "DWARF001"))), StringComparison.Ordinal);
            Assert.Equal("1 new", GeneratorTestHarness.RunProbe(Source(form, declarations, "[MapIgnore(\"Id\")]")));
        }

        public static TheoryData<string, string> NamesThatMeanNone()
        {
            var data = new TheoryData<string, string>();
            foreach (var form in Forms)
            {
                data.Add(form, "public interface IA { int Id { get; set; } } public interface IB { int Id { get; set; } }");
                data.Add(form, "public interface IA { int Id { set; } } public interface IB { int Id { set; } }");
                data.Add(form, "public interface IA { int Id { get; set; } } public interface IB { long Id { get; } }");
                data.Add(form, "public interface IA { int Id { get; set; } } public interface IB { int Id(); }");
                data.Add(form, "public interface IA { int Id { get; set; } } public interface IB { internal int Id { get => 0; set { } } }");
                data.Add(form, "public interface IRoot { int Id { get; set; } } public interface IA : IRoot { new int Id { get; set; } } public interface IB : IRoot { new int Id { get; set; } }");
                data.Add(form, "public interface IRoot { int Id { get; set; } } public interface IA : IRoot { new int Id { get; set; } } public interface IBase { int Id { get; set; } } public interface IB : IBase { }");
                data.Add(form, "public interface IEntity<T> { T Id { get; set; } } public interface IA : IEntity<int> { } public interface IB : IEntity<long> { }");
            }

            return data;
        }

        /// <summary>
        ///     C# cannot tell which of two members is meant that an interface inherits under one name from two others (CS0229). The
        ///     generated code can write neither, and says so whether or not the source has a value for it.
        /// </summary>
        [Theory]
        [MemberData(nameof(NamesThatMeanNone))]
        public void A_name_that_is_inherited_twice_is_reported(string form, string bases)
        {
            // The pair of the factory is one that the class generates: there is no method to annotate.
            var (member, ignore, advice) = form == "factory"
                ? ("'Id' of 'IOrder'", "[MapIgnore<IOrder>(\"Id\")]", "(if intentional, write [MapIgnore<IOrder>(\"Id\")] on the mapper class, where it holds for every map into 'IOrder')")
                : ("'Id'", "[MapIgnore(\"Id\")]", "(annotate the method with [MapIgnore(\"Id\")] if intentional)");
            foreach (var source in new[] { "public int Id { get; set; } = 5; ", "" })
            {
                var declarations = bases + " public interface IOrder : IA, IB { string Name { get; set; } } public class Src { " + source + "public string Name { get; set; } = \"new\"; } public class Order { }";
                // Whether the source has a value or not, so it speaks of none.
                Assert.Equal($"Destination member {member} " + InheritedTwice + ", and C# cannot tell which is meant, so nothing can assign it; declare it on the interface itself " + advice,
                    Message(Assert.Single(GeneratorAssert.Reports(Source(form, declarations), "DWARF007"))));
                GeneratorAssert.DoesNotReport(Source(form, declarations), "DWARF001");

                var (diagnostics, _) = GeneratorTestHarness.Run(Source(form, declarations, ignore));
                Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
            }
        }

        /// <summary>Each says of itself why it cannot be written.</summary>
        [Fact]
        public void One_that_is_read_only_beside_it_is_called_so()
        {
            var reported = GeneratorAssert.Reports(Source("update", "public interface IA { int Id { get; set; } } public interface IB { int Id { get; set; } } public interface IOrder : IA, IB { string Name { get; } } " +
                                                                    "public class Src { public int Id { get; set; } public string Name { get; set; } = \"\"; } public class Order { }"), "DWARF007");
            Assert.Equal(["'Id' " + InheritedTwice, "'Name' is read-only"], reported.Select(d => Message(d)["Destination member ".Length..]).Select(m => m[..Math.Min(m.IndexOfAny([',', ';']), m.Length)]).Order(StringComparer.Ordinal));
        }

        /// <summary>The way out that the documentation names: the interface declares the member itself.</summary>
        [Theory]
        [MemberData(nameof(EachForm))]
        public void A_name_that_is_declared_again_is_written(string form)
        {
            Assert.Equal("5", GeneratorTestHarness.RunProbe(Source(form, "public interface IA { int Id { get; set; } } public interface IB { int Id { get; set; } } public interface IOrder : IA, IB { new int Id { get; set; } } " +
                                                                         "public class Order : IOrder { public int Id { get; set; } } public class Src { public int Id { get; set; } = 5; }")));
        }

        /// <summary>What can only be read, by the interface that says what the name means, is read-only as before.</summary>
        [Theory]
        [InlineData("public interface IEntity { int Id { get; } } public interface IOrder : IEntity { }")]
        [InlineData("public interface IEntity { int Id { get; set; } } public interface IOrder : IEntity { new int Id { get; } }")]
        [InlineData("public interface IEntity { int Id { get; init; } } public interface IOrder : IEntity { }")]
        [InlineData("public interface IA { int Id { get; } } public interface IB { int Id { get; } } public interface IOrder : IA, IB { }")]
        public void One_that_cannot_be_written_is_read_only(string interfaces)
        {
            var declarations = interfaces + " public class Order { } public class Src { public int Id { get; set; } = 5; }";
            Assert.Contains("'Id' is read-only", Message(Assert.Single(GeneratorAssert.Reports(Source("update", declarations), "DWARF007"))), StringComparison.Ordinal);
            // The factory has set it: DWARF080.
            Assert.Contains("'Id'", Message(Assert.Single(GeneratorAssert.Reports(Source("factory", declarations), "DWARF080"))), StringComparison.Ordinal);
        }

        /// <summary>Nothing is lost where the source has no value for it.</summary>
        [Theory]
        [InlineData("public interface IEntity { int Id { get; } } public interface IOrder : IEntity { int N { get; set; } }")]
        [InlineData("public interface IA { int Id { get; } } public interface IB { int Id { get; } } public interface IOrder : IA, IB { int N { get; set; } }")]
        public void One_that_can_only_be_read_is_not_asked_for(string interfaces)
        {
            foreach (var form in new[] { "update", "factory" })
                Assert.DoesNotContain(GeneratorTestHarness.Run(Source(form, interfaces + " public class Order { } public class Src { public int N { get; set; } = 5; }")).Diagnostics, d => d.Severity >= DiagnosticSeverity.Info);
        }

        [Theory]
        [InlineData("SkipNullSourceMembers = true", "", "1 old")]
        [InlineData("", "[MapNullSkip]", "1 old")]
        [InlineData("NullStrategy = NullStrategy.SetDefault", "[MapIgnore(\"Name\")]", "0 old")]
        public void It_keeps_its_value_where_nulls_are_skipped(string options, string directives, string expected)
        {
            const string declarations = "public interface IEntity { int Id { get; set; } string? Name { get; set; } } public interface IOrder : IEntity { } " +
                                        "public class Order : IOrder { public int Id { get; set; } = 1; public string? Name { get; set; } = \"old\"; } public class Src { public int? Id { get; set; } public string? Name { get; set; } }";
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(Source("update", declarations, directives, options)));
        }

        [Theory]
        [InlineData("true", "5 new")]
        [InlineData("false", "1 new")]
        public void It_is_written_when_its_condition_says_so(string condition, string expected)
        {
            Assert.Equal(expected, GeneratorTestHarness.RunProbe(Source("update", Order + "public class Src { public int Id { get; set; } = 5; public string Name { get; set; } = \"new\"; }",
                "[MapProperty(\"Id\", \"Id\", When = nameof(Asked))]", members: $"private static bool Asked(Src s) => {condition};")));
        }

        /// <summary>A list that is merged by key was looked for in the interface itself, on either side.</summary>
        [Fact]
        public void A_list_of_it_is_merged_by_key()
        {
            Assert.Equal("1=1 2=22 3=3", GeneratorTestHarness.RunProbe("""
                #nullable enable
                using System.Collections.Generic;
                using DwarfMapper;
                namespace Demo;
                public class Line { public int Key { get; set; } public int N { get; set; } }
                public interface IHasLines { List<Line> Lines { get; set; } }
                public interface IFrom : IHasLines { }
                public interface IOrder : IHasLines { }
                public class Order : IFrom, IOrder { public List<Line> Lines { get; set; } = new(); }
                [DwarfMapper] public partial class M { [MapCollectionKey("Lines", "Key")] public partial void Map(IFrom s, IOrder t); }
                public static class Probe
                {
                    public static string Run()
                    {
                        var from = new Order { Lines = { new Line { Key = 2, N = 22 }, new Line { Key = 3, N = 3 } } };
                        var to = new Order { Lines = { new Line { Key = 1, N = 1 }, new Line { Key = 2, N = 2 } } };
                        new M().Map(from, to);
                        return string.Join(" ", to.Lines.ConvertAll(l => l.Key + "=" + l.N));
                    }
                }
                """));
        }

        /// <summary>
        ///     A class walks up the same way. The member that hides one of a base class is the one that a name means there, and what the
        ///     hidden one can do is no matter. It was: an update called the member read-only, a map with a factory left it out.
        /// </summary>
        [Theory]
        [InlineData("update", "{ get; init; }")]
        [InlineData("factory", "{ get; }")]
        [InlineData("factory", "{ get; init; }")]
        public void A_member_that_hides_another_is_written(string form, string hidden)
        {
            Assert.Equal("5", GeneratorTestHarness.RunProbe(OfAClass(form, "", $"public int Id {hidden}", "public new int Id { get; set; }", "public int Id { get; set; } = 5;")));
        }

        /// <summary>It is initialized where it has to be, as one is that hides none. It was assigned afterwards (CS8852, CS9035).</summary>
        [Theory]
        [InlineData("public new string? Id { get; init; }")]
        [InlineData("public new required string? Id { get; set; }")]
        [InlineData("public new required string? Id;")]
        public void One_that_has_to_be_initialized_is(string member)
        {
            Assert.Equal("new", GeneratorTestHarness.RunProbe(OfAClass("create", "SkipNullSourceMembers = true", "public string? Id { get; set; }", member, "public string? Id { get; set; } = \"new\";")));
        }

        /// <summary>Nor is the hidden one a second member of that name: what C# cannot tell apart are two that an interface inherits.</summary>
        [Fact]
        public void One_that_hides_another_and_cannot_be_written_is_read_only()
        {
            var source = OfAClass("update", "", "public int Id { get; set; }", "public new int Id { get; init; }", "public int Id { get; set; } = 5;").Replace("new Dst()", "new Dst { Id = 1 }", StringComparison.Ordinal);
            Assert.Contains("'Id' is read-only", Message(Assert.Single(GeneratorAssert.Reports(source, "DWARF007"))), StringComparison.Ordinal);
        }

        private static string OfAClass(string form, string options, string hidden, string member, string source)
        {
            var (ofTheClass, map, call) = form switch
            {
                "create" => ("", "public partial Dst Map(Src s);", "return new M().Map(new Src()).Id!.ToString();"),
                "update" => ("", "public partial void Map(Src s, Dst t);", "var t = new Dst(); new M().Map(new Src(), t); return t.Id.ToString();"),
                "factory" => ("[GenerateMap<Src, Dst>] [MapConstructor<Src, Dst>(nameof(Make))]", "private static Dst Make(Src s) => new Dst();", "return new M().Map(new Src()).Id.ToString();"),
                _ => throw new ArgumentOutOfRangeException(nameof(form), form, null)
            };
            return $$"""
                #nullable enable
                using DwarfMapper;
                namespace Demo;
                public class Src { {{source}} }
                public class Root { {{hidden}} }
                public class Dst : Root { {{member}} }
                [DwarfMapper({{options}})] {{ofTheClass}} public partial class M { {{map}} }
                public static class Probe { public static string Run() { {{call}} } }
                """;
        }

        private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);
    }
}
