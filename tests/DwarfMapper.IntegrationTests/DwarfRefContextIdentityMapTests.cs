// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Xunit;

namespace DwarfMapper.IntegrationTests
{
    /// <summary>
    ///     The table behind the identity map of <see cref="DwarfRefContext" />, as a table: it answers as the plainest map from
    ///     a source instance and a target type does, however far it has grown, and it takes no more memory for knowing the
    ///     type. What the map promises to generated code is in <see cref="DwarfRefContextTargetPerTypeTests" />.
    /// </summary>
    public sealed class DwarfRefContextIdentityMapTests
    {
        // Holds what a measured operation made, so that no part of it can be left off the heap.
        private object? _kept;

        /// <summary>
        ///     1.1.0-rc.1 kept a dictionary from the source alone, 24 bytes an entry, and threw for a source that became two
        ///     types. The one that took its place had the type in its key: 32 bytes an entry, and a map under Preserve
        ///     allocated a sixth more than the published one. The types are known when the mapper is compiled, so telling them
        ///     apart need not cost a byte.
        /// </summary>
        [Fact]
        public void An_entry_that_knows_its_target_type_takes_no_more_memory_than_one_that_does_not()
        {
            var sources = Enumerable.Range(0, 128).Select(_ => new object()).ToArray();
            var target = new Dto();
            var context = BytesOf(() => new DwarfRefContext(10));
            long known = 0;
            long unknown = 0;
            var tooLarge = new List<string>();
            for (var count = 1; count <= sources.Length; count++)
            {
                var registered = sources.AsMemory(0, count);
                var map = BytesOf(() =>
                {
                    var ctx = new DwarfRefContext(10, preserve: true);
                    foreach (var source in registered.Span)
                        ctx.SetReferenceAs(source, target);

                    return ctx;
                }) - context;
                var bySource = BytesOf(() =>
                {
                    var dictionary = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
                    foreach (var source in registered.Span)
                        dictionary[source] = target;

                    return dictionary;
                });

                known += map;
                unknown += bySource;

                // The two do not grow at the same sizes: 17 objects are one more than fill the map's third block, and exactly
                // fill the dictionary. It is 1.38 there, 1.2 at 33 to 37, 1.01 at 65 to 89, and less everywhere else.
                if (map > bySource * 1.4)
                    tooLarge.Add($"{count} objects: {map} bytes, and {bySource} without the type");
            }

            Assert.True(tooLarge.Count == 0, string.Join("\n", tooLarge));
            Assert.True(known < unknown * 0.7, $"The maps of 1 to {sources.Length} objects take {known} bytes, {(double)known / unknown:F2} of the {unknown} that dictionaries without the type take.");
        }

        [Fact]
        public void A_call_without_Preserve_pays_nothing_for_the_map()
        {
            // The header, the two references of the context and its depth: a map that is not there takes a reference.
            Assert.Equal(40, BytesOf(() => new DwarfRefContext(10)));
        }

        /// <summary>
        ///     Registers and asks at random, over records that are all equal, and compares every answer with a dictionary of
        ///     pairs. The sources come in slowly, so every size is passed with some of them asked, replaced and still missing.
        /// </summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void The_map_answers_as_a_dictionary_of_instance_and_type_does(int seed)
        {
            var random = new Random(seed);
            var kinds = new[]
            {
                Kind(() => new Dto()), Kind(() => new DerivedDto()), Kind(() => new List<int>()), Kind(() => new Size(random.Next())), Untyped()
            };
            var sources = Enumerable.Range(0, 900).Select(_ => new Point(1, 2)).ToArray();
            var model = new Dictionary<(object Source, Type Target), object>(new ByInstance());
            var ctx = new DwarfRefContext(10, preserve: true);

            for (var step = 0; step < 8_000; step++)
            {
                var known = Math.Min(sources.Length, 1 + step / 8);
                var kind = kinds[random.Next(kinds.Length)];
                var source = sources[random.Next(known)];
                if (random.Next(2) == 0)
                {
                    var target = kind.Make();
                    kind.Register(ctx, source, target);
                    model[(source, kind.Type)] = target;
                }

                AssertAnswers(ctx, model, kinds[random.Next(kinds.Length)], sources[random.Next(known)]);
            }

            Assert.True(model.Count > 2_048, $"Only {model.Count} targets were registered, so the map has hardly grown.");
            foreach (var kind in kinds)
            {
                foreach (var source in sources)
                    AssertAnswers(ctx, model, kind, source);
            }
        }

        /// <summary>
        ///     The hash code is what makes the size of a graph not matter, and no answer shows whether it is used. Two hundred
        ///     thousand objects are registered and found in some hundredths of a second. In a single chain each of them walks
        ///     past all the others, which takes minutes: the test gives up after five seconds of it.
        /// </summary>
        [Fact]
        public void An_object_is_found_as_fast_in_a_large_graph_as_in_a_small_one()
        {
            var ctx = new DwarfRefContext(10, preserve: true);
            var target = new Dto();
            var watch = Stopwatch.StartNew();
            for (var round = 1; round <= 200; round++)
            {
                for (var i = 0; i < 1_000; i++)
                {
                    var source = new object();
                    ctx.SetReferenceAs(source, target);
                    if (!ctx.TryGetReference<Dto>(source, out _))
                        Assert.Fail("An object that has just been registered is not found.");
                }

                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{round} thousand objects took {watch.Elapsed}.");
            }
        }

        private static void AssertAnswers(DwarfRefContext ctx, Dictionary<(object Source, Type Target), object> model, TargetKind kind, object source)
        {
            var found = kind.Find(ctx, source);
            var expected = model.GetValueOrDefault((source, kind.Type));
            Assert.True(ReferenceEquals(expected, found) || (expected is Size && expected.Equals(found)),
                $"With {model.Count} targets registered, the map finds {found ?? "nothing"} for a {kind.Type.Name}, and {expected ?? "nothing"} was registered last.");
        }

        private static TargetKind Kind<TTarget>(Func<TTarget> make)
            where TTarget : notnull
        {
            return new TargetKind(typeof(TTarget), () => make(), (ctx, source, target) => ctx.SetReferenceAs(source, (TTarget)target),
                (ctx, source) => ctx.TryGetReference<TTarget>(source, out var found) ? found : null);
        }

        // The pair that code of earlier versions calls.
        private static TargetKind Untyped()
        {
            return new TargetKind(typeof(object), () => new object(), (ctx, source, target) => ctx.SetReference(source, target),
                (ctx, source) => ctx.TryGetReference(source, out var found) ? found : null);
        }

        private long BytesOf(Func<object> operation)
        {
            void Run()
            {
                _kept = operation();
            }

            Run();
            var bytes = CostContract.ExactBytesOnFreshThread(Run, 1);
            Assert.NotNull(_kept);
            return bytes;
        }

        /// <summary>A target type, and what generated code calls for it.</summary>
        private sealed record TargetKind(Type Type, Func<object> Make, Action<DwarfRefContext, object, object> Register, Func<DwarfRefContext, object, object?> Find);

        private sealed class ByInstance : IEqualityComparer<(object Source, Type Target)>
        {
            public bool Equals((object Source, Type Target) x, (object Source, Type Target) y)
            {
                return ReferenceEquals(x.Source, y.Source) && x.Target == y.Target;
            }

            public int GetHashCode((object Source, Type Target) obj)
            {
                return RuntimeHelpers.GetHashCode(obj.Source);
            }
        }

        private class Dto;

        private sealed class DerivedDto : Dto;

        private sealed record Point(int X, int Y);

        private readonly record struct Size(int Width);
    }
}
