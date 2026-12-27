<!-- SPDX-License-Identifier: GPL-2.0-only -->

# What mutation testing does NOT cover, and whether widening it would pay

Three legs report 84 %, 95 % and 97 %. Those are honest numbers about the files they name. This is what
they do not name, measured rather than estimated, and a judgement on each.

## The headline

**11.8 % of `src/` is inside any leg's `mutate` globs** — 5,738 of 48,817 lines (the table's `all` row, re-measured
2026-11-14).

> **Corrected 2026-09-07.** This line said 12.0 % while the table below said 11.5 %, and the two are
> the same measurement — the headline simply stopped being updated when the table was re-measured
> under it. It is the table's `all` row now, and it stays so: `MutationScopeScanTests` re-derives that
> row from the configs on every build, so the headline can no longer drift away from it alone.

> **Corrected 2026-08-27.** This file previously said 15.3 %, on a table crediting the generator with 10
> files and 3,849 mutated lines. **No revision of `stryker-config.json` has ever listed more than the four
> globs it carries today** (`git log -p` on that file: `EquatableArray`, `BlittableProof`,
> `ConstructorSelector`, `LocationInfo` — unchanged since the file was created). The generator's real share
> is **3.6 %**, not 13.6 %, and the headline was inflated with it. The document written to stop anyone
> overstating mutation coverage was itself overstating it by a third.

The scores are therefore not statements about the product. They are statements about a seventh of it, and
the seventh was chosen well: `EquatableArray`, `ConstructorSelector`, the registry, the exception types,
the doc pipeline — the places where a silent wrong answer is worst. But "DwarfMapper is mutation-tested at
95 %" is not a sentence the evidence supports, and this file exists so nobody writes it.

| project | files | in a leg | lines | mutated lines | share | line coverage |
|---|---:|---:|---:|---:|---:|---:|
| `DwarfMapper.Generator` | 95 | 7 | 41,578 | 2,691 | **6.5 %** | 95.7 % |
| `DwarfMapper.Generator.Roslyn512` | 2 | **0** | 591 | 0 | **0 %** | — |
| `DwarfMapper` (runtime) | 47 | 8 | 4,363 | 1,535 | **35.2 %** | 73.9 %† |
| `DwarfMapper.DocTooling` | 11 | 5 | 1,301 | 701 | **53.9 %** | 97.4 % |
| `DwarfMapper.CodeFixes` | 6 | 5 | 1,341 | 693 | **51.7 %** | 96.8 % |
| `DwarfMapper.Testing` | 9 | 5 | 2,298 | 397 | **17.3 %** | 96.4 % |
| `Shared` | 1 | **0** | 51 | 0 | **0 %** | — |
| **all** | **171** | **30** | **51,523** | **6,017** | **11.7 %** | |

Re-measured 2026-12-27 (files only, round 37 M-71 and M-93): the generator gains `FileNames.cs`, what the generated files are
called, `Pipeline/AttributeApplications.cs`, the parts of a type that has its attribute on several, and `Pipeline/HostedMapper.cs`,
the mapper of a type that hosts its maps and the name it takes (files 92 -> 95), all three outside every `mutate` glob. The other
columns stand as below.

Re-measured 2026-12-26 again (round 37 S-01): the code fixes gain `AdvisedDirective.cs` (files 5 -> 6, in a leg 4 -> 5), which writes
the directive that `DWARF001` and `DWARF072` carry. The two providers that held that code twice shrank to what is left of them, so
the project has 30 lines less and the leg as many. The other rows stand as below.

Re-measured 2026-12-26 once more (files only, round 37 P-17): the generator gains `Pipeline/MapperExtractor.CodeInQueries.cs`
(files 91 -> 92), what a map runs of the user's own code and a query cannot, outside every `mutate` glob like the extractor
partials beside it. The other columns stand as below.

Re-measured 2026-12-26 (files only, round 37 M-34): the generator gains `Pipeline/MapperExtractor.DirectiveReach.cs`
(files 90 -> 91), what is said of a directive that does not reach every map one would expect it to, outside every `mutate`
glob like the extractor partials beside it. The other columns stand as below.

