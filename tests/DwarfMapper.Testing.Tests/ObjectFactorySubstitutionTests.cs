// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using Xunit;

namespace DwarfMapper.Testing.Tests
{
    public class Sample
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";

        public int? Maybe { get; set; }

        public List<int> Nums { get; set; } = new();

        // Nullable because ObjectFactoryV2 draws null for any reference member below the root, whatever its
        // annotation (NullProbability), and the tests below read it as the factory hands it over.
        public Nested? Child { get; set; } = new();
    }

    public class Nested
    {
        public string City { get; set; } = "";
    }

// ── Fixtures for the abstract/interface substitution tests ────────────────────────────────────────
    [UsedImplicitly(ImplicitUseTargetFlags.WithMembers)] // members populated by ObjectFactoryV2's reflection
    public abstract class ShapeBase
    {
        public int Sides { get; set; }
    }

    public sealed class Square : ShapeBase
    {
        public string Label { get; set; } = "";
    }

    public interface IHasTitle
    {
        string Title { get; set; }
    }

    public sealed class Article : IHasTitle
    {
        public string Title { get; set; } = "";
    }

    /// <summary>An abstract type with TWO concrete candidates, so the candidate list is genuinely ordered before the draw.</summary>
    public abstract class TwoWayBase
    {
        public int Id { get; set; }
    }

    public sealed class TwoWayLeft : TwoWayBase
    {
    }

    public sealed class TwoWayRight : TwoWayBase
    {
    }

    /// <summary>
    ///     A two-type-argument interface that is NOT an immutable dictionary, and that nothing implements: the
    ///     factory's immutable-dictionary branch must let it through to ordinary substitution.
    /// </summary>
    public interface IPairLookup<in TKey, out TValue>
    {
        TValue Find(TKey key);
    }

    /// <summary>An interface nothing in the loaded assemblies implements: there is no concrete candidate to draw.</summary>
    public interface IUnimplemented
    {
        int Value { get; set; }
    }

    /// <summary>An abstract type whose only concrete implementation has no parameterless constructor.</summary>
    public abstract class PositionalBase
    {
        public abstract int Id { get; }
    }

    /// <summary>The only implementation of <see cref="PositionalBase" />: it can only be built with an argument.</summary>
    public sealed class PositionalOnly : PositionalBase
    {
        public PositionalOnly(int id)
        {
            Id = id;
        }

        public override int Id { get; }
    }

    /// <summary>An interface implemented only by a struct.</summary>
    public interface IStructOnly
    {
        int Size { get; }
    }

    /// <summary>The only implementation of <see cref="IStructOnly" />: a positional record struct.</summary>
    public readonly record struct SizedStruct(int Size) : IStructOnly;

    /// <summary>An interface whose only implementation has no public constructor.</summary>
    public interface IHiddenOnly
    {
        int X { get; }
    }

    /// <summary>The only implementation of <see cref="IHiddenOnly" />: its constructor is private.</summary>
    public sealed class HiddenImplementation : IHiddenOnly
    {
        private HiddenImplementation()
        {
            X = 1;
        }

        public int X { get; }
    }

    /// <summary>
    ///     Abstract and interface members, and a dictionary of abstract values. Every member and every value is
    ///     nullable: ObjectFactoryV2 draws null for any reference position below the root whatever its annotation
    ///     (<c>NullProbability</c>), so that is what these graphs really hold.
    /// </summary>
    [UsedImplicitly(ImplicitUseTargetFlags.WithMembers)] // members populated by ObjectFactoryV2's reflection
    public class HoldsAbstract
    {
        public ShapeBase? Shape { get; set; } = new Square();

        public IHasTitle? Titled { get; set; } = new Article();

        public Dictionary<string, ShapeBase?>? ByName { get; set; } = new();
    }

    /// <summary>
    ///     Abstract and interface members get a CONCRETE instance rather than being left null forever.
    ///     <para>
    ///         REGRESSION, found migrating a ~300-map codebase off AutoMapper. The factory used to return null
    ///         for any abstract or interface type, which made polymorphic graphs untestable — exactly the shape
    ///         <c>[MapDerivedType]</c> exists to map. A <c>Dictionary&lt;K, AbstractValue&gt;</c> came out with
    ///         null VALUES, so every fixture built from it exercised the null path rather than the dispatch
    ///         path, and then looked like a real behavioural difference when replayed against a mapper that
    ///         correctly refuses nulls.
    ///     </para>
    ///     <para>
    ///         CARRIED FORWARD 2026-08-26, when the two factories were merged into <c>ObjectFactoryV2</c>.
    ///         These assertions moved with the fix they guard: V2's abstract branch carried the comment
    ///         "try to pick a concrete" above a <c>return null</c>, so the regression had silently come back in
    ///         the successor while the original factory still held the tests proving it fixed.
    ///     </para>
    ///     <para>
    ///         The assertions are DISTRIBUTIONAL rather than single-seed, because the merged factory also draws
    ///         nulls deliberately (<c>NullProbability</c>) — V1 never producing one was the largest blind spot
    ///         in the fuzz suite. Across a span of seeds an abstract member must sometimes be materialised, and
    ///         every time it is, it must be a concrete subtype. That still fails loudly if substitution breaks
    ///         — "always null" is caught — while tolerating the intentional nulls, and sampling many seeds
    ///         removes the old dependency on seed 7 happening to draw non-null.
    ///     </para>
    /// </summary>
    public class ObjectFactorySubstitutionTests
    {
        private const int Seeds = 60;

        private static IEnumerable<HoldsAbstract> Graphs()
        {
            for (var seed = 0; seed < Seeds; seed++)
            {
                yield return ObjectFactoryV2.Create<HoldsAbstract>(seed);
            }
        }

        [Fact]
        public void An_abstract_member_is_sometimes_materialised_and_is_always_a_concrete_subtype()
        {
            var shapes = Graphs().Select(g => g.Shape).ToList();

            Assert.Contains(shapes, s => s is not null);
            // the factory nulls the member on some seeds; only the populated ones are typed
            Assert.All(shapes.Where(s => s is not null), s => Assert.IsType<Square>(s));
        }

        [Fact]
        public void An_interface_member_is_sometimes_materialised_and_is_always_a_concrete_implementation()
        {
            var titled = Graphs().Select(g => g.Titled).ToList();

            Assert.Contains(titled, t => t is not null);
            Assert.All(titled.Where(t => t is not null), t => Assert.IsType<Article>(t));
        }

        [Fact]
        public void A_dictionary_of_abstract_values_is_sometimes_populated_with_concrete_values()
        {
            // The case that surfaced the original bug: abstract dictionary VALUES were always null, which is
            // indistinguishable from a mapper defect when the fixture is replayed. A dictionary the factory itself
            // nulled contributes no values.
            var values = Graphs()
                .SelectMany(g => g.ByName?.Values ?? Enumerable.Empty<ShapeBase?>())
                .ToList();

            Assert.Contains(values, v => v is not null);
            Assert.All(values.Where(v => v is not null), v => Assert.IsType<Square>(v));
        }

        /// <summary>
        ///     When substitution has nothing to substitute, an abstract or interface position comes back null
        ///     rather than throwing. That happens in two ways: the loaded assemblies offer no concrete,
        ///     parameterless-constructible implementation, or the depth cap has been reached, so no candidate is
        ///     even looked for. Both are asked for with <c>allowNull: false</c>, so the null comes from the
        ///     fallback and not from the deliberate null draw.
        /// </summary>
        [Fact]
        public void An_abstract_position_with_nothing_to_substitute_comes_back_null()
        {
            Assert.Null(ObjectFactoryV2.Create(typeof(IUnimplemented), new Random(21), 0, false));

            // ShapeBase HAS a concrete candidate (Square); at the cap it is not looked for.
            Assert.Null(ObjectFactoryV2.Create(typeof(ShapeBase), new Random(22), 6, false));
        }

        /// <summary>
        ///     With more than one concrete candidate, each of them is drawn across seeds, and nothing else is. The
        ///     candidates are ordered by full name before the draw, so which one a seed gets does not depend on the
        ///     order the runtime happens to enumerate assemblies in.
        /// </summary>
        [Fact]
        public void An_abstract_type_with_two_candidates_draws_each_of_them_across_seeds()
        {
            var drawn = Enumerable.Range(0, Seeds)
                .Select(seed => ObjectFactoryV2.Create(typeof(TwoWayBase), new Random(seed), 0, false)!.GetType())
                .Distinct()
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(new[] { typeof(TwoWayLeft), typeof(TwoWayRight) }, drawn);
        }

        /// <summary>
        ///     A concrete implementation that can only be built with arguments is still a candidate. Substitution used
        ///     to demand a parameterless constructor, so an abstract type implemented only by a positional record or a
        ///     constructor-only class always came back null, and that polymorphic shape was never fuzzed.
        /// </summary>
        [Fact]
        public void An_abstract_type_implemented_only_through_a_parameterized_constructor_is_substituted()
        {
            Assert.IsType<PositionalOnly>(ObjectFactoryV2.Create(typeof(PositionalBase), new Random(27), 0, false));
        }

        /// <summary>
        ///     A struct is a candidate whatever constructors it declares, because it can always be built through its
        ///     implicit default. A positional record struct has no parameterless constructor for reflection to
        ///     find, and used to be skipped.
        /// </summary>
        [Fact]
        public void An_interface_implemented_only_by_a_struct_is_substituted_with_that_struct()
        {
            Assert.IsType<SizedStruct>(ObjectFactoryV2.Create(typeof(IStructOnly), new Random(28), 0, false));
        }

        /// <summary>
        ///     A class with no public constructor is not a candidate: the factory has no public way to build it, so
        ///     an interface implemented only by such a class still comes back null.
        /// </summary>
        [Fact]
        public void An_implementation_with_no_public_constructor_is_not_a_candidate()
        {
            Assert.Null(ObjectFactoryV2.Create(typeof(IHiddenOnly), new Random(29), 0, false));
        }

        /// <summary>
        ///     The immutable-dictionary branch claims exactly the immutable dictionaries. The interface
        ///     <c>IImmutableDictionary&lt;K,V&gt;</c> and the concrete <c>ImmutableDictionary&lt;K,V&gt;</c> are both
        ///     built as a real immutable dictionary. A two-argument interface that is neither is let through to
        ///     ordinary substitution, which here finds no implementation and yields null.
        /// </summary>
        [Fact]
        public void Only_immutable_dictionaries_take_the_immutable_dictionary_branch()
        {
            var viaInterface = ObjectFactoryV2.Create(
                typeof(System.Collections.Immutable.IImmutableDictionary<string, int>), new Random(23), 0, false);
            Assert.IsAssignableFrom<System.Collections.Immutable.IImmutableDictionary<string, int>>(viaInterface);

            var concrete = ObjectFactoryV2.Create(
                typeof(System.Collections.Immutable.ImmutableDictionary<string, int>), new Random(24), 0, false);
            Assert.IsType<System.Collections.Immutable.ImmutableDictionary<string, int>>(concrete);

            Assert.Null(ObjectFactoryV2.Create(typeof(IPairLookup<string, int>), new Random(25), 0, false));
        }

        [Fact]
        public void Substitution_is_deterministic_for_a_seed()
        {
            // Candidates are ordered by full name before the draw, so the choice must not drift with whatever
            // order the runtime happens to enumerate assemblies in.
            for (var seed = 0; seed < 10; seed++)
            {
                var a = ObjectFactoryV2.Create<HoldsAbstract>(seed);
                var b = ObjectFactoryV2.Create<HoldsAbstract>(seed);

                // the factory can null it; determinism must hold either way
                Assert.Equal(a.Shape?.GetType(), b.Shape?.GetType());
                Assert.Equal(a.Shape?.Sides, b.Shape?.Sides);
                Assert.Equal(a.Titled?.GetType(), b.Titled?.GetType());
            }
        }

        [Fact]
        public void A_plain_graph_is_deterministic_per_seed_and_varies_across_seeds()
        {
            var a = ObjectFactoryV2.Create<Sample>(42);
            var b = ObjectFactoryV2.Create<Sample>(42);

            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.Name, b.Name);
            Assert.Equal(a.Child?.City, b.Child?.City);

            // Across seeds rather than between two of them: the merged factory draws boundary values on
            // purpose, so two particular seeds can legitimately agree on one field — comparing seed 1 against
            // seed 2 on Id alone, as the original test did, would now be flaky by construction.
            var ids = Enumerable.Range(0, Seeds).Select(s => ObjectFactoryV2.Create<Sample>(s).Id).Distinct().Count();

            Assert.True(ids > 1, $"Every one of {Seeds} seeds produced the same Id — the factory is not seeded.");
        }

        [Fact]
        public void Members_are_sometimes_populated_rather_than_uniformly_default()
        {
            // The remnant of Populates_all_members. It cannot assert "every member is non-default" any more,
            // because the merged factory draws zero, empty and null deliberately. What must still hold is that
            // it populates SOMETHING — an all-defaults factory would pass every mapping test while proving
            // nothing, which is the failure this suite exists to prevent.
            var samples = Enumerable.Range(0, Seeds).Select(ObjectFactoryV2.Create<Sample>).ToList();

            Assert.Contains(samples, s => s.Id != 0);
            Assert.Contains(samples, s => !string.IsNullOrEmpty(s.Name));
            Assert.Contains(samples, s => s.Maybe is not null);
            Assert.Contains(samples, s => s.Nums is { Count: > 0 });
            Assert.Contains(samples, s => !string.IsNullOrEmpty(s.Child?.City));
        }
    }
}
