// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime;
using Xunit;
using Xunit.Abstractions;

namespace DwarfMapper.IntegrationTests.Round31
{
    /// <summary>
    ///     Research P4 / round 31 T14: a collection handed to the ambient registry never hits an exact key, and the
    ///     interface lookup used to test EVERY interface-keyed entry in the application — 272 ns with no extra pairs,
    ///     6.3 µs with 1,000 (<c>AmbientScanBenchmarks</c>). The entries are now bucketed by destination, the one type
    ///     the caller always supplies, so only the entries that could answer are tested.
    /// </summary>
    /// <remarks>
    ///     Private marker types per test, for the registry's usual reason: it is static and add-only for the process.
    /// </remarks>
    public sealed class InterfaceBucketTests
    {
        private readonly ITestOutputHelper _output;

        public InterfaceBucketTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>GUARD: bucketing must not change ambiguity, which is always an intra-destination question.</summary>
        [Fact]
        public void Two_interfaces_accepting_one_source_for_one_destination_still_throw_naming_both()
        {
            DwarfMapperRegistry.RegisterMany(new (Type, Type, Func<object, object>)[]
            {
                (typeof(IFirst), typeof(AmbDst), _ => new AmbDst()),
                (typeof(ISecond), typeof(AmbDst), _ => new AmbDst()),
            });

            var e = Assert.Throws<DwarfMapMissingException>(() => DwarfMapperRegistry.Map(new Both(), typeof(AmbDst)));
            Assert.Contains(nameof(IFirst), e.Message, StringComparison.Ordinal);
            Assert.Contains(nameof(ISecond), e.Message, StringComparison.Ordinal);
        }

        /// <summary>GUARD: an entry that accepts the source but maps to ANOTHER destination is not a candidate.</summary>
        [Fact]
        public void An_accepting_entry_under_another_destination_is_not_a_candidate()
        {
            DwarfMapperRegistry.RegisterMany(new (Type, Type, Func<object, object>)[]
            {
                (typeof(IEnumerable<OtherMarker>), typeof(OtherDstA), _ => new OtherDstA()),
                (typeof(IEnumerable<OtherMarker>), typeof(OtherDstB), _ => new OtherDstB()),
            });

            Assert.IsType<OtherDstB>(DwarfMapperRegistry.Map(new List<OtherMarker>(), typeof(OtherDstB)));
            Assert.IsType<OtherDstA>(DwarfMapperRegistry.Map(new List<OtherMarker>(), typeof(OtherDstA)));
        }

        /// <summary>
        ///     The defect itself, counted: a lookup touches no entry of another destination. The flat list compared every
        ///     entry's destination with the wanted one. The unrelated entry accepts the source as well, so a scan that asks
        ///     that first is seen too.
        /// </summary>
        [Fact]
        public void A_lookup_touches_no_entry_of_another_destination()
        {
            var wanted = new CountingType(typeof(TouchDst));
            var otherSource = new CountingType(typeof(IEnumerable<TouchMarker>));
            var otherDestination = new CountingType(typeof(OtherTouchDst));
            DwarfMapperRegistry.RegisterMany(new (Type, Type, Func<object, object>)[]
            {
                (otherSource, otherDestination, _ => new OtherTouchDst()),
                (typeof(IEnumerable<TouchMarker>), wanted, _ => new TouchDst()),
            });
            var registering = (Source: otherSource.Touched, Destination: otherDestination.Touched);

            Assert.IsType<TouchDst>(DwarfMapperRegistry.Map(new List<TouchMarker>(), wanted));

            Assert.Equal(registering, (otherSource.Touched, otherDestination.Touched));
            // What is counted does happen: both were hashed when they were registered.
            Assert.True(registering is { Source: > 0, Destination: > 0 }, $"counted {registering}");
        }

