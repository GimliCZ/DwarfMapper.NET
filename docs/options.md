<!-- SPDX-License-Identifier: GPL-2.0-only -->
# DwarfMapper options cheat-sheet

The options of `[DwarfMapper(...)]`, `[DwarfMapperDefaults(...)]` and `[DwarfMapperOptions(...)]`, and the
attributes that configure a mapping on a mapper class. Class-level options go on `[DwarfMapper(...)]`; per-member
attributes go on the mapping method. Public types outside that scope — such as the registry and cross-assembly
attributes (`[MapTo]`, `[ProvidesMap]`, `[UsesMap]`, `[DwarfMapperValidationRoot]`) and `MapConfig<TSource, TTarget>`
— are listed in the generated [API reference](generated/api-reference.md); what each class-level option does at each
endpoint is in the [option support matrix](generated/option-support-matrix.md). Defaults are chosen so the out-of-the-box behaviour is the safe, strict one (completeness enforced, null/cycle throw by default).

Set a house style once for the whole assembly with `[assembly: DwarfMapperDefaults(...)]` — every mapper
inherits those values unless it sets its own. **Precedence: mapper > assembly defaults > built-in default.** `[MapTo]`
takes no options of its own; of these defaults it reads `AutoMatchMembers` and `NullCollections`.
The policy options layer (`CaseInsensitive`, `NameConvention`, `EnumStrategy`, `EnumStringSource`, `NullStrategy`, `NullCollections`,
`ImplicitConversions`, `RequiredMapping`, `AllowNonPublic`, `AutoNest`, `AutoMatchMembers`, `IgnoreObsoleteMembers`,
`SkipNullSourceMembers`, `RegisterCollectionShapes`); per-graph knobs (`MaxDepth`, `ReferenceHandling`, `OnCycle`) stay per-mapper.

## Class-level options — `[DwarfMapper(...)]`

