// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using JetBrains.Annotations;

namespace DwarfMapper.Benchmarks
{
    public sealed class P37Person
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public long Score { get; set; }

        public P37Team? Team { get; set; }

        public P37Person? Manager { get; set; }
    }

    public sealed class P37Team
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public List<P37Person> Members { get; set; } = [];
    }

    public sealed class P37PersonDto
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public long Score { get; set; }

        public P37TeamDto? Team { get; set; }

        public P37PersonDto? Manager { get; set; }
    }

    public sealed class P37TeamDto
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public List<P37PersonDto> Members { get; set; } = [];
    }

    [DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]
    public partial class Round37PreserveM
    {
        public partial P37TeamDto Map(P37Team s);
    }

    [Riok.Mapperly.Abstractions.Mapper(UseReferenceHandling = true)]
    public partial class Round37PreserveMapperly
    {
        public partial P37TeamDto Map(P37Team s);
    }

    /// <summary>
    ///     <b>Round 37: what it costs that a source keeps one target of each type under <c>Preserve</c>.</b>
    ///     <para>
    ///         1.1.0-rc.1 kept one target per source, so an object mapped to two types threw <c>InvalidCastException</c>. The
    ///         target is now registered under the object AND the type its map declares, which makes the key two references
    ///         instead of one. Every object of a graph pays for that, whether it is mapped to one type or to several, and no
    ///         earlier measurement covers it: round 31's <c>PreserveMap</c> category times a model of the dictionary, not a map.
    ///     </para>
    ///     <para>
    ///         One graph in one process (the LegacyAmbientFacade convention): a team of N people, each of whom refers back to
    ///         the team and to a manager who comes before them. The Published and TwoMaps arms are the mapper as emitted by
    ///         1.1.0-rc.1 and by round 36, verbatim, each with the bookkeeping of its context; Now calls the generated mapper;
    ///         Mapperly with reference handling is the bar.
    ///     </para>
    /// </summary>
    [MemoryDiagnoser]
    public class Round37PreserveBenchmarks
    {
        private readonly Round37PreserveM _mapper = new();
        private readonly Round37PreserveMapperly _mapperly = new();
        private P37Team _team = null!;

        [Params(16, 1024)]
        [UsedImplicitly] // set by BenchmarkDotNet's [Params] through reflection
        public int N { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            var people = RealisticPayloads.Elements<FlatSrc>(N).Select(f => new P37Person { Id = f.Id, Name = f.Name, Score = f.Score }).ToList();
            _team = new P37Team { Id = N, Name = "Team", Members = people };
            for (var i = 0; i < N; i++)
            {
                people[i].Team = _team;
                people[i].Manager = i == 0 ? null : people[(i - 1) / 8];
            }

            // Checked once, outside the measured methods: each arm gives the graph the shape it is timed giving it.
            foreach (var team in new[] { Published(), TwoMaps(), Now(), Mapperly() })
                if (team.Members.Count != N || team.Members.Exists(p => !ReferenceEquals(p.Team, team)) || !ReferenceEquals(team.Members[^1].Manager, team.Members[(N - 2) / 8]))
                {
                    throw new InvalidOperationException("Round37Preserve: an arm does not keep the shape of the graph.");
                }
        }

        [Benchmark(Baseline = true)]
        [BenchmarkCategory("PreserveGraph")]
        public P37TeamDto Published()
        {
            return PublishedMap(_team);
        }

        [Benchmark]
        [BenchmarkCategory("PreserveGraph")]
        public P37TeamDto TwoMaps()
        {
            return TwoMapsMap(_team);
        }

        [Benchmark]
        [BenchmarkCategory("PreserveGraph")]
        public P37TeamDto Now()
        {
            return _mapper.Map(_team);
        }

        [Benchmark]
        [BenchmarkCategory("PreserveGraph")]
        public P37TeamDto Mapperly()
        {
            return _mapperly.Map(_team);
        }

        // ── Published: the mapper as emitted by 1.1.0-rc.1, verbatim ────────────────────────────────────────────
        private static P37TeamDto PublishedMap(P37Team s)
        {
            ArgumentNullException.ThrowIfNull(s);
            var ctx = new PublishedContext(64);
            if (ctx.TryGetReference(s, out var cached)) return (P37TeamDto)cached;
            var t = new P37TeamDto();
            ctx.SetReference(s, t);
            t.Id = s.Id;
            t.Members = PublishedMembers(s.Members, ctx, 0);
            t.Name = s.Name;
            return t;
        }

        private static P37PersonDto PublishedPerson(P37Person s, PublishedContext ctx, int depth)
        {
            if (s is null) return null!;
            if (ctx.TryGetReference(s, out var cached)) return (P37PersonDto)cached;
            if (depth >= ctx.MaxDepth)
                throw new DwarfMappingDepthException(ctx.MaxDepth, depth);
            var t = new P37PersonDto();
            ctx.SetReference(s, t);
            t.Id = s.Id;
            t.Manager = PublishedPerson(s.Manager!, ctx, depth + 1);
            t.Name = s.Name;
            t.Score = s.Score;
            t.Team = PublishedTeam(s.Team!, ctx, depth + 1);
            return t;
        }

        private static P37TeamDto PublishedTeam(P37Team s, PublishedContext ctx, int depth)
        {
            if (s is null) return null!;
            if (ctx.TryGetReference(s, out var cached)) return (P37TeamDto)cached;
            if (depth >= ctx.MaxDepth)
                throw new DwarfMappingDepthException(ctx.MaxDepth, depth);
            var t = new P37TeamDto();
            ctx.SetReference(s, t);
            t.Id = s.Id;
            t.Members = PublishedMembers(s.Members, ctx, depth + 1);
            t.Name = s.Name;
            return t;
        }

        private static List<P37PersonDto> PublishedMembers(List<P37Person>? src, PublishedContext ctx, int depth)
        {
            if (src is null) return new List<P37PersonDto>();
            if (ctx.TryGetReference(src, out var cached)) return (List<P37PersonDto>)cached;
            var r = new List<P37PersonDto>(src.Count);
            ctx.SetReference(src, r);
            foreach (var item in src) { r.Add(PublishedPerson(item, ctx, depth + 1)); }
            return r;
        }

        // ── TwoMaps: the mapper as emitted by round 36, verbatim. It never shipped ──────────────────────────────
        private static P37TeamDto TwoMapsMap(P37Team s)
        {
            ArgumentNullException.ThrowIfNull(s);
            var ctx = new TwoMapsContext(64);
            if (ctx.TryGetReference<P37TeamDto>(s, out var cached)) return cached;
            var t = new P37TeamDto();
            ctx.SetReference(s, t);
            t.Id = s.Id;
            t.Members = TwoMapsMembers(s.Members, ctx, 0);
            t.Name = s.Name;
            return t;
        }

        private static P37PersonDto TwoMapsPerson(P37Person s, TwoMapsContext ctx, int depth)
        {
            if (s is null) return null!;
            if (ctx.TryGetReference<P37PersonDto>(s, out var cached)) return cached;
            if (depth >= ctx.MaxDepth)
                throw new DwarfMappingDepthException(ctx.MaxDepth, depth);
            var t = new P37PersonDto();
            ctx.SetReference(s, t);
            t.Id = s.Id;
            t.Manager = TwoMapsPerson(s.Manager!, ctx, depth + 1);
            t.Name = s.Name;
            t.Score = s.Score;
            t.Team = TwoMapsTeam(s.Team!, ctx, depth + 1);
            return t;
        }

        private static P37TeamDto TwoMapsTeam(P37Team s, TwoMapsContext ctx, int depth)
        {
            if (s is null) return null!;
            if (ctx.TryGetReference<P37TeamDto>(s, out var cached)) return cached;
            if (depth >= ctx.MaxDepth)
                throw new DwarfMappingDepthException(ctx.MaxDepth, depth);
            var t = new P37TeamDto();
            ctx.SetReference(s, t);
            t.Id = s.Id;
            t.Members = TwoMapsMembers(s.Members, ctx, depth + 1);
            t.Name = s.Name;
            return t;
        }

        private static List<P37PersonDto> TwoMapsMembers(List<P37Person>? src, TwoMapsContext ctx, int depth)
        {
            if (src is null) return new List<P37PersonDto>();
            if (ctx.TryGetReference<List<P37PersonDto>>(src, out var cached)) return cached;
            var r = new List<P37PersonDto>(src.Count);
            ctx.SetReference(src, r);
            foreach (var item in src) { r.Add(TwoMapsPerson(item, ctx, depth + 1)); }
            return r;
        }

        /// <summary>What 1.1.0-rc.1's <c>DwarfRefContext</c> keeps: one target per source, whatever its type.</summary>
        private sealed class PublishedContext(int maxDepth)
        {
            private readonly Dictionary<object, object>? _identity = new(ReferenceEqualityComparer.Instance);

            public int MaxDepth { get; } = maxDepth;

            public bool TryGetReference(object src, [NotNullWhen(true)] out object? existing)
            {
                if (_identity is null)
                {
                    existing = null;
                    return false;
                }

                return _identity.TryGetValue(src, out existing);
            }

            public void SetReference(object src, object tgt)
            {
                if (_identity is null || src is null)
                {
                    return;
                }

                _identity[src] = tgt;
            }
        }

        /// <summary>What round 36's kept: the latest target per source, and the earlier ones of another type beside it.</summary>
        private sealed class TwoMapsContext(int maxDepth)
        {
            private readonly Dictionary<object, object>? _identity = new(ReferenceEqualityComparer.Instance);
            private Dictionary<object, List<object>>? _earlier;

            public int MaxDepth { get; } = maxDepth;

            public bool TryGetReference<TTarget>(object src, [MaybeNullWhen(false)] out TTarget existing)
            {
                if (_identity is not null && _identity.TryGetValue(src, out var latest))
                {
                    if (latest is TTarget target)
                    {
                        existing = target;
                        return true;
                    }

                    if (_earlier is not null && _earlier.TryGetValue(src, out var earlier))
                    {
                        for (var i = earlier.Count - 1; i >= 0; i--)
                        {
                            if (earlier[i] is TTarget found)
                            {
                                existing = found;
                                return true;
                            }
                        }
                    }
                }

                existing = default;
                return false;
            }

            public void SetReference(object src, object tgt)
            {
                if (_identity is null || src is null || tgt is null)
                {
                    return;
                }

                ref var latest = ref CollectionsMarshal.GetValueRefOrAddDefault(_identity, src, out _);
                if (latest is not null && !ReferenceEquals(latest, tgt))
                {
                    _earlier ??= new Dictionary<object, List<object>>(ReferenceEqualityComparer.Instance);
                    ref var earlier = ref CollectionsMarshal.GetValueRefOrAddDefault(_earlier, src, out _);
                    (earlier ??= new List<object>(1)).Add(latest);
                }

                latest = tgt;
            }
        }
    }
}
