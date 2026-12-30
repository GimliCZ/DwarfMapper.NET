// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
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
    ///         target is now registered under the object AND the type its map declares. The dictionary that did it first had two
    ///         references in its key instead of one, and every object of a graph paid for that, whether it was mapped to one
    ///         type or to several; the table that took its place keeps a number for the type. No earlier measurement covers
    ///         it: round 31's <c>PreserveMap</c> category times a model of the dictionary, not a map.
    ///     </para>
    ///     <para>
    ///         One graph in one process (the LegacyAmbientFacade convention): a team of N people, each of whom refers back to
    ///         the team and to a manager who comes before them. The Published and TypeInKey arms are the mapper as emitted by
    ///         1.1.0-rc.1 and by this round, verbatim, each with the bookkeeping its context had; Now calls the generated
    ///         mapper; Mapperly with reference handling is the bar.
    ///     </para>
    /// </summary>
    [MemoryDiagnoser]
    public class Round37PreserveBenchmarks
    {
        private readonly Round37PreserveM _mapper = new();
        private readonly Round37PreserveMapperly _mapperly = new();
        private P37Team _team = null!;

        [Params(1, 16, 900, 1024)]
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
            foreach (var team in new[] { Published(), TypeInKey(), Now(), Mapperly() })
                if (team.Members.Count != N || team.Members.Exists(p => !ReferenceEquals(p.Team, team)) || (N > 1 && !ReferenceEquals(team.Members[^1].Manager, team.Members[(N - 2) / 8])))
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
        public P37TeamDto TypeInKey()
        {
            return TypeInKeyMap(_team);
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

        // ── TypeInKey: the mapper as emitted now, verbatim, over the dictionary its context had first ────────────
        private static P37TeamDto TypeInKeyMap(P37Team s)
        {
            ArgumentNullException.ThrowIfNull(s);
            var ctx = new TypeInKeyContext(64);
            if (ctx.TryGetReference<P37TeamDto>(s, out var cached)) return cached;
            var t = new P37TeamDto();
            ctx.SetReferenceAs(s, t);
            t.Id = s.Id;
            t.Members = TypeInKeyMembers(s.Members, ctx, 0);
            t.Name = s.Name;
            return t;
        }

        private static P37PersonDto TypeInKeyPerson(P37Person s, TypeInKeyContext ctx, int depth)
        {
            if (s is null) return null!;
            if (ctx.TryGetReference<P37PersonDto>(s, out var cached)) return cached;
            if (depth >= ctx.MaxDepth)
                throw new DwarfMappingDepthException(ctx.MaxDepth, depth);
            var t = new P37PersonDto();
            ctx.SetReferenceAs(s, t);
            t.Id = s.Id;
            t.Manager = TypeInKeyPerson(s.Manager!, ctx, depth + 1);
            t.Name = s.Name;
            t.Score = s.Score;
            t.Team = TypeInKeyTeam(s.Team!, ctx, depth + 1);
            return t;
        }

        private static P37TeamDto TypeInKeyTeam(P37Team s, TypeInKeyContext ctx, int depth)
        {
            if (s is null) return null!;
            if (ctx.TryGetReference<P37TeamDto>(s, out var cached)) return cached;
            if (depth >= ctx.MaxDepth)
                throw new DwarfMappingDepthException(ctx.MaxDepth, depth);
            var t = new P37TeamDto();
            ctx.SetReferenceAs(s, t);
            t.Id = s.Id;
            t.Members = TypeInKeyMembers(s.Members, ctx, depth + 1);
            t.Name = s.Name;
            return t;
        }

        private static List<P37PersonDto> TypeInKeyMembers(List<P37Person>? src, TypeInKeyContext ctx, int depth)
        {
            if (src is null) return new List<P37PersonDto>();
            if (ctx.TryGetReference<List<P37PersonDto>>(src, out var cached)) return cached;
            var r = new List<P37PersonDto>(src.Count);
            ctx.SetReferenceAs(src, r);
            foreach (var item in src) { r.Add(TypeInKeyPerson(item, ctx, depth + 1)); }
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

        /// <summary>What this round's kept first: a target per source and type, with both in the key of a dictionary.</summary>
        private sealed class TypeInKeyContext(int maxDepth)
        {
            private readonly Dictionary<Registration, object>? _identity = new();

            public int MaxDepth { get; } = maxDepth;

            public bool TryGetReference<TTarget>(object src, [MaybeNullWhen(false)] out TTarget existing)
            {
                if (_identity is not null && _identity.TryGetValue(new Registration(src, typeof(TTarget)), out var found))
                {
                    existing = (TTarget)found;
                    return true;
                }

                existing = default;
                return false;
            }

            public void SetReferenceAs<TTarget>(object src, TTarget tgt)
            {
                if (_identity is null || src is null || tgt is null)
                {
                    return;
                }

                _identity[new Registration(src, typeof(TTarget))] = tgt;
            }

            private readonly record struct Registration(object Source, Type Target)
            {
                public bool Equals(Registration other)
                {
                    return ReferenceEquals(Source, other.Source) && Target == other.Target;
                }

                public override int GetHashCode()
                {
                    return RuntimeHelpers.GetHashCode(Source);
                }
            }
        }
    }
}
