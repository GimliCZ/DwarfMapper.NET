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
- `TypeInKey`: the first repair that was kept, a dictionary with the object and the type as its key. It was never published.
- `Now`: the generated map. The context has a table of its own, where a number stands for the type.
- `Mapperly`: 4.3.1 with `UseReferenceHandling`.

| N | Arm | Mean | Ratio | Allocated | Ratio |
|---:|---|---:|---:|---:|---:|
| 1 | Published | 68.98 ns | 1.00 | 440 B | 1.00 |
| 1 | TypeInKey | 74.31 ns | 1.08 | 464 B | 1.05 |
| 1 | **Now** | **63.62 ns** | **0.92** | **440 B** | **1.00** |
| 1 | Mapperly | 292.82 ns | 4.25 | 1,176 B | 2.67 |
| 16 | Published | 642.7 ns | 1.00 | 3,264 B | 1.00 |
| 16 | TypeInKey | 649.3 ns | 1.01 | 3,776 B | 1.16 |
| 16 | **Now** | **626.2 ns** | **0.97** | **2,560 B** | **0.78** |
| 16 | Mapperly | 2,140.1 ns | 3.33 | 2,912 B | 0.89 |
| 900 | Published | 31.14 µs | 1.00 | 105,856 B | 1.00 |
| 900 | TypeInKey | 34.35 µs | 1.10 | 119,456 B | 1.13 |
| 900 | **Now** | **31.52 µs** | **1.01** | **91,480 B** | **0.86** |
| 900 | Mapperly | 117.69 µs | 3.78 | 106,592 B | 1.01 |
| 1,024 | Published | 37.38 µs | 1.00 | 167,912 B | 1.00 |
| 1,024 | TypeInKey | 40.93 µs | 1.09 | 196,960 B | 1.17 |
| 1,024 | **Now** | **38.36 µs** | **1.03** | **132,328 B** | **0.79** |
| 1,024 | Mapperly | 135.20 µs | 3.62 | 168,648 B | 1.00 |

**A map takes the published one's time, from 8 % less to 3 % more, and allocates as much or less.** The types are known when
the mapper is compiled, so telling them apart need not cost a byte. With the type in its key an entry of the dictionary is 32
bytes long, not 24, and every object of a graph paid for that. The table keeps a number for the type where a dictionary keeps
the hash code, and its entries stand in blocks that are never copied. The lead over Mapperly's reference handling stays, 3.4
to 4.6 times.

The table by itself, without the objects of the map: over 894 sizes from 1 to 131,072 entries it takes 0.61 of the memory of
the published dictionary on average. It takes more right behind a power of two, where it has just grown and the dictionary has
not: 1.38 times as much at 17 entries, 1.20 from 33 to 37, at most 1.16 from 65 on.

A second dictionary for further targets was tried before both and not kept: it allocated what the published map did, and took
16 % more time at N = 1,024.

## `[MapTo]`, with collections of its own in the target

`Round37MapToBenchmarks`, default job, on the content of `RealisticPayloads`; the first measurement of `[MapTo]`. Each source
has one collection. `Published` is the extension method of 1.1.0-rc.1, word for word, `Now` the generated one, and Mapperly
4.3.1 is told to copy (`UseDeepCloning`).

| Member | N | Published | **Now** | Mapperly | Published | **Now** | Mapperly |
|---|---:|---:|---:|---:|---:|---:|---:|
| `int[]` to `decimal[]` | 16 | 42.8 ns | **20.8 ns** (0.49) | 20.3 ns | 616 B | **304 B** (0.49) | 304 B |
| | 1,024 | 1,960 ns | **942 ns** (0.48) | 1,021 ns | 32,872 B | **16,432 B** (0.50) | 16,432 B |
| `FlatSrc[]` to `FlatDst[]` | 16 | 118.7 ns | **90.5 ns** (0.76) | 83.6 ns | 1,000 B | **816 B** (0.82) | 816 B |
| | 1,024 | 5,895 ns | **4,948 ns** (0.84) | 4,939 ns | 57,448 B | **49,200 B** (0.86) | 49,200 B |
| `List<long>` to `List<long>` | 16 | 6.5 ns | **18.2 ns** | 17.8 ns | 56 B | **240 B** | 240 B |
| | 1,024 | 6.7 ns | **272 ns** | 273 ns | 56 B | **8,304 B** | 8,304 B |

**An array of converted elements takes half of the time and of the memory it did**, and one of objects a sixth to a quarter
less time: it is allocated once, where it was a list that was copied. **A list of the destination's own type costs what its
copy costs**, as in Mapperly to the byte. It cost nothing before, because both objects held the one list.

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

**With all that came after the repair** (448eabba) the thousand mappers were measured again: six rounds, then fourteen with the
versions in either order. Against 1.1.0-rc.1 they took 1.09, 1.08 and 1.03 of the time, and 1.02 of the memory. `master` took
1.06, 0.99 and 0.98 of the time in the same runs. The state right after the repair took 1.08 in the first of them, where the
table has 1.02 for it: that much lies between two runs, and what came after the repair added nothing that can be measured. The
golden cases took 1.04 of both.

**So the generator is 3 to 9 % slower than the published one**, 0.03 to 0.09 ms for a mapper, for the questions that the fixes
ask of the compiler. Before the repair it was 12 to 18 %.