        /// <summary>
        ///     The same, timed, so that anything which makes a dispatch dearer as the registry fills is seen: a scan that
        ///     compares by reference, or a key whose hash no longer spreads. The registry gains 6,000 unrelated
        ///     interface-keyed entries — six per pair for 1,000 pairs, the load 1,000 real mappers put on it — and a dispatch
        ///     still costs no more than a few lookups in a dictionary of one entry.
        /// </summary>
        /// <remarks>
        ///     Until round 37 the dispatch was timed before and after the registrations, and at most 1.5x was allowed. One
        ///     night in 34 measured 1.66x on a shared runner with nothing wrong (2026-11-30), and the flat list, planted
        ///     again, measures 3.5x: the test's own process holds 2,400 entries before the first is added. The two are too
        ///     close for a bound between them. The lookup is timed in the same rounds, so a slow moment of the machine meets
        ///     both. A dispatch costs 3 to 5 of them; with the flat list more than 1,000, with a constant hash more than 2,000.
        /// </remarks>
        [Fact]
        [Trait("Category", "Perf")]
        public void Collection_dispatch_cost_does_not_grow_with_unrelated_registrations()
        {
            const double Bound = 25;
            DwarfMapperRegistry.RegisterMany(new (Type, Type, Func<object, object>)[]
            {
                (typeof(IEnumerable<ScanMarker>), typeof(ScanDst), _ => new ScanDst()),
            });

            var markers = new[]
            {
                typeof(int), typeof(long), typeof(short), typeof(byte), typeof(sbyte), typeof(uint), typeof(ulong),
                typeof(ushort), typeof(float), typeof(double), typeof(decimal), typeof(char), typeof(bool),
                typeof(string), typeof(DateTime),
            };
            var shapes = new[] { typeof(List<>), typeof(HashSet<>), typeof(Queue<>), typeof(Stack<>), typeof(LinkedList<>), typeof(SortedSet<>) };
            Func<object, object> never = _ => throw new InvalidOperationException("an unrelated entry was dispatched");
            DwarfMapperRegistry.RegisterMany((from a in markers from b in markers from c in markers select (a, b, c))
                .Take(1000)
                .SelectMany(t =>
                {
                    var src = typeof(ValueTuple<,,>).MakeGenericType(t.a, t.b, t.c);
                    return shapes.Select(shape => (typeof(IEnumerable<>).MakeGenericType(src), shape.MakeGenericType(src), never));
                })
                .ToArray());

            var source = new List<ScanMarker> { new() };
            var small = new ConcurrentDictionary<(Type, Type), Func<object, object>>();
            small.TryAdd((typeof(List<ScanMarker>), typeof(ScanDst)), _ => new ScanDst());
            WarmUntilTheJitIsQuiet(source, small);

            // The best of several rounds, so a scheduler hiccup in one does not count.
            const int Calls = 20_000;
            var (dispatch, lookup) = (double.MaxValue, double.MaxValue);
            for (var round = 0; round < 7; round++)
            {
                dispatch = Math.Min(dispatch, NanosPerCall(() => Dispatch(source, Calls), Calls));
                lookup = Math.Min(lookup, NanosPerCall(() => LookUp(small, source, Calls), Calls));
            }

            // Written on every run, so a red can be read against the passes before it.
            var measured = string.Create(CultureInfo.InvariantCulture,
                $"collection dispatch beside 6,000 unrelated registrations: {dispatch:F1} ns, {dispatch / lookup:F1} lookups of {lookup:F1} ns (bound {Bound:F0})");
            _output.WriteLine(measured);
            Assert.True(dispatch <= lookup * Bound, measured);
        }

        private static double NanosPerCall(Action calls, int count)
        {
            var sw = Stopwatch.StartNew();
            calls();
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds * 1_000_000 / count;
        }

        private static void Dispatch(object source, int calls)
        {
            for (var i = 0; i < calls; i++) DwarfMapperRegistry.Map(source, typeof(ScanDst));
        }

        /// <summary>One hit in a dictionary keyed as the registry's exact table is, and the call of what it holds.</summary>
        private static void LookUp(ConcurrentDictionary<(Type, Type), Func<object, object>> small, object source, int calls)
        {
            for (var i = 0; i < calls; i++)
                if (small.TryGetValue((source.GetType(), typeof(ScanDst)), out var map))
                {
                    map(source);
                }
        }

        /// <summary>
        ///     Calls both paths until the JIT has compiled nothing for half a second, five times the runtime's
        ///     call-counting delay, so the rounds time the code tiering settles on. Until round 34 they started after
        ///     2,000 calls, on whatever tier the path had reached by then: a dispatch costs ~200 ns unoptimised and ~40 ns
        ///     optimised.
        /// </summary>
        private static void WarmUntilTheJitIsQuiet(object source, ConcurrentDictionary<(Type, Type), Func<object, object>> small)
        {
            var sinceLastCompile = Stopwatch.StartNew();
            var waited = Stopwatch.StartNew();
            var compiled = JitInfo.GetCompiledMethodCount();
            while (sinceLastCompile.ElapsedMilliseconds < 500)
            {
                Dispatch(source, 2_000);
                LookUp(small, source, 2_000);
                var now = JitInfo.GetCompiledMethodCount();
                if (now != compiled)
                {
                    compiled = now;
                    sinceLastCompile.Restart();
                }

                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30),
                    "the JIT was still compiling after 30 s of calls, so no settled version of the dispatch path could be timed");
            }
        }

        /// <summary>
        ///     A type that counts how often it is hashed, compared or asked whether it accepts an object: for a type that is
        ///     not the runtime's own, each of the three goes through <see cref="UnderlyingSystemType" />.
        /// </summary>
        private sealed class CountingType(Type type) : TypeDelegator(type)
        {
            public int Touched { get; private set; }

            public override Type UnderlyingSystemType
            {
                get
                {
                    Touched++;
                    return base.UnderlyingSystemType;
                }
            }
        }

        private interface IFirst;

        private interface ISecond;

        private sealed class Both : IFirst, ISecond;

        private sealed class AmbDst;

        private sealed class OtherMarker;

        private sealed class OtherDstA;

        private sealed class OtherDstB;

        private sealed class TouchMarker;

        private sealed class TouchDst;

        private sealed class OtherTouchDst;

        private sealed class ScanMarker;

        private sealed class ScanDst;
    }
}
