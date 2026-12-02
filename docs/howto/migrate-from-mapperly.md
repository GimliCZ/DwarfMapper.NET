<!-- SPDX-License-Identifier: GPL-2.0-only -->
# How-to: migrate from Mapperly to DwarfMapper

A step-by-step walkthrough for moving off **Riok.Mapperly 4.x**. Mapperly is DwarfMapper's closest
analogue — also a Roslyn source generator built around `[Mapper] partial class` with `partial Dst Map(Src)`
methods. As a result this migration is **nearly mechanical**, often *less* ceremony than what you had, and
you gain several features Mapperly doesn't offer.

> Read [common-changes.md](common-changes.md) first. Exhaustive feature table:
> [`../MIGRATION.md` §3](../MIGRATION.md#3-from-riokmapperly-4x).

---

## The one mental-model shift

There barely is one — the shapes are the same. The only philosophical change: **Mapperly's completeness
check is a warning (RMG012, on by default); DwarfMapper's is a non-optional build error.** Where Mapperly warned
about an unmapped member and still built, DwarfMapper stops the build until you map or ignore it. Budget for
clearing those on the first build.

---

## Step 1 — Reference the packages

Follow [common-changes.md §1](common-changes.md#change-1--reference-the-packages-target-net10):
the single `DwarfMapper` package, target `net10.0` or later. Keep `Riok.Mapperly` installed until Step 5.

## Step 2 — Rename the core attributes

The class and method shapes carry straight over:

| Mapperly | DwarfMapper |
|---|---|
| `[Mapper]` | `[DwarfMapper]` |
| `partial Dst Map(Src s);` | keep as-is, **or** collapse to `[GenerateMap<Src, Dst>]` on the class |
| `partial void Map(Src s, Dst d);` (existing target) | `partial void Update(Src s, Dst d);` |
| `[UserMapping]` precedence | automatic — a non-partial `Dst Convert(Src)` method is preferred over synthesis |

```diff
- [Mapper]
- public partial class OrderMapper
- {
-     public partial OrderDto ToDto(Order src);
- }
+ [DwarfMapper]
+ public partial class OrderMapper
+ {
+     public partial OrderDto ToDto(Order src);   // identical shape
+ }
```

Or, if you'd rather drop the method signatures entirely:

```diff
+ [DwarfMapper]
+ [GenerateMap<Order, OrderDto>]
+ public partial class OrderMapper { }
```

## Step 3 — Port member attributes (mostly a rename)

| Mapperly | DwarfMapper |
|---|---|
| `[MapProperty(nameof(S.A), nameof(D.B))]` | identical `[MapProperty]` |
| `[MapProperty("A.B.C", "D")]` (deep path) | identical dotted path (`DWARF043`/`DWARF044` for unknown/nullable-hop) |
| `[MapperIgnoreTarget(nameof(D.X))]` | `[MapIgnore(nameof(D.X))]` |
| `[MapperIgnoreSource(nameof(S.X))]` | `[MapIgnoreSource("X")]` (with `RequiredMapping = Both`) |
| `[MapValue]` (constant/parameterless) | `[MapValue]` (const + parameterless `Use=`, type-checked `DWARF040–042`) |
| `[MapPropertyFromSource(t, Use=m)]` (m reads the **source**) | `[MapProperty(srcMember, t, Use=nameof(M))]` (M takes one source member), or `[AfterMap]` when computed from the whole source — **not** `[MapValue]` (its `Use=` must be parameterless → `DWARF041`) |
| referenced-method converter | `[MapProperty(src, tgt, Use = nameof(M))]` |
| `[MapDerivedType<DS, DD>]` | `[MapDerivedType<DS, DD>]` — **same attribute name** |

## Step 4 — Translate mapper options

`[Mapper(...)]` options become `[DwarfMapper(...)]` options:

| Mapperly | DwarfMapper |
|---|---|
| `PropertyNameMappingStrategy.CaseInsensitive` | `[DwarfMapper(CaseInsensitive = true)]` |
| `RequiredMappingStrategy.Target` / `Both` | `[DwarfMapper(RequiredMapping = RequiredMappingStrategy.Target/Both)]` |
| `EnumMappingStrategy.ByName` / `ByValue` | `[DwarfMapper(EnumStrategy = EnumStrategy.ByName/ByValue)]` — **Mapperly defaults to ByValue, DwarfMapper to ByName**; set it explicitly for parity |
| strict lossy-conversion diagnostics | `[DwarfMapper(ImplicitConversions = false)]` (flips `DWARF038` — a Warning for lossy conversions, Info otherwise — into build errors) |
| `UseReferenceHandling` | `[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]` — reconstructs the **full** topology (shared references, diamonds, cycles) |
| `[UseMapper]` / `[UseStaticMapper]` (compose mappers) | call another mapper from a `Use=` method, or nest types — no first-class mapper-injection attribute |

One default differs: **enum strategy** (Mapperly maps enums *by value* by default, DwarfMapper *by name*) — set `EnumStrategy` explicitly to match. Case-sensitivity defaults otherwise line up.

## Step 5 — Build, clear DWARF001, verify, remove Mapperly

1. Build. The likely new failures are `DWARF001` for members Mapperly only **warned** about (RMG012), or whose
   warning you had turned off. Map / `[MapValue]` / `[MapIgnore]` each.
2. Verify with `[RoundTrip]` — a capability Mapperly doesn't have, so this is net-new safety. It needs the
   `DwarfMapper.Testing` package, which is not on nuget.org yet
   ([common-changes.md §5](common-changes.md#change-5--prove-the-swap-was-lossless)).
3. Remove the `Riok.Mapperly` `PackageReference`.

---

## What you gain by switching

These have no Mapperly equivalent (see [`../COMPARISON.md`](../COMPARISON.md#capability-matrix)):

- **`[RoundTrip]` verification** — fuzz-driven `Back(Forward(x)) ≡ x` with structural member-path failure dumps
  (with `DwarfMapper.Testing`, which is not on nuget.org yet).
- **A non-optional completeness build-error gate** — not a warning you can forget to escalate.
- **Blittable/SIMD bulk-copy** (`MemoryMarshal.Cast`) and **SIMD widening** (`Vector.Widen`) fast-paths —
  against Mapperly 4.3.1, 2.1–2.3× faster on 1,000 blittable structs and 1.2–1.3× on an `int[]` → `long[]` widen,
  on Windows and Linux ([measurements](../COMPARISON.md#performance--memory)); Mapperly copies element by element.
- **Zero-alloc `Span<T>` mapping** and **`IAsyncEnumerable` streaming**.
- **`[FlattenGraph]`** graph degradation (homogeneous + heterogeneous).
- **`OnCycle = SetNull`** (System.Text.Json-style cycle breaking) and **full-topology `Preserve`** — uniform
  across direct, `List<T>`, and `Dictionary<K,V>` edges, with a "never a silent StackOverflow" guarantee.

---

## Known divergences & non-goals (Mapperly-specific)

- **`[MapEnum]` / `[MapEnumValue]` per-value remap** — differing enum member sets are a build error to
  resolve explicitly rather than a per-value remap attribute.
- **`[UseMapper]` / `[UseStaticMapper]` mapper injection** — no first-class attribute; compose by calling
  another mapper from a `Use=` method or by nesting types.
- **`[MapperIgnoreObsoleteMembers]`** — not a non-goal: the equivalent is
  `[DwarfMapper(IgnoreObsoleteMembers = true)]` (off by default; an explicit `[MapProperty]`/`[MapValue]` opts
  one member back in). Obsolete constructors are excluded automatically either way.

Full divergence notes: [`../MIGRATION.md` §3](../MIGRATION.md#3-from-riokmapperly-4x).
