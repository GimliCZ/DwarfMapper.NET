// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     A <c>[MapDerivedType]</c> dispatch and a map of a value, an enum or an array build nothing themselves: they hand
    ///     the whole object to another map. Two of them could each be the one the other chose, and the object went round
    ///     between them (round 37 E-14, E-15).
    /// </summary>
    /// <remarks>
    ///     The generated text is searched for such a round before anything runs. <c>Kind</c> is hidden by every class, so the
    ///     value that arrives says which type the map that built the target was made for.
    /// </remarks>
    public class NoMapHandsItsObjectBackTests
    {
        private const string Default = "";
        private const string Preserve = "ReferenceHandling = ReferenceHandlingStrategy.Preserve";
        private const string SetNull = "OnCycle = OnCycleStrategy.SetNull";

        private const string Types = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using DwarfMapper;
            namespace Demo;
            public enum Size { Small, Large }
            public enum SizeDto { Small, Large }
            public interface IThing { string Kind { get; } }
            public interface IPet : IThing { }
            public interface IBark : IThing { }
            public abstract class Animal : IThing { public string Kind => "animal"; }
            public class Dog : Animal, IPet, IBark
            {
                public new string Kind => "dog";
                public string Nick => "rex";
                public static explicit operator string(Dog? d) => "the " + d?.Kind;
                public static explicit operator int[](Dog? d) => new[] { d?.Nick.Length ?? 0 };
            }
            public class Husky : Dog { public new string Kind => "husky"; }
            public class Cat : Animal, IPet { public new string Kind => "cat"; }
            public abstract class AnyDto { public string Kind { get; set; } = ""; }
            public class PetDto : AnyDto { }
            public interface IHouse { }
            public abstract class Resident { public int Age { get; set; } public Resident? Next { get; set; } }
            public class Guard : Resident { }
            public class Puppy : Resident { }
            public class Kennel : IHouse { public Resident? First { get; set; } }
            public abstract class ResidentDto { public int Age { get; set; } public ResidentDto? Next { get; set; } }
            public class GuardDto : ResidentDto { }
            public class PuppyDto : ResidentDto { }
            public class KennelDto { public List<ResidentDto> All { get; set; } = new(); }
            public class DogDto : PetDto { }

            """;

        public static TheoryData<string, string, string, string> Dispatches() => new()
        {
            {
                "two interfaces of one type",
                """
                [MapDerivedType<Dog, DogDto>] public partial DogDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] public partial DogDto Two(IBark s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "DogDto dog, DogDto dog"
            },
            {
                "one type twice",
                """
                [MapDerivedType<Dog, DogDto>] public partial DogDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] public partial DogDto Two(IPet s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "DogDto dog, DogDto dog"
            },
            {
                "three of them",
                """
                [MapDerivedType<Dog, DogDto>] public partial DogDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] public partial DogDto Two(IBark s);
                [MapDerivedType<Dog, DogDto>] public partial DogDto Three(IThing s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog)), Show(m.Three(dog))",
                "DogDto dog, DogDto dog, DogDto dog"
            },
            {
                "beside a map declared for the pair",
                """
                [MapDerivedType<Dog, DogDto>] public partial DogDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] public partial DogDto Two(IBark s);
                [MapProperty(nameof(Dog.Nick), nameof(DogDto.Kind))] public partial DogDto Map(Dog d);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "DogDto rex, DogDto rex"
            },
            {
                "one over a type the other has an arm for",
                """
                [MapDerivedType<Dog, PetDto>] [MapDerivedType<Cat, PetDto>] public partial PetDto One(Animal s);
                [MapDerivedType<Husky, PetDto>] [MapDerivedType<Dog, PetDto>] public partial PetDto Two(Dog s);
                """,
                "Show(m.One(husky)), Show(m.One(dog)), Show(m.One(cat)), Show(m.Two(husky)), Show(m.Two(dog))",
                "PetDto husky, PetDto dog, PetDto cat, PetDto husky, PetDto dog"
            },
            {
                "the other takes the arm's type, and has arms for the types derived from it",
                """
                [MapDerivedType<Animal, PetDto>] public partial PetDto One(IThing s);
                [MapDerivedType<Dog, PetDto>] [MapDerivedType<Cat, DogDto>] public partial PetDto Two(Animal s);
                """,
                "Show(m.One(dog)), Show(m.One(cat))",
                "PetDto dog, DogDto cat"
            },
            {
                "an arm for the base the other takes",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(Animal s);
                [MapDerivedType<Animal, PetDto>] public partial PetDto Two(IThing s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "PetDto dog, PetDto dog"
            },
            {
                "an arm for a base, in the narrower one",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(IThing s);
                [MapDerivedType<Animal, PetDto>] public partial PetDto Two(Animal s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "PetDto dog, PetDto animal"
            },
            {
                "an arm for a type derived from the arm's",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(Dog s);
                [MapDerivedType<Husky, PetDto>] [MapDerivedType<Animal, DogDto>] public partial PetDto Two(Animal s);
                """,
                "Show(m.One(husky)), Show(m.Two(husky)), Show(m.Two(cat))",
                "PetDto dog, PetDto husky, DogDto animal"
            },
            {
                "a round of three",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(Dog s);
                [MapDerivedType<Animal, PetDto>] public partial PetDto Two(IThing s);
                [MapDerivedType<Dog, PetDto>] public partial PetDto Three(Animal s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog)), Show(m.Three(dog))",
                "PetDto dog, PetDto dog, PetDto dog"
            },
            {
                "arms for two interfaces the object has both",
                """
                [MapDerivedType<IPet, PetDto>] public partial PetDto One(IThing s);
                [MapDerivedType<IBark, PetDto>] public partial PetDto Two(IThing s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "PetDto dog, PetDto dog"
            },
            {
                "arms for two interfaces, each beside one for their base",
                """
                [MapDerivedType<IPet, PetDto>] [MapDerivedType<IThing, DogDto>] public partial PetDto One(IThing s);
                [MapDerivedType<IBark, PetDto>] [MapDerivedType<IThing, DogDto>] public partial PetDto Two(IThing s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog)), Show(m.Two(cat))",
                "PetDto dog, PetDto dog, DogDto cat"
            },
            {
                "the other has no arm for the type",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(Animal s);
                [MapDerivedType<Cat, PetDto>] public partial PetDto Two(IPet s);
                """,
                "Show(m.One(dog)), Show(m.Two(cat))",
                "PetDto dog, PetDto cat"
            },
            {
                "one has no arm for the type, the other a more derived target",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(Animal s);
                [MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, PetDto>] public partial PetDto Two(IPet s);
                """,
                "Show(m.One(dog)), Show(m.Two(cat))",
                "DogDto dog, PetDto cat"
            }
        };

        /// <summary>The object is handed on, and the map that takes it does something with it: these stay as they were.</summary>
        public static TheoryData<string, string, string, string> DispatchesThatHandOn() => new()
        {
            {
                "the other builds a type of its own, this one's cannot be built",
                """
                [MapDerivedType<Dog, AnyDto>] public partial AnyDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] public partial AnyDto Two(Animal s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "DogDto dog, DogDto dog"
            },
            {
                "the other has an arm for the base too",
                """
                [MapDerivedType<Dog, PetDto>] public partial PetDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] [MapDerivedType<Animal, PetDto>] public partial PetDto Two(Animal s);
                """,
                "Show(m.One(dog)), Show(m.Two(cat))",
                "DogDto dog, PetDto animal"
            },
            {
                "the other returns a more derived type",
                """
                [MapDerivedType<Dog, DogDto>] public partial PetDto One(IPet s);
                [MapDerivedType<Dog, DogDto>] public partial DogDto Two(IBark s);
                """,
                "Show(m.One(dog)), Show(m.Two(dog))",
                "DogDto dog, DogDto dog"
            }
        };

        public static TheoryData<string, string, string, string> Values() => new()
        {
            { "an enum", "public partial SizeDto One(Size s); public partial SizeDto Two(Size s);", "m.One(Size.Large), m.Two(Size.Large)", "Large, Large" },
            { "an enum as text", "public partial string One(Size s); public partial string Two(Size s);", "m.One(Size.Large), m.Two(Size.Large)", "Large, Large" },
            { "a number", "public partial int One(long s); public partial int Two(long s);", "m.One(7), m.Two(7)", "7, 7" },
            { "text as a number", "public partial int One(string s); public partial int Two(string s);", "m.One(\"7\"), m.Two(\"7\")", "7, 7" },
            { "a struct nothing can be set of", "public partial Half One(double s); public partial Half Two(double s);", "(double)m.One(7), (double)m.Two(7)", "7, 7" },
            { "text, by an operator", "public partial string One(Dog s); public partial string Two(Dog s);", "m.One(dog), m.Two(dog)", "the dog, the dog" },
            { "an array, by an operator", "public partial int[] One(Dog s); public partial int[] Two(Dog s);", "m.One(dog)[0], m.Two(dog)[0]", "3, 3" },
            {
                "beside a method written by hand",
                "public partial SizeDto One(Size s); public partial SizeDto Two(Size s); private static SizeDto Always(Size s) => SizeDto.Small;",
                "m.One(Size.Large), m.Two(Size.Large)",
                "Small, Small"
            },
            {
                "beside a dispatch",
                "public partial string One(Dog s); [MapDerivedType(typeof(Dog), typeof(string))] public partial string Two(Animal s);",
                "m.One(dog), m.Two(dog)",
                "the dog, the dog"
            },
            {
                "beside a dispatch that leads to another",
                """
                public partial string One(Dog s);
                [MapDerivedType(typeof(Animal), typeof(string))] public partial string Two(IThing s);
                [MapDerivedType(typeof(Dog), typeof(string))] public partial string Three(Animal s);
                """,
                "m.One(dog), m.Two(dog), m.Three(dog)",
                "the dog, the dog, the dog"
            },
            {
                "beside a dispatch over anything",
                "public partial string One(Size s); [MapDerivedType(typeof(Size), typeof(string))] public partial string Two(object s);",
                "m.One(Size.Large), m.Two(Size.Large)",
                "Large, Large"
            }
        };

        [Theory]
        [MemberData(nameof(Dispatches))]
        public void A_dispatch_does_not_hand_its_object_to_one_that_hands_it_back(string which, string maps, string calls, string expected)
        {
            Assert.Equal((which, expected), (which, Mapped("", Default, maps, calls)));
        }

        [Theory]
        [MemberData(nameof(Dispatches))]
        public void A_dispatch_does_not_hand_it_back_when_references_are_preserved(string which, string maps, string calls, string expected)
        {
            Assert.Equal((which, expected), (which, Mapped("", Preserve, maps, calls)));
        }

        [Theory]
        [MemberData(nameof(Dispatches))]
        public void A_dispatch_does_not_hand_it_back_when_cycles_are_set_to_null(string which, string maps, string calls, string expected)
        {
            Assert.Equal((which, expected), (which, Mapped("", SetNull, maps, calls)));
        }

        [Theory]
        [MemberData(nameof(DispatchesThatHandOn))]
        public void A_dispatch_that_does_something_with_it_still_gets_it(string which, string maps, string calls, string expected)
        {
            Assert.Equal((which, expected), (which, Mapped("", Default, maps, calls)));
        }

        [Theory]
        [MemberData(nameof(Values))]
        public void A_map_of_a_value_does_not_hand_it_to_one_that_hands_it_back(string which, string maps, string calls, string expected)
        {
            Assert.Equal((which, expected), (which, Mapped("", Default, maps, calls)));
        }

        [Theory]
        [MemberData(nameof(Values))]
        public void A_map_of_a_value_does_not_hand_it_back_when_references_are_preserved(string which, string maps, string calls, string expected)
        {
            Assert.Equal((which, expected), (which, Mapped("", Preserve, maps, calls)));
        }

        [Theory]
        [InlineData(Default)]
        [InlineData(Preserve)]
        [InlineData(SetNull)]
        public void Nor_does_the_map_of_a_generated_pair(string options)
        {
            Assert.Equal("the dog, the dog",
                Mapped("[GenerateMap<Dog, string>]",
                    options,
                    "[MapDerivedType(typeof(Dog), typeof(string))] public partial string Two(Animal s);",
                    "m.Map(dog), m.Two(dog)"));
        }

        [Fact]
        public void A_generated_pair_beside_a_map_declared_for_it_converts_too()
        {
            Assert.Equal("Large, Large", Mapped("[GenerateMap<Size, SizeDto>]", Default, "public partial SizeDto One(Size s);", "m.One(Size.Large), m.Map(Size.Large)"));
        }

        // The elements of a list are other objects than the list: a dispatch that has nothing to do with the list maps them.
        [Theory]
        [InlineData("", "public partial List<PetDto> Map(List<Animal> s);", "m.Map(new List<Animal> { dog, cat })")]
        [InlineData("[GenerateMap<List<Animal>, List<PetDto>>]", "", "m.Map(new List<Animal> { dog, cat })")]
        [InlineData("", "[MapDerivedType(typeof(List<Animal>), typeof(List<PetDto>))] public partial object Map(object s);", "(List<PetDto>)m.Map(new List<Animal> { dog, cat })")]
        public void The_elements_of_a_list_still_go_to_a_dispatch(string attributes, string map, string call)
        {
            Assert.Equal("DogDto dog, PetDto cat",
                Mapped(attributes,
                    Default,
                    "[MapDerivedType<Dog, DogDto>] [MapDerivedType<Cat, PetDto>] public partial PetDto One(Animal s); " + map,
                    $"Show(({call})[0]), Show(({call})[1])"));
        }

        // The nodes a [FlattenGraph] method's arms name are not what the method takes: it is a map, not a dispatch.
        [Fact]
        public void A_flattened_graph_with_arms_for_its_nodes_is_a_map_an_arm_can_use()
        {
            Assert.Equal("2",
                Mapped("",
                    Default,
                    """
                    [MapDerivedType<Kennel, KennelDto>] public partial KennelDto One(IHouse s);
                    [FlattenGraph(nameof(Kennel.First), nameof(KennelDto.All))] [MapDerivedType<Guard, GuardDto>] [MapDerivedType<Puppy, PuppyDto>]
                    public partial KennelDto Flat(Kennel k);
                    """,
                    "m.One(new Kennel { First = new Guard { Next = new Puppy() } }).All.Count"));
        }

        /// <summary>The text of <paramref name="calls" />, run on the mapper, once no map of it is found to hand its object back.</summary>
        private static string Mapped(string attributes, string options, string maps, string calls)
        {
            var source = Types + $$"""
                {{attributes}}
                [DwarfMapper({{options}})]
                public partial class M
                {
                    {{maps}}
                }

                public static class Probe
                {
                    private static string Show(AnyDto d) => d.GetType().Name + " " + d.Kind;

                    public static string Run()
                    {
                        var (m, dog, husky, cat) = (new M(), new Dog(), new Husky(), new Cat());
                        _ = (m, dog, husky, cat);
                        return string.Join(", ", new object[] { {{calls}} });
                    }
                }
                """;
            var (diagnostics, generated, assembly, errors) = GeneratorTestHarness.RunAndEmit(source);
            Assert.DoesNotContain(diagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
            Assert.Empty(errors);
            Assert.Equal("", TheRoundIn(generated));
            return Assert.IsType<string>(assembly?.GetType("Demo.Probe")?.GetMethod("Run")?.Invoke(null, null));
        }

        /// <summary>The first chain of generated methods that hand their whole parameter on until it is back, or nothing.</summary>
        private static string TheRoundIn(string generated)
        {
            var handsOnTo = CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(m => m.ParameterList.Parameters.Count > 0)
                .ToLookup(m => m.Identifier.Text, CallsWithTheWholeObject);
            return handsOnTo.Select(m => Follow([m.Key])).FirstOrDefault(round => round.Length > 0) ?? "";

            static List<string> CallsWithTheWholeObject(MethodDeclarationSyntax method)
            {
                var parameter = method.ParameterList.Parameters[0].Identifier.Text;
                return method.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(call => call.ArgumentList.Arguments.Count > 0 &&
                                   call.ArgumentList.Arguments[0].ToString().TrimEnd('!') is var argument &&
                                   (argument == parameter || argument == "__s"))
                    .Select(call => call.Expression.ToString())
                    .ToList();
            }

            string Follow(List<string> chain)
            {
                foreach (var next in handsOnTo[chain[^1]].SelectMany(calls => calls))
                {
                    var round = chain.Contains(next) ? string.Join(" -> ", chain.Append(next)) : Follow([.. chain, next]);
                    if (round.Length > 0)
                    {
                        return round;
                    }
                }

                return "";
            }
        }
    }
}