Re-measured 2026-12-25 (files only, round 37 V-05): the generator gains `Pipeline/CodePlace.cs` (files 89 -> 90), where
generated code will stand and what C# finds for a call in it. It is outside every `mutate` glob, like `TypeInterfaces.cs`
where the question stood before. The other columns stand as below.

Re-measured 2026-12-24 (round 37, the table of `Preserve`): the runtime's `DwarfRefContext.cs`, inside the runtime leg's
`mutate` globs, holds the identity map itself where it held a `Dictionary`, so the runtime's share rose 33.4 % -> 35.2 % and
past the scan's one-point tolerance. Every other row moved by line growth since 2026-12-14 and was re-measured with it. The
line-coverage column is not re-measured here.

Re-measured 2026-12-23 (files only, round 37 C-29): the generator gains `Model/ConverterCall.cs` and
`Model/ConverterParameter.cs` (files 87 -> 89), how the call of a converter is written and which overload it means, outside
every `mutate` glob like the model types beside them. The other columns stand as below.

Re-measured 2026-12-22 again (files only, round 37 H-02): the generator gains `Pipeline/MapperExtractor.Hooks.cs` (files
86 -> 87), which hooks a mapper has and which run for a pair, outside every `mutate` glob like the extractor partials
it was moved from. The other columns stand as below.

Re-measured 2026-12-22 (files only, round 37): the generator gains `Core/TypeNames.cs` (files 85 -> 86), how a type is
spelled in generated code, outside every `mutate` glob; `Core/TypeNamesTests.cs` pins each spelling. The other columns
stand as below.

Re-measured 2026-12-21 (files only, round 37 P-01): the generator gains `Pipeline/MapperExtractor.BlockCopy.cs` (files
84 -> 85), the block-copy gate's agreement question, outside every `mutate` glob like the extractor partials beside it.
The leg columns do not move, and the line columns stand at the 2026-11-15 measurement: the file's ~270 lines keep every
share within the check's tolerance.

Re-measured 2026-11-16 (files only): `Model/FlattenGraphDirective.cs` leaves the generator with the dead model data
(files 85 -> 84). It sat in no `mutate` glob, so the leg columns do not move; the line columns stand at the 2026-11-15
measurement below, and every share stays within the check's tolerance.

Re-measured 2026-11-15 again (inspection round, nullable polyfills): the generator gains
`Compatibility/NullableAttributes.cs` and `Compatibility/RequiredMemberAttributes.cs` (files 83 -> 85) - netstandard2.0
polyfills of compile-time-only attributes the compiler reads, outside every `mutate` glob like `IsExternalInit.cs` beside
them. Every line column was re-measured with them; the inspection edits moved the rest (the one leg file touched,
`MapperExtractor.Members.Phases.cs`, is a refactor with no behaviour change).

