<!-- SPDX-License-Identifier: GPL-2.0-only -->
# Ambient cross-assembly maps (the global `IDwarfMapper`)

DwarfMapper normally generates a concrete mapper class per `[DwarfMapper]` host, and you reference it
directly — fully compile-checked, zero indirection. But sometimes a consumer needs a map declared in a
*different* assembly it does not (and should not) reference — the situation AutoMapper handled with one global
`IMapper`. DwarfMapper offers the same ergonomics with the **ambient registry**, but compile-time/codegen and
**zero-reflection (AOT-safe)**, and without giving up loud failure.

## Using it

Inject `IDwarfMapper` and call `Map<TDestination>(source)`:

<!-- snippet: ambient-facade -->
```csharp
public sealed class SettingsService(IDwarfMapper mapper)
{
    public CustomerSummary Summarise(Customer customer)
    {
        return mapper.Map<CustomerSummary>(customer);
    }
}
```
<!-- endsnippet -->

`IDwarfMapper` (`DwarfMapperFacade`) is registered for you by the generated `services.AddDwarfMappers()` — but that method is generated **only in an assembly that declares at least one mapper**, in that assembly's own namespace. A pure-consumer/composition-root assembly with no local `[GenerateMap]`/`[DwarfMapper]` must call a **referenced provider assembly's** `AddDwarfMappers()` (or register `DwarfMapper.DwarfMapperFacade.Instance` directly) to get `IDwarfMapper` into DI. You
do **not** declare the map in the consuming assembly — it is declared once, anywhere, with `[GenerateMap<S,T>]`.

## How it works

- Each assembly that declares an eligible stateless, public-typed map emits a `[ModuleInitializer]` that **self-registers** its stateless,
  public-typed `T Map(S)` maps into the process-wide `DwarfMapperRegistry` at load (a typed delegate +
  dictionary — no reflection), plus a `[assembly: DwarfProvidesMap(typeof(S), typeof(T))]` manifest.
- Consumption (`Map<TDest>(src)` call sites and `[UsesMap<S,T>]`) is recorded as
  `[assembly: DwarfRequiresMap(...)]`.
- Mark your composition root `[assembly: DwarfMapperValidationRoot]`. There — the one place that references the
  whole graph — DwarfMapper cross-checks every required pair against every provided pair and raises a
  **compile-time `DWARF061`** for anything unprovided — a missing cross-assembly map fails the **build**. Note
  this proves the reference *graph*: a provider's map only actually registers once its assembly loads (its
  `[ModuleInitializer]` runs), so with trimming or lazy-loaded plugins an `IDwarfMapper.Map<TDest>` call can
  still throw `DwarfMapMissingException` at runtime even though the build passed — the next bullet closes that gap.
- Run the generated `DwarfMap.Validate()` for a reflection-free runtime fail-fast: it throws
  **`DwarfMapValidationException`** listing every required ambient pair not registered in the process. It checks
  exactly the pairs the graph consumes, so a map used both directions is validated both ways automatically — no
  configuration. Three ways to invoke it:
  - **Explicit:** call `DwarfMapper.DwarfMap.Validate()` once at startup.
  - **DI (recommended):** `services.AddDwarfMappers().ValidateDwarfMaps();` — runs **synchronously at that
    call site** (during service registration). Chain it after every `AddDwarfMappers()` that loads a provider
    assembly, so their maps are registered first.
  - **Automatic:** `[assembly: DwarfMapperValidationRoot(AutoValidate = true)]` emits a `[ModuleInitializer]`
    that calls `Validate()` on load. Reliable for **trimmed / eagerly-referenced** providers; for a genuinely
    *lazy*-loaded plugin whose module initializer hasn't run yet, prefer the DI form or call `Validate()` after
    the plugin loads (an on-load call would false-positive).

## When to use which

| Situation | Use |
|---|---|
| Both types in this assembly (or a referenced one) | the concrete generated mapper / `order.ToOrderDto()` extension — fully compile-checked |
| Map declared in an assembly you don't reference | `IDwarfMapper.Map<TDest>(src)` (ambient) |
| You want the ambient call without injecting anything | `Dwarf.Map<TSrc, TDest>(src)` / `Dwarf.Map(src, existing)` — see below |
| Collections | `mapper.Map<ICollection<Dst>>(listOfSources)` — by default (`RegisterCollectionShapes = true`) each declared object map is also registered under the common collection shapes, so no separate collection pair is needed. With `RegisterCollectionShapes = false` the registry holds single-object maps only: project at the call site, `list.Select(mapper.Map<Dst>)` |

### `Dwarf.Map`: the ambient call, bound at compile time where possible

`Dwarf.Map<TSrc, TDest>(src)` resolves exactly like `IDwarfMapper.Map<TSrc, TDest>(src)` - the exact
`(TSrc, TDest)` pair first, then the runtime type - but it is static, so the generator can bind it. When the
project making the call also registers the pair (and, for a create map, no project it references provides the
same pair), the generator emits a C# interceptor that turns the call into a direct call on the generated mapper:
the same mapper instance and the same expression the ambient registration uses, without the registry lookup.
Every other call - a map from another assembly, a call inside a generic method whose types are type parameters -
runs through the registry at run time, as it always did.

- Nothing to configure: the package enables interceptors for its own `DwarfMapper.Generated` namespace, and only
  that one, through `build/DwarfMapper.targets`. A project that references `src/DwarfMapper` by *project* reference
  imports that file or states `InterceptorsNamespaces` itself; see
  [building from source](common-changes.md#change-1--reference-the-packages-target-net10).
- `IDwarfMapper` calls are never bound. An injected `IDwarfMapper` may be your own decorator or a test double, and
  binding the call statically would silently skip it.
- One case can differ from the registry: an update-into pair registered by two assemblies. Update maps carry no
  manifest, so the bound call uses the local map, while the registry uses whichever registered first.
  `DwarfMapperRegistry.IsUpdateAmbiguous(typeof(S), typeof(T))` reports that pair either way.

## Limits

- **Public types only** — internal types cannot be named by another assembly, so they are in-assembly only.
- **Stateless mappers only** — a mapper with constructor dependencies is not ambient-registered (`DWARF062`);
  inject it directly.
- **One provider per pair** — two assemblies providing the same `(S,T)` is `DWARF063` (the first wins). The
  check reads the manifests the root can see at compile time; a duplicate that only arrives at runtime (a
  lazy-loaded plugin the root never referenced) is still first-wins, in load order, and `DwarfMap.Validate()`
  checks presence, not uniqueness. If load-order independence matters there, ask
  `DwarfMapperRegistry.IsAmbiguous(typeof(S), typeof(T))` after the plugins have loaded.
- **Base-type resolution is a runtime fallback** — `DwarfMapperRegistry.Map` matches by the object's runtime
  type, then walks its base types, then the interfaces it implements (taken only when exactly one registered
  interface accepts the object). If only `Base→Dto` is registered and you call `Map<Dto>(derivedInstance)`,
  the **base map runs and members that exist only on the derived type are silently dropped** (the compile-time
  completeness gate can't see this). Register the derived pair, or use `[MapDerivedType]`, when derived-only
  data must survive. A validation root reports such a call as `DWARF061` where the argument's static type is the
  derived one; pass the value as the base type if the base's map is what you mean. Collections lose nothing by it,
  so a `List<Src>` counts as provided by the shapes of `Src`.

See also: [diagnostics](../diagnostics.md) `DWARF061`/`DWARF062`/`DWARF063`, and
[Runtime exceptions](../diagnostics.md#runtime-exceptions) for `DwarfMapMissingException`/`DwarfMapValidationException`.
