// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using JetBrains.Annotations;

namespace DwarfMapper.Benchmarks
{
    [MapTo(typeof(P37PricesDto))]
    public sealed class P37Prices
    {
        public int[] Prices { get; set; } = [];
    }

    public sealed class P37PricesDto
    {
        public decimal[] Prices { get; set; } = [];
    }

    [MapTo(typeof(P37RowsDto))]
    public sealed class P37Rows
    {
        public FlatSrc[] Rows { get; set; } = [];
    }

    public sealed class P37RowsDto
    {
        public FlatDst[] Rows { get; set; } = [];
    }

    [MapTo(typeof(P37ScoresDto))]
    public sealed class P37Scores
    {
        public List<long> Scores { get; set; } = [];
    }

    public sealed class P37ScoresDto
    {
        public List<long> Scores { get; set; } = [];
    }

    [Riok.Mapperly.Abstractions.Mapper(UseDeepCloning = true)]
    public static partial class Round37MapToMapperly
    {
        public static partial P37PricesDto Map(P37Prices s);

        public static partial P37RowsDto Map(P37Rows s);

        public static partial P37ScoresDto Map(P37Scores s);
    }

    /// <summary>
    ///     <b>Round 37: what a collection costs that <c>[MapTo]</c> builds.</b>
    ///     <para>
    ///         No earlier measurement covers <c>[MapTo]</c>. Its collections are written by the converters of the mapper classes
    ///         now, and two things changed that can be counted. An array of converted elements was a list that was copied; it is
    ///         allocated once. And a list of the destination's own type was the source's own list, which cost nothing and left
    ///         one list in two objects; it is copied, and this is the price.
    ///     </para>
    ///     <para>
    ///         Three members of one collection each, on one payload in one process. Published is the extension as emitted by
    ///         1.1.0-rc.1, verbatim; Now calls the generated one; Mapperly, told to copy, is the bar.
    ///     </para>
    /// </summary>
    [MemoryDiagnoser]
    [GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
    [CategoriesColumn]
    public class Round37MapToBenchmarks
    {
        private P37Prices _prices = null!;
        private P37Rows _rows = null!;
        private P37Scores _scores = null!;

        [Params(16, 1024)]
        [UsedImplicitly] // set by BenchmarkDotNet's [Params] through reflection
        public int N { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            var flat = RealisticPayloads.Elements<FlatSrc>(N);
            _prices = new P37Prices { Prices = flat.Select(f => f.Id).ToArray() };
            _rows = new P37Rows { Rows = flat };
            _scores = new P37Scores { Scores = flat.Select(f => f.Score).ToList() };

            // Checked once, outside the measured methods: each arm gives the values it is timed giving. The published list is
            // the source's own, and that is the one arm that may hand it over.
            foreach (var dto in new[] { ConvertedArray_Published(), ConvertedArray_Now(), ConvertedArray_Mapperly() })
                if (!dto.Prices.SequenceEqual(_prices.Prices.Select(p => (decimal)p)))
                    throw new InvalidOperationException("Round37MapTo: an arm does not convert the prices.");

            foreach (var dto in new[] { ObjectArray_Published(), ObjectArray_Now(), ObjectArray_Mapperly() })
                if (dto.Rows.Length != N || dto.Rows.Where((r, i) => r.Id != flat[i].Id || r.Name != flat[i].Name || r.Score != flat[i].Score || r.Active != flat[i].Active).Any())
                    throw new InvalidOperationException("Round37MapTo: an arm does not map the rows.");

            foreach (var dto in new[] { SameList_Now(), SameList_Mapperly() })
                if (ReferenceEquals(dto.Scores, _scores.Scores) || !dto.Scores.SequenceEqual(_scores.Scores))
                    throw new InvalidOperationException("Round37MapTo: an arm does not copy the scores.");
        }

        // ── int[] → decimal[] ───────────────────────────────────────────
        [Benchmark(Baseline = true)]
        [BenchmarkCategory("ConvertedArray")]
        public P37PricesDto ConvertedArray_Published()
        {
            return PublishedPrices(_prices);
        }

        [Benchmark]
        [BenchmarkCategory("ConvertedArray")]
        public P37PricesDto ConvertedArray_Now()
        {
            return _prices.ToP37PricesDto();
        }

        [Benchmark]
        [BenchmarkCategory("ConvertedArray")]
        public P37PricesDto ConvertedArray_Mapperly()
        {
            return Round37MapToMapperly.Map(_prices);
        }

        // ── FlatSrc[] → FlatDst[] ───────────────────────────────────────
        [Benchmark(Baseline = true)]
        [BenchmarkCategory("ObjectArray")]
        public P37RowsDto ObjectArray_Published()
        {
            return PublishedRows(_rows);
        }

        [Benchmark]
        [BenchmarkCategory("ObjectArray")]
        public P37RowsDto ObjectArray_Now()
        {
            return _rows.ToP37RowsDto();
        }

        [Benchmark]
        [BenchmarkCategory("ObjectArray")]
        public P37RowsDto ObjectArray_Mapperly()
        {
            return Round37MapToMapperly.Map(_rows);
        }

        // ── List<long> → List<long> ─────────────────────────────────────
        [Benchmark(Baseline = true)]
        [BenchmarkCategory("SameList")]
        public P37ScoresDto SameList_Published()
        {
            return PublishedScores(_scores);
        }

        [Benchmark]
        [BenchmarkCategory("SameList")]
        public P37ScoresDto SameList_Now()
        {
            return _scores.ToP37ScoresDto();
        }

        [Benchmark]
        [BenchmarkCategory("SameList")]
        public P37ScoresDto SameList_Mapperly()
        {
            return Round37MapToMapperly.Map(_scores);
        }

        // ── The Published arms: the extensions as emitted by 1.1.0-rc.1, verbatim ─────────────────
        private static P37PricesDto PublishedPrices(P37Prices source)
        {
            ArgumentNullException.ThrowIfNull(source);
            return new P37PricesDto
            {
                Prices = PublishedPricesArray(source.Prices),
            };
        }

        private static decimal[] PublishedPricesArray(int[] s)
        {
            if (s is null) return Array.Empty<decimal>();
            var __r = new List<decimal>(s.Length);
            foreach (var x in s) __r.Add(x);
            return __r.ToArray();
        }

        private static P37RowsDto PublishedRows(P37Rows source)
        {
            ArgumentNullException.ThrowIfNull(source);
            return new P37RowsDto
            {
                Rows = PublishedRowsArray(source.Rows),
            };
        }

        private static FlatDst[] PublishedRowsArray(FlatSrc[] s)
        {
            if (s is null) return Array.Empty<FlatDst>();
            var __r = new List<FlatDst>(s.Length);
            foreach (var x in s) __r.Add(PublishedRow(x));
            return __r.ToArray();
        }

        private static FlatDst PublishedRow(FlatSrc s) => s is null ? default! : new FlatDst
        {
            Id = s.Id,
            Name = s.Name,
            Score = s.Score,
            Active = s.Active,
        };

        private static P37ScoresDto PublishedScores(P37Scores source)
        {
            ArgumentNullException.ThrowIfNull(source);
            return new P37ScoresDto
            {
                Scores = source.Scores,
            };
        }
    }
}
