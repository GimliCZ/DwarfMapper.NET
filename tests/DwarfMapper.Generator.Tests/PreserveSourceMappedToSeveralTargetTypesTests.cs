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