<!-- table: class-options -->
| Option | Type | Default | What it does |
|---|---|---|---|
| `CaseInsensitive` | `bool` | `false` | Match member names ordinal-ignore-case. Ambiguity → `DWARF010`. |
| `NameConvention` | `NameConvention` | `Exact` | `Flexible` matches across `PascalCase` ↔ `camelCase` ↔ `snake_case` ↔ `UPPER_CASE`. Collision → `DWARF048`. |
| `EnumStrategy` | `EnumStrategy` | `ByName` | Enum↔enum mapping by member name (`ByName`) or underlying value (`ByValue`). Missing by-name member → `DWARF015`. For enum↔**string**, a member's `[EnumMember(Value="…")]` (else `[Description("…")]`, else its identifier) is used as the string form — so `InProgress` can serialize as `"in_progress"` with no custom converter. Non-`[Flags]` enums only. Switch that off with [`EnumStringSource`](#class-level-options--dwarfmapper) when the annotations are for display. |
| `NullStrategy` | `NullStrategy` | `Throw` | Nullable-value source → **non-nullable** target when null: `Throw`, or `SetDefault` (use the destination default). It governs that case only: when the target **can hold the null** — a `Nullable<T>` or a nullable-annotated reference — the null is *lifted* (null in, null out) regardless of this setting, including across a nested pair whose two sides are declared with different kinds, and per element of a mapped collection or dictionary. The same lift holds through `Project`: an `IQueryable` projection cannot express `NullStrategy` at all, so a nullable source into a target that cannot hold the null is refused at build time with `DWARF028` rather than answered differently from `Map`. A collection that is a struct (`ImmutableArray<T>?`) is a collection first: `NullCollections` answers for its null. |
| `NullCollections` | `NullCollectionStrategy` | `AsEmpty` | Null source collection → `AsEmpty` (never throws) or `AsNull` (propagates null **only** when the target member is nullable — a nullable reference or a nullable value-type collection like `ImmutableArray<T>?`; a non-nullable target silently degrades to `AsEmpty`). A target written `ImmutableArray<T>?` keeps the null in either mode. The source may be a struct as well, `ImmutableArray<T>?` or a nullable collection of your own. An `ImmutableArray<T>` nobody has set (`default`, which is how a JSON body leaves a member it does not mention) counts as null. The same answer holds through `Project`, degrade included: the projection emits `__s.M == null ? new List<T>() : …` (or `Array.Empty<T>()` / `Enumerable.Empty<T>()`, per target kind) rather than answering differently from `Map`. One bound: the projection guards only a source member that **may** be null (nullable-annotated, nullable-oblivious or a nullable struct), so a member declared non-nullable that is null anyway throws from `Project` where `Map` returns empty, and so does an `ImmutableArray<T>` nobody has set — guarding unconditionally would put a null check into every correctly-annotated query for input that violates its own annotation. |
| `AutoNest` | `bool` | `true` | Auto-synthesize a private mapper for a nested `(S,T)` pair with no declared method. `false` requires explicit declarations. |
| `SkipNullSourceMembers` | `bool` | `false` | A null source member never overwrites the destination's default: emits `if (src.X is not null) dst.X = …;` for nullable-source, post-construction-settable members. The equivalent of AutoMapper's `ForAllMembers(o => o.Condition((_,_,src) => src != null))`. An `ImmutableArray<T>` nobody has set counts as null here too (`if (src.X is { IsDefault: false }) …`). Other non-nullable value-type sources and `required`/`init`-only targets are unaffected, and so is a member with its own `[MapProperty(NullSubstitute = …)]`, whose substitute decides. **Narrow it to one pair or one method with [`[MapNullSkip]`](#mapnullskip--patch-merge-for-one-pair-or-one-method).** |
| `AllowNonPublic` | `bool` | `false` | Opt in to using non-public but reachable **constructors AND members** — an `internal`/`protected internal` ctor, getter, or setter in the same assembly or one exposed via `[InternalsVisibleTo]`. `private`/`protected` are never usable (the generated code could not compile). Off by default: an internal ctor/accessor is non-public on purpose, so reaching it from a mapper should be a deliberate, stated choice. |
| `ReferenceHandling` | `ReferenceHandlingStrategy` | `None` | `None` (depth-guarded, zero alloc) or `Preserve` (full topology reconstruction). |
| `OnCycle` | `OnCycleStrategy` | `Throw` | In `None` mode: `Throw` (catchable depth exception) or `SetNull` (break cycles ≡ `System.Text.Json` IgnoreCycles). Ignored under `Preserve` → `DWARF037`. |
| `MaxDepth` | `int` | `64` | Depth bound for recursion-capable pairs; throws `DwarfMappingDepthException` instead of a silent `StackOverflowException`. Hard cap `1000`. |
| `ImplicitConversions` | `bool` | `true` | `true`: non-lossless conversions are applied but surface `DWARF038` (a Warning for the lossy kinds — numeric narrowing/sign-change, `string ↔ T` parse/format and cross-category numeric; Info for a user-defined explicit operator). `false`: they become build errors (Mapperly-strict). **The same answer at every endpoint, `Project` included**: a lossy conversion that is nonetheless implicit in C# (`long → double`) is reported from the projection too, and at the same severity, so the option decides whether the build breaks rather than which method you happened to call. A `Nullable<>` wrapper changes nothing — `long? → double?` is the same question as `long → double`, and same-category widening (`int → long`, wrapped or not) stays silent because it loses nothing. |
| `RequiredMapping` | `RequiredMappingStrategy` | `Target` | `Target`: every destination member must be mapped. `Both`: also require every source member to be read (`DWARF039`), by each map the mapper declares and by the maps of its elements or arms. |
| `GenerateExtensions` | `bool` | `true` | Emit `source.ToTarget()` convenience extension methods (namespace `DwarfMapper.Extensions`). `false` suppresses them for this mapper. |
| `AutoMatchMembers` | `bool` | `true` | `false` = explicit-only (trust-boundary guard): nothing is wired by name, every member needs `[MapProperty]`/`[MapValue]` or `[MapIgnore]`, and a would-be auto-match raises `DWARF072`. It holds for every object the mapper makes; for one of a pair that no method maps, the directive stands on the class and names the pair (`[MapProperty<S, T>]`, `[MapIgnore<T>]`). Stops an untrusted same-named field (e.g. `IsAdmin`) over-posting onto a protected member. |
| `IgnoreObsoleteMembers` | `bool` | `false` | Drop `[Obsolete]` members from mapping: an obsolete destination is neither required nor auto-populated, an obsolete source needn't be consumed (no `DWARF039`). An explicit `[MapProperty]`/`[MapValue]` still opts a specific one back in, and so does a path into the member. A constructor parameter that sets one is left to its default; a member C# cannot leave out, a `required` one or one whose parameter has no default, is `DWARF079`. A member declared `new` is judged by itself and not by the one it hides, an `override` with the one it overrides. |
| `RegisterCollectionShapes` | `bool` | `true` | Also register each declared object map into the ambient registry under the common **collection shapes**, so `IDwarfMapper.Map<ICollection<TTarget>>(listOfSources)` resolves without declaring a separate collection pair. Emitted at compile time — no reflection, no runtime synthesis. Six rows per pair, all keyed on `IEnumerable<TSource>`, so a `List`, an array, a `HashSet` and a lazy LINQ iterator are served by one entry. `false` keeps the table minimal for a mapper never reached through the facade over a collection. |
| `EnumStringSource` | `EnumStringSource` | `Attribute` | Which text an enum member maps to and from when the other side is a `string`. `Attribute` (default): `[EnumMember(Value="…")]`, else `[Description("…")]`, else the identifier — so `InProgress` ↔ `"in_progress"` with no converter. `Identifier`: always the C# member name, exactly as `Enum.ToString()`/`Enum.Parse` use it. **The one-line answer to `DWARF083`**: `[Description]` is overwhelmingly a *display* annotation, and under the default it silently becomes the *persistence* format — a store full of `"NextDay"` starts receiving `"Next-Day"`. Applies to both directions and to `[assembly: DwarfMapperDefaults]`. Non-`[Flags]` enums only (a `[Flags]` string form is the comma-joined list `Enum.ToString` builds from identifiers, so the two settings agree). |
<!-- endtable -->

> **`CaseInsensitive` and `NameConvention` interact** — they both govern how member names are matched, so set
> one or the other. `NameConvention.Exact` honours `CaseInsensitive` (`Exact` + `CaseInsensitive=true` =
> ordinal-ignore-case). `NameConvention.Flexible` already normalizes case for auto-matching, so `CaseInsensitive`
> is largely redundant under it (it still applies to `[Flatten]` leaves). Prefer `Exact` (optionally with
> `CaseInsensitive`) **or** `Flexible`, not surprising combinations of both.

### Strategy enum values

| Enum | Values |
|---|---|
| `EnumStrategy` | `ByName` (default), `ByValue` |
| `EnumStringSource` | `Attribute` (default), `Identifier` |
| `NullStrategy` | `Throw` (default), `SetDefault` |
| `NullCollectionStrategy` | `AsEmpty` (default), `AsNull` |
| `ReferenceHandlingStrategy` | `None` (default), `Preserve` |
| `OnCycleStrategy` | `Throw` (default), `SetNull` |
| `RequiredMappingStrategy` | `Target` (default), `Both` |
| `NameConvention` | `Exact` (default), `Flexible` |

All of these live in the single `DwarfMapper` namespace — one `using DwarfMapper;` brings in every attribute,
enum, and `DwarfMappingDepthException`.

## Assembly-level options — `[assembly: DwarfMapperOptions(...)]`

<!-- table: assembly-options -->
| Option | Type | Default | What it does |
|---|---|---|---|
| `PublicExtensions` | `bool` | `false` | Emit generated convenience extensions as **`public`** (cross-assembly) for pairs whose source and target types are both public — pairs involving a non-public type stay assembly-internal for safety. **Governs BOTH extension emitters:** the aggregate facade in `DwarfMapper.Extensions` *and* the `[MapTo]` registry's per-source `__DwarfRegistry_<Source>` class. A library that ships `[MapTo]` types for another assembly to consume **must** set this, because `source.MapTo<TTarget>()` is the only way to invoke a registry map — there is no mapper instance to fall back on. The opt-in for the layered "mappers in a library, consumed elsewhere" layout. |
<!-- endtable -->

## Per-member / per-method attributes

Put these on the mapping method (or the class, where noted).

What stands on a method is about the object that the method maps. An object that it hands to another map goes by the
directives that name its pair, or by what stands on a method declared for the pair: an element of a collection, a span or
an async stream, an arm of a `[MapDerivedType]` of another pair, a case of a union. A directive that does not reach such an
object is reported: [`DWARF090`](diagnostics.md#dwarf090), or [`DWARF092`](diagnostics.md#dwarf092) for one that is not read
there at all.

> **`nameof` vs string literals:** use `nameof(Type.Member)` for plain member names (refactor-safe). Dotted
> paths (`"Customer.Name"`, `"Address.City"`) and constructor-parameter names must be **string literals** —
> `nameof` can't express a path or a parameter name — so mixing the two styles in one attribute is normal.

| Attribute | Use |
|---|---|
| `[MapProperty(src, tgt)]` | Rename. `src`/`tgt` may be dotted paths (deep read / single-level unflatten). |
| `[MapProperty(src, tgt, Use = nameof(M))]` | Custom conversion via a named method (`M(srcType) → tgtType`). |
| `[MapProperty(src, tgt, NullSubstitute = v)]` | Emit `src ?? v` for a nullable source, a constructor's argument included. |
| `[MapProperty(src, tgt, When = nameof(P))]` | Guard the assignment with `bool P(S)`. A member that is set while the object is built (by a constructor, `init`-only, `required`) has no assignment to guard: `DWARF050`. |
| `[MapProperty(src, tgt, AllowNull = true)]` | State that the destination member may receive a `null` from a nullable source although its type forbids one. The generated assignment does not change and `DWARF070` is not reported for the member. Stated on a member that no null can reach → `DWARF116`. |
| `[MapProperty(src, tgt, When = nameof(P), KeepDefault = true)]` | State that the member keeping its default when `When` is false is intended, so `DWARF066` is not reported. The generated code does not change. Meaningful only beside `When` on a map that creates its destination; anywhere it accepts nothing → `DWARF116`. |
| `[MapProperty(src, tgt, StringFormat = "F2")]` | Format an `IFormattable` source into a `string` member: `src.ToString("F2", InvariantCulture)`. Non-string target / non-formattable source / with `Use=` → `DWARF073`. |
| `[MapValue(tgt, "const")]` / `[MapValue(tgt, Use = nameof(M))]` | Constant or computed (parameterless `M`) value for a source-less member. |
| `[MapCollectionKey("Items", "Id")]` | **Update-into only.** Merge a `List<T>` member by key instead of replacing it: matched keys update the slot, new keys are added, unmatched existing elements are kept. A null source list leaves the destination list as it is, which is also what a null skip (`SkipNullSourceMembers`, `[MapNullSkip]`) asks; a `When` predicate decides whether the merge runs at all. The element type must be the same on both sides. Out of scope → `DWARF074`. |
| `[MapIgnore("Member")]` | Intentionally drop a destination member (suppresses `DWARF001`). Method-level for the object the method is called with, mapped as the method's own pair of types, or class-level for every pair the class declares, by any mapping method, a query included, or a `[GenerateMap]`, also where a map or a query meets that pair as a member, an element or a dictionary value, or a `[FlattenGraph]` as a node. A nested, element or node pair, or an arm of a `[MapDerivedType]`, that nothing else declares takes the pair-scoped form below: an ignore that names a member of such an object and does not reach it → `DWARF090`. Names nothing → `DWARF095`. |
| `[MapIgnoreSource("Member")]` | Source-side mirror (under `RequiredMapping = Both`). |
| `[MapProperty<TSource, TTarget>(src, tgt)]` | **Class-level, pair-scoped** rename/convert (`Use`/`NullSubstitute`/`When` too). Configures a `[GenerateMap]` pair — or an auto-synthesized nested/collection-element pair — with **no partial method**, an update-into of the pair, `void Put(TSource s, TTarget t)`, and a query over it. What a method says of the same member holds over it, whichever directive says it. Matches nothing → `DWARF056`. |
| `[MapIgnore<TTarget>("Member")]` | **Class-level, pair-scoped** ignore (suppresses `DWARF001`) for any pair targeting `TTarget`, an update-into, a query and a node of a `[FlattenGraph]` included. It names no source: a map whose source has the member leaves it out as well, and nothing reports that. For the maps of one source alone, write `[MapIgnore("Member")]` on the method of that map; a `[GenerateMap]` pair is declared as a `partial` method for it. A method that maps the member all the same is refused → `DWARF012`. Matches nothing → `DWARF056`. |
| `[MapValue<TTarget>(tgt, const)]` / `[MapValue<TTarget>(tgt) { Use = … }]` | **Class-level, pair-scoped** constant/computed value for a source-less member of `TTarget`. Lets a `[GenerateMap]` pair be completed with no method. What a method says of the same member holds over it. Matches nothing → `DWARF056`. |
| `[MapConstructor<TSource, TTarget>(nameof(Factory))]` | **Class-level, pair-scoped** `ConstructUsing`: names a factory `TTarget Factory(TSource)` on the mapper; settable members are then filled from source. Invalid factory → `DWARF059`; matches nothing → `DWARF056`. |
| `[MapNullSkip<TSource, TTarget>]` / `[MapNullSkip<TSource, TTarget>(false)]` | **Class-level, pair-scoped** `SkipNullSourceMembers` for that one pair, overriding the mapper and assembly setting. Matches nothing → `DWARF056`. |
| `[MapNullSkip]` / `[MapNullSkip(false)]` | **Method-level** `SkipNullSourceMembers` for the object that the method maps. |
| `[RestatesBase<TSource, TTarget>]` / `[RestatesBase<TSource, TTarget>(Overrides = [...])]` | **Class-level.** Declares that the derived `(TSource → TTarget)` pair restates the configuration of the pair for their base types (inferred from the type hierarchy, on the same mapper). Changes no emitted code: the two pairs' resolved mappings are compared member by member, whether a map assigns the member or a constructor takes it, and a member the base configures explicitly (a `[MapIgnore]` included) but the derived pair treats differently → `DWARF085`. `Overrides` lists destination members configured differently on purpose. No base pair declared, two equally close, or one that only dispatches (`[MapDerivedType]`) → `DWARF084`. |
| `[GenerateWrapperMap(typeof(W<>))]` | **Class-level, opt-in.** For every `[GenerateMap<A, B>]` on the same class, also synthesize the closed wrapper map `W<A> → W<B>` (`Result<T>`, `Page<T>`, `Envelope<T>`, …). Closed instantiations only. `W` must have exactly one type parameter and a single payload member of that parameter's type; a wrapper that does not qualify → `DWARF067`. |
| `[MapClone]` | **Method-level.** State that the method's source and destination are the same type on purpose (a clone), so `DWARF076` is not reported for it. The generated method does not change: a member-by-member copy in which a nested object is the same instance in both, while a collection or array member is copied into a new one. On a method that is not a same-type create map → `DWARF116`. |
| `[Flatten("Root")]` | Pull a complex member's sub-members up to same-named destination members. |
| `[FlattenGraph(...)]` | Collapse an object graph to a flat collection. A node leaves out what is ignored for its pair; a `[MapProperty]` or `[MapValue]` for the pair does not reach it. |
| `[MapDerivedType<TDerivedSrc, TDerivedDst>]` | Polymorphic dispatch arm on a base-type method. |
| `[ReverseMap]` | Inherit inverted simple renames onto a declared inverse method, for the members that neither the method nor the class speaks of. |
| `[RoundTrip]` | Emit a fuzz-driven round-trip verifier (needs `DwarfMapper.Testing`, not on nuget.org yet; without it no verifier is emitted). |
| `[BeforeMap]` / `[AfterMap]` | Lifecycle hooks (validate the source / fill computed or ignored members). A hook that is passed over because a map of the object's base type takes the object → `DWARF123`. |
| `[Reinterpret("Member")]` | Force the blittable/SIMD bulk-copy fast-path on an array member, for element types laid out the same whose field names differ. Like `[MapShare]` and `[MapDenseEnumKeys]` below, it holds wherever the member's value comes from (its source member, a `[MapProperty]` that only renames, a flattened member, a mapping parameter) and whoever sets the member, a constructor included; a member that cannot be filled that way is an error → `DWARF022`. |
| `[MapShare("Member")]` | **Share the source reference** for that member instead of copying it — for a shape the automatic immutability proof cannot see through (an interface such as `IReadOnlyList<T>`, an unsealed class, a type from an assembly the proof cannot follow). You usually do **not** need this: a provably immutable member is shared automatically, with no attribute. Provably MUTABLE (a settable member, a writable field, an array anywhere in the reachable graph) → `DWARF104`, in this mode too: no assertion makes a settable member unsettable. Read at the create-map and update-into endpoints; on a query → `DWARF092`, on a method that hands the objects to another map → `DWARF090`. |
| `[MapDenseEnumKeys("Member")]` / `[MapDenseEnumKeys("Member", Offset = n)]` | Fill an `[InlineArray]` destination member from an enum-keyed dictionary **by index** — one slot per declared enum member, so the entries live inside the destination object and the dictionary is never built. `Offset` shifts a non-zero-based enum onto slot 0. A key that would index outside the array → `DWARF105`. Read at the create-map and update-into endpoints (the two that resolve members one at a time); written elsewhere → `DWARF092`. |
| `[AutoNest(false)]` | Disable auto-nesting for a single method even when the class enables it. |
| `[DwarfMapperConstructor]` | Disambiguate which constructor to use on an immutable target. |

## How a method becomes a converter

Three routes, in precedence order. Only the first two are explicit, and the third is worth understanding
because it acts at a distance.

1. **Named** — `[MapProperty(src, tgt, Use = nameof(M))]`. `M` converts that one member and nothing else.
2. **Pair factory** — `[MapConstructor<S,T>(nameof(F))]`. `F` constructs that pair's target and nothing else.
3. **Adopted by signature** — any method on the mapper whose signature converts `S` to `T` is used
   automatically wherever that conversion is needed. The one exception is a collection the generator can map element by
   element: a method for the **whole** of it is used where it is named, and only there.

Route 3 is a deliberate feature: it is the replacement for AutoMapper's `ConvertUsing` /
`ITypeConverter<S,D>`, and it is why a plain `Dst Convert(Src s)` on the mapper simply works with no
attribute. Two consequences follow from it, and both are enforced:

- **A method dedicated by route 1 or 2 is withheld from route 3.** Naming a converter for a member states
  that it belongs to that member; it is not an offer to convert every pair of those types. The reservation is
  **mapper-wide**, not per-method — a sibling method that declares no `Use=` of its own does not get to
  borrow one. Of overloads, the one closest to the member's type is dedicated, as in a call written by hand; another
  method of the same name stays on offer.
  A **mapping** method dedicated this way still maps by its own directives what it finds of its own types inside the
  object it is given, and only there. What another mapping method takes over on the way is mapped by that one, with all
  that is in it; a directive written for the pair on the mapper class (`[MapIgnore<TTarget>("…")]`) holds there too.
  (Under `ReferenceHandling = Preserve`, a mapper in which one call would map such objects in two ways, to different
  values, is `DWARF032`.)
- **Of several matching methods the one for exactly the two types goes first**, as it does in a call written by hand,
  and wherever it stands in the class. Where none is, or two are, it is a build error (`DWARF013`), never an arbitrary
  choice: picking one would make the mapping depend on declaration order.
- **A null goes only to a method that says it takes one.** For an `int?`, a `string?` or an object that may be null, that is
  a method of yours whose parameter is a `Nullable<T>` or a reference with a `?`. Where there is none, the value goes to the
  method that fits it, and a null stays one where the member can hold it, or is what `NullStrategy` says. Where the value
  itself needs no conversion (`int?` to `int`) only a method for exactly the `int?` is asked. What a method gives may be
  optional as well: `int? Read(string)` converts a `string` to an `int?`, and goes before `int Parse(string)` there.

**The method that is chosen is the one that is called.** A converter takes the value and nothing more, and gives something
back. Another method of its name can be closer to the value in C#'s eyes and still be no converter for it: one that is
dedicated elsewhere, gives something else or nothing, or has a further parameter, even an optional one. So where a name is
shared, the generated call says which method it means: `Conv((Shape)(s.Outline))`.

**A list, array, set or dictionary goes by its elements.** `List<Dto> MapMany(IEnumerable<Order> all) =>
all.Select(Map).ToList()` has the signature of a converter and is a convenience for the callers of the mapper. Called for a
member, it would have the mapper call itself through your code, outside what cuts a cycle, shares an object and turns a
null list into an empty one. So the elements are mapped one by one, with route 3 open to each of them, and `DWARF106`
(Info) names the method that was passed over. Name it with `Use` where it is meant. A target that only a method can make
(`string` to `List<string>`, a `SortedSet<T>`) takes route 3 as a single value does.

A class that hosts its own maps (`[GenerateMap]` on a DTO) offers its methods by the same three routes. Its mapper is
another class, `<Host>Mapper`, so a method it uses has to be `static` and at least `internal`. One that a map needs and
that is not is an error (`DWARF122`), never passed over.

> **Why this is spelled out.** Both rules exist because their absence produced silent data loss in a real
> migration: a `string BuildDocumentId(Guid)` written for one member was also serving a plain `Guid`→`string`
> member on the same type, and a `[MapConstructor]` factory was adopted as a collection's element converter,
> mapping the whole collection to blanks. Both behind green builds. The behaviour is now pinned by
> `ConverterAdoptionPolicyTests`.

A converter may call the mapper again (`Rest(n) => Map(n)`). The depth guard does not count that loop - it is
your code, not generated code - so each mapping method of a mapper with a method body of its own checks the stack on
entry, and an input too deep for it ends in `InsufficientExecutionStackException` rather than a stack overflow.

Adding an unrelated helper to a mapper class can therefore change existing maps, if its signature happens to
fit a conversion nothing else provides. That is the cost of the convenience; the reservation rules bound it
to methods you have not already dedicated elsewhere.

## `[MapNullSkip]` — patch-merge for one pair or one method

`SkipNullSourceMembers` is a **policy** option: it applies to every map on the mapper (or, via
`[DwarfMapperDefaults]`, every mapper in the assembly). That is the right default — one statement of intent
reads better than the same attribute repeated per pair.

But a mapper often has genuinely both kinds of map: a **replace** map where a `null` means *"clear this"*, and
a **patch** map where a `null` means *"leave this alone"*. `[MapNullSkip]` narrows the option to a single pair
or method so those can live together:

<!-- fence-exempt: contrasts two methods on ONE class to make the scoping point; no single sample file holds both -->
```csharp
[DwarfMapper]
public partial class SettingsMappers
{
    // Full replace: a null in the DTO clears the destination member.
    public partial void Replace(SettingsDto src, Settings dst);

    // Patch-merge: a null in the DTO leaves the destination member alone.
    [MapNullSkip]
    public partial void Patch(SettingsDto src, Settings dst);
}
```

`[MapNullSkip(false)]` carves one map out of a class that enables the option, and
`[MapNullSkip<TSource, TTarget>]` does the same for one pair, wherever the mapper maps it: a method, a `[GenerateMap]`, a
nested object or the elements of a collection. One that names a pair nothing maps is `DWARF056`.

> **Why it exists.** AutoMapper's `ForAllMembers(o => o.Condition((_,_,src) => src != null))` was configured
> **per map**. Translating a profile that mixed both kinds therefore meant splitting it across two mapper
> classes purely to carry one boolean — and that split had a real consequence: a nested pair reached from both
> classes was synthesized twice, once guarded and once not, silently.

## See also

- [`../README.md`](../README.md) — prose reference with examples for most options.
- [`generated/api-reference.md`](generated/api-reference.md) — every public type and member, from the XML docs.
- [`generated/option-support-matrix.md`](generated/option-support-matrix.md) — what each class-level option does at
  each endpoint, measured.
- [`diagnostics.md`](diagnostics.md) — every `DWARF…` diagnostic, what triggers it, and how to fix it.
- [`MIGRATION.md`](MIGRATION.md) — how each AutoMapper / Mapster / Mapperly option maps to the above.
- [`howto/`](howto/) — task-oriented migration walkthroughs.