Re-measured 2026-11-15 (round 35 T31/T32): `DwarfMapper.DocTooling` 1,219 -> 1,269 lines, share 56.2 % -> 54.0 %. The
growth is `GalleryIndexRenderer.RenderSectionHeads` (the Gallery README's section heads checked against the catalogue)
and `ApiReferenceRenderer`'s reference-tag, arity, code-block and inherited-member fixes; neither file is in the
doctooling leg's `mutate` list, as before. Their tests are `DocsAreSnippetCurrentTests` and `ApiReferenceRendererTests`.

Re-measured 2026-11-14 (round 35 T23, the multi-version generator): the generator gains `Pipeline/UnionSupport.cs`,
`Pipeline/UnionSupport.Floor.cs` and `Model/UnionEmptyArm.cs` (files 80 -> 83), outside every `mutate` glob like the
extractor partials and models beside them.
The new row, `DwarfMapper.Generator.Roslyn512`, counts the files only the Roslyn 5.12 build compiles - the union
support - which no leg targets: that project has no Stryker config, and its focused pass and the gap it leaves are
recorded in T23's note in `Issues/round35/ROUND35-TASKS.md`. Every line column was re-measured with the file counts
(the generator's and DocTooling's had not moved with their growth since round 32; the scan checks files and shares,
not lines).

Re-measured 2026-12-14 (round 36, B4): the runtime's `DwarfRefContext.cs` - inside the runtime leg's `mutate`
globs - grew by the typed identity lookup that keeps one target per type for a source mapped to several, so the
runtime's share rose 32.3 % -> 33.4 % and past the scan's one-point tolerance. Every other row moved only by line
growth since round 35, within tolerance, and was re-measured with it. The line-coverage column is not re-measured
here.

Re-measured 2026-10-27 (round 34): `DwarfMapper.Testing` grew by its record-and-report of type-load failures
(`ObjectFactoryV2`, outside every `mutate` glob) and shrank by fourteen null checks that became
`ArgumentNullException.ThrowIfNull` (CA1510 fixed, not suppressed), so its share fell 18.2 % -> 17.0 %; the
generator and runtime rows moved by their own growth since round 32. The line-coverage column is not re-measured
here.

Re-measured 2026-10-11 (round 32, [MapClone]): one more runtime file, `MapCloneAttribute.cs` - a compile-time marker
the generator reads and the runtime never executes - outside every `mutate` glob like the other attributes, so
runtime files 46 -> 47 and the share is unchanged.

Re-measured 2026-10-11 (round 32, DWARFR15): one more generator file, `Registry/NullabilityLanding.cs` - where a direct
assignment's nullable annotations disagree - outside every `mutate` glob like the rest of the registry front door, so
files 79 -> 80 and the share is unchanged at 6.9 %.

Re-measured 2026-09-27 (round-31 T08, ResolutionSettings): one more generator file (`ResolutionSettings.cs`, outside
every glob) and 32 fewer mutated lines - `MapperExtractor.Members.Phases.cs`, in the pipeline leg, passes `req.Settings`
where it passed eight arguments at four call sites. The pipeline leg was re-run for that change (see TASK-LOG).

Re-measured 2026-09-27 (round-31 T17): one more generator file, `EfAotProjectionCheck.cs` (DWARF115), outside every
`mutate` glob - files 76 -> 77, share 7.1 %.

Re-measured 2026-09-27 (round-31 T24 + T25): the generator gains one file, `MapperExtractor.ClosedHierarchy.cs`
(DWARF114), outside every `mutate` glob like the rest of the extractor partials it sits beside - files 75 -> 76, share
unchanged at 7.1 %.

Re-measured 2026-09-27 (round-31 T26): runtime 34.0 % -> 32.8 %, generator 7.0 % -> 6.9 %. `ExactPairSlot.cs` was
DELETED (Dwarf.Map calls whose pair the calling assembly registers are now bound to the generated mapper at compile
time, so the cache had nothing left to do) and `Dwarf.cs`, the statically-bound entry point's run-time fallback, takes
its place in the runtime `mutate` list, so `in a leg` stays 8 and mutated lines fall 1,379 -> 1,301. The generator gains
`Pipeline/DwarfCallSites.cs` (79 files), outside any glob like the rest of the emission code.

Re-measured 2026-09-27 (round-31 T11 + T14): runtime 32.9 % -> 34.0 %, both halves of the ratio inside the ONE
file that moved, `DwarfMapperRegistry.cs` (+70 lines, already in the runtime leg): `RegisterMany` and the per-destination
interface buckets. No file entered or left a leg. The generator's lines grew with T10/T13/T16/T23 emission and
extraction code, none of it in a `mutate` glob, so its share drifted 7.2 % -> 7.1 % the usual way — by denominator.

Re-measured 2026-09-26 (round-31 T12): the runtime assembly moves 25.9 % -> 32.9 %, and this is the one entry in
this file's history that moved because scope was ADDED rather than because the denominator drifted. Round 31
shipped two new runtime files, and neither was inside any `mutate` glob: `ExactPairSlot.cs` (T12 — a version-
stamped cache whose whole correctness argument is an ordering, i.e. precisely the kind of code where a surviving
mutant is the only honest proof a case is untested) and `DwarfCollectionMap.cs` (T09 — the fast paths every
auto-registered collection shape now walks). Both are now named in `stryker-config.runtime.json`, so `in a leg`
goes 6 -> 8 and mutated lines 996 -> 1,309. THE LEG'S FLOOR IS STALE UNTIL IT IS RE-RUN: a bigger denominator of
never-mutated code can only move the score down first, and the answer to that is to kill the survivors, not to
lower `break`.

The other four rows drift for the usual reason — code added outside the globs — all within the gate's 1 pp
tolerance: generator 7.1 % -> 7.2 %, DocTooling 55.6 % -> 56.1 %, CodeFixes 53.2 % -> 52.7 %, Testing
17.9 % -> 18.2 %, overall 12.1 % -> 12.7 %. The line-coverage column is NOT re-measured here; it comes from the
coverage runs, not from this scan, and nothing in this commit moved it.

Re-measured 2026-09-21 (round-30 sweep, continued): `DwarfMapper.DocTooling` moves 57.3 % -> 55.6 % for the same
reason again - 35 more lines outside the leg's globs, this time RepoLayout's root walk split into FindRoot and
ResolveRoot so both its outcomes could be stated. The mutated line count does not move, because the leg's globs
name neither file.

Re-measured 2026-09-20 (round-30 sweep): `DwarfMapper.DocTooling` moves 59.1 % -> 57.3 %, and the total lines
with it, WITHOUT any change to the configs. The assembly gained 36 lines outside the leg's globs - the extracted
`ApiReferenceRenderer.IsRenderableType` predicate and its documentation - so the mutated share of it fell. That is
the number behaving correctly: the share is of the assembly, so code added outside a leg dilutes it, and the audit
exists to keep that visible rather than letting a leg's score stand in for the whole. The line-coverage column moves
96.3 % -> 97.0 % in the same commit, from the DocTooling tests added beside that extraction.

Re-measured 2026-08-27 at `0485ff7` by expanding each config's `mutate` globs against the files actually on
disk. `DwarfMapper.CodeFixes` moved from 0 % to 100 % because the leg this audit recommended was built.
`DwarfMapper.Generator`'s file/line counts were bumped again 2026-09-03 (round 29, T0.2): the span-map blit
added one file, `Pipeline/MapEmitter.SpanMap.cs` (82 lines, outside every `mutate` glob), and a top-level
`Nullable<T>` refusal in `BlittableProof.cs` (39 lines, INSIDE the glob — a CS0453 regression T0.1's Nullable
branch introduced, found and fixed in the same task) — mutated lines move with it, both shares within the
gate's 1 pp tolerance of where they were. Bumped once more the same day (round 29, T0.3): `DWARF101`'s
struct-layout measurement added `Pipeline/LayoutHygiene.cs` (273 lines, outside every `mutate` glob) and 25
lines to `Pipeline/MapperExtractor.Conversions.Arms.cs`, so the denominator grew again and the generator's
share reads 7.0 % where it read 7.1 %. Re-measured in full 2026-09-06 (round 29, T2.1), which added
`Pipeline/TransferModelShape.cs` (757 lines, outside every `mutate` glob) and 59 lines to
`Pipeline/LayoutHygiene.cs`: every column above is the measurement as of that commit rather than an
increment on the last one, because the line columns had drifted further than the file counts â€” the gate
pins files EXACTLY and shares to a percentage point, so 2,250 lines of round-29 work had accumulated in the
generator's denominator (and 253 in `BlittableProof.cs`, inside the glob) without tripping it. The
generator's share reads 7.3 % where it read 7.0 %, and the headline is unchanged at 12.0 %. Re-measured
in full again 2026-09-06 (round 29, T2.3), which added the FIFTH code-fix provider,
`ConvertToRecordStructCodeFixProvider.cs` (559 lines — the `DWARF103` transitive rewrite). The generator grew
1,103 lines across the same task (the classifier's inlined-model collector and the `DWARF103` report site's
diagnostic properties, 28 of them inside `BlittableProof.cs`'s glob); its share reads 7.2 % where it read
7.3 %. **Re-measured in full again 2026-09-07**, after the `[GenerateView]` endpoint was withdrawn
(`Issues/round29/WITHDRAWN-generated-views.md`): the four files that endpoint added —
`Model/ViewModel.cs`, `Pipeline/MapperExtractor.Views.cs`, `Pipeline/ViewEmitter.cs` and the runtime's
`GenerateViewAttribute.cs` — are gone, so the file counts return to 71 and 42 (137 overall). The LINE
columns do not return with them, and that is the point of re-measuring rather than restoring: unrelated
round-29 work landed either side of the endpoint, so the generator reads 32,784 lines against the 31,965
recorded before it, and 2,322 mutated lines against 2,289 — the numerator moved in
`Pipeline/MapperExtractor.Members.Phases.cs`, which the pipeline leg already covers, and not one of the
withdrawn files was ever inside a `mutate` glob. Shares: the generator 7.1 %, the whole of `src/` 11.4 %.

**Re-measured in full again 2026-09-07 (round 29, T3.1)**, which added `[MapShare]`: two generator files —
`Pipeline/ImmutabilityProof.cs` (the deep-immutability proof, 451 lines) and
`Pipeline/MapperExtractor.Share.cs` (the per-member decision, 161 lines), both **outside** every `mutate`
glob — and the runtime's `MapShareAttribute.cs` (86 lines, likewise outside). File counts 71 → 73 and
42 → 43, 137 → 140 overall. The numerator moved by 48 lines in
`Pipeline/MapperExtractor.Members.Phases.cs` and `Pipeline/MemberResolutionContext.cs`, which the pipeline
leg already covers. The generator's share reads 7.0 % where it read 7.1 %, the runtime's 26.8 % where it
read 27.5 %, and the headline 11.2 % where it read 11.4 %. **The measurement is the whole table again, not
an increment**: the line columns had drifted between the last re-measure and this one, which is the drift the
file-count pin cannot see and the reason this document is re-measured rather than adjusted.

**Re-measured in full again 2026-09-07 (round 29, T3.2)**, which added `[MapDenseEnumKeys]`: two generator
files — `Pipeline/DenseEnumProof.cs` (the range proof and the helper it authorises, 418 lines) and
`Pipeline/MapperExtractor.DenseEnum.cs` (the per-member decision and the directive's own validation, 235
lines), both **outside** every `mutate` glob — and the runtime's `MapDenseEnumKeysAttribute.cs` (91 lines,
likewise outside). File counts 73 → 75 and 43 → 44, 140 → 143 overall. The numerator moved by 103 lines,
in `Pipeline/BlittableProof.cs`'s neighbours inside the pipeline leg —
`Pipeline/MapperExtractor.Members.Phases.cs`, `Pipeline/MapperExtractor.Members.cs`,
`Pipeline/MapperExtractor.cs` (the `DWARF092` arm) and `Pipeline/MemberResolutionContext.cs` — all of which
that leg already covers. The generator's share reads 7.1 % where it read 7.0 %, the runtime's 26.1 % where
it read 26.8 %, and the headline 11.1 % where it read 11.2 %. **The measurement is the whole table again,
not an increment**, for the reason the block above gives: the line columns drift between re-measures and the
file-count pin cannot see it.

**Re-measured in full again 2026-09-09 (round 29, Phase 4)**, which added the lens-law oracle: two files in
`DwarfMapper.Testing` — `LensLaws.cs` (the two verifiers, 140 lines) and `LensLawException.cs` (the informed
dump, 49 lines), both **outside** every `mutate` glob, as the whole of that package always has been. File
counts 7 → 9 for `DwarfMapper.Testing` and 143 → 145 overall; its line column 2,054 → 2,243, and the
headline stays at 11.1 % because the denominator moved by 189 lines against 43,165. Its `line coverage`
column is corrected from a stale 87.1 % to the enforced floor of 96.4 % in the same pass — the column had
not been touched since the package was at 87.1 %, and nothing checks it, which is its own small instance of
the disease this document exists to name.

**`DwarfMapper.Testing` is no longer at 0 %, as of 2026-09-09** (round 29, after the maintainer named the
regression below as a release block). `stryker-config.testing.json` covers the five VERIFIER files —
`LensLaws`, `LensLawException`, `RoundTrip`, `RoundTripException`, `StructuralComparer`, 402 lines — and the
package reads **17.9 %**. The whole-repository share moves **11.1 % → 12.0 %**.

**What forced it, stated as the regression it was.** Round 29's Phase 4 added 189 lines to this package, and
because the package sat in no leg, the repository's mutation share fell **11.134 % → 11.085 %**. Line
coverage rose on all five assemblies that day; the number that fell was this one, and it fell precisely
because the new code was consumer-facing verification code in the one package no leg could see. A 0.049 pp
regression is small; being unable to see it at all was the actual problem.

**Scope is the verifiers, not the package**, on the pipeline leg's one-area precedent. `ObjectFactoryV2`
(326 lines) and `GraphOracleComparer` (394 lines) are FIXTURE machinery: a wrong answer there produces a
fixture nobody asked for, which a test notices. A wrong answer from a VERIFIER certifies a broken map, which
nothing notices. They remain the named follow-on.

**`DwarfMapper.Testing` remains at 0 % mutation coverage**, and the new code does not change the argument
for that: the package is test-only, never AOT-published, and its own suite is what verifies it. What DID
change is the consequence of a wrong answer from it. `RoundTrip.Verify` and now `LensLaws` are the
instruments consumers grade THEIR mappers with, so a verifier that silently passes is a verifier that
certifies a broken map. That moves the package up the list in §2 below rather than settling it.

**Neither the range proof nor the decision beside it is in a mutation leg**, which is the same sentence the
block below writes about `ImmutabilityProof` and it is worse here: a wrong `true` from `DenseEnumProof`
authorises an index. What guards it instead is a per-refusal test set (`MapDenseEnumKeysTests`, 32 cases,
most of them refusals), a runtime suite that executes the fill and the guard, a `NegativeCases` row pinning
the out-of-range message, and the `feat:MapDenseEnumKeys` golden case — whose pinned bytes include the
emitted subtraction, so an offset silently dropped on the way through moves a hash. Adding the file to a leg
is a leg-runtime decision outside this task; recorded here so it is a known hole rather than an assumed
covering.

**The proof itself is not in a mutation leg, and that is worth stating rather than leaving to the table.**
`ImmutabilityProof` is the component whose wrong answer is worst in this feature — a false `Proven` shares a
mutable object and nothing afterwards reports it — and it sits in the 93 % of the generator no leg covers.
What guards it instead is a per-verdict test set (`MapShareTests`, `MapShareRuntimeTests`) and the golden
manifest's `feat:MapShare` case, which carries a proven member, an asserted one and a copied one in one
method precisely so that a verdict flipping in either direction moves a pinned byte.

**`DwarfMapper.CodeFixes` drops from 100 % to 53.2 %, and that is the honest number rather than a regression
nobody noticed.** T2.3 did add the new provider to `stryker-config.codefixes.json` and ran the leg
(2026-09-06): **79.24 %** — 449 mutants created, 230 tested, 187 killed, 43 survived, 6 uncovered — which
crashes that config's `break: 87`. Two facts from that run decided it was not a threshold to lower:

- **26 of the 43 survivors are in the new file, and roughly half are provably equivalent** — three
  `ConfigureAwait(false)` flips, the two `converted.Add` lines that add the same symbol for a non-generic
  type, `Short`'s strip-the-`T:` branch which is a no-op for any namespaced id. Even a complete kill program
  over *the mutants that ran* lands near **85 %**, *below* the current break — and that figure is not itself
  a ceiling, because the run's mutant set was truncated by the safe-mode removal in the next bullet. The raw
  ceiling has moved either way, and re-pinning it needs the per-mutant case analysis
  `Issues/ledgers/codefixes-mutation-survivors.md` holds for the existing 23, not a number chosen to fit.
- **Stryker's safe mode removed every mutation in `Convert` and `ObliviousNestedMembers`** — the two methods
  that perform the rewrite — because two mutants there hit CS0165 and CS1503. That run scored the new file
  on its periphery and would have said almost nothing about the code that edits a consumer's source.

The 43 survivors split 3 + 5 + 3 + 12 = 23 across the four existing providers and 26 in the new file; those
23 are exactly the set that ledger already dispositions, so nothing in T2.3 moved them and the four-file
leg's standing 87.01 % continues to describe it unchanged.

So the file stays out of the leg until a task does the kill program properly, and the debt is recorded HERE,
where this scan pins it exactly and it cannot rot. The headline falls to **11.5 %** from 12.0 % — the
denominator grew by 559 lines of the most literally user-facing code in the repository, and the numerator did
not move, which is precisely the shape of gap this audit was written to make visible rather than the kind it
should be allowed to hide.

**Round 27 made the generator's share worse, not better.** The seam stage added 6,659 lines across 13 new
`Pipeline/` files — `MapperExtractor.Phases.cs` (3,398), `.Conversions.Arms.cs` (795),
`.Members.Phases.cs` (775), `.Flatten.Directive.cs` (609) and nine smaller ones — and **not one of them is
inside a `mutate` glob**. The refactor moved the most intricate code in the product into files no mutation
leg names, so the denominator grew while the numerator did not.

This is the gap that matters most here: the round-27 brief asked for the moved functions to be covered
"close to 100 % from mutation and other standpoints". Line coverage and reach were delivered; **mutation
coverage of those functions was 0 %**.

`stryker-config.pipeline.json` closes the first slice of it — the four member-resolution phases and the two
context records that parameterise them, 944 lines — and the sizing of that slice was decided by measurement
rather than taste. A leg scoped at all 13 extracted files generated 13,129 mutants, of which 1,353 needed
testing, and **after 158 minutes on 12 cores it had not finished**, leaking idle vstest hosts as it went (26
of 32 alive with no CPU). It was abandoned deliberately. Two things follow, and both argue the same way:

- **It cannot run nightly.** The CI matrix sizes each leg at roughly ten times its measured wall-clock; ten
  times 158 minutes exceeds the six-hour ceiling GitHub Actions imposes on a job. The four existing legs run
  in 5–20 minutes and fit comfortably.
- **It did not reliably terminate locally either**, which makes it useless as a gate regardless of CI.

So the remaining ten files are not "not worth covering" — they are covered **one area at a time**, each leg
sized to complete, each with its own measured floor, exactly as section 3 below already recommended. The
abandoned run's cost curve is what makes that recommendation concrete: ~0.20 tested mutants per line, so an
area of about a thousand lines is the largest unit that behaves.


**Round 31 T09 (2026-09-26).** `DwarfCollectionMap.cs` was added to the runtime: the element walk the ambient
registry's auto-registered collection shapes use, moved OUT of the emitted registrations and into one generic
helper. It is not in the runtime leg's `mutate` globs, so the runtime row's file count goes 44 → 45 and its
share 27.2 % → 25.9 % without any leg's population changing — the denominator grew and the numerator did not.
Recorded rather than absorbed, per this document's own purpose: a share that drifts silently is how a leg's
score comes to be read as covering the product.
## What is NOT excluded — worth stating, because it is the good news

- **No mutator is disabled anywhere.** No config carries `ignore-mutations` or an excluded-mutator list, and
  none sets `mutation-level` below the default. Every mutation kind Stryker offers is in play on the files
  that are in play.
- **No test is skipped.** Zero `Skip =` on any `[Fact]`/`[Theory]`; every run reports `Přeskočeno: 0`.
- **No test project is excluded from a leg**, and the runtime config records the measurement proving why
  that matters: excluding `DwarfMapper.Generator.Tests` would drop that leg from 97 % to **60.17 %**, because
  three fuzz/oracle classes there contribute 37 kills, 8 of them exclusive. It also records that an earlier
  "costs zero kills" claim was false *and* had been measured on a run where the exclusion never took effect.
- **Exactly one in-source `Stryker disable`**, the H7 progress guard, paired with its restore and pinned at
  exactly 1 by `RatchetInvariantScanTests`.

So the exclusion story is purely FILE SCOPE. Nothing is being hidden by a filter, a skip, or a suppression.

## Would exposing more pay? Ranked, with the reasoning

### 1. `DwarfMapper.CodeFixes` — DONE, and the answer was emphatic

**88.8 % line coverage and 0 % mutation coverage.** That combination is the exact shape mutation testing
exists to interrogate: code that is thoroughly *executed* by tests which may assert nothing about it. 268
coverable lines is a small mutant population, so the leg would be fast.

It is also user-facing in the most literal way — these are the IDE lightbulbs a consumer clicks. A code fix
that produces subtly wrong source is worse than one that fails loudly, and nothing proved the tests would
notice.

**Measured 2026-08-26, first run: 52.54 %** — 93 detected of 177 scoreable, 55 survived, 29 uncovered, in
7 min 04 s. 88.8 % of these lines are executed by tests and barely half the mutants are detected, which is
the gap this leg was predicted to expose and did. Per provider: `AddReverseMapInverse` 40.0 %,
`AddMapIgnore` 50.0 %, `ResolveExplicitOnlyMember` 54.8 %, `RestateBaseConfiguration` 55.7 %.

The survivor profile names the remedy. Sixteen **String** mutations survive, and in a code fix the string
literals ARE the source written into the consumer's file plus the action title in their lightbulb — so the
tests assert very little about what the fix produces. Then 11 Logical, 9 Equality and 8 Boolean survivors:
condition logic nothing checks. The 29 uncovered mutants are a different problem needing a different
remedy — 12 Statement and 11 Block-removal mutants sit in code no test reaches, so tests must be written
before assertions can be strengthened.

The leg is live at `break: 52`, its honest first floor. Both sibling legs started this way — the generator
at 71.64 and doc-tooling at 67.96 — and were raised by killing survivors, never by re-measuring.

### 2. `DwarfMapper.Testing` — yes, but coverage first

**66.3 % line coverage, 0 % mutation.** This ships as its own NuGet package, so its defects land in other
people's test suites. But mutants in the uncovered third would come back `NoCoverage`, which scores as
undetected and would produce a low floor that says "we have not written the tests" rather than "the tests
are weak". Raise line coverage first, then mutate; otherwise the number measures the wrong thing.

### 3. The generator's other 86 % — worth it, but not as one leg

28,181 lines. The CodeFixes leg gives the only honest cost datum this repo has: **177 mutants from 711
lines**, roughly one mutant per four lines. Extrapolated naively the generator is ~7,000 mutants, which is
not a gate anyone runs in one leg. (The "718 mutants from ~2,800 lines" this section used to cite belongs
to no leg that exists; it went with the erroneous table above.)

The tractable form is per-area legs added one at a time, each with its own measured floor, prioritised by
where a wrong answer is worst — `CollectionConverter` and `DictionaryConverter` first, since they synthesize
the code that actually moves consumer data.

### 4. `Shared` — no

52 lines, and it is `DwarfLimits`: constants with no branches. There is nothing for a mutator to say that
the compiler and `ShippedRuntimeSafetyTests` do not already say.

## The recommendation in one line

The CodeFixes leg is done (87.01 %, and it found what it was predicted to find). **Next is a leg over the
round-27 extracted `Pipeline/` files**, because that is where the brief actually pointed and where the share
was 0 %. Record **12.0 %** wherever the leg scores are quoted, so the numbers keep meaning what they say.

That figure is no longer maintained by hand: `MutationScopeScanTests` recomputes it from the configs on
disk and fails when this table drifts from them. The 15.3 % this document used to publish was a one-off
measurement nothing could re-derive, which is exactly how it survived being wrong for so long.

**Re-measured 2026-09-10 (round 30, item F).** The ambient-dispatch allocation fix rewrote
`src/DwarfMapper/DwarfMapperRegistry.cs` — net +52 lines (61 added, 9 removed): the copy-on-write array
replacing the `ConcurrentBag`, the swap under a `Lock`, the lazy key enumerator, and the remarks explaining
why. That file is **inside** the runtime leg's `mutate` glob, so both the numerator and the denominator of
the runtime row moved together: 944 → 996 lines in a leg, 3,614 → 3,666 total, share 26.1 % → 27.2 %. The
headline reads 11.2 % where it read 11.1 %, and the `all` row 12.1 % where it read 12.0 %. File counts are
unchanged — no file was added or removed, which is exactly the drift the file-count pin cannot see and the
share tolerance can.

† **The runtime leg's 73.9 % mutation score is now UNVERIFIED and is not re-stated here as if it were
measured.** 52 new lines entered a mutated file, which creates mutants nothing has yet tried to kill; the
score can only have moved. It is left at its last measured value with this marker rather than adjusted by
guesswork, because a number nobody measured is worse than a number flagged as stale — the failure this
document exists to prevent. Re-run `scripts/housekeeping.ps1 -MutationLeg runtime` before quoting it, and
per R1 that re-measure updates this cell in the same commit.
