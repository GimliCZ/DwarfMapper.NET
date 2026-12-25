// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     <b>Under <c>ReferenceHandling = Preserve</c> one source instance can be mapped to several target types.</b>
    ///     An <c>Order</c> whose <c>Buyer</c> and <c>Payer</c> are the same <c>Customer</c>, mapped to a
    ///     <c>CustomerDto</c> and a <c>CustomerRef</c>, threw <c>InvalidCastException</c>: the identity map kept ONE target
    ///     per source, and every emitted lookup cast that target to its own type -
    ///     <c>if (ctx.TryGetReference(src, out var __cc)) return (CustomerRef)__cc;</c> - so the second type found the
    ///     first type's target. The same held for one source collection mapped to a list and a set, an array or a
    ///     dictionary of another value type, and for a polymorphic dispatch reached after another map of its source.
    ///     None mode never had it: it keeps no identity map.
    /// </summary>
    /// <remarks>
    ///     Found 2026-12-06 (round 36 B4) by a probe beside the generator-output fixes; the fix keeps every target registered
    ///     for a source and asks for one by type (<c>DwarfRefContext.TryGetReference&lt;TTarget&gt;</c>), so each row below also checks that
    ///     two members of the SAME target type still share one instance, which is what Preserve is for. The context's
    ///     own contract is pinned by <c>DwarfRefContextTargetPerTypeTests</c> in IntegrationTests.
    /// </remarks>
    public class PreserveSourceMappedToSeveralTargetTypesTests
    {
        private const string Preserve = "[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]";

        [Fact]
        public void One_customer_maps_to_a_dto_and_a_reference_and_the_two_dto_members_share_one_instance()
        {
            var result = RunProbe("""
                                  public class Customer { public string Name { get; set; } = ""; }
                                  public class CustomerDto { public string Name { get; set; } = ""; }
                                  public class CustomerRef { public string Name { get; set; } = ""; }
                                  public class Order
                                  {
                                      public Customer Buyer { get; set; } = new();
                                      public Customer Payer { get; set; } = new();
                                      public Customer Approver { get; set; } = new();
                                  }
                                  public class OrderDto
                                  {
                                      public CustomerDto Buyer { get; set; } = new();
                                      public CustomerRef Payer { get; set; } = new();
                                      public CustomerDto Approver { get; set; } = new();
                                  }
                                  """ + Preserve + """
                                                   public partial class M { public partial OrderDto Map(Order o); }
                                                   public static class Probe
                                                   {
                                                       public static string Run()
                                                       {
                                                           var ann = new Customer { Name = "ann" };
                                                           var dto = new M().Map(new Order { Buyer = ann, Payer = ann, Approver = ann });
                                                           return string.Join(" ", dto.Buyer.Name, dto.Payer.Name, ReferenceEquals(dto.Buyer, dto.Approver) ? "shared" : "copied");
                                                       }
                                                   }
                                                   """);

            Assert.Equal("ann ann shared", result);
        }

        [Fact]
        public void A_cycle_through_a_source_mapped_to_two_types_is_still_reconstructed()
        {
            var result = RunProbe("""
                                  public class Customer { public string Name { get; set; } = ""; public Order? Last { get; set; } }
                                  public class CustomerDto { public string Name { get; set; } = ""; public OrderDto? Last { get; set; } }
                                  public class CustomerRef { public string Name { get; set; } = ""; }
                                  public class Order { public Customer Buyer { get; set; } = new(); public Customer Payer { get; set; } = new(); }
                                  public class OrderDto { public CustomerDto Buyer { get; set; } = new(); public CustomerRef Payer { get; set; } = new(); }
                                  """ + Preserve + """
                                                   public partial class M { public partial OrderDto Map(Order o); }
                                                   public static class Probe
                                                   {
                                                       public static string Run()
                                                       {
                                                           var ann = new Customer { Name = "ann" };
                                                           var order = new Order { Buyer = ann, Payer = ann };
                                                           ann.Last = order;
                                                           var dto = new M().Map(order);
                                                           return (ReferenceEquals(dto.Buyer.Last, dto) ? "cycle" : "broken") + " " + dto.Payer.Name;
                                                       }
                                                   }
                                                   """);

            Assert.Equal("cycle ann", result);
        }

        /// <summary>
        ///     One source collection mapped to <c>First</c>, then to <c>Second</c> of another built type, then to
        ///     <c>Third</c> of First's type. Each row reaches one registering helper's lookup with the first helper's
        ///     target already registered: the set, the counted array, the list (of another element type), the
        ///     buffered array behind an uncounted source, and the dictionary.
        /// </summary>
        [Theory]
        [InlineData("List<int>", "List<int>", "HashSet<int>", "new List<int> { 1, 2 }")]
        [InlineData("List<int>", "List<int>", "int[]", "new List<int> { 1, 2 }")]
        [InlineData("List<int>", "List<int>", "List<long>", "new List<int> { 1, 2 }")]
        [InlineData("IEnumerable<int>", "List<int>", "int[]", "Gen()")]
        [InlineData("Dictionary<string, int>", "Dictionary<string, int>", "Dictionary<string, long>", "new Dictionary<string, int> { [\"a\"] = 1, [\"b\"] = 2 }")]
        public void One_source_collection_maps_to_two_built_types_and_the_same_type_members_share_one_instance(string sourceType, string firstType, string secondType, string sourceValue)
        {
            var result = RunProbe(string.Format(CultureInfo.InvariantCulture, """
                                                                             using System.Collections.Generic;
                                                                             public class A {{ public {0} Items {{ get; set; }} = default!; }}
                                                                             public class B {{ public {1} First {{ get; set; }} = default!; public {2} Second {{ get; set; }} = default!; public {1} Third {{ get; set; }} = default!; }}
                                                                             {4}
                                                                             public partial class M
                                                                             {{
                                                                                 [MapProperty(nameof(A.Items), nameof(B.First))]
                                                                                 [MapProperty(nameof(A.Items), nameof(B.Second))]
                                                                                 [MapProperty(nameof(A.Items), nameof(B.Third))]
                                                                                 public partial B Map(A a);
                                                                             }}
                                                                             public static class Probe
                                                                             {{
                                                                                 private static IEnumerable<int> Gen() {{ yield return 1; yield return 2; }}
                                                                                 public static string Run()
                                                                                 {{
                                                                                     var b = new M().Map(new A {{ Items = {3} }});
                                                                                     return string.Join(" ", System.Linq.Enumerable.Count(b.First), System.Linq.Enumerable.Count(b.Second),
                                                                                         ReferenceEquals(b.First, b.Third) ? "shared" : "copied");
                                                                                 }}
                                                                             }}
                                                                             """, sourceType, firstType, secondType, sourceValue, Preserve));

            Assert.Equal("2 2 shared", result);
        }

        /// <summary>
        ///     The type a built collection is registered under is the one that was built, not the one the member declares: a list
        ///     behind two of its interfaces is one list, whatever each member calls it.
        /// </summary>
        [Theory]
        [InlineData("List<S>", "List<D>", "IReadOnlyList<D>", "new List<S> { new() }")]
        [InlineData("List<S>", "IList<D>", "IReadOnlyCollection<D>", "new List<S> { new() }")]
        [InlineData("S[]", "ICollection<D>", "List<D>", "new[] { new S() }")]
        [InlineData("HashSet<S>", "HashSet<D>", "ISet<D>", "new HashSet<S> { new() }")]
        [InlineData("Dictionary<int, S>", "Dictionary<int, D>", "IReadOnlyDictionary<int, D>", "new Dictionary<int, S> { [1] = new() }")]
        public void A_collection_behind_its_interfaces_is_one_instance(string sourceType, string firstType, string secondType, string sourceValue)
        {
            var result = RunProbe($$"""
                                    using System.Collections.Generic;
                                    public class S { public int V { get; set; } }
                                    public class D { public int V { get; set; } }
                                    public class A { public {{sourceType}} First { get; set; } = default!; public {{sourceType}} Second { get; set; } = default!; }
                                    public class B { public {{firstType}} First { get; set; } = default!; public {{secondType}} Second { get; set; } = default!; }
                                    {{Preserve}}
                                    public partial class M { public partial B Map(A a); }
                                    public static class Probe
                                    {
                                        public static string Run()
                                        {
                                            var one = {{sourceValue}};
                                            var b = new M().Map(new A { First = one, Second = one });
                                            return System.Linq.Enumerable.Count(b.First) + (ReferenceEquals(b.First, b.Second) ? " shared" : " copied");
                                        }
                                    }
                                    """);

            Assert.Equal("1 shared", result);
        }

        /// <summary>
        ///     The dispatch path's lookups: the dog is first mapped to a <c>DogRef</c> (Mascot, a nested map that
        ///     registers in the zoo's identity map), then reached through the <c>[MapDerivedType]</c> dispatch (Star). Its
        ///     wrapper asks for an <c>AnimalDto</c> and its arm for a <c>DogDto</c>; before the fix both cast whatever the
        ///     map held, and the arm threw (InvalidCastException, <c>DogRef</c> to <c>DogDto</c>). The arm's
        ///     <c>DogDto</c> must also still close the cycle back to the zoo.
        /// </summary>
        [Fact]
        public void A_dispatch_reached_after_another_map_of_its_source_maps_its_own_target()
        {
            var result = RunProbe("""
                                  public abstract class Animal { public string Name { get; set; } = ""; }
                                  public class Dog : Animal { public Zoo? Home { get; set; } }
                                  public abstract class AnimalDto { public string Name { get; set; } = ""; }
                                  public class DogDto : AnimalDto { public ZooDto? Home { get; set; } }
                                  public class DogRef { public string Name { get; set; } = ""; }
                                  public class Zoo { public Dog? Mascot { get; set; } public Animal? Star { get; set; } }
                                  public class ZooDto { public DogRef? Mascot { get; set; } public AnimalDto? Star { get; set; } }
                                  """ + Preserve + """
                                                   public partial class M
                                                   {
                                                       [MapDerivedType<Dog, DogDto>]
                                                       public partial AnimalDto MapAnimal(Animal a);
                                                       public partial ZooDto Map(Zoo z);
                                                   }
                                                   public static class Probe
                                                   {
                                                       public static string Run()
                                                       {
                                                           var zoo = new Zoo();
                                                           var rex = new Dog { Name = "rex", Home = zoo };
                                                           zoo.Mascot = rex;
                                                           zoo.Star = rex;
                                                           var dto = new M().Map(zoo);
                                                           var star = dto.Star as DogDto;
                                                           return string.Join(" ", dto.Mascot?.Name, star?.Name, ReferenceEquals(star?.Home, dto) ? "cycle" : "broken");
                                                       }
                                                   }
                                                   """);

            Assert.Equal("rex rex cycle", result);
        }

        /// <summary>Where the four references to one customer are held, by the text of the holder's members.</summary>
        private static readonly System.Collections.Generic.Dictionary<string, (string Source, string Target, string Value, string Read)> Places = new(StringComparer.Ordinal)
        {
            ["members"] = ("public class Order { public Customer A { get; set; } = new(); public Customer B { get; set; } = new(); public Customer C { get; set; } = new(); public Customer D { get; set; } = new(); }",
                "public class OrderDto { public [0]? A { get; set; } public [1]? B { get; set; } public [0]? C { get; set; } public [1]? D { get; set; } }", "ann", "[x]!"),
            ["init-only members"] = ("public class Order { public Customer A { get; set; } = new(); public Customer B { get; set; } = new(); public Customer C { get; set; } = new(); public Customer D { get; set; } = new(); }",
                "public class OrderDto { public [0]? A { get; init; } public [1]? B { get; init; } public [0]? C { get; init; } public [1]? D { get; init; } }", "ann", "[x]!"),
            ["constructor arguments"] = ("public class Order { public Customer A { get; set; } = new(); public Customer B { get; set; } = new(); public Customer C { get; set; } = new(); public Customer D { get; set; } = new(); }",
                "public record OrderDto([0] A, [1] B, [0] C, [1] D);", "ann", "[x]!"),
            ["list elements"] = ("public class Order { public List<Customer> A { get; set; } = new(); public List<Customer> B { get; set; } = new(); public List<Customer> C { get; set; } = new(); public List<Customer> D { get; set; } = new(); }",
                "public class OrderDto { public List<[0]> A { get; set; } = new(); public List<[1]> B { get; set; } = new(); public List<[0]> C { get; set; } = new(); public List<[1]> D { get; set; } = new(); }", "new List<Customer> { ann }", "[x][0]"),
            ["dictionary values"] = ("public class Order { public Dictionary<int, Customer> A { get; set; } = new(); public Dictionary<int, Customer> B { get; set; } = new(); public Dictionary<int, Customer> C { get; set; } = new(); public Dictionary<int, Customer> D { get; set; } = new(); }",
                "public class OrderDto { public Dictionary<int, [0]> A { get; set; } = new(); public Dictionary<int, [1]> B { get; set; } = new(); public Dictionary<int, [0]> C { get; set; } = new(); public Dictionary<int, [1]> D { get; set; } = new(); }", "new Dictionary<int, Customer> { [7] = ann }", "[x][7]"),
            ["one array"] = ("public class Order { public Customer[] A { get; set; } = null!; public Customer[] B { get; set; } = null!; public Customer[] C { get; set; } = null!; public Customer[] D { get; set; } = null!; }",
                "public class OrderDto { public [0][] A { get; set; } = null!; public [1][] B { get; set; } = null!; public [0][] C { get; set; } = null!; public [1][] D { get; set; } = null!; }", "all", "[x]"),
        };

        public static TheoryData<string, bool> Derived()
        {
            var rows = new TheoryData<string, bool>();
            foreach (var place in Places.Keys)
            {
                rows.Add(place, true);
                rows.Add(place, false);
            }

            return rows;
        }

        /// <summary>
        ///     A target type and one that derives from it are two target types (round 37, E-12). A lookup by assignability
        ///     handed the member of the base type the object the OTHER pair had made, when that pair came first: with
        ///     everything the derived type adds, and past its own pair's configuration and hooks. Which one came first was
        ///     the alphabetical order of the members.
        /// </summary>
        [Theory]
        [MemberData(nameof(Derived))]
        public void A_target_type_and_one_that_derives_from_it_are_two_types(string place, bool derivedFirst)
        {
            var (source, target, value, read) = Places[place];
            var (first, second) = derivedFirst ? ("CustomerDto", "CustomerRef") : ("CustomerRef", "CustomerDto");
            string Read(string member) => read.Replace("[x]", "d." + member, StringComparison.Ordinal);

            var result = RunProbe($$"""
                                    using System.Collections.Generic;
                                    public class Customer { public string Name { get; set; } = ""; public string Email { get; set; } = ""; }
                                    public class CustomerRef { public string Name { get; set; } = ""; }
                                    public class CustomerDto : CustomerRef { public string Email { get; set; } = ""; }
                                    {{source}}
                                    {{target.Replace("[0]", first, StringComparison.Ordinal).Replace("[1]", second, StringComparison.Ordinal)}}
                                    {{Preserve}}
                                    public partial class M { public partial OrderDto Map(Order o); }
                                    public static class Probe
                                    {
                                        public static string Run()
                                        {
                                            var ann = new Customer { Name = "ann", Email = "a@b" };
                                            var all = new[] { ann };
                                            var d = new M().Map(new Order { A = {{value}}, B = {{value}}, C = {{value}}, D = {{value}} });
                                            return string.Join(" ", {{Read("A")}}.GetType().Name, {{Read("B")}}.GetType().Name, ReferenceEquals({{Read("A")}}, {{Read("C")}}), ReferenceEquals({{Read("B")}}, {{Read("D")}}), all.Length);
                                        }
                                    }
                                    """);

            var array = string.Equals(place, "one array", StringComparison.Ordinal) ? "[]" : "";
            Assert.Equal((place, $"{first}{array} {second}{array} True True 1"), (place, result));
        }

        [Theory]
        [InlineData("Buyer", "Payer")]
        [InlineData("Payer", "Buyer")]
        public void What_the_map_of_the_base_type_leaves_out_stays_out(string whole, string part)
        {
            var result = RunProbe($$"""
                                    public class Customer { public string Name { get; set; } = ""; public string Phone { get; set; } = ""; }
                                    public class CustomerRef { public string Name { get; set; } = ""; public string Phone { get; set; } = ""; }
                                    public class CustomerDto : CustomerRef { }
                                    public class Order { public Customer Buyer { get; set; } = new(); public Customer Payer { get; set; } = new(); }
                                    public class OrderDto { public CustomerDto {{whole}} { get; set; } = new(); public CustomerRef {{part}} { get; set; } = new(); }
                                    {{Preserve}}
                                    [GenerateMap<Customer, CustomerRef>]
                                    [MapIgnore<CustomerRef>(nameof(CustomerRef.Phone))]
                                    public partial class M { public partial OrderDto MapOrder(Order o); }
                                    public static class Probe
                                    {
                                        public static string Run()
                                        {
                                            var ann = new Customer { Name = "ann", Phone = "555" };
                                            var d = new M().MapOrder(new Order { Buyer = ann, Payer = ann });
                                            return d.{{whole}}.Name + d.{{whole}}.Phone + " " + d.{{part}}.Name + d.{{part}}.Phone;
                                        }
                                    }
                                    """);

            Assert.Equal("ann555 ann", result);
        }

        /// <summary>
        ///     One dog held as a <c>Dog</c> and as an <c>Animal</c>: the first member maps it to a tag, the second goes through the
        ///     dispatch to the arm of the dog. Both targets are an <c>AnimalDto</c>, which is what the dispatch asked for.
        /// </summary>
        [Theory]
        [InlineData("Dog A; Animal B; Dog C; Animal D", "DogTag? A; AnimalDto? B; DogTag? C; AnimalDto? D", "rex", "", "DogTag DogDto True True")]
        [InlineData("Animal A; Dog B; Animal C; Dog D", "AnimalDto? A; DogTag? B; AnimalDto? C; DogTag? D", "rex", "", "DogDto DogTag True True")]
        [InlineData("List<Dog> A; List<Animal> B; List<Dog> C; List<Animal> D", "List<DogTag>? A; List<AnimalDto>? B; List<DogTag>? C; List<AnimalDto>? D", "new() { rex }", "[0]", "DogTag DogDto True True")]
        [InlineData("List<Animal> A; List<Dog> B; List<Animal> C; List<Dog> D", "List<AnimalDto>? A; List<DogTag>? B; List<AnimalDto>? C; List<DogTag>? D", "new() { rex }", "[0]", "DogDto DogTag True True")]
        public void A_dispatch_does_not_hand_out_what_another_map_made_of_its_source(string source, string target, string value, string element, string expected)
        {
            var result = RunProbe($$"""
                                    using System.Collections.Generic;
                                    public abstract class Animal { public string Name { get; set; } = ""; }
                                    public class Dog : Animal { }
                                    public abstract class AnimalDto { public string Name { get; set; } = ""; }
                                    public class DogDto : AnimalDto { }
                                    public class DogTag : AnimalDto { }
                                    public class Zoo { {{Members(source, " = null!;")}} }
                                    public class ZooDto { {{Members(target, "")}} }
                                    {{Preserve}}
                                    public partial class M
                                    {
                                        [MapDerivedType<Dog, DogDto>]
                                        public partial AnimalDto MapAnimal(Animal a);
                                        public partial ZooDto Map(Zoo z);
                                    }
                                    public static class Probe
                                    {
                                        public static string Run()
                                        {
                                            var rex = new Dog { Name = "rex" };
                                            var d = new M().Map(new Zoo { A = {{value}}, B = {{value}}, C = {{value}}, D = {{value}} });
                                            return string.Join(" ", d.A!{{element}}.GetType().Name, d.B!{{element}}.GetType().Name, ReferenceEquals(d.A{{element}}, d.C!{{element}}), ReferenceEquals(d.B{{element}}, d.D!{{element}}));
                                        }
                                    }
                                    """);

            Assert.Equal(expected, result);

            static string Members(string list, string init)
            {
                return string.Join(" ", (list ?? "").Split("; ").Select(m => "public " + m + " { get; set; }" + init));
            }
        }

        /// <summary>
        ///     The type a target is registered under is the one its map declares, not the one it is: a factory may return a
        ///     type derived from it, and the cycle has to find that object under the declared one.
        /// </summary>
        [Fact]
        public void A_cycle_is_closed_on_the_object_of_a_factory_that_returns_a_derived_type()
        {
            var result = RunProbe($$"""
                                    public class Node { public int V { get; set; } public Node? Next { get; set; } }
                                    public class NodeDto { public int V { get; set; } public NodeDto? Next { get; set; } }
                                    public class Marked : NodeDto { }
                                    {{Preserve}}
                                    [GenerateMap<Node, NodeDto>]
                                    [MapConstructor<Node, NodeDto>(nameof(Make))]
                                    public partial class M { private static Marked Make(Node n) => new Marked(); }
                                    public static class Probe
                                    {
                                        public static string Run()
                                        {
                                            var a = new Node { V = 1, Next = new Node { V = 2 } };
                                            a.Next.Next = a;
                                            var d = new M().Map(a);
                                            return string.Join(" ", d.GetType().Name, d.V, d.Next!.GetType().Name, d.Next.V, ReferenceEquals(d.Next.Next, d));
                                        }
                                    }
                                    """);

            Assert.Equal("Marked 1 Marked 2 True", result);
        }

        /// <summary>Compiles the shapes with the generator, then runs <c>Demo.Probe.Run()</c> and returns what it reports.</summary>
        private static string RunProbe(string shapes)
        {
            var (diagnostics, _, assembly, errors) = GeneratorTestHarness.RunAndEmit("#nullable enable\nusing DwarfMapper;\nnamespace Demo;\n" + shapes);
            Assert.True(assembly is not null,
                "did not emit: " + string.Join(", ", diagnostics.Concat(errors).Select(e => e.Id + " " + e.GetMessage(CultureInfo.InvariantCulture))));
            var probe = assembly.GetType("Demo.Probe");
            Assert.NotNull(probe);
            var run = probe.GetMethod("Run");
            Assert.NotNull(run);
            return Assert.IsType<string>(run.Invoke(null, null));
        }
    }
}
