# DwarfMapper.NET

[![CI](https://github.com/GimliCZ/DwarfMapper.NET/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/GimliCZ/DwarfMapper.NET/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/GimliCZ/DwarfMapper.NET/graph/badge.svg?branch=master)](https://codecov.io/gh/GimliCZ/DwarfMapper.NET)
[![Mutation testing badge](https://img.shields.io/endpoint?style=flat&url=https%3A%2F%2Fbadge-api.stryker-mutator.io%2Fgithub.com%2FGimliCZ%2FDwarfMapper.NET%2Fmaster)](https://dashboard.stryker-mutator.io/reports/github.com/GimliCZ/DwarfMapper.NET/master)
[![NuGet prerelease](https://img.shields.io/nuget/vpre/DwarfMapper?logo=nuget&label=NuGet%20prerelease)](https://www.nuget.org/packages/DwarfMapper)
[![downloads](https://img.shields.io/nuget/dt/DwarfMapper?label=downloads)](https://www.nuget.org/packages/DwarfMapper)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![license](https://img.shields.io/badge/license-GPL--2.0--only-blue)](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/LICENSE)
[![last commit](https://img.shields.io/github/last-commit/GimliCZ/DwarfMapper.NET)](https://github.com/GimliCZ/DwarfMapper.NET/commits)

> A compile-time object mapper for .NET where **an unmapped member is a build error**, maps are **round-trip-verifiable
> with one attribute**, and blittable data (unmanaged, fixed-layout structs) is copied in bulk, with SIMD where the
> hardware allows it.

> [!IMPORTANT]
> **Is DwarfMapper for you?** Three things to decide *before* you invest time:
> - **License — GPL-2.0-only (strong copyleft).** Because DwarfMapper is a source generator, if you build on it and
>   **distribute** the binary, your project must also be GPLv2 with source available. Running it inside a hosted
>   service (SaaS) does **not** trigger that. **If you ship closed-source binaries, this is not the mapper for you.**
>   ([why →](#license))
> - **.NET 10 or later.** The runtime package ships one `net10.0` assembly, which a `net10.0` or later project
>   references; .NET 11 is verified in CI. net8/net9 projects can't reference it.
> - **Pre-release.** DwarfMapper is in release candidates: APIs are stabilising; install it with the `--prerelease`
>   flag. ([status →](#status))
>
> If GPLv2, .NET 10 or later, and pre-release all work for you, read on: completeness becomes a *build error*, maps are
> *round-trip-verifiable* (opt in per pair with `[RoundTrip]`), and blittable data is bulk-copied.

**Quick links:** [Quick start](#quick-start) · [Why another mapper?](#why-another-mapper) · [The landscape](#the-landscape-and-where-we-sit) · [Migration guides](https://github.com/GimliCZ/DwarfMapper.NET/tree/master/docs/howto) · [Diagnostics reference](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/diagnostics.md) · [Options cheat-sheet](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/options.md) · [Packages](#packages)

DwarfMapper mines the mapping at compile time and forges direct field copies — no reflection, no expression-tree engine,
no surprises. Its first job is not to be fast (though it is). Its first job is to make sure you **never silently fail to
map a property again**.

---

## Why another mapper?

Every C# mapper today optimizes for ergonomics or raw speed. None of them treat **the most common real-world failure —
forgetting to wire up a property — as a compile error by default** (Mapperly warns, and can be configured to fail the
build). That single class of bug is the reason teams hand-write
fixtures and round-trip assertions, and pay the maintenance cost forever.

DwarfMapper is built around that pain:

1. **You cannot ship an incomplete map.** Every destination member must be mapped, or *explicitly* ignored. Anything
   else is a build error.
2. **Round-trips are verifiable in one line.** Tag a forward/back pair with `[RoundTrip]` and the generator emits a fuzz
   harness you call from a test to prove `Back(Forward(x)) ≡ x`. No hand-written fixtures. (A **test-time** check: it
   uses the reflection-based `DwarfMapper.Testing` package — not for AOT/production, unlike the mapper itself — and
   that package is not on nuget.org yet.)
3. **Failures explain themselves.** When a check fails you get a *structural, member-path* diff: which member diverged,
   its expected vs. actual value, and the replay seed — not a blind object dump.

Speed is the supporting act: on ordinary DTOs DwarfMapper emits the same direct assignments as the fastest
compile-time mappers, and it is ahead on some collection shapes ([COMPARISON](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/COMPARISON.md)).

---

## The landscape (and where we sit)

| Library         | Mechanism                                          | Speed                                             | Alloc (mapper) | AOT / trim              | Completeness as a build error? | Built-in round-trip testing? |
|-----------------|----------------------------------------------------|---------------------------------------------------|----------------|-------------------------|--------------------------------|------------------------------|
| **AutoMapper**  | Runtime, compiled expression trees                 | Moderate                                          | Allocates      | Poor                    | No                             | No                           |
| **Mapster**     | Runtime codegen **or** source gen                  | Fast                                              | Low (codegen)  | Codegen mode only       | No                             | No                           |
| **Mapperly**    | Pure Roslyn source generator                       | Fastest tier                                      | Zero           | Excellent               | Warning by default             | No                           |
| **DwarfMapper** | Pure Roslyn source generator + blit/SIMD fast-path | Fastest tier; ahead on some collection shapes     | Zero by default | Excellent (CI-verified) | **Yes, error by default**      | **Yes**, with `DwarfMapper.Testing` (not on nuget.org yet) |

**Honest performance claim:** Mapperly already emits `dest.A = src.A`, which is the JIT floor for name-based mapping. On
typical DTOs (strings, references, transforms) DwarfMapper produces the *same* direct-assignment shape and measures
within run-to-run noise of Mapperly / hand-written. Where it differs is collections: blittable, layout-compatible arrays
are copied as whole spans (`MemoryMarshal.Cast` plus SIMD widening) instead of per-element field writes, and value-element
lists and mixed graph fills come out ahead too; on arrays of reference elements Mapperly is ahead on Windows. The current
figures, per platform, are in [COMPARISON](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/COMPARISON.md).
We never claim to be "faster than everything"; we claim to be *as fast as the floor on ordinary DTOs, ahead on some
collection shapes, and far harder to get wrong.*

---

## Design principles

- **0 reflection.** No `System.Reflection` member access, no `Reflection.Emit`, no runtime configuration. In-assembly
  mapping is fully resolved by the source generator; the optional cross-assembly ambient facade does only a `Type`-keyed
  dictionary lookup (no member reflection). NativeAOT- and trimming-safe, and verified so in CI.
- **0 hidden allocation.** By default the mapper itself allocates nothing: mapping into a new reference type allocates
  only that target (unavoidable). Reference handling (`Preserve`/`SetNull`) adds one small per-call context, and says
  so below.
- **0 silent data loss.** Completeness is enforced at compile time, and only members the generator resolved are ever
  written. Resolution matches by name, so a same-named member is wired automatically; at a trust boundary (binding
  request input onto an entity) turn that off with `AutoMatchMembers = false` and list every member explicitly — see
  [over-posting guidance](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/SECURITY.md#over-posting--mass-assignment-guidance-consumer-responsibility).
- **Proof-gated blit.** No `unsafe` code and no `Unsafe` class in the shipped assemblies. The blittable fast-path is
  gated by analyzer proofs (unmanaged types, matching size, no managed references, compatible layout). The **automatic** fast-path never emits a cast without that full layout+name
  proof — it falls back to plain assignments instead. (The opt-in `[Reinterpret]` override emits a memory-safe blit
  — the same byte-level proof, minus the names — whose field correspondence *you* assert.)
- **Declarative only.** Configuration lives in attributes and partial methods — never a runtime fluent builder. (Fluent
  runtime config is the reflection trap that breaks AOT; we don't go there.)

---

## How it works: sort → pair → prove → emit

The "radical" core is that DwarfMapper **sorts members into a canonical order before pairing them**, instead of matching
each member dynamically. This does two things at once:

### 1. Sort

Members of the source and destination are sorted into a canonical order keyed by their *resolved* name (after
conventions, renames, and flattening paths are applied). Sorting makes pairing **declaration-order-independent**:
reordering fields in either type can never silently re-link them to the wrong target. (This same canonical ordering is
also what lets the generator recognize a whole `TSrc[] → TDst[]` array whose element type is a layout-identical
unmanaged struct/primitive and take the blittable fast-path below.)

### 2. Pair

Pairing walks the two sorted member lists ordinally. The result is a deterministic, stable mapping plan.

### 3. Prove (the completeness gate + blit proof)

- **Completeness:** every destination member must be paired or carry `[MapIgnore]`. Otherwise → **build error** (
  always — even a `.globalconfig` that silences the diagnostic would not ship an incomplete map: the method body simply isn't
  generated, so the build still fails, just with a rawer compiler error; see *Completeness diagnostics* below). The
  source side is opt-in: with `RequiredMapping = Both`, a source member nothing reads reports `DWARF039` (Info, which
  you can escalate). *"I forgot to map it" stops compiling.*
- **Blit proof:** for a whole collection member (`TSrc[] → TDst[]`, and likewise `List<T>`, `ImmutableArray<T>` and
  span maps) the generator asks: is the element type unmanaged, identically sized, and layout-compatible? If yes, the
  whole span is bulk-copied with a single `MemoryMarshal.Cast<TSrc,TDst>(...).CopyTo(...)` — the proof is the guard;
  there is no runtime size check in the copy, because the same-bytes verdict is established once, at generation
  time; `int[]→long[]` widening uses `Vector.Widen`. Everything else — including ordinary scalar members — is plain
  direct assignment. (There is no member-level run-coalescing; the fast-path copies whole collections only.)

### 4. Emit

The generator writes direct assignments, inline converters, and null guards for the ordinary members, and bulk/SIMD
copies for the proven runs. The emitted code reads like something you'd have hand-written — judge for yourself,
because both halves below are extracted, not written by hand.

You write ([`01_FlatMap.cs`](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/samples/DwarfMapper.Gallery/01_FlatMap.cs)):

<!-- snippet: flat-map -->
```csharp
[DwarfMapper]
[GenerateMap<Person, PersonDto>]
public partial class Mapper
{
}
```
<!-- endsnippet -->

…and the generator emits, verbatim, `global::` prefixes and all:

<!-- snippet: emitted-flat-map -->
```csharp
// <auto-generated/>
// SPDX-License-Identifier: GPL-2.0-only
#nullable enable

namespace DwarfMapper.Gallery.Ex01;

public partial class Mapper
{
    /// <summary>Generated by DwarfMapper — maps <c>global::DwarfMapper.Gallery.Ex01.Person</c> to <c>global::DwarfMapper.Gallery.Ex01.PersonDto</c>.</summary>
    /// <remarks>Mapping plan:<list type="bullet">
    /// <item><description>Age &lt;- Age</description></item>
    /// <item><description>Name &lt;- Name</description></item>
    /// </list></remarks>
    public global::DwarfMapper.Gallery.Ex01.PersonDto Map(global::DwarfMapper.Gallery.Ex01.Person src)
    {
        global::System.ArgumentNullException.ThrowIfNull(src);
        return new global::DwarfMapper.Gallery.Ex01.PersonDto
        {
            Age = src.Age,
            Name = src.Name,
        };
    }
}
```
<!-- endsnippet -->

No reflection, no expression tree, no dictionary lookup — just the assignments you would have typed, plus an
argument null guard and a mapping plan in the XML docs so the IDE can tell you what a call actually does. A
dotted path is no different; `[MapProperty("Customer.Address.City", …)]`
([`06_DeepPaths.cs`](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/samples/DwarfMapper.Gallery/06_DeepPaths.cs)) becomes exactly the member access you would
have written — unguarded here precisely because those members are non-nullable, which the generator checked.
Make the root a nullable reference and it says so (`DWARF044`) instead of emitting a silent `NullReferenceException`:

<!-- snippet: emitted-deep-paths -->
```csharp
// <auto-generated/>
// SPDX-License-Identifier: GPL-2.0-only
#nullable enable

namespace DwarfMapper.Gallery.Ex06;

public partial class Mapper
{
    /// <summary>Generated by DwarfMapper — maps <c>global::DwarfMapper.Gallery.Ex06.Order</c> to <c>global::DwarfMapper.Gallery.Ex06.OrderSummary</c>.</summary>
    /// <remarks>Mapping plan:<list type="bullet">
    /// <item><description>CustomerName &lt;- Customer.Name</description></item>
    /// <item><description>City &lt;- Customer.Address.City</description></item>
    /// <item><description>Id &lt;- Id</description></item>
    /// </list></remarks>
    public partial global::DwarfMapper.Gallery.Ex06.OrderSummary ToSummary(global::DwarfMapper.Gallery.Ex06.Order o)
    {
        global::System.ArgumentNullException.ThrowIfNull(o);
        return new global::DwarfMapper.Gallery.Ex06.OrderSummary
        {
            CustomerName = o.Customer.Name,
            City = o.Customer.Address.City,
            Id = o.Id,
        };
    }
}
```
<!-- endsnippet -->

---

## Quick start

Start with two plain classes — your domain type and the shape you want to map it to. Mark the **source** with `[MapTo]`
and the generator gives you an extension method — no mapper class, nothing to register, no reflection. (One `net10.0`
package bundles the attributes, generator, and IDE code fixes — reference `DwarfMapper`; it's a release candidate, so
install with `--prerelease`. See [Status](#status).)

```bash
dotnet new console -o HelloDwarf && cd HelloDwarf
dotnet add package DwarfMapper --prerelease
```

<!-- snippet: map-to-registry -->
```csharp
[MapTo(typeof(RuneDto))]
public sealed class Rune
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class RuneDto
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public static class RuneUse
{
    public static RuneDto Convert(Rune rune) => rune.ToRuneDto(); // the generated extension
}
```
<!-- endsnippet -->

That's the whole loop: **two plain classes, one attribute, one call.** The generated body is exactly what you'd write by
hand — `new RuneDto { Id = rune.Id, Name = rune.Name }`.

**The payoff:** add a `Power` property to `RuneDto` and forget to map it, and **the build fails** — `DWARFR02` names
the unmapped member (`Power`). (The squiggle sits on the `[MapTo]` source type. You'll also see
`CS1061: 'Rune' does not contain a definition for 'ToRuneDto'` — that's expected: the generator withholds the
extension method until the map is complete, so the `DWARFR02` is the real cause, not a missing `using`.) You cannot silently ship an incomplete
map. Don't want a member mapped? Put `[MapIgnore]` on it.

`[MapTo]` carries the full conversion engine — number/string/enum/date conversions, nested objects, and collections, from
arrays to dictionaries — and one source can target several DTOs with per-member control (see [No mapper class —
`[MapTo]`](#no-mapper-class--mapto) below).

### When you need a mapper class

For custom converters (`Use=`), before/after hooks, reference-cycle handling, projections, or `[RoundTrip]`
verification, declare a `partial` class marked `[DwarfMapper]` with empty `partial` methods — the generator fills in the
bodies, and your source/target types stay plain POCOs:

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

If `CustomerDto` gains a `Region` property and you don't map or ignore it, **the build fails** — deliberate, not
nagging: forgetting to wire up a new property is the single most common real-world mapping bug, and here it can't ship.
The fix is one attribute: map it, or `[MapIgnore(nameof(CustomerDto.Region))]` to drop it on purpose (audited, not
silent). Both forms run the same **sort → pair → prove → emit** engine and completeness gate — reach for `[MapTo]` on
ordinary DTOs, the mapper class when you need converters, hooks, cycles, or projections. The rest of this page is the
reference.

### Declaring maps without a method per pair (`[GenerateMap]`)

For low-ceremony migration — e.g. replacing AutoMapper's `CreateMap<A, B>()` — annotate the mapper **class** with
`[GenerateMap<TSource, TTarget>]` instead of writing a `partial` method for every pair. The generator emits a
`public TTarget Map(TSource src)` overload per declared pair, with the **same** completeness gate, conversions,
nested/collection handling, and hooks as a declared method. The source/target types stay plain POCOs (no attributes on
them):

<!-- snippet: generate-map-pairs -->
```csharp
[DwarfMapper]
[GenerateMap<Order, OrderRow>]
[GenerateMap<Customer, CustomerRow>]
public partial class Mappers
{
}
```
<!-- endsnippet -->

Overloads are distinguished by source type; declaring two pairs with the same source type but different targets is
the build error `DWARF060` — declare those as named `partial` methods instead.

### Configuring a pair without partial methods

`[MapProperty<TSource, TTarget>(...)]`, `[MapIgnore<TTarget>(...)]` and `[MapValue<TTarget>(...)]` declared on the
class configure a `[GenerateMap]` pair — or an auto-synthesized nested or collection-element pair — wherever that pair
is mapped, so a fully configured mapper, nested renames included, needs no `partial` method at all. An update-into of
the pair and a query over it follow them too, and a node of a `[FlattenGraph]` follows a `[MapIgnore<TTarget>]`, though not
the other two. An attribute that matches no mapped pair is `DWARF056`.

A `[MapIgnore<TTarget>]` names no source, so it leaves the member out of every map into `TTarget`, also where the source has it.
An ignore that is meant for one source goes on the `partial` method that maps that source.

<!-- snippet: nested-list-config-ergonomic -->
```csharp
[DwarfMapper]
[GenerateMap<Place, PlaceDto>]
[MapProperty<Person, PersonDto>(nameof(Person.Name), nameof(PersonDto.FullName))]
public partial class Mapper
{
} // no methods — the pair-scoped attribute carries the nested rename
```
<!-- endsnippet -->

The same attributes let a DTO declare its own mapping. A class that carries `[GenerateMap<S,T>]` but is **not** a
`[DwarfMapper]` mapper gets its mapping emitted into a separate generated `<Host>Mapper` type, so the DTO stays a plain
(even `sealed`, non-`partial`) data class, consumed through the generated extension or `AddDwarfMappers()`. Delete the
type and its mapping goes with it; the trade-off is that the host takes a compile-time dependency on the other type.
A member of it can say how it is filled: `[MapProperty("Full")]` names the source member, and a bare `[MapIgnore]` leaves
it out. Both hold on a member that the host inherits too, where the host itself says nothing of it.
Its methods serve the mapping as a mapper's own do (converters, guards, factories, hooks), as long as `<Host>Mapper` can
call them: they have to be `static` and at least `internal` (`DWARF122`).

<!-- snippet: co-located -->
```csharp
[GenerateMap<Person, PersonDto>]
[MapProperty<Person, PersonDto>(nameof(Person.Name), nameof(FullName))]
public sealed class PersonDto
{
    public string FullName { get; set; } = "";

    public int Age { get; set; }
}
```
<!-- endsnippet -->

### No mapper class — `[MapTo]`

The default, lowest-ceremony form (introduced in the Quick start): put `[MapTo]` on the **source type** and call the
generated extension — no `partial` class, nothing to instantiate. One source can target **several DTOs**, and per-member
directives are **stacked and read in source order, each aligned to the matching `[MapTo]` target** — so a member can be
renamed differently per target, or mapped in some and ignored in others:

<!-- snippet: map-to-multi-target -->
```csharp
[MapTo(typeof(GateDto), typeof(GateSummary))]
public sealed class Gate
{
    public int Id { get; set; }

    [MapProperty("Name")]
    [MapProperty("Title")] // GateDto.Name ; GateSummary.Title
    public string Label { get; set; } = "";

    [MapProperty("Warden")]
    [MapIgnore] // mapped into GateDto ; ignored for GateSummary
    public string Keeper { get; set; } = "";
}
```
<!-- endsnippet -->

The same completeness gate applies (every destination member must be satisfied, or it's a build error), and the **full
conversion engine** is reused — numeric widening/narrowing, `string`↔`T` parse/format, enums, nested objects, and the
collections of the class model (arrays, lists, sets, queues, stacks, dictionaries and the immutable ones, of nested
objects too) all work, generating the same helpers as the class model. A collection that can change, in itself or in one
it holds, is built again, so the two objects do not share it, and a dictionary or a set keeps the comparer of its source
where the type of its keys stays; one that nobody can change is handed over. A null collection becomes an empty one, unless
`[assembly: DwarfMapperDefaults(NullCollections = NullCollectionStrategy.AsNull)]` keeps it. `[MapProperty]` and
`[MapIgnore]` are the same attributes the mapper class uses — on a source member they take the destination-name (member)
form.

They hold on the members of a nested type too, wherever the registry meets it: a single one for every target, stacked ones
by the targets of that type's own `[MapTo]`. An override without a directive of its own keeps those of the member it
overrides.

What stays on the `[DwarfMapper]` class model (`[MapTo]` emits a diagnostic pointing you there): `Use=` custom
converters, a collection type only a method of yours can make (`SortedSet<T>`, `ObservableCollection<T>`, one of your
own), hooks, projections, `[MapDerivedType]`/`[FlattenGraph]`, reference cycles, and a nullable value C# does not convert
by itself (`Kind?` to `KindDto?`). The `[MapTo]` diagnostics are listed under
[Registry diagnostics](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/diagnostics.md#registry-diagnostics-mapto).

### Four ways to call a mapper

The mapper is a stateless, allocation-free class, so use whichever style fits — the three direct styles shown
here, or the fourth, the ambient call described first below (`IDwarfMapper`, with `Dwarf.Map` as its static form):

<!-- snippet: four-ways-to-call -->
```csharp
// 1. Instance — new it (it holds no state, so this is free) or inject it.
var byInstance = new CallStyles().Map(order);

// 2. Convenience extension method, generated by default into DwarfMapper.Extensions.
var byExtension = order.ToOrderView(); // named after the target type

// 3. Dependency injection, when Microsoft.Extensions.DependencyInjection is referenced.
using var provider = new ServiceCollection().AddDwarfMappers().BuildServiceProvider();
var byDi = provider.GetRequiredService<CallStyles>().Map(order);
```
<!-- endsnippet -->

- **Ambient `IDwarfMapper.Map<TDest>(src)`** is a near-verbatim drop-in for AutoMapper's `IMapper.Map<TDest>(src)` —
  ideal for migrating many call sites without writing an aggregate mapper. It resolves from a process-wide registry that
  **public** `[GenerateMap<S,T>]` / `[DwarfMapper]` mappers self-register into at load time (via a
  `[ModuleInitializer]`), so it works **across assemblies you don't reference**. Mark one assembly
  `[assembly: DwarfMapperValidationRoot]` and the generator verifies at **build time** that every `Map<TDest>(src)` call
  site has a provider in the reference graph (`DWARF061`). A call for a type that is not public is reported everywhere, since no
  mapper registers a map of one (`DWARF125`). Registration runs in each provider assembly's
  `[ModuleInitializer]`, so `DWARF061` proves the *graph*, not runtime *load order* — run the generated
  `DwarfMap.Validate()` (explicitly, via `services.AddDwarfMappers().ValidateDwarfMaps()`, or automatically with
  `[assembly: DwarfMapperValidationRoot(AutoValidate = true)]`) to also fail-fast when a provider hasn't loaded yet (
  trimming / lazy-load); otherwise `Map<TDest>` can still throw `DwarfMapMissingException`. Collections need no
  separate pair: by default (`RegisterCollectionShapes = true`) each declared object map is also registered under the
  common collection shapes, so `mapper.Map<ICollection<Dst>>(listOfSources)` resolves; with
  `RegisterCollectionShapes = false`, project at the call site instead: `list.Select(mapper.Map<Dst>)`. Full
  guide: [ambient cross-assembly maps](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/howto/ambient-cross-assembly-maps.md).

- **`Dwarf.Map<TSource, TDest>(src)`** is the same ambient call made static, so the generator can bind it: when the
  calling project registers the pair itself, the call compiles to a direct call on the generated mapper (a C#
  interceptor, enabled by the package for DwarfMapper's own generated namespace only) — no registry lookup. Any other
  pair falls back to the registry, so the result is what `IDwarfMapper` would return (the one exception, an update-into
  pair registered by two assemblies, is in the `Dwarf` API docs). Use `IDwarfMapper` where
  you inject a mapper (decorators and test doubles keep working, because an interface call is never bound);
  `Dwarf.Map` where you just want the map. `Dwarf.Map(patch, existing)` is the update-into form.

- **Extension methods** are generated for every simple `TTarget Map(TSource)` method, named `To<TargetType>()`, backed
  by a cached stateless instance. They live in the `DwarfMapper.Extensions` namespace (one `using` to surface them). Opt
  a mapper out with `[DwarfMapper(GenerateExtensions = false)]`. Update-into, span, async-streaming, projection, and
  derived-dispatch methods, and any pair whose generated name would collide, are skipped.
  > **Cross-assembly note:** these `[DwarfMapper]`-class `To<Target>()` extensions are **assembly-internal by default**,
  so `order.ToOrderDto()` resolves only inside the assembly that declares the mapper. To call them from another project,
  set `[assembly: DwarfMapperOptions(PublicExtensions = true)]` — extensions then become `public` for pairs whose source
  **and** target types are both public (pairs involving a non-public type stay internal, for accessibility safety). Or
  call the mapper **instance** / use **DI** (`AddDwarfMappers()`), which always work across assemblies.
  >
  > The `[MapTo]`-registry extensions — `x.MapTo<Dto>()` / `x.ToDto()` — are a separate front door but obey the
  **same** option, so they are assembly-internal by default too. A library that ships `[MapTo]` types for another
  project to consume **must** set `PublicExtensions = true`: unlike a `[DwarfMapper]` class there is no mapper
  instance and no DI registration to fall back on, so the extension is the only way in. Without the opt-in the
  call site sees `CS1061`. *(Before 1.1.0-rc.1 these were `public` whenever the types allowed it, contradicting the
  documented default; see the CHANGELOG.)*
- **`AddDwarfMappers()`** is generated only when your project references
  `Microsoft.Extensions.DependencyInjection.Abstractions`. It registers each mapper as a singleton (no reflection, no
  assembly scan) — AOT-safe like everything else.
- **Thread-safe.** Generated mappers hold no mutable state; `DwarfMapperFacade.Instance` / `IDwarfMapper` and the
  `DwarfMapperRegistry` are safe for concurrent use (the registry is a `ConcurrentDictionary`); and reference-handling (
  `Preserve`/`SetNull`) allocates a fresh per-call context. So a single mapper instance — or the DI singleton, or the
  shared facade — can map from any number of threads at once.

### Configuring mapping (name-matching & conversions)

<!-- fence-exempt: CaseInsensitive needs a case-mismatched fixture; no sample shows it yet -->
```csharp
[DwarfMapper(CaseInsensitive = true)]      // opt-in: match 'name' to 'Name'
public partial class CustomerMapper
{
    [MapProperty(nameof(Customer.FullName), nameof(CustomerDto.Name))]  // explicit rename
    public partial CustomerDto ToDto(Customer src);
}
```

- **Fields and properties** are both mapped (public, instance; writable on the destination, readable on the source).
- **Matching is exact/case-sensitive by default**; set `CaseInsensitive = true` to relax it (an ambiguous match then
  becomes `DWARF010`).
- **Naming conventions**: `[DwarfMapper(NameConvention = NameConvention.Flexible)]` makes `PascalCase`, `camelCase`,
  `snake_case` and `UPPER_CASE` interchangeable for auto-matching (names are normalized by stripping `_` and
  lowercasing) — e.g. `user_name → UserName`. A post-normalization collision (two source members reducing to one target)
  is the build error `DWARF048`; explicit `[MapProperty]` stays exact.
- **`[MapProperty(source, target)]`** maps differently-named members and suppresses the completeness error for that
  destination; an unknown source/target is `DWARF009`/`DWARF008`.
- **Convention — `nameof` vs string literals.** Use `nameof(Type.Member)` for plain member names (refactor-safe).
  **Dotted paths** — a deep source path (`"Customer.Name"`) or an unflatten target (`"Address.City"`) — and
  **constructor-parameter names** must be **string literals**, because `nameof` can't express a path or a parameter name.
  So a mapper commonly mixes the two styles, by design: `[MapProperty(nameof(Src.Total), "Order.Total")]`.
- A **read-only destination** member that has a matching source is flagged (`DWARF007`) rather than silently dropped.
- **Source-member coverage (opt-in).** By default the completeness gate is destination-side only (every target must be
  mapped). Set `[DwarfMapper(RequiredMapping = RequiredMappingStrategy.Both)]` to also require every **source** member
  to be read by some destination — a source consumed by nothing (incl. via a constructor argument or a `[Flatten]` root)
  surfaces the **`DWARF039`** suggestion (Info), so a forgotten/mis-wired field is never silent. Each map you declare
  answers for its own source; one of a collection answers for its elements, a dispatch for its arms. Suppress one with
  `[MapIgnoreSource("Member")]` (class- or method-level, the source-side mirror of `[MapIgnore]`); make it strict with
  `dotnet_diagnostic.DWARF039.severity = error` in a `.globalconfig` (`is_global = true`).

**Converting between types.** When a source and destination member have different types, DwarfMapper bridges them in one
of two ways:

<!-- fence-exempt: contrasts two overloads on one class to make a point about signatures; no single sample shape -->
```csharp
[DwarfMapper]
public partial class OrderMapper
{
    public partial OrderDto ToDto(Order o);
    public partial AddressDto ToDto(Address a);   // nested: auto-wired by type signature

    // custom scalar conversion: name a method with Use
    [MapProperty(nameof(Order.Total), nameof(OrderDto.Total), Use = nameof(FormatMoney))]
    public partial OrderDto ToDto2(Order o);

    private static string FormatMoney(decimal d) => d.ToString("C");
}
```

- **Nested objects** map automatically when you declare a mapping method for the nested type pair; it is found by
  signature and called (`Home = ToDto(o.Home)`). When no such method is declared, **auto-nesting** synthesizes one for
  the nested pair (on by default; class-level `[DwarfMapper(AutoNest = false)]` turns it off, and the per-method
  `[AutoNest(false)]` attribute disables it for a single mapping method even when the class enables it). An
  abstract/interface source type under auto-nesting is `DWARF033` — declare an explicit method or `[MapDerivedType]`
  instead.
- **Custom conversions** use `[MapProperty(src, tgt, Use = nameof(Method))]`, where `Method` takes the source member
  type and returns the destination type. Of overloads, the one closest to the source member's type is meant. A method named
  this way is for the members that name it: it converts nothing else, and the directives of a mapping method named this
  way apply to no other member. They hold for the object it maps and for those of the same types inside it; what another
  mapping method of the mapper takes over on the way is mapped by that one, with all that is in it. A method that no
  `Use` names is found by its types.
- **Null substitution & conditions**: `[MapProperty(src, tgt, NullSubstitute = "(none)")]` emits `src ?? "(none)"` for a
  nullable source (members and constructor arguments without a converter; the value is type-checked → `DWARF049`).
  `[MapProperty(src, tgt, When = nameof(Predicate))]` guards the assignment — `if (Predicate(s)) dst.X = …;` — where
  `Predicate` is a `bool` method taking the source (the member keeps its default when false; an invalid predicate is
  `DWARF050`, and so is a guard on a member that is set while the object is built: by a constructor, or because it is
  `init`-only or `required`).
- **Deep source paths**: the source may be a **dotted path** that reads through the object graph —
  `[MapProperty("Customer.Name", nameof(Dto.CustomerName))]` emits `s.Customer.Name` (member names never contain dots,
  so the path is unambiguous). The leaf type goes through the same conversion rules (`Use=` works too). An unresolvable
  segment is `DWARF043`; a **nullable interior hop** (which can throw `NullReferenceException` at runtime) is the
  `DWARF044` warning.
- **Unflattening (dotted target)**: the *target* may also be a single-level dotted path —
  `[MapProperty(nameof(Src.City), "Address.City")]` assigns `City` through an intermediate `Address`, which is
  instantiated once if null (`if (t.Address is null) t.Address = new …();`). Multiple leaves into the same intermediate
  share one instance. The intermediate must be a **class with a public parameterless constructor**, and neither it nor its
  member one that C# lets be set only while the object is built, as a record's is (else `DWARF045`); a
  direct mapping of the same root conflicts (`DWARF046`) when it stands before the path, or assigns the source's own object,
  into which the path would write; so does a constructor that is given that object. A target path deeper than one level is also `DWARF045`, and so
  is `When`, `NullSubstitute` or `StringFormat` on a dotted target. The path takes the place of the match by name for the whole
  member: where the source has an `Address` as well, the rest of that one is not mapped beside it, which is the `DWARF124`
  warning until you map it too or say that the path alone is meant.
- Of several methods that could convert a value the one for exactly its types goes first; two that fit equally well are
  `DWARF013`. An invalid `Use` method is `DWARF014`. If no conversion is possible at all, the build still fails: `DWARF005`,
  no implicit conversion between the mapped members.

**Constant & computed values (`[MapValue]`).** Assign a destination member that has no source — and count it as mapped (
suppressing `DWARF001`):

<!-- snippet: explicit-directives -->
```csharp
[MapProperty(nameof(Src.Existing), nameof(Dst.Renamed))] // it had a differently-named source
[MapValue(nameof(Dst.Source), "api-v2")] // it's a constant/computed value
[MapIgnore(nameof(Dst.PasswordHash))] // dropping it is intentional and audited
public partial Dst ToDst(Src s);
```
<!-- endsnippet -->

A constant must be an attribute-legal value (string, bool, char, numeric, enum, or null) **assignable to the destination
type** — a mismatch (e.g. `"x"` to an `int`, or `null` to a non-nullable value type) is `DWARF040`. A `Use` provider
must be a **parameterless** method whose return type is assignable to the destination — otherwise `DWARF041`.
Conflicting with `[MapProperty]`/`[MapIgnore]` on the same target, an unknown target, or targeting a constructor
parameter is `DWARF042`.

**Built-in scalar conversions.** DwarfMapper handles common scalar type mismatches automatically without requiring
`[MapProperty(Use=...)]`:

| Conversion kind                                   | Example                                                             | Emitted code                                                                                                                                                     | Notes                                                                                                                                                                                                                                          |
|---------------------------------------------------|---------------------------------------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Implicit / identity**                           | `byte → int`, `int → int`                                           | direct assignment                                                                                                                                                | Zero-cost; compiler-proven lossless                                                                                                                                                                                                            |
| **Integral narrowing**                            | `long → int`, `int → uint`, `uint → int`                            | `global::System.Int32.CreateChecked(v)`                                                                                                                          | Throws `OverflowException` if value doesn't fit; never silent truncation                                                                                                                                                                       |
| **string → T** (`T : IParsable<T>`)               | `string → int`, `string → Guid`, `string → bool`, `string → double` | `global::System.Int32.Parse(v, InvariantCulture)`                                                                                                                | InvariantCulture; throws `FormatException`/`OverflowException` on bad input; an explicit implementation is called through the interface                                                                                                        |
| **string → DateTime / DateTimeOffset**            | `string → DateTime`                                                 | `DateTime.Parse(v, InvariantCulture, DateTimeStyles.RoundtripKind)`                                                                                              | Preserves `DateTimeKind` (UTC, Local, Unspecified) and sub-second precision                                                                                                                                                                    |
| **T → string** (`T : IFormattable`)               | `int → string`, `Guid → string`, `decimal → string`                 | `v.ToString(null, InvariantCulture)`                                                                                                                             | InvariantCulture (decimal separator is always `.`); a type that implements the interface explicitly, as `Uri` and `Version` do, is asked through the interface                                                                                 |
| **bool / char → string**                          | `bool → string`, `char → string`                                    | `v.ToString()`                                                                                                                                                   | No-arg overload (culture-invariant by nature); `bool` → "True"/"False"; `char` → single-char string                                                                                                                                            |
| **dates and times → string**                      | `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly` → `string`     | `v.ToString("o", InvariantCulture)`                                                                                                                              | ISO-8601 round-trip format ("o"); lossless including sub-second precision and `Kind`/offset                                                                                                                                                    |
| **enum ↔ enum** (by name, default)                | `Color.Red → Status.Red`                                            | `switch`                                                                                                                                                         | Missing member → `DWARF015`                                                                                                                                                                                                                    |
| **enum ↔ enum** (by value)                        | `E1:short → E2:int`                                                 | `(E2)Int32.CreateChecked((short)v)` — via **both** enums' actual underlying types                                                                                | Throws `OverflowException` on overflow                                                                                                                                                                                                         |
| **enum ↔ string**                                 | `Color.Red ↔ "Red"`                                                 | `switch`                                                                                                                                                         | `string→enum` on an unknown name **throws `ArgumentOutOfRangeException`**; `enum→string` on an undefined value falls back to `ToString()`                                                                                                      |
| **enum ↔ integral**                               | `Color:byte → int`, `enum:uint → long`, `int → Status:short`        | `Int32.CreateChecked((byte)v)` — cast through the enum's **actual declared underlying** type (`byte`/`short`/`uint`/`long`/…, never a fixed `int`), then checked | Runtime throws `OverflowException` on overflow. In a **projection**, a genuine widening (`short→int`) inlines a plain cast, but any narrowing — including a same-width unsigned→signed like `uint→int` — is `DWARF028` (SQL can't range-check) |
| **T → T?** (target-nullable, non-nullable source) | `long → int?`, `string → int?`, `int → Color?`                      | inner conversion result implicitly lifted to `T?`                                                                                                                | Overflow/format errors still propagate                                                                                                                                                                                                         |
| **T? → U?** (both nullable)                       | `long? → int?`, `E1? → E2?`                                         | `src.HasValue ? (U?)Conv(src.Value) : null`                                                                                                                      | Null-preserving: null source → null target; non-null out-of-range still throws (e.g. `OverflowException`)                                                                                                                                      |
| **T? → U** (nullable source, non-nullable target) | `int? → short`, `E1? → E2`                                          | `src ?? throw` (default strategy) or `src.GetValueOrDefault()` (`SetDefault`)                                                                                    | Follows mapper's `NullStrategy` setting                                                                                                                                                                                                        |

**User methods take precedence over built-in synthesized conversions.** Any non-partial single-parameter method on the
mapper class that matches a `(srcType → tgtType)` pair is used automatically — at higher priority than `CreateChecked`/
`Parse`/`ToString` synthesis. This lets you intentionally shadow the built-in with custom logic (e.g. a rounding
`long→int`). For an `int?` a method that gives an `int?` is as good as one that gives an `int`, and goes first. One whose
parameter admits a null (`string Describe(int? score)`, `int? Length(string? text)`) is handed the null too, and says what
becomes of it, unless the member's `NullSubstitute` does; one that takes the plain value never sees a null. Explicit `Use=`
still wins first.

**Not automatically handled (require `Use=`):** float/double/decimal → integer (silent fractional truncation is never
emitted automatically). Declare a custom method and reference it with `[MapProperty(Use=nameof(...))]`.

All emitted calls (`CreateChecked`, `Parse`, `ToString`) are concrete static/instance invocations — no reflection, no
`Activator`, trim/NativeAOT-safe.

**Conversion policy (`ImplicitConversions`, no silent surprises).** Lossless same-category widening (`int→long`,
`float→double`) and identity always map silently. Every **non-lossless** auto-conversion — narrowing (`long→int`),
parse/format (`string↔int`), and cross-category numeric (`int→double`, `int→float`) — instead surfaces a **`DWARF038`
warning** (Info only for a user-defined explicit conversion operator) so it is visible in the IDE, never silent, while
still being applied. Set `[DwarfMapper(ImplicitConversions = false)]` to flip those diagnostics into **build errors**
(Mapperly-style strict) —
then each such conversion must be made explicit with `[MapProperty(Use = nameof(...))]`. Default is `true` (permissive),
so this is opt-in and non-breaking.

**Enums.** Enum members map automatically:

- **enum ↔ enum** by name (default) — a source member with no same-named destination member is `DWARF015`. Opt into
  value-based casting with `[DwarfMapper(EnumStrategy = EnumStrategy.ByValue)]`.
- **enum ↔ string** and **enum ↔ integral** are handled via generated `switch`/cast helpers (no reflection, AOT-safe).

**Nullable values.** A nullable value-type source mapped to a non-nullable destination (`int? → int`) is unwrapped per
`NullStrategy`: **throw on null** (default) or `[DwarfMapper(NullStrategy = NullStrategy.SetDefault)]` to use the
destination default; a method of yours that takes exactly the `int?` is asked instead. A non-nullable source mapped to a
nullable-value-type destination (`long → int?`, `string → int?`) is handled automatically — the inner conversion (e.g.
`CreateChecked`, `Parse`) runs, and the result is implicitly lifted to `T?`; overflow and format errors still propagate.
Nullable-source + nullable-target (`long?→int?`, `E1?→E2?`) is also handled automatically and is null-preserving: a null
source maps to a null target, and a non-null value runs the inner conversion (out-of-range still throws, e.g.
`OverflowException`) — see the `T? → U?` row in the conversion table above. The same holds for an object that becomes a
string or is parsed from one (`Uri? → string?`, `string? → IPAddress?`).

**Collections.** `T[]`, `List<T>`, and `HashSet<T>` members map element-by-element, applying the same conversion rules
per element (nested objects, converters, enums, nullable unwrap, even nested collections). When the element type is
unchanged, the whole collection is bulk-copied (`T[]` → `T[]` clone, `→ List<T>`/`HashSet<T>` bulk constructor).
Read-only / interface shapes (`IEnumerable<T>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IReadOnlySet<T>`,
`ICollection<T>`, …) are accepted as **both source and target**, and immutable collections are supported targets. A
**null source collection** never throws: by default (`[DwarfMapper(NullCollections = NullCollectionStrategy.AsEmpty)]`)
it produces an empty target collection; set `NullCollections = NullCollectionStrategy.AsNull` to propagate null
instead where the target member can hold it (a non-nullable one still gets an empty collection). A target written
`ImmutableArray<T>?` keeps the null in either mode. A source collection that is a struct, `ImmutableArray<T>` or one of
your own, is mapped like any other, with a `?` and without; an `ImmutableArray<T>` nobody has set counts as null. A method of yours that converts the **whole** collection is
called where a `[MapProperty]` names it with `Use`; everywhere else the elements are mapped, and `DWARF106` (Info) names
the method. An unsupported collection/dictionary target type is `DWARF027`, unless a method on the mapper makes it from the
source.

**Flattening.** `[Flatten("Address")]` pulls a complex source member's sub-members up to top-level destination members
of the same name (`Address.City → City`). The flattened leaf goes through the same conversion rules (converters, enums,
nullable). One level deep; a null flatten root throws at runtime. Unknown root → `DWARF016`; a name flattened from two
roots → `DWARF017`.

**Reverse mapping.** Annotate a forward method with `[ReverseMap]` and declare a separate inverse partial method (
`Entity FromDto(Dto d)` for a forward `Dto ToDto(Entity e)`) — the inverse **inherits the inverted
simple `[MapProperty]` renames** (`A → B` becomes `B → A`), so you don't restate them. Only single-member renames invert
automatically; non-invertible forward config (`Use=` converters, dotted paths, `NullSubstitute`/`When`) is `DWARF051` (
declare those reverse renames explicitly), and a `[ReverseMap]` with no inverse method is `DWARF052`. A rename is inherited
for a member that nothing else speaks of: a directive of the inverse method, or of the mapper class for the pair, takes
precedence, a `[MapIgnore]` and a `[MapValue]` included.

**Additional mapping parameters.** A map method may declare **extra parameters after the source** —
`public partial Dto Map(Entity e, string tenant)` — each matched to a destination member **by name** (
case-insensitively) and emitted directly: `Tenant = tenant`. Precedence is `[MapProperty]`/`[MapValue]` > extra
parameter > by-name source member. An extra parameter that matches no destination is the `DWARF047` suggestion. Extra
parameters are **not** propagated into nested mappings (the nested mapper keeps its single-source signature) — pass
values explicitly where needed. The method's own directives do hold for an object of the same types inside the one it
maps, unless another method of the mapper maps those types or takes over an object on the way there. A map of a
collection, a `[MapDerivedType]` method and the map of a union take none (`DWARF003`).

**Hooks.** `[BeforeMap]` (`void Hook(TSource)`) and `[AfterMap]` (`void Hook(TTarget)` or `void Hook(TSource, TTarget)`)
methods on the mapper run around the generated body — validate the source, or fill computed/`[MapIgnore]`d destination
members. Hooks apply to every mapping whose types are assignable to their parameters, nested members and collection
elements included, and run in the order the mapper declares them. A hook runs once for each object that is mapped, in
every reference mode. An object goes to a map you declared for its base type where none is declared for its own, and that
map runs the hooks for the base: one for the object's own type does not run there (`DWARF123`). Behind a `[MapDerivedType]` dispatch the map of the arm runs it, and the dispatch only for an arm
that is a method of your own. Under `Preserve` an object reached again is not mapped again, so its hooks do not run
again. A struct target is taken by `ref`, or the hook would change a copy (`DWARF023`); a `readonly` struct or an `in`
parameter has nothing to lose and needs none. A `ref` hook can also put another object in the target's place: every
reference then gets that one, except a cycle that led back to the first object before the hook ran. An invalid
signature is `DWARF018`.

**Dictionaries.** `Dictionary<K,V>` (and `IDictionary<K,V>`/`IReadOnlyDictionary<K,V>` sources) map to a dictionary
**target** — `Dictionary<K2,V2>`, the `IDictionary`/`IReadOnlyDictionary` interfaces (which resolve to `Dictionary`), or
`ImmutableDictionary<K2,V2>`/`IImmutableDictionary` — converting **both keys and values** through the same rules as any
other member (converters, nested mappers, enums, nullable). A target is filled via the indexer, an immutable one
included, so post-conversion key collisions overwrite (last wins).

### Constructor & record mapping

DwarfMapper can map into targets that have **no parameterless constructor** — positional `record`s, `record struct`s,
`readonly record struct`s, and constructor-based immutable classes/structs. The generator binds source members to
constructor parameters by name, resolves any necessary conversion (same rules as property mapping), and emits a
named-argument constructor call. `init`-only and mutable properties beyond the constructor parameters are
object-initialized in the same statement.

<!-- snippet: record-target -->
```csharp
public record PersonDto(int Id, string Name); // immutable, no parameterless ctor

[DwarfMapper]
public partial class Mapper
{
    public partial PersonDto ToDto(Person p); // emits new PersonDto(Id: p.Id, Name: p.Name)
}
```
<!-- endsnippet -->

Every **mandatory** constructor parameter must be satisfied — if DwarfMapper cannot find a matching source member for a
non-optional, non-`params` parameter, it emits `DWARF024 ConstructorParameterUnmapped` (a build error). Optional
parameters and `params` arrays with no matching source take their declared default. The call omits them, or names the default
where another constructor could take the call without it. Positional record members that are satisfied by a constructor parameter
are not double-assigned in the object initializer. A parameter satisfies the member that is spelled as it is or, where the type
has none, the one that differs from it in case alone: `text` satisfies `Text`. Beside a property `text` of its own, `Text` is a
member like any other and has to be mapped.

**Constructor selection policy** (deterministic, in order):

1. A constructor annotated `[DwarfMapperConstructor]` is selected first — provided it's a usable candidate (no `ref`/
   `out` params, not the record copy-ctor, not `[Obsolete]`); an unusable annotated ctor is ignored and normal selection
   resumes. More than one annotated constructor → `DWARF025 AmbiguousConstructor`.
2. An accessible parameterless constructor → object-initializer path (existing behavior, no ctor args emitted).
3. Exactly one non-parameterless constructor → use it.
4. Multiple non-parameterless constructors → pick the one with the most parameters; if there is a tie → `DWARF025`.
5. No candidates → `DWARF026 NoMappableConstructor`.

Obsolete constructors and the implicit record copy constructor (`R(R original)`) are always excluded from selection.

**`[MapProperty]` works with constructor parameters.** Use `[MapProperty("SourceMember", "ctorParamName")]` to redirect
a source member onto a differently-named constructor parameter. A parameter that sets a member of its own name (`text`
sets `Text`) can be named by that member as well: `[MapProperty(nameof(Src.Other), nameof(Dst.Text))]`. `Use`,
`NullSubstitute`, `StringFormat` and `AllowNull` apply to the argument as they do to a member. `When` does not: an argument
is always passed, so a guard on one is `DWARF050`.

**So does `[MapIgnore]`.** An ignored member has no source, so its parameter takes its default, and a constructor that can
do without it is preferred. A mandatory one cannot be left out: that is `DWARF079`.

**All conversions apply to constructor parameters.** `CreateChecked` narrowing, `IParsable<T>` string parsing, enum
conversions, nullable unwrap, and `T?→U?` null-preserving mapping all work identically on constructor parameters.

**Emitted code is AOT-safe.** Named-argument constructor calls are concrete, non-reflective invocations — no
`Activator.CreateInstance`, no expression trees.

### Projection (IQueryable)

A partial method `IQueryable<TDto> Project(IQueryable<T> src)` generates `src.Select(s => new TDto { … })` — an
expression tree your ORM translates to SQL. **Projection is provably translatable:** directly-assignable members,
`[MapProperty]` renames/`[MapIgnore]`, enum→int casts, nested objects (`new TInnerDto { … }`, recursively),
collections (`.Select(…).ToList()/.ToArray()`), and dotted-path source flattening (`[MapProperty("A.B", …)]`) are all
inlined into the expression tree. Only members needing a runtime conversion — narrowing, string-parse, enum-by-name, a
custom `Use=`, a non-translatable collection/dictionary target (`HashSet`/`ISet`/immutable/`Dictionary`), or reference
handling — those that lead back to a type already being built, and those for which a map would run code of yours, are rejected
as `DWARF028` (with a reason); do those with a runtime mapper instead.

A row becomes whatever a member of its type becomes, and need not be an object: a number, an enum by its value, a list
(`IQueryable<List<TDto>>`), or an object that may not be there. A left join or `DefaultIfEmpty()` makes null rows; declare
`IQueryable<TDto?>` for them, and they stay null.

**What the mapper says of a pair holds in a query.** The projected object goes by the attributes of its own method, then by
those of the class. An object inside it goes, member by member, by a query for its pair
(`partial IQueryable<TInnerDto> Inner(IQueryable<TInner> q)`), then by the pair's map, then by the class. So where a map
uses something that a query cannot, such as `Use =`, a query for the pair can name another source for that one member, and
the rest of what the map says still holds. The same goes for a value that `Map` hands to a method you wrote, or to a
`[MapDerivedType]` dispatch: a query for the two types says that a query makes it member by member, and an enum by its value. Your
method is not asked there. A hook or a factory of the
pair is for every map of it, and has no place beside a query over it. Two maps of one pair that say different things about it,
or two queries, are `DWARF028`. A pair with neither of its own goes by the one that takes such an object, by a base type or an interface of it,
as it does in `Map`; where more than one does, that is `DWARF028` too.

The tree is built once per process, and every projection also exposes it as a static `{Method}Expression`
(`OrderMapper.ProjectExpression`), so you can compose it into your own query:
`db.Orders.Where(o => o.Open).OrderBy(o => o.Id).Select(OrderMapper.ProjectExpression)`. **For EF Core with
NativeAOT, that composed shape is the one to use:** EF's query precompiler only sees a query whose whole chain is
written at the call site, so `mapper.Project(db.Orders)` is not precompiled (measured on EF Core 10), while
`.Select(OrderMapper.ProjectExpression)` is. A project that sets `PublishAot` and references EF Core gets `DWARF115`
on each projection method as the reminder. A `list.AsQueryable()` source skips the tree and runs a compiled delegate.

### Blittable fast-path (SIMD)

When `TSrc[]` and `TDst[]` have **provably identical memory layout** — both unmanaged, `Sequential`, same packing and
explicit `Size`, the same `[InlineArray]` length, every instance field in one declaration, and the same ordered field
names/types (including nested structs, down to 16 levels, and fixed-buffer lengths) — DwarfMapper skips the element loop and
reinterprets the whole block in one vectorized `MemoryMarshal.Cast` memmove. The storage need not be an array on both
sides: `List<T>` (and the interfaces that materialise to it), `ImmutableArray<T>`, enum arrays whose conversion is a
reinterpret, `Nullable<T>` pairs and span maps take the same copy. The proof **is** the guard: the copy
carries no runtime size check, because the same-bytes verdict is settled at generation time, and every shape the
proof cannot settle is refused there. This is where DwarfMapper beats a hand-written name-based copy, and it is
emitted **only when proven safe** — otherwise it falls back to the element loop, and `DWARF100` names the one
thing that kept the pair off the fast path. For layout-compatible types the proof can't confirm (differing field
names you know are positionally correct), opt in with `[Reinterpret("Member")]` — still memory-safe (the same
unmanaged + same-bytes proof, with only the name check waived), with the field correspondence as your assertion. A
bad `[Reinterpret]` target is `DWARF022`.

### Update-into-existing

Declare a two-parameter partial method to map onto an **existing** target instead of constructing a new one — the
target's identity is preserved (handy for updating tracked entities, pooled objects, or pre-allocated buffers):

<!-- snippet: update-into -->
```csharp
[DwarfMapper]
public partial class Mapper
{
    public partial void Update(ForgeOrderDto src, ForgeOrder dest); // mutates dest in place
}
```
<!-- endsnippet -->

Settable members are assigned from the source; the same completeness gate (`DWARF001`), conversions, `[MapProperty]`/
`[MapIgnore]` (on the method, or for the pair on the class), and hooks apply. Both parameters are null-guarded (loud `ArgumentNullException`). Nested members and
collections are **replaced** (mapped fresh / assigned), not merged, unless `[MapCollectionKey]` opts a `List<T>` member
into a merge by key. The target must be a reference type (a struct passed
by value couldn't observe the mutation). Recursion-capable nested members are depth-guarded as usual.

### Zero-alloc span mapping

Declare `void Map(ReadOnlySpan<S> src, Span<D> dst)` to map element-wise into a caller-provided buffer with no heap
allocation — ideal for hot paths over `stackalloc`/pooled memory:

<!-- snippet: span-map -->
```csharp
[DwarfMapper]
public partial class Mapper
{
    public partial void Map(ReadOnlySpan<int> src, Span<long> dst); // int -> long, widened per element
}
```
<!-- endsnippet -->

When the element pair is proven layout-identical (the same fast path as the array/list blit above), the body is one
`MemoryMarshal.Cast<S, D>(src).CopyTo(dst)` block copy; when it is one of the seven lossless primitive widenings
(`int → long`, `float → double`, `byte → ushort`, ...) it is the `Vector.Widen` loop the array and list shapes use;
otherwise each element runs through the full conversion pipeline (`dst[i] = convert(src[i])`). A pair that narrowly misses the block copy — byte-identical but for the field
names, say — gets `DWARF100` explaining exactly what to change. The destination must be a writable `Span<D>` (source
may be `Span<S>` or `ReadOnlySpan<S>`), and a destination smaller than the source throws `ArgumentException` — never a
silent truncation.

### Async streaming

Declare `IAsyncEnumerable<D> Map(IAsyncEnumerable<S> src)` to lazily transform an async sequence — the generator emits
an `async` iterator (`await foreach … yield return convert(item)`) that streams element-by-element without buffering,
preserving back-pressure:

<!-- snippet: async-stream -->
```csharp
[DwarfMapper]
public partial class Mapper
{
    public partial IAsyncEnumerable<OreDto> Map(IAsyncEnumerable<Ore> src);
}
```
<!-- endsnippet -->

Ideal for mapping a streamed data source (DB cursor, network stream) to DTOs without materializing the whole sequence.

### Reference handling & cycles

Recursive/self-referential types (`Node { Node? Next }`, a tree, mutually-recursive types) are detected at generator
time. Only the `(src,tgt)` pairs that can actually re-enter get the extra machinery — acyclic pairs stay zero-overhead.
A loop that runs through **your own code** (a converter or hook that calls the mapper again) is outside what the
generator can count; a mapper that has methods of its own checks the stack at each mapping method's entry, so that
loop ends in a catchable `InsufficientExecutionStackException` too.
The behaviour for shared references and cycles is controlled per mapper:

<!-- snippet: reference-cycles -->
```csharp
[DwarfMapper(OnCycle = OnCycleStrategy.SetNull)]
public partial class Mapper
{
    public partial DwarfDto ToDto(Dwarf d);
}
```
<!-- endsnippet -->

- **`ReferenceHandling = None`** (default): no identity tracking, zero allocation. Recursion-capable pairs carry a depth
  counter — a cycle (or an over-deep chain), whether through a **direct reference member or
  a `List<T>`/`Dictionary<K,V>` edge**, throws a loud, catchable `DwarfMappingDepthException` at `MaxDepth` (default 64,
  hard cap 1000) instead of a silent `StackOverflowException`. Non-recursive collections stay zero-overhead (no context
  threaded).
- **`ReferenceHandling = Preserve`**: a reference-identity map (register-before-populate) is threaded through the
  recursive pairs, reconstructing the **complete topology** — shared nodes, diamonds, and all cycles are relinked
  isomorphically; two distinct-but-value-equal records are never merged. A source object reached as two different target
  types (one `Customer` as a `CustomerDto` and as a `CustomerRef`) gets one target of each, shared wherever its type
  recurs, also when one of the two types derives from the other. A struct target is a value, so every reference gets an
  equal copy of it, and a member that names a method with `Use` gets what that method makes. One small dictionary per
  top-level `Map` call, shared by every mapping method that call leads to. An
  `IAsyncEnumerable` is read after the call that returned it, and has one of its own.
- **`OnCycle = SetNull`** (None mode only): breaks a reference cycle by **nulling the re-entrant back-edge** —
  equivalent to `System.Text.Json`'s `ReferenceHandler.IgnoreCycles`. A node already on the active mapping stack is not
  mapped again; the member pointing back to it becomes `null`, yielding a finite acyclic projection (handy for
  display/DTO shapes). Shared-but-acyclic nodes (diamonds) are still mapped on each path (duplicated) — only true
  ancestor cycles are nulled. The one shared `DwarfRefContext` is threaded through nested object, collection, and
  dictionary mappers alike, so a cycle routed through a **`List<T>` element or `Dictionary<K,V>` value** breaks the same
  way (the re-entrant element/value becomes `null`). Setting `OnCycle = SetNull` together with `Preserve` reports
  `DWARF037` (Preserve reconstructs cycles, so `OnCycle` has no effect).

### C# 15 unions

With the .NET 11 SDK, one union maps into another case by case — a `switch` over the source union's case types,
each case paired with a target case by an explicit arm, by the same type, or by the one declared method that maps it
(never by member names):

<!-- snippet: union-map -->
```csharp
[DwarfMapper]
public partial class PetMapper
{
    public partial PetDto ToDto(Pet pet); // a switch over Pet's cases

    public partial CatDto ToDto(Cat cat); // pairs the Cat case with CatDto

    public partial DogDto ToDto(Dog dog); // pairs the Dog case with DogDto
}
```
<!-- endsnippet -->

Union members, collections of unions, `Nullable<T>` unions and the empty union are covered in
[Map C# 15 unions](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/howto/map-unions.md); the runnable
examples are in [`samples/DwarfMapper.Unions`](https://github.com/GimliCZ/DwarfMapper.NET/tree/master/samples/DwarfMapper.Unions). An older compiler refuses every union pair with
`DWARF113`, naming what is missing.

---

## Resilience: the headline feature

### Completeness diagnostics

Unmapped destination members are a `DWARF` build error — always. Completeness is enforced **by construction**, not
merely by the diagnostic's severity: even a `.globalconfig` that silences the diagnostic would not ship an incomplete map — the
method body isn't generated, so the build still fails (with a rawer compiler error instead of the helpful `DWARF001`).
This is the compile-time replacement for the manual "did I wire everything up?" review.

### `[RoundTrip]` verification

> **Test-time only — not AOT-safe.** `[RoundTrip]` calls the **reflection-based** `DwarfMapper.Testing`
> package, so it runs in your **test** run, never in a shipped / AOT-published assembly, and is *not* part of
> the reflection-free / AOT-safe mapper. Reference `DwarfMapper.Testing` (not on nuget.org yet) from test
> projects only.

Tag the forward method with `[RoundTrip]`; the generator finds the inverse mapping method and emits a
`VerifyRoundTrip_<method>(seed, iterations)` that fuzzes inputs (seeded, reproducible), runs `Back(Forward(x))`, asserts
structural equality, and on mismatch throws an **informed dump**. One attribute replaces the fixtures you used to
maintain by hand — call it from a single test:

<!-- snippet: round-trip -->
```csharp
[DwarfMapper]
public partial class Mapper
{
    [RoundTrip] // emits VerifyRoundTrip_ToDto(seed, iterations)
    public partial LedgerDto ToDto(Ledger l);

    public partial Ledger FromDto(LedgerDto d); // the inverse it verifies against
}

public static class LedgerMapperTests
{
    // In a test project this is a [Fact]; the defaults are seed 12345 and 100 iterations.
    public static void LedgerRoundTrips() => new Mapper().VerifyRoundTrip_ToDto(seed: 7, iterations: 50);
}
```
<!-- endsnippet -->

Requires a reference to `DwarfMapper.Testing`; without it, `[RoundTrip]` is a no-op (no verifier is generated). No
inverse → `DWARF020`; ambiguous inverse → `DWARF021`.

### Informed dumps

When a round-trip check fails you get a **structural diff**, not "two objects differ somewhere": `RoundTrip.Verify`
throws a `RoundTripException` that walks the two graphs and reports the **member path** that diverged with its
**expected vs. actual** value, plus the replay **seed** so you can reproduce the exact failing input (
`ObjectFactoryV2.Create<T>(seed)` rebuilds it). See *Verifying maps today* below.

### Verifying maps today

`DwarfMapper.Testing` also exposes the verifier for a direct call (the package is not on nuget.org yet):

<!-- snippet: informed-dumps -->
```csharp
[DwarfMapper]
public partial class Mapper
{
    public partial CoinDto ToDto(Coin c);

    [MapIgnore(nameof(Coin.Mint))] // nothing to restore it from — stated, not forgotten
    public partial Coin FromDto(CoinDto d);
}

public static class CoinMapperTests
{
    // The ad-hoc form, for a pair without [RoundTrip]: throws RoundTripException naming Coin.Mint.
    public static void CoinRoundTrips()
    {
        var mapper = new Mapper();
        RoundTrip.Verify<Coin, CoinDto>(mapper.ToDto, mapper.FromDto, seed: 7, iterations: 20);
    }
}
```
<!-- endsnippet -->

On a mismatch it throws with a structural diff (the differing member's path, expected vs. actual, and the replay seed).
`ObjectFactoryV2.Create<T>(seed)` and `Fuzzer.Generate<T>(count, seed)` build seeded fixtures for your own tests. The
package is reflection-based and test-only — it is never AOT-published and does not affect the core library's
reflection-free guarantees. (Prefer `[RoundTrip]` above for the zero-boilerplate path; this direct call is for ad-hoc
verification.)

### Verifying an update-into map

A mapper pair is a *lens*: `Map` reads a view out of the source, `Update(source, destination)` writes one back.
`RoundTrip.Verify` checks the law the round-trip names (*PutGet*). `LensLaws` checks the two that are only
visible when the destination **already holds data**:

- `LensLaws.VerifyIdempotent<TSource, TDestination>(m.Update)` — *GetPut*: writing the same source twice equals
  writing it once.
- `LensLaws.VerifyLastWriteWins<TSource, TDestination>(m.Update)` — *PutPut*: writing two sources in sequence
  equals writing only the last.

The pre-existing destination is the point: update into a freshly constructed object and every member the mapper
leaves alone looks exactly like one it wrote correctly. A failure throws `LensLawException` naming the law and
carrying one seed that replays the whole case, through the published `LensLaws.DestinationSeedSalt` and
`LensLaws.SecondSourceSeedSalt`.

`VerifyLastWriteWins` is opt-in per mapper on purpose. *PutPut* requires the set of members written to be
independent of the source's **values**, which a mapper using `[MapNullSkip]` or `[MapProperty(When = ...)]` is
documented not to be — a member the first source wrote and the second skipped keeps the first source's value.
That is a real violation and the right behaviour for that endpoint, so assert the law only where you mean it.
`VerifyIdempotent` carries no such caveat and applies to conditional mappers too.

**Conformance sample.** On top of the generator/integration test suite,
[`samples/DwarfMapper.Conformance`](https://github.com/GimliCZ/DwarfMapper.NET/tree/master/samples/DwarfMapper.Conformance)
is a single runnable app that asserts the core features at run time — flat/rename/conversions, enum strategies,
nested/collections, projection, all three cycle strategies, `[MapTo]`, `[Flatten]`/`[FlattenGraph]`, `[Reinterpret]`,
hooks, `[ReverseMap]`, ambient registry, `[RoundTrip]` — plus adversarial "dirty paths" (null source →
`ArgumentNullException`, narrowing overflow → `OverflowException` with no silent truncation, bad parse →
`FormatException`, unguarded cycle → throw), with **87 runtime assertions** (a test keeps that figure equal to the
sample). CI runs it and fails if any assertion fails or the count drops.

---

## Security model

DwarfMapper treats mapping as an attack surface and a correctness surface at once:

- **Zero reflection / AOT- & trim-safe.** The shipped runtime library uses no reflective member access or runtime emit
  (its one runtime-type check is the ambient registry dispatching on `GetType()`); the optional
  `DwarfMapper.Testing` package (test projects only) is reflection-based. CI runs a NativeAOT + trimming build and fails
  on any reflection fallback.
- **Over-posting is a decision you can see.** Only members the generator resolved at build time are written, and an
  ambiguous match is a build error, never a silent guess. Matching by name still wires a same-named member, so where a
  DTO carries untrusted input onto an entity, set `AutoMatchMembers = false` (each written member must then be named, in
  nested objects too; `DWARF072`) — see [over-posting guidance](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/SECURITY.md#over-posting--mass-assignment-guidance-consumer-responsibility).
- **Proof-gated blit.** The bulk copy is emitted only behind a layout proof made at generation time, with no `unsafe`
  code; otherwise the generator emits ordinary assignments.
- **Completeness diagnostics.** No silent data loss in either direction.

### Supply chain (CRA-aligned)

Tagged releases are built and published to be independently verifiable. (The three 1.0.x release candidates on
nuget.org were pushed by hand before this pipeline existed and carry no SBOM or provenance; everything below applies
from the first tagged release, 1.1.0-rc.1.)

- **Deterministic, reproducible builds** (`Deterministic` + `ContinuousIntegrationBuild`) with SourceLink and embedded
  untracked sources.
- **Machine-readable SBOM** (CycloneDX) generated in CI and attached to every tagged release.
- **Keyless signing — no private key stored anywhere.** Releases are signed via GitHub's OIDC identity through
  Sigstore (`actions/attest-build-provenance`) and recorded in a public transparency log; authenticity = each artifact's
  **SHA-256 fingerprint** (`SHA256SUMS`) + the **git identity** that built it (verify with `gh attestation verify`).
- **Hardened CI**: all GitHub Actions pinned to commit SHAs; CodeQL, NativeAOT/trim gate, and coverage gate.

See [Verifying a release](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/RELEASING.md) for step-by-step
verification (fingerprint, provenance/identity, SBOM).

---

## Performance

- **Direct-assignment path:** identical codegen to the fastest source-gen mappers — the JIT floor.
- **Blittable fast-path:** a whole array, `List<T>`, `ImmutableArray<T>` or span of layout-identical unmanaged
  elements is copied whole-span via `MemoryMarshal.Cast<TSrc, TDest>` (and `Vector.Widen` for primitive widening) —
  whole collections only, not member-run coalescing.

### Transfer models as structs

The largest speed-up available to a mapped collection is not in the copy — it is in **where the copy lands**. A
collection of class elements allocates one heap object per element (allocation, zeroing, an object header, a write
barrier, eventual Gen1/Gen2 promotion); the same collection of `readonly record struct` elements is **one** allocation.
`DWARF103` finds the element types where that swap is safe, prints the size you would get, and the IDE lightbulb
performs the rewrite — the element type and every transfer model it inlines, transitively. `DWARF101` names a field
order that packs such a struct. The gain grows with the collection size, because what it removes is an allocation per
element; the measurements, their method and their limits are in
[PERFORMANCE](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/PERFORMANCE.md).

Every hazard of converting a class to a `readonly record struct` — aliasing, `default` for `null`, `Nullable<T>`
boxing, `CS1612`, value equality, `[JsonConstructor]`, EF Core — is tabulated under
[`DWARF103`](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/diagnostics.md#dwarf103), with the four that
the compiler does **not** catch marked as such.

---

## Packages

DwarfMapper ships one **`net10.0`** assembly, which a `net10.0` **or later** project references — .NET 11 is verified
in CI; net8/net9 projects cannot reference it. The one exception is the generator/code-fix assemblies
(see note below).

**Toolchain floor: .NET SDK 10.0.100 or newer (Roslyn 5.0+).** Roslyn refuses to load an analyzer compiled
against a *newer* compiler than the host (`CS9057`), so the package carries the generator twice: built against
`Microsoft.CodeAnalysis` 5.0.0 in `analyzers/dotnet/roslyn5.0/cs`, which every .NET 10 SDK loads, and against 5.12
in `analyzers/dotnet/roslyn5.12/cs`, which the .NET 11 SDK loads instead — the build that maps C# 15 unions. The SDK
picks exactly one; CI proves which from the packed package on each SDK. The floor is the .NET 10 line itself, not a
specific patch, and CI builds and tests the solution on the newest 10.0.1xx SDK to hold it. (The repo's own `global.json` pins one exact patch, but that is about reproducing *this* build byte-for-byte;
it is not a requirement on consumers.)

| Reference                                                   | Purpose                                                                                                                                                                                                                                                                                                                          | TFM       |
|-------------------------------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| **`DwarfMapper`**                                           | **Everything you need in one package** — the attributes + tiny abstractions (`lib/net10.0`) **and** the Roslyn source generator + IDE code fixes bundled in the analyzer slot. Zero runtime dependencies.                                                                                                                        | `net10.0`* |
| `DwarfMapper.Testing` *(optional — **test projects only**)* | Fixture builders, seeded property-based fuzzer, round-trip verifier, informed dumps. Add to **test** projects to enable `[RoundTrip]`. Not on nuget.org yet; without it, `[RoundTrip]` emits no verifier. **It is reflection-based — do not reference it from a shipped/AOT-published assembly** (there is no build-time guard; doing so reintroduces reflection and voids the AOT-safe guarantee). | `net10.0` |

```xml
<!-- one reference enables compile-time mapping + the IDE quick-fixes; no analyzer wiring -->
<PackageReference Include="DwarfMapper" Version="1.1.0-rc.1" />
```

\* The bundled generator/code-fix assemblies target `netstandard2.0` because Roslyn loads analyzers/source generators
*into the compiler host*, which only accepts `netstandard2.0` components. This is a hard requirement of the Roslyn
toolchain, not a runtime-support choice — the code it **generates** targets .NET 10 like everything else. They sit in
the package's analyzer folders, which the compiler loads and the app never does, so they never become a runtime
dependency of your app.

Tagged releases attach a CycloneDX SBOM, `SHA256SUMS`, and a keyless GitHub-identity provenance attestation (no
stored key) to the GitHub Release — see
[Verifying a release](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/RELEASING.md).

---

## Repository layout

```
DwarfMapper.NET.sln
src/
  DwarfMapper/               # attributes + abstractions
  DwarfMapper.Generator/     # incremental source generator + analyzers (built against Roslyn 5.0)
  DwarfMapper.Generator.Roslyn512/ # the same generator built against Roslyn 5.12, plus its union support
  DwarfMapper.CodeFixes/     # IDE code fixes, bundled in the package's analyzer slot
  DwarfMapper.DocTooling/    # renders the doc snippets, option tables + generated references
  DwarfMapper.Testing/       # fixtures, fuzzers, round-trip, informed dumps
  Shared/                    # DwarfLimits.cs — recursion bounds compiled into runtime and generator
tests/
  DwarfMapper.Generator.Tests/   # generator snapshot + behavior tests
  DwarfMapper.Generator.Roslyn512.Tests/ # the Roslyn 5.12 build: union mapping, and the golden corpus byte-identical
  DwarfMapper.IntegrationTests/  # end-to-end mapping integration tests
  DwarfMapper.Testing.Tests/     # DwarfMapper.Testing library unit tests
  DwarfMapper.CorpusTests/       # real-world mapping parity corpus
  DwarfMapper.CompilerTests/     # pinned corpus, differential-oracle + metamorphic compile tests
  DwarfMapper.ConsumerTests/     # consumer-shaped harness: multi-assembly, DI, runtime registry
  DwarfMapper.DifferentialTests/ # one payload through DwarfMapper, Mapperly + AutoMapper, member by member
  DwarfMapper.NegativeCases/     # what the build must refuse, and the message it must give
  Shared/                        # TestPopulations.cs — the one set of test population sizes
scripts/                     # housekeeping, gate checks, conformance gate, git hooks
conformance/                 # results/ — evidence files written by the conformance gate
benchmarks/
  DwarfMapper.Benchmarks/    # BenchmarkDotNet suite (vs hand-written + Mapperly/Mapster/AutoMapper)
  DwarfMapper.UnionBenchmarks/ # C# 15 union mapping (needs the .NET 11 SDK; not in the solution)
  comparison-probes/         # validation and hostile-shape probes against Mapperly and Mapster
  results/                   # the measurements the docs quote, indexed current vs superseded
samples/                     # see samples/README.md
  DwarfMapper.Gallery/       # runnable simple→advanced mapping examples — start here
  DwarfMapper.Unions/        # C# 15 union mapping, runnable (needs the .NET 11 SDK; not in the solution)
  DwarfMapper.AotSample/     # NativeAOT + trimming gate sample
  DwarfMapper.AotBench/      # NativeAOT benchmarking & stability harness
  DwarfMapper.Conformance/   # self-checking app over the core features + adversarial paths
docs/                        # user documentation: diagnostics, options, how-tos, comparison, security
Issues/, docs/superpowers/   # maintainers' records: task ledgers, design specs, plans (not user docs)
README.md
```

---

## License

**GNU General Public License v2.0 only** (`SPDX: GPL-2.0-only`).

DwarfMapper is free and open source, and it is **strong copyleft on purpose**. You may use, study, modify, and
redistribute it freely. But note what that means *for this kind of library specifically*:

> DwarfMapper is a **source generator** — it emits code directly into your assembly. Under GPLv2, software you build and
> distribute on top of it is a derivative work and must itself be released under GPLv2, with corresponding source made
> available to whoever you distribute it to.

In plain terms: **if you build on DwarfMapper and ship it, your project is GPLv2 too, and your users get the source.**
That is the point. The library stays free, and anyone who profits from it does so in the open, where its origin is
visible.

Caveats, stated honestly:

- **Two copyleft triggers — one settled, one not.** (1) *Settled (linking):* your product **redistributes and links the
  GPL-2.0 runtime library `DwarfMapper.dll`**, and generated maps call real runtime types from it (`DwarfRefContext`,
  `DwarfMapperRegistry`, `DwarfMappingDepthException`) — under the ordinary GPL linking reading this attaches copyleft
  on its own, independent of the next point. (2) *Unsettled (output):* whether the generator's *emitted source alone*
  would independently be a derivative work is genuinely contested and untested in court. Either way, shipping a
  closed-source binary that bundles the GPL runtime DLL is exactly the case this section warns about. This is guidance,
  not legal advice; if your use is commercially sensitive, get your own counsel rather than relying on this summary.
- **SaaS is not distribution.** A company running DwarfMapper inside a hosted service never ships binaries, so GPLv2
  does not compel them to publish source. (Closing that loophole would require AGPL — a deliberate choice we did *not*
  make.)
- **GPLv2-only**, not "v2 or later" — the version is fixed.
- GPLv2-only is incompatible with Apache-2.0 and GPLv3, which constrains what third-party code can be pulled in later.
  DwarfMapper has zero dependencies, so this is a non-issue today.

The full license text lives in [`LICENSE`](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/LICENSE). Every source
file carries an SPDX header (`// SPDX-License-Identifier: GPL-2.0-only`).

## Status

**Release candidate.** The generator, all documented attributes, and the testing toolkit are built and covered by
tests; APIs are stabilising, so install with the `--prerelease` flag. Changes per version are in the
[CHANGELOG](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/CHANGELOG.md). Tagged releases are built, tested,
attested (keyless, GitHub identity) and attached to a GitHub Release by CI; the nuget.org push is done by the
maintainer from those artifacts ([RELEASING](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/docs/RELEASING.md)).
Feedback on rough edges welcome.

The mutation and coverage badges at the top of this page are published by CI and read live, not committed numbers;
what they aggregate and which gates fail a build is described in
[CONTRIBUTING](https://github.com/GimliCZ/DwarfMapper.NET/blob/master/CONTRIBUTING.md#quality-gates).

## Name

Dwarves mine with precision and forge what they find. DwarfMapper mines your types at compile time and forges the
copies — small, exact, and unwilling to leave a seam unmapped.
