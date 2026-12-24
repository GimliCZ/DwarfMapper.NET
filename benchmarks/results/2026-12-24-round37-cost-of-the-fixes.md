<!-- SPDX-License-Identifier: GPL-2.0-only -->

# Round 37 — what the round's fixes cost

The round fixed wrong results, and nearly every fix makes the generator ask one more question or the generated code do one
more thing. This measures both: what the generator takes now, and what the generated maps take.

Machine: AMD Ryzen 5 5600, 6 cores / 12 threads, Windows 10 22H2, SDK 10.0.405, runtime .NET 10.0.16. Nothing else of ours
ran beside a measurement.

## The generated code: what changed at all

The generators of the published 1.1.0-rc.1, of `master` before the round (05b266d7) and of the round's fixes, each run over
the 1,043 golden cases on Roslyn 5.0, and what they emit compared case by case. Between 1.1.0-rc.1 and the round's fixes 264
cases differ, 234 of them in the names of helpers only. The other 30, read line by line:

- `ReferenceHandling = Preserve` registers a target under the object **and** the type it becomes (measured below).
- A `[MapDerivedType]` arm under `Preserve` hands the context on, where it made a new one for each element of a list. Fewer
  allocations.
- A widened `ImmutableArray<T>` asks once for each collection, not for each element, whether there is one.
- Casts, and shapes that did not compile before.

So one path is worth a measurement of its own. The 63 benchmarks of `MapperBenchmarks` were run as the smoke of
`scripts/housekeeping.ps1 -BenchSmoke` runs them, and both of its gates hold: the 28 pinned scenarios allocate what they did,
to the byte, and the block copies stay 2.5 times as fast as their scalar twins (floor 1.5).

## `Preserve`, with a target for each type an object becomes

`Round37PreserveBenchmarks` (category `PreserveGraph`), BenchmarkDotNet 0.15.8, default job. A team of N people who refer
back to the team and to an earlier manager, with the content of `RealisticPayloads`: every object is met more than once. All
arms map the same graph in one process.

- `Published`: the map and the context of 1.1.0-rc.1, word for word. One target for each object, so an object that became two
  types threw `InvalidCastException`.
- `TwoMaps`: the first repair, a second dictionary for further targets. It was never published.
- `Now`: the generated map.
- `Mapperly`: 4.3.1 with `UseReferenceHandling`.

| N | Arm | Mean | Ratio | Allocated | Ratio |
|---:|---|---:|---:|---:|---:|
| 16 | Published | 672.7 ns | 1.00 | 3.19 KB | 1.00 |
| 16 | TwoMaps | 651.0 ns | 0.97 | 3.20 KB | 1.00 |
| 16 | **Now** | **687.9 ns** | **1.02** | **3.70 KB** | **1.16** |
| 16 | Mapperly | 2,193.7 ns | 3.26 | 2.84 KB | 0.89 |
| 1,024 | Published | 38.26 µs | 1.00 | 163.98 KB | 1.00 |
| 1,024 | TwoMaps | 44.23 µs | 1.16 | 163.98 KB | 1.00 |
| 1,024 | **Now** | **38.84 µs** | **1.02** | **192.35 KB** | **1.17** |
| 1,024 | Mapperly | 136.77 µs | 3.58 | 164.70 KB | 1.00 |

**The time is the published one's within 2 %, and a map allocates a sixth more**: an entry of the dictionary holds two
references as its key and is 32 bytes long, not 24. It keeps the lead over Mapperly's reference handling (3.2 and 3.5 times).
The dictionary beside the first one, which `TwoMaps` has, saves those bytes and costs 16 % of the time on a large graph.

## The generator itself

The generators of the packages side by side in one process, each in a load context of its own, on Roslyn 5.0. Every run has a
new compilation; six rounds of all versions, interleaved, after two to warm up. Ratios are taken within a round, and their
median is given with the smallest and the largest. Bytes are those the calling thread allocates, which is the one a generator
driver runs on.

One compilation with the 1,000 mappers of `GeneratorCompileCostTests`:

| Generator | Median | Time against rc.1 | Allocated | Against rc.1 |
|---|---:|---:|---:|---:|
| 1.1.0-rc.1 | 950 ms | 1 | 297.3 MB | 1 |
| `master` before the round | 947 ms | 0.98 (0.90–1.07) | 299.0 MB | 1.006 |
| the round's fixes | 1,066 ms | **1.12** (1.07–1.14) | 345.0 MB | **1.160** |
| the round's fixes, repaired | 989 ms | **1.02** (0.92–1.16) | 304.0 MB | **1.023** |

The 1,043 golden cases, a compilation each:

| Generator | Median | Time against rc.1 | Allocated | Against rc.1 |
|---|---:|---:|---:|---:|
| 1.1.0-rc.1 | 1,526 ms | 1 | 455.6 MB | 1 |
| `master` before the round | 1,534 ms | 1.00 (1.00–1.01) | 456.0 MB | 1.001 |
| the round's fixes | 1,562 ms | 1.02 (1.02–1.04) | 471.8 MB | 1.036 |
| the round's fixes, repaired | 1,557 ms | 1.02 (1.01–1.03) | 469.8 MB | 1.031 |

**The fixes had cost a large project an eighth more generator time, and every gate stayed green.** An allocation trace named
two walks. Both are older than the round, and its questions made them more frequent:

- To find the types that derive from a source, the generator asked every type of the assembly for all its members, to pick the
  nested types among them.
- To prove that a value may be shared, it asked a constructed `List<T>` for its members, which makes a new symbol of each, and
  the first settable property disproved it.

Both are repaired, with the same output to the byte. `GeneratorCompileCostTests` has a budget now: 355 KB for each mapper of
its corpus, where 340 are allocated and 385 were. It fails with either walk as it was.
