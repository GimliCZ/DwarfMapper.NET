<!-- SPDX-License-Identifier: GPL-2.0-only -->
# How-to: migrate from Mapster to DwarfMapper

A step-by-step walkthrough for moving off **Mapster 10.x**. Mapster is convention-first and zero-config at
the call site (`src.Adapt<Dst>()`), with `TypeAdapterConfig` for overrides. Because the happy path has *no
declarations to port*, this migration is mostly **adding explicit declarations** — one attribute line per
pair you actually use.

> Read [common-changes.md](common-changes.md) first. Exhaustive feature table:
> [`../MIGRATION.md` §2](../MIGRATION.md#2-from-mapster-10x).

---

## The one mental-model shift

**Mapster maps by convention on demand; DwarfMapper requires you to declare each pair, once, at compile
time.** Mapster's `src.Adapt<Dst>()` "just works" for any two shapes at runtime. DwarfMapper trades that
implicitness for a compile-time guarantee: you list the pairs you use, and in return every one is
completeness-checked and AOT-safe. (Mapster's runtime mode is **not** AOT-safe — this is the main reason to
switch.)

---

## Step 1 — Reference the packages

Follow [common-changes.md §1](common-changes.md#change-1--reference-the-packages-target-net10):
the single `DwarfMapper` package, target `net10.0`. Keep Mapster installed until Step 6.

## Step 2 — Inventory the pairs you actually `Adapt`

Because Mapster needs no per-pair declaration, the first job is to find every `.Adapt<T>()` /
`.Adapt(dest)` / `.ProjectToType<T>()` call and list the `(Source, Dest)` pairs. That list becomes your
`[GenerateMap]` declarations. A quick grep for `.Adapt<` and `.ProjectToType<` finds them.

## Step 3 — Declare the pairs

One attribute line per pair:

```diff
+ [DwarfMapper]
+ [GenerateMap<Order, OrderDto>]
+ [GenerateMap<Customer, CustomerDto>]
+ public partial class Mappers { }
```

And replace the call sites (drop the generic arg — the overload is resolved by source type):

```diff
- var dto = order.Adapt<OrderDto>();
+ var dto = mappers.Map(order);          // mappers = new Mappers() or injected
```

For update-into-existing:

```diff
- order.Adapt(existingDto);
+ mappers.Update(order, existingDto);    // declare: public partial OrderDto Update(Order s, OrderDto d);
```

## Step 4 — Port your `TypeAdapterConfig` overrides

Anything you configured via `config.NewConfig<S,D>()` / `ForType<S,D>()` becomes attributes on a named
partial method for that pair:

| Mapster | DwarfMapper |
|---|---|
| `.Map(d => d.X, s => s.Y)` | `[MapProperty(nameof(S.Y), nameof(D.X))]` |
| `.Map(d => d.X, s => Expr(s))` | `[MapProperty(nameof(S.Y), nameof(D.X), Use = nameof(Method))]` |
| `.Ignore(d => d.X)` | `[MapIgnore(nameof(D.X))]` — required (completeness gate) |
| `.IgnoreIf((s, d) => cond, d => d.X)` | `[MapProperty(src, tgt, When = nameof(P))]` — **negate the condition**: `IgnoreIf` *skips* when true, `When` *assigns* when true; and `When` sees the **source only** (no dest) |
| `.AfterMapping((s, d) => …)` / `.BeforeMapping(…)` | `[AfterMap]` / `[BeforeMap]` named methods |
| `.MapWith(s => convert(s))` (type pair) | a non-partial `D Convert(S s)` method on the mapper |
| `.ConstructUsing(s => new D(...))` | `[MapConstructor<S, D>(nameof(Factory))]` — names a `D Factory(S)` on the mapper (the direct equivalent); the generator emits the ctor automatically when you don't need a factory |
| `.AddDestinationTransform(...)` | post-process in `[AfterMap]` or a `Use=` method |

The rule (same as every guide): **lambdas become named methods.**

<!-- snippet: composite-mapper -->
```csharp
[DwarfMapper]
public partial class CustomerMapper
{
    [MapProperty(nameof(Customer.FullName), nameof(CustomerDto.Name))] // rename
    [MapProperty(nameof(Customer.Total), nameof(CustomerDto.Total), Use = nameof(FormatMoney))] // conversion
    [Flatten(nameof(Customer.Address))] // Address.City -> City
    public partial CustomerDto ToDto(Customer src);

    private static string FormatMoney(decimal d)
    {
        return d.ToString("C", CultureInfo.GetCultureInfo("en-US"));
    }
}
```
<!-- endsnippet -->

## Step 5 — Match Mapster's global settings

Mapster's global `TypeAdapterConfig.GlobalSettings` knobs map to class-level `[DwarfMapper(...)]` options:

| Mapster | DwarfMapper |
|---|---|
| `NameMatchingStrategy.Flexible` | `[DwarfMapper(NameConvention = NameConvention.Flexible)]` (snake/camel/Pascal/UPPER interchangeable) |
| `NameMatchingStrategy.IgnoreCase` | `[DwarfMapper(CaseInsensitive = true)]` (ambiguity → `DWARF010`) |
| `.MaxDepth(n)` | `[DwarfMapper(MaxDepth = n)]` (catchable depth exception, never silent SO) |
| `.PreserveReference(true)` | `[DwarfMapper(ReferenceHandling = ReferenceHandlingStrategy.Preserve)]` (full topology) |
| enum mapping (by **value** default) | `[DwarfMapper(EnumStrategy = EnumStrategy.ByValue)]` for parity (DwarfMapper defaults to **by name**) |
| `ProjectToType<Dst>()` (EF) | `partial IQueryable<Dst> Project(IQueryable<S> q)` — translatable subset (nested/collection/**enum→int casts**/dotted supported — enum→enum needs `EnumStrategy.ByValue`; non-translatable → `DWARF028`) |
| `Mapster.Tool` codegen step | **not needed** — DwarfMapper is always source-gen, no separate tool/CLI |

> **Watch the enum default.** Mapster maps enums by value; DwarfMapper maps by **name** by default. If you
> relied on by-value, set `EnumStrategy = EnumStrategy.ByValue`, or you'll get `DWARF015` where member names
> differ.

## Step 6 — Build, clear DWARF001, verify, remove Mapster

1. Build. Clear the `DWARF001` completeness errors — these are members Mapster was silently leaving at their
   default. Map / `[MapValue]` / `[MapIgnore]` each.
   ([common-changes.md §4](common-changes.md#change-4--clear-the-build-the-dwarf001-wall).)
2. Verify: assert old≡new over real inputs while Mapster is still installed (no extra package needed), and/or
   use `[RoundTrip]`, which needs `DwarfMapper.Testing`, not on nuget.org yet
   ([common-changes.md §5](common-changes.md#change-5--prove-the-swap-was-lossless)).
3. Remove the Mapster `PackageReference`, any `TypeAdapterConfig` setup, and the `Mapster.Tool` build step
   if you used one.

---

## Known divergences & non-goals (Mapster-specific)

- **`.IgnoreNullValues(true)`** → **`[DwarfMapper(SkipNullSourceMembers = true)]`** — a null source member never overwrites the destination (emits `if (src.X is not null) dest.X = …`). Not `[MapIgnore]`, which would drop the member *unconditionally*. (Non-nullable value-type sources, except an `ImmutableArray<T>` nobody has set, and `required`/`init` members are always assigned.)
- **`.ConstructUsing`** → **`[MapConstructor<S, D>(nameof(Factory))]`** (a `D Factory(S)` on the mapper — the compile-time equivalent); the generator otherwise selects/emits the constructor itself.
- **Runtime polymorphism** — Mapster maps each element by its *actual runtime subtype* (`Dog` → `DogDto`'s extra members). DwarfMapper maps the *statically-declared* type unless you declare each arm with `[MapDerivedType<Derived, DerivedDto>]` on the base-type method; **without it, only base-type members are mapped and derived-only data is dropped**. DwarfMapper reports it:
`DWARF071` (Info, in the IDE) for a source member declared as a class that something in your compilation derives
from, `DWARF033` (Error) when an auto-nested source is abstract or an interface.
- **Zero-config "map anything at runtime"** — by design you declare each pair. The payoff is the completeness
  gate, AOT-safety, and no first-call expression-compilation cost.
- **Nested deep-merge into existing objects** — `Update` preserves top-level identity but replaces nested
  members/collections. The exception is a `List<T>` member with the same element type on both sides:
  `[MapCollectionKey]` merges it by key instead (`DWARF074` names what it refuses).

Each non-goal surfaces a diagnostic or has a typed alternative — see
[`../MIGRATION.md` §4](../MIGRATION.md#4-deliberate-non-goals-all-libraries--and-the-idiomatic-replacement).
