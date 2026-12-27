<!-- SPDX-License-Identifier: GPL-2.0-only -->
# DwarfMapper diagnostics reference

> Machine-generated companions: [diagnostics index](generated/diagnostics-index.md)
> (every id, severity and title, rendered from the descriptors), the
> [API reference](generated/api-reference.md) (the public surface, from the assembly and its XML
> summaries), and the [option support matrix](generated/option-support-matrix.md) (what each
> `[DwarfMapper]` option actually does at each endpoint, measured by compiling with and
> without it). All three are rendered from the code and checked against it, so they cannot drift.

Every DwarfMapper diagnostic (`DWARF001`–`DWARF125`) is listed here with what triggers it and how to
fix it. The IDE "learn more" link on each `DWARFnnn` diagnostic points at the matching `#dwarfNNN` anchor below;
the `[MapTo]` registry's `DWARFRnn` ids carry no link and are described in the
[registry table](#registry-diagnostics-mapto).
These are **compile-time**; for what a generated mapper can throw **at runtime**, see
[Runtime exceptions](#runtime-exceptions) at the bottom.

## How severities and suppression work

| Severity | Meaning | Can I turn it off? |
|---|---|---|
| **Error** | The mapping is incomplete or the configuration is invalid — the build fails. | Resolve it (often a one-line `[MapIgnore]`/`[MapProperty]`/`[MapValue]`). A `.globalconfig` can change how it is reported, but where the error stopped a mapper or method from being generated, it is still not generated and the build fails with a compiler error such as `CS8795` instead. |
| **Warning** | The configuration compiles but something was skipped or won't behave as you might expect. | `dotnet_diagnostic.DWARFxxx.severity = none` in a `.globalconfig` (project-wide), or the per-site statement its entry names. |
| **Info / suggestion** | Visible in the IDE, never build-breaking — surfaces a footgun without forcing a change. | Suppress, or escalate to `error`, in a `.globalconfig`. |

The headline rule, **`DWARF001` (completeness)**, is enforced **by construction**: you *can* set its severity in a `.globalconfig`, but that doesn't ship an incomplete map — the method body isn't generated, so the build still fails (with a rawer compiler error instead of the helpful `DWARF001`). See
[`CORRECTNESS.md`](CORRECTNESS.md). The same holds for any error that stops generation. Every id's severity is set - suppressed or escalated - through a **`.globalconfig`** - a file with `is_global = true`,
which the SDK picks up from the project directory - and **not** through `.editorconfig`, whose per-file
severities never reach a DwarfMapper diagnostic: DwarfMapper reports at a location the compiler does not tie
to a source file, and per-file severities apply only to diagnostics that are. E.g.:

```ini
# .globalconfig — make an opt-in suggestion strict, or silence a known-safe one
is_global = true
dotnet_diagnostic.DWARF039.severity = error   # only fires under [DwarfMapper(RequiredMapping = Both)]; escalates its Info to Error
dotnet_diagnostic.DWARF044.severity = none    # I accept the nullable-path risk here
```

### `#pragma warning disable` does **not** work for any `DWARF…` id

This is the one suppression mechanism that is unavailable, and it is worth stating plainly because it is the
first thing most people reach for:

<!-- fence-exempt: demonstrates a suppression that does NOT work; a compiling sample cannot express "has no effect" -->
```csharp
#pragma warning disable DWARF076   // has no effect — the diagnostic is still reported
```

Pragmas are applied by the **compiler's** diagnostic filtering, and diagnostics reported by a *source
generator* never pass through it. That is a Roslyn platform limitation, not something DwarfMapper can honour,
and it applies uniformly to every id in this file.

So the suppression options are:

| Scope | Mechanism | Availability |
|---|---|---|
| One member or method | the statement of intent the id's entry names - `[MapProperty(AllowNull = true)]` for `DWARF070` and `DWARFR15`, `[MapClone]` for `DWARF076`, `[MapProperty(When = …, KeepDefault = true)]` for `DWARF066` | the ids whose entry names one; a statement that matches nothing is [`DWARF116`](#dwarf116) |
| Whole project | `dotnet_diagnostic.DWARFxxx.severity = none` in a `.globalconfig` (`is_global = true`) | **every** id |
| Whole project, by the compiler | `<NoWarn>` | every id too - but never the advice: a `.globalconfig` does the same, can also escalate, and leaves the per-site statements as the place a single accepted risk is written |
| Whole project, per file | the same line under `[*.cs]` in an `.editorconfig` | **never** - DwarfMapper reports at a location the compiler does not tie to the source file, so per-file severities do not reach it |
| One mapper class, in the file | `[SuppressMessage("DwarfMapper", "DWARFxxx:…")]` on the mapper | `DWARF076` and `DWARF108`; see the note below |
| One line | `#pragma warning disable` | **never** — see above |

`[SuppressMessage]` is an ordinary attribute the generator can read, so it *can* be honoured where the
diagnostic is reported against a symbol the generator has in hand. It is wired for `DWARF076`, whose whole
point is acknowledging a deliberate same-type clone, and for `DWARF108`. Ids reported against a *member* rather than the class
mostly have a better in-place answer already — `[MapIgnore]`, `[MapValue]`, `[MapProperty]` — which states
*what you meant* rather than merely silencing the message.

`DWARF004`, `DWARF006`, `DWARF019`, `DWARF029`, `DWARF077` and `DWARF102` are retired/reserved ids and are never emitted.

The `[MapTo]` registry front door emits a **separate** `DWARFR01`–`DWARFR18` family — see
[Registry diagnostics](#registry-diagnostics-mapto) just below.

### Adopting incrementally (the strictness valve)

DwarfMapper is strict by default so that a mapping decision you didn't make is a build-time signal, not a
runtime surprise. When retrofitting it onto an existing codebase you can dial that strictness up or down, per
rule, without giving up the guarantees you *do* want:

1. **Loosen the noise, keep the guarantees.** Turn opt-in *suggestions* off where they don't fit
   (`dotnet_diagnostic.DWARF039.severity = none` in a `.globalconfig`), while the correctness rules (`DWARF001`, conversions,
   depth guard) stay on. `DWARF001` is enforced *by construction* — you cannot accidentally ship an incomplete
   map even if you silence its id.
2. **One-click resolutions.** The common completeness diagnostics carry code fixes: `DWARF001` → *Add
   [MapIgnore]*, `DWARF072` → *Add [MapProperty]* / *Add [MapIgnore]*, `DWARF052` → *scaffold the inverse*, `DWARF085` →
   *restate the base configuration* / *mark a deliberate override*. Adopt member by
   member from the IDE lightbulb rather than hand-editing attributes, or all of them with *Fix all*. `DWARF103` carries one too — it
   rewrites a transfer model, and every model it holds, into `readonly record struct`s in one step.
3. **Tighten as you go.** Escalate a suggestion to a build error once a module is clean
   (`dotnet_diagnostic.DWARF038.severity = error` in a `.globalconfig` for strict, Mapperly-style conversions;
   `[DwarfMapper(RequiredMapping = Both)]` to also flag unused source members), or reach for the
   trust-boundary guard (`AutoMatchMembers = false`) on the maps that cross one.
4. **Migrating from another mapper?** Start from the matching guide under
   [`howto/`](howto/) (AutoMapper / Mapperly / Mapster / handwritten) — each maps that library's knobs onto
   these.

Every diagnostic below documents its own fix; this table is just the order to apply them in.

---

## Registry diagnostics (`[MapTo]`)

The `[MapTo]` registry front door (attribute-on-the-source, no mapper class) has its own `DWARFR##` codes,
category `DwarfMapper.Registry`, distinct from the `[DwarfMapper]` class-model `DWARF###` codes below. **`[MapTo]`
is a prototype/experimental tier**. Its diagnostics follow the same severity and suppression rules as the rest;
only the id prefix and the category differ, and they carry no IDE help link.

| Code | Meaning & fix |
|---|---|
| `DWARFR01` | **Invalid `[MapTo]` target** (Error) — the target type is not mappable: it must be a non-abstract class, or a struct the registry can write a member of, and not a built-in type (`int`, `string`, `object`), a nullable value (`Price?`) or the source type itself. An array, a pointer and a `null` in the list are no such type either. The registry assigns the members of `new T { … }`, so a struct that holds a value and lets nobody write it (`Guid`, `DateOnly`, a readonly struct) would come back empty whatever the source holds. |
| `DWARFR02` | **Destination member is not mapped** (Error) — the registry's completeness gate (the `[MapTo]` counterpart of `DWARF001`). Members are enumerated along the base-type chain, as in the `[DwarfMapper]` class model, so **inherited destination members** count too. **Fix:** add a source member or a `[MapProperty]` binding for it, or remove the destination member. |
| `DWARFR03` | **Conflicting sources for one destination member** (Error) — more than one source member claims it. Inherited members take part: a member the source class picks up from a base class can conflict with one declared directly, and so can a derived member renamed onto a name its base also supplies. **Fix:** give them distinct positional `[MapProperty]` names. |
| `DWARFR04` | **`[MapProperty]` value count does not match the targets** (Error) — supply one value (all targets) or exactly one per `[MapTo]` target, in order. Two arities can be wrong and both report this code. **How many attributes are stacked:** `[MapProperty]` on a base class is read for every derived `[MapTo]` source, not just the class that declares it — so a base annotated for a 2-target derived type can emit `DWARFR04` on a 1-target sibling derived type that inherits the same attribute. **How many values one of them carries:** `[MapProperty("A", "X")]` on a source member is the `[DwarfMapper]` class model's *method* form; the member form takes the single destination name this member supplies. Drop the first argument. Directives **on the members of a nested type** go by the targets of that type's own `[MapTo]`: where that lists none, or an ignore is among them, stacked ones report this code for a target that is not in the list. Name the target there, or keep one directive, which holds for every target. Stacked names beside a list that lacks the target are about those others: the member goes by its own name then. |
| `DWARFR05` | **No conversion between mapped members** (Error) — the member types are incompatible; use the `[DwarfMapper]` class model for a custom `Use=` converter. A nullable value (`long?`, `Kind?`, `Money?`) on either side maps only where C# converts it implicitly (`int?` into `long?`); anything else, `Kind?` into `KindDto?` included, belongs in the class model, which lifts and unwraps nullable values. The same goes for a struct the registry cannot write a member of (`DateTimeOffset` into `DateOnly`, one `KeyValuePair` into another), and for a text into an array or a list: it is not taken for its characters. A **collection** the registry cannot build is refused although C# would assign it (`SortedSet<T>`, `ObservableCollection<T>`, `ReadOnlyCollection<T>`, `T[,]`, one of your own, each into the same type), because one collection would then stand in both objects. A frozen collection, and an immutable queue, stack or sorted one, is refused only where what it holds can change (`FrozenDictionary<string, int[]>`); otherwise it is handed over. Make the destination a type the registry builds (`T[]`, `List<T>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `Dictionary<K, V>`, `ImmutableArray<T>`, `ImmutableList<T>`, `ImmutableHashSet<T>`, `ImmutableDictionary<K, V>`, a generic collection interface), or use the class model with a method that copies it. For a `T[,]` or an `ArrayList`, whose type does not say what one element is, only the class model is left. |
| `DWARFR06` | **Recursive nested mapping is not supported by the registry** (Error) — the front door threads no reference context; use the `[DwarfMapper]` class model (`ReferenceHandling`/`OnCycle`) for cyclic graphs. |
| `DWARFR07` | **Lossy implicit numeric conversion** (Info) — the conversion is implicit in C# but crosses numeric categories (`long`→`double`, `int`→`float`, `long`→`decimal`) and loses precision for large magnitudes. The `[DwarfMapper]` class model reports the same thing as `DWARF038`; map through an explicit member type if the precision matters. |
| `DWARFR08` | **Two `[MapTo]` targets generate the same method name** (Error) — targets whose *simple* names collide (`Foo.Order` and `Bar.Order`) would each emit `ToOrder(this Src)` into one static class (CS0111). Rename a target, or use the `[DwarfMapper]` class model where every method is named explicitly. |
| `DWARFR09` | **A type the `[MapTo]` registry constructs has no accessible parameterless constructor** (Error) — the registry builds every type it touches with `new T { … }`, and that is two kinds of type: the `[MapTo]` target itself, and every nested object — including a collection's **element** type. A positional record or any other constructor-only type in either position cannot be built that way. **Fix:** add a public parameterless constructor, or map the pair with the `[DwarfMapper]` class model, which supports constructor mapping. The message names the type at fault and, for a nested one, the member it was reached through. |
| `DWARFR10` | **Member has a source match but auto-matching is disabled** (Error) — the registry counterpart of `DWARF072`. Under `[assembly: DwarfMapperDefaults(AutoMatchMembers = false)]` nothing is auto-wired by name, so a destination the names merely happen to line up with is refused rather than copied — the same trust boundary the class model draws, and as there for every object that is filled, a nested one or an element too. **Fix:** name the destination deliberately with `[MapProperty("Dest")]` on the source member. The registry fills every member of a destination, so one that has to stay unwritten goes from the destination's type, or the pair to the class model, where `[MapIgnore]` leaves it out. The name that a member states for itself is for each destination that has such a member; one that has none leaves it unread, as it does where names match. On a type that hosts the map into itself a directive is about that map; there the class model is the way for a name as well. A member refused here does *not* also draw `DWARFR02`. |
| `DWARFR11` | **`[DwarfMapperConstructor]` is not read by the `[MapTo]` registry** (Warning) — the directive names the constructor DwarfMapper must build a target with, and this front door selects no constructor at all: every type it constructs — the `[MapTo]` target and every nested object (including a collection's element type) — is built with `new T { … }` and its members assigned afterwards. The mapping is still generated and still complete; what it is not is the construction the caller asked for, and the *same* annotation on the *same* type is honoured through a `[DwarfMapper]` class-model map over that pair. **Fix:** map the pair with the class model — a `partial Dst Map(Src s)` on a `[DwarfMapper]` class, which selects the annotated constructor — or remove the attribute if the object-initializer mapping is what you want. |
| `DWARFR12` | **`[MapIgnore]` argument is not read by the `[MapTo]` registry** (Warning) — the registry's member-form `[MapIgnore]` ignores the **annotated source member itself**, so an argument written on it (`[MapIgnore("x")]`) is never read: the member is still ignored, and `"x"` names nothing. The identical text on a co-located `[GenerateMap]` host member is refused as `DWARF089`. **Fix:** write the bare `[MapIgnore]`, or map the pair with the `[DwarfMapper]` class model, where `[MapIgnore("Member")]` names a destination member to exclude. |
| `DWARFR13` | **A `[MapTo]` source type cannot be generic** (Error) — the registry emits extension methods on the source type, and a generic source (`class Src<T>`, or any class nested in a generic type such as `Outer<T>.Src`) would leave `T` undeclared in them. The `[DwarfMapper]` class model refuses the same shape as `DWARF054`. Nothing is generated for the type. **Fix:** put `[MapTo]` on a non-generic source type, or map the closed pair (`Src<int>` → `Dto`) with the `[DwarfMapper]` class model, for example `[GenerateMap<Src<int>, Dto>]`. |
| `DWARFR14` | **A `[MapTo]` target type cannot be an open generic** (Error) — `[MapTo(typeof(Dto<>))]`, or `typeof(Outer<>.Dto)` for a class nested in an unbound generic type, names no type the registry can construct. Nothing is generated for the source type. **Fix:** close the type arguments (`typeof(Dto<int>)`), or map the pair with the `[DwarfMapper]` class model. |
| `DWARFR15` | **A nullable source is assigned where the destination forbids null** (Warning) — the registry counterpart of `DWARF070`. A nullable reference written straight into a member, element or dictionary value whose type forbids null (`string? Name` into `string Name`, `List<string?>` into `List<string>`, `Dictionary<K, string?>` into `Dictionary<K, string>`) is null-forgiven in the generated code, so no `CS8601`/`CS8619` reaches a file you cannot edit — which means a null at run time is stored rather than refused, and this warning is what says so. Fix it at the declaration — make the destination nullable, or the source non-nullable if it never holds null — or map the pair through the `[DwarfMapper]` class model, where `[MapProperty(NullSubstitute = …)]` supplies a fallback. A separate id rather than `DWARF070` because that message offers remedies this front door does not read. A nested object goes through a null-tolerant helper and is not reported, as in the class model, and neither is a null **collection**, which becomes an empty one (`List<string>?` into `List<string>`); a difference C# accepts (`string[]` into `string?[]`) needs neither. A deliberate null in a source member's own value is accepted for that member alone with `[MapProperty("Dest", AllowNull = true)]` on it; written where no null can reach, that is [`DWARF116`](#dwarf116). |
| `DWARFR16` | **`[MapProperty]` argument is not read by the `[MapTo]` registry** (Warning) — the registry's member form reads the destination name, and `AllowNull` (which accepts `DWARFR15`), and nothing else: `Use`, `When`, `NullSubstitute`, `StringFormat` and `KeepDefault` are class-model features this front door does not apply, so a converter written there is not run and a guard does not guard. The member is still mapped, as if the argument were not written; map the pair through the `[DwarfMapper]` class model, where `[MapProperty]` honours it, or remove it. The `[MapProperty]` twin of `DWARFR12`. |
| `DWARFR17` | **`[MapProperty]` destination member not found** (Error) — the registry's `DWARF008`: a `[MapProperty("Name")]` on a source member names a destination member the target does not have, or cannot write, so it binds nothing. Reported at the directive; fix the name (names match exactly, including case) or remove the attribute. One directive holds for every type that its own is mapped to, inside another object as well. Where the name is meant for one of them, list the types in a `[MapTo]` on the member's type and give the member one directive for each, in that order. In a nested type with a `[MapTo]` of its own that lists other targets, such a name is about those and is not reported. A member's own name matching nothing is only an unused source member and is not reported, also where `AutoMatchMembers = false` asks for that name to be written. |
| `DWARFR18` | **Destination member is read-only** (Error) — the registry's `DWARF007`: a source member's name matches a destination member the registry can read and not write (get-only, computed, `private set`, a readonly field), so its value would be lost. **Fix:** make the member settable, or write `[MapIgnore]` on the source member if losing the value is intentional. In a **nested** type that is a member of that type. One whose members describe the map into itself (`[GenerateMap<S, Leaf>]` on `Leaf`) has no place for it: map the pair with the `[DwarfMapper]` class model and `[MapIgnore<LeafDto>("Member")]`. |

---

## dwarf001
**Destination member is not mapped** · Error

A destination member has no matching source member and no explicit handling. This is the core completeness
gate. **Fix:** map it (`[MapProperty(src, "{member}")]`), give it a value (`[MapValue("{member}", …)]`), or
intentionally drop it (`[MapIgnore("{member}")]`). A member that is `required` cannot be dropped ([`DWARF079`](#dwarf079)), so
the message does not offer that for one. See [`CORRECTNESS.md`](CORRECTNESS.md).

On the method, a directive is about the object that the method maps. A member of any other one is reported with its type
(`'Rest' of 'TownDto'`): of an object inside it, an element of a collection, an arm of a dispatch, a pair of `[GenerateMap]`.
Its directive stands on the mapper class and names the type: `[MapIgnore<TownDto>("Rest")]`, `[MapValue<TownDto>("Rest", …)]` or
`[MapProperty<Town, TownDto>(src, "Rest")]`. The first two name only the type that is made, and hold for every map of the mapper
into it, whatever that is made of. Where the two types of a pair have one name, a message writes them as far as it takes to tell
them apart: `[MapIgnore<Domain.Town>("Rest")]`.

## dwarf002
**Mapper type must be partial** · Error

A class annotated `[DwarfMapper]` is not `partial`, so the generator can't add the method bodies.
**Fix:** add the `partial` modifier to the class.

## dwarf003
**Invalid mapping method signature** · Error

A mapping method isn't a `partial` instance method with exactly one parameter and a non-void return type.
**Fix:** match a supported shape — `partial TTarget Map(TSource s)`, `partial void Update(S s, T d)`,
`partial IQueryable<T> Project(IQueryable<S> q)`, span, or async-streaming.

A mapping parameter after the source is for a method that builds one object. A method that maps a collection, a
`[MapDerivedType]` method and the map of a union hand the source on to other maps, which take nothing else.

## dwarf005
**No implicit conversion between mapped members** · Error

A source and destination member are paired but their types can't be bridged automatically and no converter
applies. **Fix:** declare a mapping method for the two types, or use `[MapProperty(src, tgt, Use = nameof(M))]`.

**A struct nothing can be set of is a value, not an object.** `JsonElement`, `Half` and a readonly struct with a private
constructor hold something, but have no settable member and no constructor that takes a value, so an object map could
only return their default. Such a struct is converted instead, wherever the pair appears - a member, an element, a
declared map, a `[GenerateMap]` pair: by a method of the mapper that takes the one type and returns the other, or by
the type's own conversion operator. Without either, the pair is refused here. An `[AfterMap]` that takes the struct by
`ref`, or a `[MapConstructor]` factory for the pair, fills it too.

## dwarf007
**Destination member is read-only** · Error

A writable-looking pairing targets a read-only member, so the value would be lost. For an update-into that is a member which
only a constructor sets, too, where the mapper class maps it for the pair (`[MapProperty<TSource, TTarget>]`): the pair's other
maps follow the directive, and the update cannot. An `init`-only member is read-only to an update as well, whatever maps it.
**Fix:** make the member settable, or `[MapIgnore("{member}")]` if dropping it is intentional. On an update that leaves the member
as it is, and the other maps go on by the class. For an object inside another one, or a pair of `[GenerateMap]`, the ignore stands
on the mapper class and names the type, `[MapIgnore<TownDto>("{member}")]`, as the message then says; it holds for every map into
that type.

The same is reported of a member that the target, an interface, *is inherited from more than one interface*: with
`interface IOrder : IHasId, IHasKey`, where both declare `Id` and neither inherits the other, C# cannot tell which `Id` of an
`IOrder` is meant (`CS0229`), and no code can write it. It is reported whether or not the source has a value. **Fix:** declare the
member on the interface itself (`new int Id { get; set; }`), or `[MapIgnore("Id")]`.

## dwarf008
**MapProperty target not found** · Error

`[MapProperty]`'s destination member doesn't exist or isn't writable. **Fix:** correct the name (consider
`nameof(...)`), or make the member settable.

## dwarf009
**MapProperty source not found** · Error

`[MapProperty]`'s source member doesn't exist or isn't readable. **Fix:** correct the name, or use a dotted
source path if you meant to read through the graph.

## dwarf010
**Ambiguous source member** · Error

Under `CaseInsensitive = true`, a destination member matches more than one source member. **Fix:** rename
one, or pin the intended one with `[MapProperty]`.

## dwarf011
**Duplicate explicit mapping** · Error

A destination member has more than one `[MapProperty]`. A constructor parameter and the member it sets count as one
(`"text"` and `nameof(Dst.Text)`). **Fix:** keep a single mapping for it.

## dwarf012
**Conflicting [MapIgnore] and a mapping directive** · Error

A member is both ignored and mapped. The message names the directive that maps it — `[MapProperty]`,
`[Reinterpret]`, `[MapShare]`, `[MapDenseEnumKeys]` or `[FlattenGraph]` — so you know which attribute conflicts with the
`[MapIgnore]`. A path into the member, `[MapProperty("Town", "Address.City")]` beside `[MapIgnore("Address")]`, maps it as
well.

Between a mapping method and its class, what the method says of the member holds: a `[MapIgnore]` on it leaves out what a
`[MapProperty<TSource, TTarget>]` on the class maps, for that method alone. The other way round is reported. An ignore of the
class is for every map, and nothing else would say that one of them does not follow it. **Fix:** remove one of the two
attributes, or write the ignore of the class on the methods that it is meant for.

## dwarf013
**Ambiguous conversion method** · Error

More than one mapping method can convert the member's types, and none of them is for exactly these types, or more than one
is. One for exactly the member's types goes first, whatever else could take the value: of `Map(Team)` and `Map(TeamBase)` a
`Team` is mapped by `Map(Team)`. The message says which of the two it is.

**Fix:** where none is for exactly these types, declare one that is. Else, or where no method of the pair's own is wanted,
disambiguate with `[MapProperty(src, tgt, Use = nameof(M))]`. A method named there is for the members that name it, so of two
methods the one that no member names is left for the rest. (Under `ReferenceHandling = Preserve` an object that a `Use` makes
would lose its identity, which is [DWARF032](#dwarf032); a map declared for exactly the types keeps it.)

A method for the value inside a `Nullable<T>` cannot take its null. Where another method says that it can, that one is called,
as C# would: of `Show(int)` and `Any(object?)`, an `int?` goes to `Any`. A method for exactly `int?` goes before both. For a
member that is an `int?`, a method that gives an `int?` goes before one that gives an `int`.

## dwarf014
**Conversion method not found** · Error

The `Use =` method doesn't exist or has an incompatible signature. Of overloads, the one closest to the source member's type
is checked. **Fix:** it must take the source member type and return the destination member type.

## dwarf015
**Incomplete enum mapping** · Error

By-name enum mapping (the default) found a source enum member with no same-named destination member.
**Fix:** add the missing member, or switch that mapper to `EnumStrategy.ByValue`.

## dwarf016
**Invalid flatten source** · Error

`[Flatten]`'s root doesn't exist, isn't readable, or exposes no readable sub-members. **Fix:** correct the
root name or map the leaves with dotted `[MapProperty]`.

## dwarf017
**Ambiguous flattened member** · Error

A destination member is flattened from more than one source root. **Fix:** disambiguate with `[MapProperty]`.

## dwarf018
**Invalid mapping hook signature** · Error

A `[BeforeMap]`/`[AfterMap]` method has the wrong shape. **Fix:** hooks return `void`; `[BeforeMap]` takes one
parameter, `[AfterMap]` takes one or two.

## dwarf020
**No inverse for [RoundTrip]** · Error

A `[RoundTrip]` method has no inverse mapping method. **Fix:** declare the inverse (a partial method with the
source/destination types swapped).

## dwarf021
**Ambiguous inverse for [RoundTrip]** · Error

A `[RoundTrip]` method has more than one candidate inverse. **Fix:** remove or rename the extra candidate.

## dwarf022
**Invalid [Reinterpret] target** · Error

`[Reinterpret("X")]` forces the blittable bulk copy for `X`: the bytes of the source's array become the
destination's, and no element is converted. So it must map an array to an array of an **unmanaged (blittable)**
element type that is laid out the same — e.g. `int[] → uint[]`. Arrays of reference types, of structs that contain
references, or of elements of different sizes can't be reinterpreted. **Fix:** remove `[Reinterpret]` — the
generator already falls back to a safe element-by-element copy.

The directive holds wherever the value comes from — the source member of that name, a `[MapProperty]` that only names
another one, a flattened member, a mapping parameter — and whoever sets the member, a constructor included.

**Every other thing this error says**, all with the same remedy:

- **The member does not exist**, or nothing the map does can write it.
- **Nothing of the source is copied into the member.** `[MapValue]` supplies its value; it is put together from dotted
  targets such as `[MapProperty("City", "Address.City")]`; no source member matches, so the constructor's parameter is
  left to its default; or the pair's `[MapConstructor]` factory sets it.
- **The member also carries a `[MapProperty]` that modifies its assignment** — `Use=`, `When=`, `NullSubstitute=` or
  `StringFormat=`. The block copy hands over the bytes and calls nothing, so the two directives cannot both apply.

## dwarf023
**[AfterMap] value-type target must be passed by ref** · Error

An `[AfterMap]` method takes a struct target by value, so it would change a copy and what it changed would be lost. It
is reported for every map the hook applies to - a declared map, a `[GenerateMap]` pair, a nested member, a collection
element or dictionary value, a `[MapDerivedType]` dispatch. The hook is left out there; the rest of the mapper is
generated.

**Fix:** take the target by `ref`, declared as exactly that struct: `void Fix(ref PointDto target)`. A hook that is meant
for other types and reaches the struct through `object` or an interface needs a narrower parameter, a type the struct
does not convert to.

Nothing can be lost to a `readonly` struct, through an `in` parameter, or to a C# 15 union, which shares the case object
it holds. There a by-value hook runs.

## dwarf024
**Constructor parameter has no mappable source member** · Error

A required constructor parameter has no matching source member. **Fix:** add a matching source member, or
redirect one with `[MapProperty("Source", "<paramName>")]`.

## dwarf025
**Ambiguous constructor** · Error

Either several constructors tie for the most parameters, **or** more than one constructor is annotated
with `[DwarfMapperConstructor]`. **Fix:** for a tie, mark exactly one with `[DwarfMapperConstructor]`; for
duplicate annotations, remove all but one.

## dwarf026
**No mappable constructor** · Error

The destination type has no accessible, non-obsolete instance constructor to map into. **Fix:** add one, or
map to a different type.

## dwarf027
**Unsupported collection/dictionary target type** · Error

The collection/dictionary target type isn't supported, or its source is no collection (`string` to `List<string>`).
**Fix:** use a supported target (`T[]`, `List<T>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `Dictionary<K,V>`, the collection
interfaces, and the immutable family), write a method on the mapper that takes the source and returns the target
(`List<string> Split(string s)`), which is then used wherever that pair appears, or name one for a single member with
`[MapProperty(Use = ...)]`.

> `Queue<T>` and `Stack<T>` map with their enumeration order preserved (mapping a sequence keeps the sequence).
> `Queue<T>` is FIFO so this is natural; `Stack<T>` is LIFO, so the source is reversed on construction — which
> means `List → Stack → List` round-trips to the original order, rather than silently reversing.

## dwarf028
**Projection member cannot be translated to a database query** · Error

An `IQueryable` projection becomes an expression tree your database/ORM provider translates into a query. A
member that needs a runtime conversion, a custom converter, a `[MapValue(Use = ...)]` value provider, a
non-translatable collection/dictionary target
(`HashSet`/`ISet`/immutable/`Dictionary` — `List<T>`/`T[]` targets *do* translate), a tuple that C# converts element by
element (`(int, string)` into `(long, string)`), or reference handling has no
query equivalent, and neither has code of yours that `Map` would run. The build error names the specific reason (narrowing,
parse, by-name, converter, value provider, collection kind, hook, factory, method, reference handling, …). **Fix:** map
those members with a runtime mapper (an ordinary `Map` method) rather than `Project`. A `[MapValue]` **constant** does
translate — it becomes a literal in the query — so only the `Use =` form is refused.

A destination struct with no writable member and no usable constructor is refused as well, as a member and as the
projected type itself: every row would be the struct's default.

**A row is held to what a member is held to.** It need not be an object: a number, a text, an enum, a list, an array, or an
object that may not be there (`IQueryable<OrderDto?>`, for what `DefaultIfEmpty()` or a left join leaves empty) becomes as a row
what it becomes as a member of one, and what is refused there is refused here. The report then names the query itself
(`Projection member 'Project'`).

So is a member that leads back to a type the query is already building: a node's list of nodes, or the orders of the
customer of an order. A query has no calls, everything in it is written out, and this one would have no end. **Fix:** leave
the member out with `[MapIgnore]`, give it a destination type that ends the chain, or map the type with `Map`.

**An object inside the query is held to the same rules**, and the report names the way to its member (`Orders.Label`). It is
written out where it stands, so nothing of its pair's map is called; what the mapper says of the pair holds all the same,
member by member: what a query for that pair says goes first, then what its map says, then the class. A `Use =`, a `When =`, a
`NullSubstitute`, a value provider or a null skip that the map has is therefore refused in a query over the object that holds
it. **Fix:** say on a query for the pair how that one member is filled there. For the others the map still holds.

Where the mapper has no query and no map for exactly the two types, one that takes a base type or an interface of the object,
or makes a type derived from the one asked for, holds in its place, because that is what `Map` calls for such a member. One
that a member names with `Use` does not. If more than one takes the object, the query is refused. **Fix:** declare a query or
a map for exactly these types.

<!-- snippet: projection-inside -->
```csharp
[DwarfMapper]
public partial class CustomerMapper
{
    [MapProperty(nameof(Order.Code), nameof(OrderLineDto.Label), Use = nameof(InBrackets))]
    public partial OrderLineDto ToLine(Order order);

    // A query cannot call InBrackets. This says what to take instead, here and for the orders of a customer.
    [MapProperty(nameof(Order.Code), nameof(OrderLineDto.Label))]
    public partial IQueryable<OrderLineDto> Lines(IQueryable<Order> orders);

    public partial IQueryable<CustomerDto> Customers(IQueryable<Customer> customers);

    private static string InBrackets(string code)
    {
        return $"[{code}]";
    }
}
```
<!-- endsnippet -->

**Where `Map` would run code of yours, the query is refused**, because it cannot, and what it wrote instead would be something
else than `Map` gives:

- **A method that takes the value**: one written by hand (`TownDto Convert(Town town)`, or `Tint Convert(Hue hue)` where a
  query would cast), or a `[MapDerivedType]` dispatch, which goes by the type that the object has at run time. **Fix:**
  declare a query for the two types, `private partial IQueryable<TownDto> Towns(IQueryable<Town> source);`. It says that a
  query makes them member by member, and is followed wherever such a value stands. It is the query's own conversion then, not
  what your method returns: an enum goes by its value. A map that the mapper declares for the two
  types is followed as well: beside it, `Map` has a choice of two (`DWARF013`), and a query has only the one.
- **A hook or a factory** (`[BeforeMap]`, `[AfterMap]`, `[MapConstructor]`) that fits the two types. Every map of the pair runs
  it, so this is refused for the rows of a query as for an object inside one, whatever else is declared. **Fix:** keep it and
  the query in two mappers, or map at runtime. A hook for a narrower type than the map that is followed takes runs in no map
  there either, which is [`DWARF123`](#dwarf123).

Two maps of one pair that say different things about its members are refused inside a query, and so are two queries: to follow
one of them would be to drop what the other says. **Fix:** give them the same directives, or move one to another mapper.

What only a map can follow is refused too, for the query alone: a `[MapProperty]` into an object inside the destination
(`"Address.City"`), and a directive that names a non-public member, which `AllowNonPublic` opens to a map.

**Nullable members are not among the reasons.** A nullable source mapped to a target that **can hold the null**
projects as a null-preserving conditional (`s.M == null ? null : new D { … }`, or the `HasValue` form for a
`Nullable<T>` source), for **every** combination of source and destination kind — struct, record struct, class,
record — exactly as `Map` lifts it. Only a target that **cannot** hold the null is refused, and the message says
so: that link needs a null decision, and `NullStrategy` — the option that makes it — has no expression-tree
form. A nullable-*annotated* reference target can hold the null; an un-annotated one is a promise that it holds
none, and keeps the refusal. See [`NullStrategy`](options.md). A null **collection** is not refused: `NullCollections`
answers for it as it does in `Map`, also where the collection is a nullable struct (`ImmutableArray<T>?`).

Only the **projection method** is refused, never the whole mapper: the `Map` methods beside it are still
generated, and the one `CS8795` that follows is signposted by [`DWARF096`](#dwarf096).

## dwarf030
**Constructor parameter is part of a reference cycle** · Error

A member set through a constructor parameter or `init`-only property takes part in a reference cycle under
`ReferenceHandling=Preserve`. A cycle can only be reconstructed when the looping member is assigned *after* the
object is created (the mapper records each object before filling it, so cycles can point back to it). The
diagnostic names only the parameter or member that carries the cycle: one whose mapping leads back to the type being
built, directly or through a collection or dictionary (`TreeDto(int v, List<TreeDto> kids)` names `kids`, never `v`),
and, in a same-type map, one whose source member can hold a reference back to the source type. An `init`-only or
`required` member counts exactly like a constructor parameter: C# fills it in the object initializer, before the
mapper can record the new object. **Fix:** make the member a settable, non-`required` property, or break the cycle.

## dwarf031
**Mapping nests too deeply** · Error

The generator reached its limit of 512 synthesized nested mappers. **Fix:** declare explicit mapping methods
for the deeply-nested types to bound the recursion.

## dwarf032
**Custom converter can't preserve reference identity** · Error

Under `ReferenceHandling = Preserve` one `Map` call gives every object of the source one counterpart. Two things
would break that, and the message says which of them it found.

**A member of a reference type names a method with `Use`.** What the method makes is known to nobody but the
method: another reference to the same object would get a counterpart of its own, and a cycle through it would not be
reconnected. **Fix:** map the member without naming a method.

**One call would map objects of a pair in two ways.** A map that a member names with `Use`, or that takes further
parameters and so is called by nobody but you, follows its `[MapIgnore]`, `[MapProperty]` and other directives for the
members, elements and dictionary values of its pair inside the object it makes, and the rest of the mapper maps the pair
without them. An object that one call reaches both inside and outside would get the counterpart that is made first,
whichever that is. A directive that makes no difference to the object, `[MapIgnoreSource]` for one,
is no reason. **Fix:** write the directives for the pair, on the mapper class (`[MapIgnore<TTarget>("…")]`,
`[MapProperty<TSource, TTarget>("…", "…")]`), or declare another mapping method for the pair: the objects inside are
mapped by that one then.

## dwarf033
**Abstract or interface source type in auto-nested mapping** · Error

Auto-nesting an abstract/interface source maps only declared members and would silently drop members that exist
only on derived runtime types. **Fix:** declare an explicit mapper (or `[MapDerivedType]`), `[MapIgnore]` it, or
make the source concrete.

## dwarf034
**Invalid [FlattenGraph] configuration** · Error

A `[FlattenGraph]` is misconfigured; the message states the specific problem. **Fix:** follow the message
(usually a target-shape or root mismatch).

The walk fills each node member by member and calls neither a constructor nor a mapping method for it. A node type with
nothing to fill - a number, an enum, `string`, `object`, a struct without a settable member - is refused, because every
node would come out as its default. An arm of a mixed graph with such a target is [`DWARF035`](#dwarf035).

A node leaves out what is ignored for its pair, by the pair's map or on the class. Where the mapper has two maps for the pair
and only one of them leaves out a member that the walk would fill, a node cannot follow both, and the walk is refused. **Fix:**
let the two agree, or flatten the graph in a mapper of its own, where a `[MapIgnore<TTarget>("Member")]` says what the nodes
leave out. A walk on a method that maps the nodes' own pair goes by that method. And for a member that leads to other nodes one
ignore is enough, since no map gives it to a node. A pair without a map goes by those that take such a node by a base type or an
interface of it, or make a type derived from the one asked for.

## dwarf035
**Invalid [MapDerivedType] configuration** · Error

A `[MapDerivedType]` arm is invalid; the message states the specific problem. On a C# 15 union map (Roslyn 5.12 or
newer) an arm's source must be one of the source union's case types, or derive from or be a base of one, and its
target must convert to the target union - be one of its case types. **Fix:** correct the source/target pair.

## dwarf036
**Ambiguous [MapDerivedType] dispatch arms** · Error

Two `[MapDerivedType]` arms overlap so dispatch is ambiguous. **Fix:** make the arms mutually exclusive (most
specific type wins).

## dwarf037
**OnCycle is ignored under ReferenceHandling.Preserve** · Warning

`OnCycle = SetNull` is set together with `ReferenceHandling = Preserve`. `OnCycle` only applies in `None` mode
(Preserve already reconstructs cycles), so it has no effect. **Fix:** drop `OnCycle`, or switch to `None` mode if
you wanted cycle-breaking.

## dwarf038
**Implicit type conversion applied** · Warning for lossy conversions, Info otherwise (escalates to Error)

A non-lossless conversion is being applied. It's visible, not silent. **Lossy** sub-cases — numeric
narrowing/sign-change, parse/format (`string ↔ T`, which can throw `FormatException` / `OverflowException` at
runtime), and cross-category numeric (precision loss) — are **Warnings**. A user-defined explicit conversion
operator stays **Info** (you defined it deliberately). It is reported from **every endpoint that applies the
conversion, including `Project`** — a lossy conversion that C# nonetheless performs implicitly (`long → double`)
is not translatability-refused there, it is reported here, at the same severity `Map` reports it. **Fix
(optional):** make it explicit with `[MapProperty(Use = nameof(...))]`. Set `[DwarfMapper(ImplicitConversions = false)]` to turn all such
conversions into build errors. To silence it project-wide, downgrade it in a `.globalconfig`:
`dotnet_diagnostic.DWARF038.severity = suggestion` (a `-warnaserror` build treats the Warning as an error
until downgraded). A conversion on a nested/collection element may be reported without a file location; for a
blanket downgrade across a project use `<WarningsNotAsErrors>DWARF038</WarningsNotAsErrors>` in the `.csproj` (keep
the warning, don't fail the build), or `dotnet_diagnostic.DWARF038.severity = none` in the `.globalconfig` to suppress it.

## dwarf039
**Source member is read by no destination member** · Info

Emitted only under `RequiredMapping = Both`: a source member is consumed by nothing. **Fix:** map it, or mark
it `[MapIgnoreSource("{member}")]`. Escalate to `error` in a `.globalconfig` to make source-coverage strict.

Every map the mapper declares answers for its source, by a method or by a `[GenerateMap]`. A map of a collection, a
dictionary, a span, a stream or a union, and a `[MapDerivedType]` method, reads no member itself: it answers for what the
maps of its elements, keys, values, cases or arms leave unread, and a `[MapIgnoreSource]` on it holds for them. If the
mapper declares a map for such a pair, the report is at that map and is not repeated. An object inside another one is
asked about only if the mapper declares a map for its pair.

## dwarf040
**Constant [MapValue] is not assignable to the destination** · Error

A constant `[MapValue]` literal can't be assigned to the destination type. **Fix:** supply an attribute-legal
value assignable to that type.

## dwarf041
**[MapValue(Use=)] provider method is invalid** · Error

A `[MapValue(Use = ...)]` provider is wrong. **Fix:** it must be a **parameterless** method whose return type is
assignable to the destination.

## dwarf042
**Conflicting or invalid [MapValue]** · Error

`[MapValue]` conflicts with `[MapProperty]`/`[MapIgnore]` on the same target, targets an unknown member, or
targets a constructor parameter. A `[MapValue]` on a mapping method conflicts with no `[MapProperty<TSource, TTarget>]` of the
class: what the method says of the member holds. With an ignore of the class it does ([`DWARF012`](#dwarf012) says why).
**Fix:** remove the conflict or correct the target.

## dwarf043
**[MapProperty] source path segment not found** · Error

A dotted source path has a segment that doesn't resolve. **Fix:** correct the path; member names never contain
dots, so each segment must be a real member.

## dwarf044
**[MapProperty] source path traverses a nullable member** · Warning

A dotted source path passes through a nullable member, which can throw `NullReferenceException` at runtime — a
data-integrity hazard, so it is a **Warning**, consistent with the other runtime-throwing diagnostics.
**Fix (optional):** guard the value, or downgrade it project-wide in a `.globalconfig` if you know it is non-null:
`dotnet_diagnostic.DWARF044.severity = suggestion` (or `none`). A `-warnaserror` build treats the Warning as an
error until downgraded.

## dwarf045
**Invalid [MapProperty] unflatten target path** · Error

A dotted *target* path is invalid (deeper than one level, or the intermediate has no public parameterless
constructor), or the directive carries a `When`, a `NullSubstitute` or a `StringFormat`, which a dotted target does not take.
**Fix:** use a single-level target path into a class with a parameterless constructor. In place of a `NullSubstitute` or a
`StringFormat`, name a converter with `Use`.

A path is written into an object that is there, or into one made with `new` where there is none. So it is an error as well
where C# lets a member be set only while its object is built: a record's member or another `init`-only one on either side of
the dot, a `required` member of the target that nothing else gives a value, or a `required` member inside. **Fix:** map the
member whole, with a converter that makes the object: `[MapProperty("Town", "Address", Use = nameof(ToAddress))]`. Other paths
into it can stay where every member they write can be set afterwards and none inside is `required`; they stand before that
directive. A converter takes one member of the source. Where the paths that cannot stay read more than one, make the outer
object in a factory (`[MapConstructor<From, To>(nameof(Make))]` beside a `[GenerateMap<From, To>]`), and leave the member out
with `[MapIgnore]`. The report writes the directives down.

## dwarf046
**Conflicting [MapProperty] unflatten target** · Error

An unflatten target conflicts with a direct mapping of the same root: `[MapProperty("Town", "Address.City")]` with a
`[MapProperty("Home", "Address")]` that stands before it, or with one behind it that assigns the source's own object, as it does
where both members are of one class. The path would be written into the source. **Fix:** keep one or the other. To have both,
write the path first and give the member an object of its own, with a converter (`Use`) that makes one.

A constructor that sets the member can be given the source's own object as well, by a directive or because the names agree:
`To(Place address)` takes the source's `Address`. **Fix:** give the parameter an object of its own,
`[MapProperty("Address", "address", Use = nameof(Copy))]`. The report writes the directive down.

It is a **warning** where the map cannot see whose object it is: a factory (`[MapConstructor]`) builds the target and the source
has an object that fits, or a constructor is given one for a parameter that no member goes by (`To(Place home)`). **Fix:** set in
the factory what the paths are for and write `[MapIgnore<To>("Address")]` in place of them, or give the parameter an object of its
own. Mapping the member whole behind the path, with a converter, does it in both cases.

## dwarf047
**Additional mapping parameter is unused** · Info

An extra method parameter matched no destination member by name. **Fix:** rename it to match a destination
member, remove it, or suppress it project-wide in a `.globalconfig`.

## dwarf048
**Ambiguous member match under NameConvention.Flexible** · Error

Under `NameConvention.Flexible`, two source members normalize to the same destination member. **Fix:** rename
one, or pin the mapping with `[MapProperty]` (which stays exact).

## dwarf049
**Invalid [MapProperty(NullSubstitute=)]** · Error

The `NullSubstitute` value isn't valid for the member: it is not assignable to the destination type, the member's value goes
through a converter (which decides itself what a null becomes), or the source is a value type such as `int`, which is never
null. **Fix:** supply a value assignable to the destination type, or remove the substitute.

## dwarf050
**Invalid [MapProperty(When=)] predicate** · Error

The `When` guard cannot be applied, for one of two reasons:

* **The predicate is wrong.** It must be a `bool` method taking the source.
* **The member is set while the object is built**: a constructor's parameter sets it, as with a positional record, or it is
  `init`-only or `required`. A guard leaves an assignment out, and here there is none. A constructor's argument is always
  passed, and an object initializer names its members whatever the source holds.

<!-- fence-exempt: illustrates the shape that TRIGGERS DWARF050; the mapper around it would add nothing -->
```csharp
public record PersonDto(int Id, string Note);

[MapProperty(nameof(Person.Note), nameof(PersonDto.Note), When = nameof(IsPublic))]   // DWARF050 on Note
public partial PersonDto ToDto(Person p);
```

**Fix:** name a `bool` method that takes the source. For a member set while the object is built, remove the guard, or give
the member an ordinary setter and no parameter. A converter named with `Use` can decide by the value alone what is written.

## dwarf051
**[ReverseMap] cannot auto-invert this configuration** · Warning

A forward `[MapProperty]` couldn't be auto-inverted (it uses `Use=`, a dotted path, `NullSubstitute`, or `When`).
**Fix:** declare the reverse rename explicitly on the inverse method.

## dwarf052
**[ReverseMap] has no inverse mapping method** · Error

A `[ReverseMap]` has no inverse method to attach to. **Fix:** declare the inverse partial method (types swapped).

## dwarf053
**Generic mapping methods are not supported** · Error

A mapping method declares type parameters; a generator can't emit a body for an unbound type. **Fix:** use a
closed `[GenerateMap<A,B>]` or a non-generic partial method.

## dwarf054
**Mapping is not supported on a generic class** · Error

The class carrying the mapping (a [DwarfMapper] class or a co-located [GenerateMap<>] host) is generic.
**Fix:** declare the mapping on a non-generic class.

## dwarf055
**Mapper is very large; consider splitting it** · Info

A single mapper resolves a very large number of members, which can add IDE/compile latency. **Fix (optional):**
split it into several mappers, or suppress it project-wide in a `.globalconfig`.

## dwarf056
**Pair-scoped attribute matches no mapped pair** · Warning

A class-level pair-scoped attribute — `[MapProperty<TSource, TTarget>(…)]`, `[MapIgnore<TTarget>(…)]`, `[MapValue<TTarget>(…)]`, `[MapConstructor<TSource, TTarget>(…)]`, or
`[MapNullSkip<TSource, TTarget>]` — matched no mapped pair, so it silently does nothing (usually a typo'd type argument or a
missing `[GenerateMap]`). Both types have to be the pair's own: an object of a derived type that goes to the map of its base
type is mapped by what is said of that map's pair. A pair-scoped linkage applies wherever its `(TSource → TTarget)` pair is actually mapped —
a top-level `[GenerateMap]` pair, an auto-synthesized nested/collection-element pair, an update-into of the
pair, or a query over it. The nodes of a `[FlattenGraph]` follow a `[MapIgnore<TTarget>]` and none of the others, so one of
those that is about nodes alone is reported here. It is about the pair's members, so a pair of collections, enums or numbers has nothing for it to
configure: write it for the pair of the elements. **Fix:** add the
`[GenerateMap<TSource, TTarget>]` (or the mapping that nests it), correct the type arguments, or remove the
attribute.

> **Note — a host with *no* trigger is inert.** Pair-scoped attributes only take effect on a class that also
> declares a mapping: a `[GenerateMap<>]` pair (or a `[DwarfMapper]` mapper). On a class carrying *only*
> pair-scoped attributes (no `[GenerateMap]`, no `[DwarfMapper]`) they currently do nothing and raise no
> diagnostic — make sure the host carries a `[GenerateMap<>]`.

## dwarf057
**Generated mapper name collides with another type** · Error

A co-located `[GenerateMap<>]` host would emit a generated mapper named `<Host>Mapper`, but a type with that
name already exists (a hand-written mapper, or a `[DwarfMapper]` class of the same name), or another host in the
namespace would get one of the same name: the types `One.Order` and `Two.Order`, each nested in a class of its own,
would both get an `OrderMapper`, and it is reported on each. DwarfMapper reports this rather than emitting the
colliding type (which would be a raw C# error against generated code or a silent partial-merge). **Fix:** rename
the existing type or all but one of the hosts, or declare the mapping on a `[DwarfMapper]` mapper class instead of
co-locating it.

## dwarf058
**Convenience extension method was not generated (ambiguous)** · Info

Two or more mappers would produce the same `source.ToTarget()` convenience extension (same source type, same
target-derived name), so it was **not** generated for either — the mapping still works through the instance
methods. **Fix (optional):** call the mapper instance method (`new XMapper().Map(x)`), or disable one mapper's
extensions with `[DwarfMapper(GenerateExtensions = false)]`. Suppress it project-wide in a `.globalconfig` if intentional.

## dwarf059
**Constructor factory method cannot be used** · Error

`[MapConstructor<TSource, TTarget>("Method")]` names a factory that does not exist on the mapper or whose
signature is incompatible. The factory must take a value assignable from `TSource` and return one assignable to
`TTarget` (it may invoke any constructor or logic). Of several methods of that name the one C# calls for a `TSource`
counts, wherever it is declared. **Fix:** add the method, correct its name, or fix its
parameter/return types — e.g. `private static AliasCommand MakeAlias(CommandDto s) => new(s.CommandFormat, s.Alias!);`.

Also reported when the factory is itself a mapping method and what it maps leads back to the pair:

<!-- fence-exempt: illustrates the shape that TRIGGERS DWARF059; a compiling sample would defeat the point -->
```csharp
[GenerateMap<Node, NodeDto>]
[MapConstructor<Node, NodeDto>(nameof(Make))]    // DWARF059 — a Node holds a Node
public partial class M
{
    public partial NodeDto Make(Node n);
}
```

A factory constructs the target, and the map that calls it sets the members. `Make` sets them as well, so every level
down would be mapped twice as often as the one above it. **Fix:** let the factory only construct the target, or remove
the `[MapConstructor]` and the pair's `[GenerateMap]` and let the mapping method map the pair. A mapping method is a
usable factory where nothing it maps leads back.

## dwarf060
**Conflicting map methods from the same source type** · Error

Two maps from the **same** source type to **different** targets — e.g. `[GenerateMap<Order, OrderDto>]` and
`[GenerateMap<Order, OrderSummary>]`, or a `[GenerateMap]` plus a partial `OrderSummary Map(Order o)` — would
both generate a method named `Map` taking `Order`, differing only by return type. C# cannot overload by return
type (CS0111). DwarfMapper reports this instead of emitting opaque generated-code errors, and suppresses the
duplicate so this is the only diagnostic. **Fix:** give one a distinct name with a partial method —
`public partial OrderSummary ToSummary(Order o);`. Its pair-scoped `[MapProperty]`/`[MapIgnore]` attributes still
apply. (Update-into `void Map(S, T)`, span, and async-stream maps take distinct parameter lists and never collide.)

## dwarf061
**Required ambient map is not provided** · Error

In the assembly marked `[assembly: DwarfMapperValidationRoot]` (the composition root, which references the
whole graph), DwarfMapper checks that every ambient map consumed through `IDwarfMapper` — auto-detected from
`Map<TDest>(src)` call sites or declared with `[UsesMap<S,T>]` — is provided by *some* assembly in the graph.
A pair with no provider would otherwise throw `DwarfMapMissingException` at runtime; this reports it at build
time.

The call is looked up by the static type of its argument. A collection is looked up the way the registry does it at
runtime: under its own type, then the classes it derives from, then its interfaces, of which exactly one may have a
map. That is how `mapper.Map<ICollection<Dst>>(list)` is served by the collection shapes every object map registers.
A nullable value is looked up as the value it holds.

An array and a collection of .NET's are collections in this sense. A class of your own that can be enumerated is one
where you ask for an array or a collection of .NET's, and an object where you ask for anything else, because it can have
members of its own besides its elements.

An object is looked up under its own type alone. At runtime the map of its base class, or of an interface, would take
it as well and leave out the members that only its own type has, so such a call is reported: declare its pair, or pass
the value as the base type (`mapper.Map<AnimalDto>((Animal)dog)`) to say that the base's map is the one you mean.

**Fix:** declare `[GenerateMap<S,T>]` in a referenced assembly (it self-registers into the ambient
registry via a module initializer), or reference the assembly that already declares it. Only effectively-public
types participate (internal types have no cross-assembly meaning): a call for another one is
[`DWARF125`](#dwarf125), in every assembly.

## dwarf062
**Mapper not added to the ambient registry** · Info

The ambient registry is populated by generated module initializers, which run with no DI context and can only
construct mappers that have an accessible parameterless constructor. A mapper with constructor dependencies
(e.g. an object factory) is therefore left out of ambient `IDwarfMapper` resolution. **Fix:** inject the
concrete mapper directly, or give it a parameterless constructor. (Informational — the mapper still works.)

## dwarf063
**Ambiguous ambient map provider** · Warning

Two assemblies in the graph both provide an ambient map for the same `(source, destination)`. The registry
keeps the first registration and ignores the rest. **Fix:** ensure the duplication is intentional, or remove
all but one definition. Reported at the validation root.

## dwarf064
**[MapValue] shadows an auto-matchable source member** · Info

A `[MapValue]` supplies a constant/provider for a target that *also* has a readable source member which would
have auto-matched it under the mapper's name convention (`first_name` for `FirstName` under `Flexible` counts),
so the real source value is never read — usually a leftover stub from before the source member existed. The
message names that source member as the source spells it. **Fix:** remove the `[MapValue]` to map the source
member, or `[MapIgnoreSource("{source member}")]` — the name from the message — if the shadow is intended. A
source member already disowned by `[MapIgnoreSource]` does not count as a shadow, at either endpoint. Under
`AutoMatchMembers = false` nothing is auto-matched, so there is no shadow.

## dwarf065
**Update-into replaces a nested member instead of merging it** · Info

An update-into `Map(S src, T dest)` maps a nested object member by replacing `dest`'s existing instance with a
freshly-mapped one (its identity discarded), not by deep-merging into it. **Fix:** map the leaf members directly
if you need to preserve the nested instance, or accept the replacement. (A collection member is rebuilt as a whole,
unless `[MapCollectionKey]` selects a keyed merge — see [`DWARF074`](#dwarf074).)

## dwarf066
**[MapProperty(When=)] can leave a non-nullable member at its default** · Info

A `[MapProperty(When=)]` guards a non-nullable reference target with no non-null default: when the predicate is
false the member is not assigned and keeps its default (which for a non-nullable reference is `null`). A member
declared with its own non-null initializer (`= ""`, `= string.Empty`, `= new()`) is not reported; `= null!` and
`= default!` are nulls in disguise and still report. A member a positional record declares (`record Base(string Name)`) is not
reported either: every constructor has to pass it, so a false guard leaves what the constructor was given - unless
the parameter's own default is a null in disguise (`string Name = null!`). An update-into (`partial void Patch(Src s, Dst d)`) is not reported either: it
writes into an instance the caller already holds, so a false guard leaves the member at its current value, which
is the point of a guarded update. **Fix:** give the member a non-null default initializer, make it nullable, or
state that the unset default is intended, for that one member:
`[MapProperty(nameof(Src.Note), nameof(Dst.Note), When = nameof(Ready), KeepDefault = true)]` drops this report and
changes nothing that is generated. Written where no null default can be left - no `When` beside it, a nullable or
value-type member, a member with its own non-null default, or an update-into - it accepts nothing and is
[`DWARF116`](#dwarf116). It is an attribute argument (method-level, pair-scoped, or on a co-located host's member);
a `MapWhen` in a `MapConfig` convention class cannot carry it, and the `.globalconfig` switch is what remains there.

## dwarf067
**[GenerateWrapperMap] wrapper is not a single-payload generic** · Error

`[GenerateWrapperMap(typeof(W<>))]` requires `W` to be a generic type with exactly one type parameter and exactly
one member of that parameter's type (a `List<T>` payload is not a single non-collection payload). **Fix:** point
the attribute at a single-payload envelope (`Result<T>`/`Page<T>`/`Envelope<T>`), or declare the wrapper pairs
explicitly with `[GenerateMap<W<A>, W<B>>]`.

## dwarf068
**Unsupported MapConfig expression** · Error

A `MapConfig<S,T>` convention method's fluent call uses a selector that isn't a member-access chain (e.g. a
method call like `s => Identity(s.A)`), or a converter/factory/predicate argument that isn't a method group (e.g.
an inline lambda `v => v`). **Fix:** extract a named method (a method group), or use a plain member selector
(`t => t.A.B`).

## dwarf069
**Conflicting member configuration** · Error

The same destination member is configured more than once — by both an attribute (`[MapProperty<,>]`/
`[MapValue<>]`) and a `MapConfig<S,T>` `.Map`/`.Value` call, or twice within the same `MapConfig<S,T>` method.
**Fix:** remove one of the two configurations for that member.

---

## dwarf070
**A nullable source is assigned to a non-nullable target member** · Warning

Something that may be null is being written into a destination slot whose type says it cannot hold one. That
something is one of four things, and the message says which:

* **`Source member 'X'`** — a nullable reference member of the source type (`string?` into `string`, or `string?` into
  `int` through a converter whose parameter forbids null, `int Parse(string text)`; a conversion operator counts as one). The
  nullability is the one the compiler uses, attributes included: a `[MaybeNull] string` source counts as nullable,
  and a `[DisallowNull] string?` destination counts as non-nullable. `[NotNull]` and `[AllowNull]` are not read,
  so they cannot silence this warning. In a query (`.Project`) an object counts too (`Child?` into `ChildDto`): it is
  written out in place, and a null one is stored as null.
* **`Mapping parameter 'x'`** — an extra parameter on the map method
  (`partial Dst Map(Src s, Child? inner)`), matched to the destination member by name.
* **`The source element mapped into 'Items'`** — a nullable reference *element* of a mapped collection, array,
  span or async stream (`List<Child?>` into `List<ChildDto>`), or a row of a query (`IQueryable<Child?>` into
  `IQueryable<ChildDto>`). The name is the destination member, or the method for a span / async-stream endpoint and for a
  query, because that is what locates the edge.
* **`The source value mapped into 'Lookup'`** — the same thing for a dictionary *value*
  (`Dictionary<string, Child?>` into `Dictionary<string, ChildDto>`).

`NullStrategy` does **not** cover either: it governs nullable *value* types (`int?`) only, and a nullable
*reference* source raw-assigns by design.

Left alone, that raw assignment would also make the **compiler** emit `CS8601` ("possible null reference
assignment") from inside the *generated* file — a warning you cannot fix, in code you cannot edit, and a hard build
break under `TreatWarningsAsErrors`. DwarfMapper null-forgives the assignment and reports this instead, against
your own source, where you can act on it.

**Fix, for a source MEMBER** — pick the one that matches your intent:

| You want | Use |
|---|---|
| a fallback value when the source is null | `[MapProperty(nameof(Src.Name), nameof(Dst.Name), NullSubstitute = "(none)")]` |
| the destination to keep its own default | `[DwarfMapper(SkipNullSourceMembers = true)]` |
| null to be a legal value here | make the destination member nullable (`string?`) |
| to accept the null for **this one member** | `[MapProperty(nameof(Src.Name), nameof(Dst.Name), AllowNull = true)]` — drops this warning for that member only and changes no generated byte (the `!` stays); written where no null can reach, it is [`DWARF116`](#dwarf116) |
| to accept every such null knowingly | `dotnet_diagnostic.DWARF070.severity = none` in a `.globalconfig` (project-wide) |

A query cannot do either of the first two: an expression tree always assigns, and both are refused there
([`DWARF028`](#dwarf028)).

**Fix, for a mapping PARAMETER.** The first two rows above do not apply — both are source-member
instruments, and an extra parameter is not a member of the source type. Two remedies remain:

| You want | Use |
|---|---|
| null to be a legal value here | make the destination member nullable (`ChildDto?`) |
| the parameter never to be null | declare it non-nullable (`Child inner`) |
| to accept the null knowingly | `dotnet_diagnostic.DWARF070.severity = none` in a `.globalconfig` (project-wide) |

**Fix, for a collection ELEMENT or a dictionary VALUE.** The two source-member instruments do not reach these
either — the null is in the *element* type, not in the member — and the destination member being non-nullable
is not what this is about:

| You want | Use |
|---|---|
| null to be a legal element here | make the destination *element* type nullable (`List<ChildDto?>`, `ChildDto?[]`, `Dictionary<string, ChildDto?>`) |
| the converter to handle the null itself | declare its parameter nullable (`ChildDto ToDto(Child? c)`) — it then keeps receiving the null, un-forgiven |
| to accept the null knowingly | `dotnet_diagnostic.DWARF070.severity = none` in a `.globalconfig` (project-wide) |

A nullable element reaching a map method you declared, and one reaching a `[FlattenGraph]` leaf, are both
forgiven **and** reported, on one shared decision, so the `!` and this warning cannot diverge between one edge
and the next.

Whichever it is, the generated code is warning-free: the mapper emits the null-forgiving `!` so no
`CS8601`/`CS8604` reaches a file you cannot edit, and reports this against your own source instead. This
warning is the *suppressible* form of the compiler warnings that would otherwise come from inside the generated
file.

Only fires for a genuinely annotated source (`string?`) flowing into an annotated non-nullable target. Code in
a `#nullable disable` context is *oblivious*, the compiler raises no `CS8601` there, and neither does this — a
legacy codebase is not flooded with warnings about a contract it never opted into.

The same rule, the same report and the same suppression cover a **constructor parameter** bound from a
nullable source member (`new Dst(alias: s.Alias)` where `Alias` is `string?` and the parameter is `string`) —
whether bound by name or through `[MapProperty]`. The message names the source member; the "member" in its
wording is the source side. Before 1.1.0-rc.1 this warning covered object-initializer members only; mapping
parameters, constructor parameters, collection elements and dictionary values are reported from 1.1.0-rc.1.

**Accepting a null for one member.** `AllowNull = true` is read on every `[MapProperty]` form - the
method-level one, the pair-scoped `[MapProperty<S, T>]` (which also reaches a nested or element pair), and the
member-placement form on a co-located `[GenerateMap]` host - and on the `[MapTo]` registry's member form, where
it accepts [`DWARFR15`](#registry-diagnostics-mapto). It reaches a member, a constructor parameter and a
projected member, at `.Map`, update-into and `.Project` alike. It does **not** reach a null *inside* the member
(a collection element or a dictionary value), a null going into a converter's parameter, a mapping parameter,
or a `[FlattenGraph]` leaf: each of those is a different edge with its own remedy in the tables above, and the
project-wide `.globalconfig` switch is what remains for them. A statement no null can reach is reported as
[`DWARF116`](#dwarf116), with the reason.

---

## dwarf071
**Source type has derived types whose members would be dropped** · Info

The source member is declared as a concrete class that something else in your compilation *derives from*. A
mapper resolves members at **compile time from the declared type**, so if that member holds a derived instance
at run time, the members declared only on the derived type are dropped — silently, with no error:

<!-- fence-exempt: illustrates a type shape that triggers DWARF071; a fragment, not a compilable unit -->
```csharp
public class Animal { public string Name { get; set; } = ""; }
public sealed class Dog : Animal { public string Breed { get; set; } = ""; }

public class Kennel { public Animal Pet { get; set; } = new(); }   // may actually hold a Dog
// -> the mapper copies Name and drops Breed.
```

This is the one place where being a compile-time mapper is a genuine disadvantage against a reflective one,
which can dispatch on the runtime type. So DwarfMapper does the next best thing: it tells you.

The same holds for the nodes of a `[FlattenGraph]` walk. Without a `[MapDerivedType]` arm the walk builds every
node from the declared node type, so a derived node met anywhere in the graph comes out as the base DTO without
its extra members; the diagnostic then names the node type, and the fixes below apply to the flatten method. A
node type that is not abstract also needs an arm for itself (`DWARF119`), as any dispatch over a concrete base does.

**Fix** — pick the one that matches your intent:

| You want | Use |
|---|---|
| dispatch on the runtime type | `[MapDerivedType<Dog, DogDto>]` on the mapping method |
| the declared type to be the only type | `sealed` on the source class |
| base members only — that *is* the intent | `dotnet_diagnostic.DWARF071.severity = none` in a `.globalconfig` |

Related: **`DWARF033`** is the same hazard when the source is *abstract or an interface*. That one is an
**Error**, not an Info, and the difference is principled — an abstract source is *necessarily* a derived
instance at run time, so the drop is certain, whereas a concrete base may genuinely hold exactly the base type.

Deliberately quiet: it does not fire for a `sealed` source, nor for a non-sealed class that nothing in the
compilation actually derives from.

---

## dwarf072
**Member has a source match but auto-matching is disabled** · Error

The mapper is declared `[DwarfMapper(AutoMatchMembers = false)]` (explicit-only), and this destination member
has a **same-named source member** — so it *would* have auto-wired, but the mode refuses to do it silently.

This is the **trust-boundary / anti-over-posting guard**. By-name auto-matching is how mass assignment
([OWASP API6](https://owasp.org/API-Security/editions/2019/en/0xa6-mass-assignment/)) happens: an
attacker-controlled field (`IsAdmin`, `Balance`, `Id`) that lines up by name with a protected entity member is
copied with no diagnostic — and `DWARF001` never catches it, because the field *is* mapped. Turning
auto-matching off makes every such wire an explicit, reviewable decision.

<!-- fence-exempt: illustrates the trust-boundary configuration DWARF072 guards; a sample would have to fail the build -->
```csharp
[DwarfMapper(AutoMatchMembers = false)]        // explicit-only: nothing auto-wires
[MapIgnore("IsAdmin")]                          // protected — never assigned
[MapProperty<AddressInput, Address>(nameof(AddressInput.City), nameof(Address.City))]  // allowed, in the object inside
public partial class AccountUpdateMapper
{
    [MapProperty(nameof(Input.DisplayName), nameof(Account.DisplayName))]  // allowed
    [MapProperty(nameof(Input.Home), nameof(Account.Home))]                // an object: its own members are asked for too
    public partial Account Map(Input input);
}
```

**Fix** — for each member the mapper reports:

| You want | For the object the method maps, on the method | For any other pair of types, on the class |
|---|---|---|
| this field to be mapped | `[MapProperty(nameof(Src.X), nameof(Dst.X))]` | `[MapProperty<Src, Dst>(nameof(Src.X), nameof(Dst.X))]` |
| this field to be a fixed/computed value | `[MapValue(nameof(Dst.X), …)]` | `[MapValue<Dst>(nameof(Dst.X), …)]` |
| this field left alone (protected) | `[MapIgnore("X")]` | `[MapIgnore<Dst>("X")]` |

The two that name the `Dst` alone hold for every map into it, whatever it is made of. The message names the directive that fits,
and the code fix writes it where it belongs; *Fix all* does so for a whole file or project. A member that is `required` cannot be
left alone ([`DWARF079`](#dwarf079)), so for one the message offers a value instead, or the mapping alone where a `[MapValue]` is not
followed: for a node of a `[FlattenGraph]`, and for a member that a parameter of the constructor sets as well. An `init`-only member
of an update cannot be mapped at all, and is [`DWARF007`](#dwarf007).

**It holds wherever a name would decide**: for the members of an object inside, of an element of a collection, a span or a stream, of
a dictionary's value, of an arm of a `[MapDerivedType]` or a union, of a node of a `[FlattenGraph]`, and of an object inside a query;
for the parameters of a constructor, so that `record Dst(int Id)` is asked for like `class Dst { public int Id { get; set; } }`; and
for the leaves of a `[Flatten]`, which are named by their path (`[MapProperty("Home.City", "City")]`). A parameter that a constructor
has to be given cannot be ignored, and the message says so. Not asked for is what no name decides: an additional parameter of the
mapping method, which the caller hands over for that member; an object that is assigned as it is; and a `[Reinterpret]`, which copies
by position.

Related: `DWARF001` is the *other* completeness case — a destination member that has **no** source at all.
`DWARF072` is specifically "a source exists, but I won't auto-wire it here." See
[`SECURITY.md`](SECURITY.md#over-posting--mass-assignment-guidance-consumer-responsibility).

---

## dwarf073
**`[MapProperty(StringFormat=)]` is not applicable here** · Error

A `StringFormat` was given where it cannot apply. It formats a value into a string —
`source.ToString(format, InvariantCulture)` — so it is valid **only** when the destination member is `string`
and the source implements `System.IFormattable` (`int`, `decimal`, `DateTime`, `Guid`, `TimeSpan`, …), and
**not** alongside `Use=` (the converter already produces the value). A `char` implements the interface and takes no
notice of the format, so it is refused as a `bool` is, which does not implement it.

<!-- fence-exempt: attribute fragments shown to contrast StringFormat targets; not a compilable unit -->
```csharp
[MapProperty(nameof(Src.When), nameof(Dst.When), StringFormat = "yyyy-MM-dd")]   // DateTime -> string ✓
[MapProperty(nameof(Src.Amount), nameof(Dst.Amount), StringFormat = "F2")]        // decimal  -> string ✓
```

The provider is always `InvariantCulture`, by design — the formatted output must be stable across deployments
and threads, not shift with the ambient culture (see [`SECURITY.md`](SECURITY.md), the culture-footgun row).
**Fix:** map to a `string` member, drop `Use=`, or remove the `StringFormat`.

---

## dwarf074
**`[MapCollectionKey]` cannot be applied here** · Error

`[MapCollectionKey("Member", "Key")]` merges an update-into collection member by key instead of replacing it,
but the upsert has a defined scope and refuses anything outside it rather than silently replacing:

- the named member must be a **`List<T>`** on both source and destination;
- the element type must be the **same** on both sides (the common Entity↔Entity update);
- the key must be a **readable member** of the element type.

<!-- fence-exempt: attribute fragment illustrating [MapCollectionKey]; no sample covers update-into merge yet -->
```csharp
[MapCollectionKey(nameof(Order.Lines), nameof(OrderLine.Id))]
public partial void Merge(OrderUpdate src, Order dst);   // dst.Lines merged by Id, not replaced
```

Merged in place: an element whose key matches an existing one updates that slot, a new key is added, and
existing elements the update didn't mention are kept — so the list instance and its untouched elements survive
(contrast `DWARF065`, whole-collection replacement). **Fix:** meet the scope above, or drop the attribute to
accept whole-collection replacement.

---

## dwarf075
**`[FlattenGraph]` leaf member was not flattened** · Warning

A graph node carried a **data-bearing complex leaf** — a nested object, collection, or dictionary member such as
`List<string> Tags` or `Money Price` — that could not be flattened, so the destination member is left at its
default. This is reported only under `ReferenceHandling = Preserve`: there, the helper synthesized for such a
leaf may later be force-marked recursion-capable (three parameters) while the flat-node helper calls it with
one, so emitting the call would not compile. Outside Preserve the leaf **is** flattened normally.

Note this is different from **edge** members (the navigation properties named in `[FlattenGraph(...)]`), which
are deliberately set to `null` — that topology degradation is the whole point of flattening a graph. A *data*
leaf going missing is not, which is why it is reported instead of silently dropped.

A collection that is block-copied or widened (`int[]` to `long[]`, `List<int>` to `List<long>`) is refused for a
second reason. Its helper would compile, but it copies without tracking: two nodes that share ONE source list would
each get their own destination list, where the same mapper's plain `Map` keeps them one. The member is left at its
default and reported, like every other collection leaf.

**Fix:** leave the member out on purpose with `[MapIgnore<NodeDto>("Tags")]` on the mapper, which an `[AfterMap]` hook of
the method can still fill, or use `ReferenceHandling = None` for this mapper if the graph does not need reference
preservation. A `[MapProperty]` for the node's pair does not help: it does not reach the nodes.

## dwarf076
**Source and target are the same type** · Warning

A declared create-map maps a type to **itself** — `[GenerateMap<Dto, Dto>]`, or `partial Dto Map(Dto s)` — so the
generated method is just a **shallow copy** of every member. The completeness gate cannot object here: a type
trivially satisfies itself, so every destination member resolves and the map is "complete" and silent. In
practice this is almost always a mistyped type argument (`[GenerateMap<Dto, Dto>]` where the entity was meant),
and the cost of the silence is that the mapper looks wired up while mapping nothing across.

**Deliberately exempt:**

- **Update-into** — `partial void Update(Order src, Order dest)` (or the fluent `partial Order Update(…)`).
  Copying values onto an *existing* instance of the same type is a real pattern (refreshing a tracked entity
  from a detached one), so it is never reported.
- **Auto-synthesized nested pairs** — if `Src.Child` and `Dst.Child` are both `Leaf`, the generator synthesizes a
  `Leaf → Leaf` pair. That reflects the shape of your graph rather than anything you typed, and there would be
  nothing to fix, so it stays quiet.

**Fix:** correct the type argument to the target you meant. If a shallow clone genuinely *is* what you want, say
so where it is:

| Scope | Statement |
|---|---|
| this one method | `[MapClone] public partial Dto Copy(Dto source);` - changes nothing that is generated |
| every same-type map of the mapper class | `[SuppressMessage("DwarfMapper", "DWARF076:…")]` on the class - the per-site answer for a `[GenerateMap<Dto, Dto>]`, which has no method to carry `[MapClone]` |
| the whole project | `dotnet_diagnostic.DWARF076.severity = none` in a `.globalconfig` |

A `[MapClone]` on a method that is not a same-type create map - its types differ, or it is an update-into, span,
stream or projection map, none of which this id judges - accepts nothing and is [`DWARF116`](#dwarf116). This is a
Warning, so a warnings-as-errors build still fails until you make that choice explicit.

> **`#pragma warning disable DWARF076` does not work**, and neither does a pragma for any other `DWARF…` id.
> Pragmas are applied by the compiler's diagnostic filtering, which source-generator-reported diagnostics do
> not pass through — a Roslyn limitation rather than something DwarfMapper can honour. Use `[SuppressMessage]`
> for an in-file, next-to-the-code hatch, or a `.globalconfig` to change the rule project-wide.
> An `.editorconfig` does not reach it either.

---

## dwarf078
**No code was generated for this mapper** · Warning

Reported once per mapper class that had at least one DwarfMapper **error**. It is not a problem in its own
right — it is a **signpost for the wall of `CS8795` that is about to appear**.

When any **class-level** diagnostic on a class is an error, the generator emits **nothing at all** for that
class. That is the right call (half-generated code produces worse errors than none), but it means every
`partial` mapping method on the class loses its implementing part simultaneously, and the build fills with
`CS8795: … must have an implementing part`.

Two errors are **not** class-level. [`DWARF028`](#dwarf028), an untranslatable projection member, is a fact
about one `Project` method and says nothing about the `Map` methods beside it. [`DWARF001`](#dwarf001), an
unmapped destination member, is a fact about one method's pair and one method's `[MapIgnore]` set — its own
remedy names the method — and says nothing about the method beside it. Either way that one method is withheld,
the rest of the mapper is generated as usual, and [`DWARF096`](#dwarf096) or [`DWARF097`](#dwarf097) — not this
diagnostic — signposts the single `CS8795` that follows. A method raising `DWARF001` **together with** a
class-level error keeps the whole-class kill, and so does an incomplete *synthesized* pair, which is shared by
every route that reaches it.

That wall is ambiguous, and both readings are common:

| What you see | Actual cause |
|---|---|
| Many `CS8795`, **plus** `DWARF078` and the errors it names | the generator ran and refused — fix the `DWARF…` errors |
| Many `CS8795`, **no** `DWARF…` diagnostics at all | the generator never ran — the project is missing the analyzer reference |

The second case is easy to hit, because a package's generator does **not** flow to other projects through a
`ProjectReference`: each project that declares mappers needs its own `PackageReference` to DwarfMapper, even when
a project it references already has one. See [`howto/common-changes.md`](howto/common-changes.md).

**Fix:** fix the errors listed in the `DWARF078` message; the `CS8795`s disappear with them. Do not start by
investigating the `CS8795`s — they are a cascade, and there will be one per mapping method regardless of how
many real problems there are.

---

## dwarf079
**[MapIgnore] cannot ignore a required member** · Error

`[MapIgnore("X")]` where `X` is declared `required` on the destination. Ignoring a member means omitting it
from the generated object initializer, and C# refuses that with **`CS9035`** — reported against *generated*
code, with nothing linking it back to the attribute that caused it.

<!-- fence-exempt: illustrates the shape that TRIGGERS DWARF079; a compiling sample would defeat the point -->
```csharp
public class Doc { public required string Id { get; set; } public string Name { get; set; } = ""; }

[DwarfMapper]
public partial class M
{
    [MapIgnore(nameof(Doc.Id))]     // DWARF079 — Id is required
    public partial Doc Map(Src s);
}
```

**Fix — pick the one that matches your intent:**

| You mean | Write |
|---|---|
| "the caller assigns it right after mapping" | `[MapValue(nameof(Doc.Id), "")]` — a placeholder that is immediately overwritten |
| "it comes from somewhere else in the source" | `[MapProperty(nameof(Src.Something), nameof(Doc.Id))]` |
| "it genuinely has no value here" | drop `required` from the member |

The `[MapValue]` route is the usual answer when migrating: a repository or factory sets the real id on the next
line. Say so in a comment — a placeholder that is never observed is fine, one that reaches storage is not. For an object inside
another one it stands on the mapper class and names the type, `[MapValue<Doc>(nameof(Doc.Id), "")]`, as the message then says.
There it holds for every map into a `Doc`.

> **Why this is common when migrating from AutoMapper.** AutoMapper constructs destinations *reflectively*,
> which bypasses the `required` rule entirely, so `.Ignore()` on a required member simply leaves it `null`.
> DwarfMapper emits ordinary C# and cannot.

Not reported when the chosen constructor carries `[SetsRequiredMembers]`: it has set the member already, so ignoring it
is legitimate.

A node of a `[FlattenGraph]` takes no `[MapValue]`, and neither does a member that a parameter of the constructor sets as well
(`DWARF042`), so there the member is mapped, or no longer `required`. A node is made by
the constructor without parameters, or by one whose parameters all have a default where there is none. It is that one's
`[SetsRequiredMembers]` that counts.

**A member that a constructor parameter sets** is reported as well when the parameter has no default, as in every
positional record: C# has no call that leaves such a parameter out.

<!-- fence-exempt: illustrates the shape that TRIGGERS DWARF079; a compiling sample would defeat the point -->
```csharp
public record Doc(string Id, string Name);

[DwarfMapper]
public partial class M
{
    [MapIgnore(nameof(Doc.Id))]     // DWARF079 — the constructor has to be given Id
    public partial Doc Map(Src s);
}
```

| You mean | Write |
|---|---|
| "it keeps a value of its own" | a default for the parameter: `record Doc(string Name, string Id = "")` |
| "it comes from somewhere else in the source" | `[MapProperty(nameof(Src.Something), nameof(Doc.Id))]` |
| "another constructor does without it" | `[DwarfMapperConstructor]` on that constructor |
| "I meant another map of this mapper" | the ignore on the method of that map, or `[MapIgnore<TTarget>("Id")]` |

A parameter that has a default is left to it, and of several constructors one without the parameter is chosen, so neither
is reported. `[MapValue]` is no way out here: it does not reach a constructor parameter (`DWARF042`). In a projection a
default does not help either, since an expression tree can leave no argument out; that is `DWARF028`.

**`IgnoreObsoleteMembers`** leaves an `[Obsolete]` member out as a `[MapIgnore]` does, so one that is `required`, or
that a parameter without a default sets, is reported as well. Besides the ways above, a `[MapProperty]` that names the
member maps it all the same.

---

## dwarf080
**A [MapConstructor] factory cannot assign this member** · Info

The pair names a `[MapConstructor]` factory, and an `init`-only or `required` destination member has a matching
source member. The factory owns construction, so the generator cannot assign that member afterwards
(`CS8852` forbids it) — the mapped source value is **discarded** and the member keeps whatever the factory set.

The same goes for a read-only member. The hint is only reported when a source member would actually have supplied a value.
A factory-owned member that nothing maps to loses nothing.

**A `[MapProperty]` that names such a member is reported as a warning.** The hint is mild because the factory may mean its
own value. A directive says that somebody meant another one, and it is not followed.

<!-- fence-exempt: illustrates the shape that TRIGGERS DWARF080; a compiling sample would need a whole factory + type pair to make one attribute line legible -->
```csharp
// Identifier is init-only, so Create() owns it — and Src.Identifier is silently dropped.
[GenerateMap<Src, Dst>]
[MapConstructor<Src, Dst>(nameof(Create))]   // DWARF080 on Identifier
```

**Fix — prefer the first:**

1. **Bind the constructor parameters instead of naming a factory.** Direct construction fills an *object
   initializer*, and `init` members **are** assignable there:

   <!-- fence-exempt: the contrasting FIX for the shape above; paired with it for legibility -->
   ```csharp
   [GenerateMap<Src, Dst>]
   [MapProperty<Src, Dst>(nameof(Src.Index), "number")]   // binds the ctor PARAMETER
   ```

   This is the better default generally — a factory is also invisible to synthesized element mappers, so a
   collection pair over the same types cannot reuse it.
2. Have the factory take the value as a parameter.
3. `[MapIgnore("X")]`, in place of any `[MapProperty]` for the member, to state that the factory's value is intended. The
   point is that the choice be explicit, not that factories be forbidden.

**Why Info and not Warning.** The generator cannot read the factory body, so it cannot tell a factory that
deliberately supplies its own value from one that forgot — and both are legitimate designs. Escalate with
`dotnet_diagnostic.DWARF080.severity = warning` in a `.globalconfig` where the stricter reading is wanted.

---

## dwarf081
**The same nested pair is synthesized two different ways** · Info

Two mappers each auto-synthesize a private helper for the same nested `(S, T)` pair, and the two copies do not
agree. A synthesized helper inherits the policy of the mapper that **reached** it, so a class-level option set
on one mapper and not the other produces one pair of types mapped two different ways in one assembly.

Both copies compile. Both are correct in isolation. Nothing else in the build reports it.

<!-- fence-exempt: the point is the two DECLARATIONS differing; a runnable sample would bury one attribute under a type graph -->
```csharp
[DwarfMapper]                                   // Outer -> OuterDto, and Inner -> InnerDto with it
[GenerateMap<Outer, OuterDto>]
public partial class Replace;

[DwarfMapper(SkipNullSourceMembers = true)]     // …and a SECOND Inner -> InnerDto, null-guarded
[GenerateMap<Outer, OuterDto>]
public partial class Patch;                     // DWARF081: the two copies treat Note differently
```

**Fix — pick the one that matches the intent:**

1. **Narrow the differing option to the pair that needs it.** `[MapNullSkip<Inner, InnerDto>]` on both mappers
   makes the nested pair's null policy a property of the *pair* rather than of whichever class reached it, so
   the copies agree again while the classes still differ at the top level.
2. **Declare the pair once and share it** — a partial method, or `[GenerateMap]` on one mapper — so there is
   only one mapping to disagree about.
3. **Accept it deliberately**, and say so where the two mappers are declared.

The message names both mappers, the pair, and the member whose treatment differs — the helper itself is private
and generated, so naming *that* would send you to code you never wrote.

**Why Info and not Warning.** Two mappers configured differently is a design, not a defect. And the reported
divergence is detected by comparing the generated *models*, so it fires for a difference from any cause —
`NullStrategy`, `CaseInsensitive`, `EnumStrategy`, a converter reserved in one mapper and not the other — not
only for the options someone thought to enumerate.

> **A common cause.** Splitting patch-merge maps from ordinary ones into two mapper classes, one with
> `SkipNullSourceMembers = true`, yields one null-guarded and one unguarded copy of every nested pair the two
> share. `[MapNullSkip]` on a method, or `[MapNullSkip<TSource, TTarget>]` for a pair, lets both maps stay on one
> class.

---

## dwarf084
**[RestatesBase] cannot identify the base pair** · Error

`[RestatesBase<TSource, TTarget>]` declares that a pair restates the configuration of the pair for their base
types, so the two can be checked against each other. It changes no emitted code — it exists so `DWARF085` has
something to compare. This fires when there is nothing to compare against:

| Cause | Fix |
|---|---|
| the named pair is not declared on this mapper | add `[GenerateMap<TSource, TTarget>]` (or a partial method), or fix the type arguments |
| no base pair is declared | declare the base pair on the same mapper, or drop the attribute |
| two base pairs sit at the same depth | declare the one you mean and remove the other |
| the base pair only hands its objects on (`[MapDerivedType]`), with no arm for its own types | declare a pair of base types that maps members, or drop the attribute |
| the named pair itself does only that | put the attribute on the pairs its arms lead to |
| the base pair has two maps of one kind, and neither bears the name of the map that restates it | give the map and the one it restates one name |

**Fix:** whichever row above applies — the message names the case.

A base pair is one whose **source is a base class of `TSource`** and whose **target is a base class of
`TTarget`**, declared on the same mapper. Only base classes are walked: an interface base has no single
distance, so "the nearest one" would be a coin toss — and a coin toss deciding which configuration a drift
check compares against is worse than refusing.

> **Why refused rather than skipped.** The author asked for a check. A check that silently does not run is
> precisely the drift risk they were guarding against — the same reasoning as `DWARF082`.

---

## dwarf085
**Restated base configuration has drifted** · Warning

A pair declared with `[RestatesBase]` no longer maps a member the way its base pair does — either it maps it
**differently**, or it does not map it **at all**, or it maps one that the base pair **ignores**.

<!-- fence-exempt: the drift is the difference between two DECLARATIONS; a runnable sample would bury it -->
```csharp
[GenerateMap<Command, CommandDto>]
[MapProperty<Command, CommandDto>(nameof(Command.Raw), nameof(CommandDto.Text), Use = nameof(Clean))]

[GenerateMap<AliasCommand, AliasCommandDto>]
[RestatesBase<AliasCommand, AliasCommandDto>]
[MapProperty<AliasCommand, AliasCommandDto>(nameof(Command.Raw), nameof(CommandDto.Text))]  // DWARF085: no Use=
```

**Fix:**

1. **Restate the base configuration here.** The mechanical answer, and usually the right one.
2. **`[RestatesBase<S, T>(Overrides = new[] { "Member" })]`** if the difference is intended. An override is a
   decision, and a decision should be visible where it is made — listing the member exempts exactly that one
   and leaves every other member guarded.

Both are a code fix away: the lightbulb offers *Restate the S -> T configuration here* and *Mark 'Member' as a
deliberate override*.

### Why this exists instead of `IncludeBase`

DwarfMapper has no inheritance primitive, deliberately: every pair's configuration stays literally visible at
its own declaration, so a reader of one pair never has to go and find what some other pair decided on its
behalf. The cost is restatement, and that cost splits in two — **typing it** is mechanical, annoying and over
once; **drifting from the base later** is silent, and it only ever drifts toward wrong data.

This closes the second half without introducing override semantics that would have to interact with
pair-scoped attributes, `[MapDerivedType]` and the policy layer.

### What is compared

The **resolved mappings**, not the attribute text. That is what catches a restatement which is present but no
longer does the same thing — the case a "mirrors base" comment convention cannot see.

A member is compared whether the map assigns it or a constructor takes it: the two are the same mapping when the value
is the same. A parameter goes by the name of the member it sets, in the message and
in `Overrides`, and a dotted target by its whole name (`Address.City`). A `[MapIgnore]` counts as well: the base pair
leaves that member alone, and a derived pair that maps it has to say that it means to.

Where a pair has several maps, each map of the derived pair is compared with the one of its own kind: an update-into
with an update-into, then the one that takes the same mapping parameters, then the one of the same name. What builds the
object is not compared (a constructor, a factory), so a member that nothing but the factory of the base pair sets is not
missed in a derived pair that has none. Neither are hooks, which run for every pair their types fit.
Projections, span maps and stream maps are left out: they map a sequence, and the pair is one of objects.

Auto-matched members are compared too and agree trivially. A member the derived target **redeclares with a
different type** (`new`) is exempt: two different members wearing one name, whose mappings are supposed to
differ.

---

## dwarf082
**[ProvidesMap] method cannot be registered** · Error

`[ProvidesMap]` marks a **hand-written** method for registration into the ambient registry, so a shape the
generator cannot express is still reachable through `IDwarfMapper`. The registry holds every map as a
`Func<object, object>`, so the method must match that shape:

| Requirement | Why |
|---|---|
| `public` | the registration is called from generated code in the same assembly, and the pair is resolvable from any other |
| exactly one parameter | the registry passes one source value |
| returns a value | a `void` method has nothing to hand back |
| both types publicly nameable | a cross-assembly consumer has to be able to name the pair |

Static and instance methods are both fine — a static one is invoked on the type and needs no cached instance.

**Fix:** adjust the signature, or remove the attribute if the method is a helper rather than a map.

> **Why this is refused rather than skipped.** The author asked for a registration. Dropping a mis-shaped one
> quietly would leave every facade call site for that pair throwing `DwarfMapMissingException`, with nothing
> to explain why — which is the exact failure `[ProvidesMap]` exists to prevent.

### When to reach for `[ProvidesMap]`

Some conversions are legitimately not mapping *shapes*. The common one is an object that **holds** a
collection, mapped to the collection itself — one side is a container, the other an element sequence:

<!-- fence-exempt: the shape is the point; a fuller sample would bury it -->
```csharp
[ProvidesMap]
public ICollection<QuoteData> ToQuotes(UserQuotesDocument document) =>
    document.Quotes.Select(Map).ToList();     // delegates to the generated element map
```

Without the attribute this is an ordinary method: nothing registers it, so `mapper.Map<ICollection<QuoteData>>(doc)`
throws, and an equivalence test that resolves maps through `IDwarfMapper` reports the pair as not registered
even though the code is correct.

Note the registry does **not** wrap your method — it calls it. A hand-written map carries its own argument
guards, unlike a generated one.

---

## dwarf083
**Enum maps to strings that are not its member identifiers** · Info

A declared enum↔string mapping involves an enum whose string form is redirected by
`[EnumMember(Value = "…")]` or `[Description("…")]`. Those are the values that will be **written and read**.

The precedence is deliberate and useful — it is how `InProgress` serializes as `"in_progress"` with no custom
converter. This exists because of the case where it is *not* what anyone intended:

<!-- fence-exempt: shows the hazard; a "correct" version would not demonstrate it -->
```csharp
public enum DispatchChannel
{
    [Description("Next-Day")] NextDay,   // put here for a combo-box label…
    Standard
}
```

`[Description]` is overwhelmingly a **display** annotation. Here it becomes the **persistence** format: the
map writes `"Next-Day"` where a store built by a previous mapper's `.ToString()` holds `"NextDay"` — and the
string→enum direction stops parsing the existing values for the same reason.

**Fix — pick the one that matches your intent:**

| You mean | Do |
|---|---|
| the attribute IS the wire format | nothing; this is working as intended |
| the attribute is for display only | remove it from the members you persist, or map through `[MapProperty(Use = …)]` with a converter that returns the identifier |

Reported **once per enum**, naming the first few divergent members and the total, because an enum annotated
for display usually annotates most of its members.

Not reported for `[Flags]` enums: their string form is the comma-joined list `Enum.ToString` builds from
identifiers, so the attributes do not apply.

---

## dwarf086
**Manifest attribute is emitted by the generator** · Error

`[assembly: DwarfProvidesMap(…)]` and `[assembly: DwarfRequiresMap(…)]` are **output, not input**. The
generator writes one entry per map an assembly registers or consumes, and the `[DwarfMapperValidationRoot]`
compilation reads those entries back out of referenced metadata to decide [`DWARF061`](#dwarf061). Writing one
by hand is therefore not a shortcut — it is an assertion about this assembly that nothing checked:

<!-- fence-exempt: the shape IS the error; a compiling sample cannot demonstrate a refusal -->
```csharp
[assembly: DwarfProvidesMap(typeof(Legacy), typeof(Modern))]   // DWARF086
```

That row satisfies a `DwarfRequiresMap` row for a pair no assembly actually registers, so the whole-graph
check passes and the failure moves back to the first call site at run time (`DwarfMapMissingException`) —
which is precisely what `DWARF061` exists to pull forward.

**Fix — declare the thing itself and let the generator write the manifest:**

| You meant | Write this instead |
|---|---|
| this assembly **consumes** a cross-assembly map | `[assembly: UsesMap<TSource, TDestination>]` — or nothing at all, since a direct `IDwarfMapper.Map<…>` call site is detected automatically |
| this assembly **provides** a map | declare the map: `[GenerateMap<TSource, TTarget>]` on a `[DwarfMapper]` class, or `[ProvidesMap]` on a hand-written method |
| I was mirroring a referenced assembly's manifest | delete it; the root reads that assembly's own metadata directly |

Only **hand-written** occurrences are refused. The generator's own emission arrives in a `.g.cs` file and is
recognised as its own, so an ordinary multi-assembly build never sees this diagnostic.

> **Why this is refused rather than ignored.** Ignoring it would still leave the attribute reading, to the
> next person, like a supported way of declaring a map — and the one thing it is guaranteed not to do is make
> the map exist.

---

## dwarf087
**Duplicate `[FlattenGraph]` destination collection** · Error

`[FlattenGraph]` is `AllowMultiple`, so one method may flatten **several** graphs — but each directive
contributes its own initializer for the collection it names, and two directives naming the **same** collection
therefore assign it twice:

<!-- fence-exempt: the shape IS the error; a compiling sample cannot demonstrate a refusal -->
```csharp
[FlattenGraph("Entry", "Nodes")]
[FlattenGraph("Entry", "Nodes")]   // DWARF087 — 'Nodes' is filled twice
public partial RootDto Map(Root r);
```

Emitted as written, that shape is `new RootDto { Nodes = …, Nodes = … }`, and the build fails with
`CS1912: Duplicate initialization of member 'Nodes'` — pointing at a generated file you never wrote and cannot
edit. That is why this is an `Error` rather than a `Warning`: there is no version of the program that builds.

**Fix:**

| You meant | Do |
|---|---|
| the second directive is a copy-paste | delete it |
| flatten a second graph as well | name a **different** collection member on the destination type, as [`FlattenGraph`](options.md) intends |
| merge two navigations into one collection | not supported; give each its own collection, or flatten one and map the other with `[MapProperty]` |

Keyed on the **destination collection**, not on the two directives being character-identical:
`[FlattenGraph("Entry", "Nodes")]` beside `[FlattenGraph("Other", "Nodes")]` would produce the same `CS1912` from
two directives that are not duplicates of each other at all. Both shapes are refused.

> **Refused rather than collapsed**, matching [`DWARF011`](#dwarf011) on `[MapProperty]`. Silently keeping one
> of the two would hide a copy-paste mistake from the only person able to fix it — and if the intent was the
> second directive rather than the first, the collapse would quietly pick the wrong one.

---

## dwarf088
**Member-placement directive written on a mapper** · Error

`[MapProperty]` and `[MapIgnore]` each cover **two placements** behind one name, and each placement has its
own constructor. The member form belongs on a member of a type that declares its own mapping — a `[MapTo]`
source, a `[GenerateMap]` host — where "the annotated member" is a real thing:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[MapProperty("Name")]              // DWARF088 — member form: binds 'Name' to itself
[MapIgnore]                        // DWARF088 — member form: names nothing to ignore
public partial Target Map(Source s);
```

On a mapper class or a mapping method there **is** no annotated member: the mapping is declared by the method
and the DTO pair is two ordinary types, so neither directive has anything to act on.

**Fix — supply the argument the method form takes:**

| You wrote | You meant | Write |
|---|---|---|
| `[MapProperty("Name")]` | map a source member to a differently-named destination | `[MapProperty("Name", "FullName")]` |
| `[MapProperty("Name", Use = nameof(F))]` | convert a member with `F` | `[MapProperty("Name", "Name", Use = nameof(F))]` |
| `[MapIgnore]` | exclude a destination member from `DWARF001` | `[MapIgnore("Extra")]` |

The `[MapProperty]` half is the sharper of the two, because the named arguments ride on that **same**
one-argument constructor: `[MapProperty("Name", Use = "F")]` is `ctor(1)` plus a property initializer, so the
converter, the `When` predicate, the `NullSubstitute` and the `StringFormat` would be discarded along with the
binding. A caller who names a conversion method would get auto-matching.

**Three placements, not two.** The same id also covers a `[MapProperty]` or `[MapIgnore]` written on a
**member of the mapper class itself** — a property or field of your `[DwarfMapper]` type. That member belongs
to the mapper, not to either type of any pair it maps, so no resolution step ever looks at it and **every**
form is inert there, the class/method form included. The two remedies differ and the message says which
applies:

| Where you wrote it | What was wrong | Remedy in the message |
|---|---|---|
| Member form, on the mapper class or a mapping method | The wrong **overload** | Supply the missing argument (the table above) |
| Member form, on a member of the mapper class | The wrong **kind of type** — the member form belongs on a `[MapTo]` source or a `[GenerateMap]` host | Name the destination and move it to the class or the method |
| Class/method form, on a member of the mapper class | The wrong **symbol** — this overload *is* the one the mapper reads, just not from there | Move it to the mapper class or to a mapping method |

A directive on a member of a real `[GenerateMap]` **host** is a different question and is *not* reported here:
there the annotated type is a mapped type and its members are read as intended. A host directive that cannot
be placed is [`DWARF089`](#dwarf089).

> **Refused whichever way you read it.** Honouring `[MapProperty("Name")]` at a method would bind `Name` to
> itself — the identity binding auto-matching already produces, so it is a no-op by construction and cannot be
> what the caller wanted. Discarding it evaporates a binding they wrote explicitly. Only saying so lets them
> fix it.

> **An `Error`, matching its registry mirror `DWARFR04`.** A blocking DwarfMapper error suppresses the whole
> class's emission, so the partial mapping method loses its implementing part and the refusal arrives alongside
> `CS8795` (see
> [`DWARF078`](#dwarf078)). That cost is paid by **every** blocking DwarfMapper error — [`DWARF011`](#dwarf011)
> and [`DWARF087`](#dwarf087) refuse the same duplicate-directive shape on the same class and are both Errors —
> so it cannot decide the severity of this one. What this id refuses is silent data loss:
> `[MapProperty("Name", Use = nameof(F))]` on a mapper discards the converter, the `When` predicate, the null
> substitute and the format string along with the binding, and hands you auto-matching instead. A
> `.globalconfig` downgrade does not let the build proceed: it changes how the diagnostic is reported, and the mapper
> class is still not generated, so fix the call sites.

---

## dwarf089
**Directive on a co-located host member cannot be applied** · Warning

The inverse of [`DWARF088`](#dwarf088). A co-located `[GenerateMap<S, T>]` host **declares its own mapping**,
so a member of the host *is* part of that declaration and takes the **member** form. The host is the
destination, so the one argument names the **source** member it is filled from — the mirror image of the
`[MapTo]` registry, where the annotated type is the source and the argument names the destination.
`[MapProperty("Full")]` on a `Name` member means *`Name` comes from `Person.Full`*; a bare `[MapIgnore]` means
*never assign this member*. Anything else acts on nothing:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[GenerateMap<Person, PersonDto>]
public sealed class PersonDto
{
    [MapProperty("Full", "Name")] public string Name { get; set; } = "";  // DWARF089 — method form
    [MapIgnore("Age")]            public int Age { get; set; }            // DWARF089 — names it twice
}
```

Refused rather than dropped, in all four shapes:

| You wrote, on a host member | Why it cannot apply | Write |
|---|---|---|
| `[MapProperty("Full", "Name")]` | the method form names a source *and* a destination; here the destination is the annotated member | `[MapProperty("Full")]` |
| `[MapIgnore("Age")]` | the method/class form names what to exclude; here that is the annotated member | `[MapIgnore]`, or `[MapIgnore("Age")]` on the **host class** |
| two directives, one declared pair | stacked directives bind **positionally**, one per pair in source order | one directive (it applies to every pair), or exactly one per pair |
| any member directive on a host that is not the destination of a pair it declares | its members are part of no mapping | move it to the destination type, or use `[MapProperty<TSource, TTarget>]` / `[MapIgnore<TTarget>]` on the class |

The named arguments ride on that same one-argument constructor, so `Use`, `When`, `NullSubstitute` and
`StringFormat` are carried with the binding — and dropped with it.

**A member the host inherits is part of the declaration as well**, and an override without a directive of its own keeps
those of the member it overrides. What the host says of the member itself, on its class or on an override, holds over
them. A method that such a directive names is looked for in the host first and then in its base classes.

A base class may serve other hosts and have maps of its own, so every map into the host is asked by itself. One that
cannot follow the directive goes by the member's own name, and that is reported at the host, where the answer belongs:

| On a member of a base class | It is not followed, because |
|---|---|
| `[MapProperty("Full")]` | the source of this map has no `Full` |
| `[MapIgnore]`, where the base class is the source of a `[MapTo]` | it is about the maps out of that class |
| stacked directives | the host declares another number of maps into itself |
| stacked directives, one of them `[MapIgnore]`, where the base class hosts maps of its own | they go with those maps, and none is from this source or from one type that it derives from |

Write on the host's class what holds: `[MapIgnore<TTarget>("Member")]`, or
`[MapProperty<TSource, TTarget>("Source", "Member")]`. Nothing is reported where a name is about other maps alone: on a
member of a `[MapTo]` source it is a destination's, and on a member of another host it can be that of one of its sources.

> **Why a Warning.** A blocking error suppresses the whole host's emission, so the generated `<Host>Mapper`,
> its convenience extension and its DI registration all vanish and every call site meets `CS1061` instead of
> the refusal. (Not the reasoning of [`DWARF088`](#dwarf088), which is an `Error`: there the directive's whole
> payload is discarded, here it is one directive dropped off an otherwise-emitted host.) The offending
> directive is dropped and the rest
> of the host's mapping is emitted as though it had not been written. Escalate with
> `dotnet_diagnostic.DWARF089.severity = error` in a `.globalconfig` where the stricter reading is wanted.

---

## dwarf090
**Directive does not reach an object that is mapped here** · Warning

What stands on a mapping method is about the object that the method maps. A directive that names no pair of types holds
for this one object, and for none that the method hands to another map:

- The map of a **collection**, a **span map** and an **async-stream map** hand on each element.
- A **query** whose rows are collections (`IQueryable<List<Town>>`) writes each element out by what the mapper says of its pair.
- A method with `[MapDerivedType]` hands each object to the map of its own type, and the map of a C# **union** each case.
- An **update** maps the object it is given itself. An object of the same types that it finds inside that one is made anew,
  by the map of their pair.

That other map is shared by every route to its pair. It goes by the directives that **name the pair**, and by what stands
on a method that is declared for the pair. A directive on the first method never arrives there:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [MapIgnore("Note")]                            // DWARF090 — each Town of the list is mapped with its Note
    public partial List<TownDto> MapAll(List<Town> towns);

    [MapIgnore("Note")]                            // DWARF090 — holds for an Animal; a Dog is mapped with its Note
    [MapDerivedType<Dog, DogDto>]
    [MapDerivedType<Animal, AnimalDto>]
    public partial AnimalDto Map(Animal animal);

    [MapIgnore("Note")]                            // DWARF090 — holds for `into`; into.Next is made with its Note
    public partial void Put(Node from, NodeDto into);
}

[DwarfMapper]
[MapIgnore("Note")]                                // DWARF090 — holds for a House; the Town in it is mapped with its Note
public partial class Houses
{
    public partial HouseDto Map(House house);
}
```

Left unreported, the same line would leave a member out of one map and let the next one copy it, saying nothing.

The message names the pair, says what becomes of the member there, and what to write. A directive is reported once for
each pair whose objects have what it names and are mapped as if nothing were said of it. Nothing is reported

- where the pair has an answer of its own about the member: a directive that names the pair, or one on its declared map.
  `[MapShare]`, `[Reinterpret]` and `[MapDenseEnumKeys]` say there how a member is copied and not what from, so a plain
  rename is reported beside them;
- where the member comes out the same: a `[MapProperty("Id", "Id")]`, or a `[MapNullSkip]` where no source can be null.

A directive that nothing mapped there could go by is reported as well: on the map of a `List<int>`, or with a name that no
element has.

A `[MapIgnore]` on the mapper **class** holds for every pair of types that the class **declares**, by a mapping method, a
query or a `[GenerateMap]`, wherever an object of the pair is met. An object of any other pair is mapped without it, whatever
leads there: a member, a collection, an arm, a query, or a `[FlattenGraph]` to its nodes. It is reported once for each such
pair, at the attribute, by the same rule. For the ignore to hold there too, name the pair; or declare it, with a
`[GenerateMap]` for example.

**Fix:** write the directive in the form that **names the pair**, on the mapper class. It holds wherever the pair is met. The two
that name the `Dst` alone hold for whatever a `Dst` is made of; for one source only, put the plain form on a map that is declared for
the pair:

| You wrote on the method | Write instead | Result |
|---|---|---|
| `[MapIgnore("Id")]`, there or on a class that declares no map of the pair | `[MapIgnore<Dst>("Id")]` on the class | left out of every map that makes a `Dst` |
| `[MapProperty("Id", "Name")]`, with `Use`, `When`, `NullSubstitute`, `AllowNull` or `KeepDefault` or without | `[MapProperty<Src, Dst>("Id", "Name")]` on the class, with the same arguments | applied; an `int` into a `string` still reports `DWARF038` |
| `[MapValue("Name", "api-v2")]` | `[MapValue<Dst>("Name", "api-v2")]` on the class | the constant is assigned in every map that makes a `Dst` |
| `[MapNullSkip(false)]` | `[MapNullSkip<Src, Dst>(false)]` on the class | applied. `[DwarfMapper(SkipNullSourceMembers = …)]` reaches the pair too, if the policy is meant for the whole mapper |
| `[Flatten("Child")]` | `[MapProperty<Src, Dst>("Child.<leaf>", "<leaf>")]` on the class, one for each leaf | applied. There is no `[Flatten<Src, Dst>]`: the path names each leaf |
| `[Reinterpret("Data")]`, `[MapShare("Data")]`, a `StringFormat` | the same on a **declared** map of the pair, `partial Dst Map(Src s)` beside it | no form of these names a pair. Where the class declares a map of the pair, the elements, arms and cases go through that one, and what stands on it holds |

In a query, the forms above hold for whatever a query can do. For a `Use`, a `When`, a `NullSubstitute`, a `StringFormat`, a value
provider, a `[MapNullSkip]` and a path into an object of the destination there is none, because each is
[`DWARF028`](#dwarf028) for any pair. The report says so: remove the directive, or map at runtime.

If the directive is meant for the method's own object alone, say of the other pair what is true there, and the warning is
gone: `[MapProperty<Dog, DogDto>("Note", "Note")]` on the class states that a `Dog` is mapped with its `Note`.

Where only the `Dog` has a `Note` and the `Animal` has none, the directive on the dispatch holds nothing back. It says what
becomes of a member that a plain `Animal` has nothing for, as [`DWARF119`](#dwarf119) advises for the arm of the base, and
the other arm fills it. That is reported as an **information** and not as a warning.

> **Why refused rather than propagated.** The map of the other
> pair is one map, shared by every route to the pair. Pushing one method's directive into it would silently re-configure
> what some **other** method maps — a worse defect than the silence, and invisible from the declaration that caused it.
> The forms that name the pair exist precisely so the caller can say which pair they mean, and where there is none, a
> method declared for the pair says the same thing.

> **Why a Warning.** A blocking error suppresses the whole class's emission, so every partial mapping method on
> it loses its implementing part and this refusal arrives buried under a wall of `CS8795` (see
> [`DWARF078`](#dwarf078)) — the same reasoning as [`DWARF089`](#dwarf089). The directive is dropped where it does not
> reach and the rest of the mapper is emitted. Escalate with
> `dotnet_diagnostic.DWARF090.severity = error` in a `.globalconfig` where the stricter reading is wanted.

---

## dwarf091
**Mapping hook on a partial method with no body** · Warning

`[BeforeMap]` and `[AfterMap]` mark a method **you** wrote to run around the mapping. Written on a **partial
mapping method** they mark a method whose body the generator writes, so there is no code of yours there to run:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [AfterMap]                                          // DWARF091 — no body to run
    public partial void Update(Src s, Dst d);
}
```

C# **erases** a partial method with no implementing part, along with every call to it — so as a hook it can
only ever be a no-op. And where DwarfMapper supplies the missing part, the call is into the method being
generated. Neither is what `[AfterMap]` means, at any endpoint, which is why this is refused before the
signature is considered at all.

Judged by its signature alone, the same mistake would get three different answers:

| Written on | Judged by signature alone |
|---|---|
| `Dst Map(Src s)` | [`DWARF018`](#dwarf018), the hook is not `void` — a signature complaint about a signature that is not the problem |
| `void MapSpan(ReadOnlySpan<Src>, Span<Dst>)` | fits the two-parameter after-hook shape exactly, is registered, and is **never called** |
| `void Update(Src, Dst)` | fits **and is called**: the generated body of `Update` ends in `Update(s, d);` — unconditional **infinite recursion**, which compiles |

**Fix:** move the attribute to an ordinary method on the mapper — one with a body — whose parameters are the
mapped types: `void Hook(TSource)` for `[BeforeMap]`, `void Hook(TTarget)` or `void Hook(TSource, TTarget)` for
`[AfterMap]`. Or remove it, if the mapping method was the fixup you meant.

> **Why a Warning.** An error would strand every partial mapping method on the class behind `CS8795`, the same
> reasoning as [`DWARF089`](#dwarf089) and [`DWARF090`](#dwarf090). The hook is not registered, and the mapper
> is emitted. Escalate with
> `dotnet_diagnostic.DWARF091.severity = error` in a `.globalconfig` where the stricter reading is wanted.

---

## dwarf092
**Directive is not read where it stands** · Warning

Some directives are read at **one** mapping endpoint and at no other. Written on one of the other four they are
read by nobody — the identical text on the identical mapper class would mean one thing on one overload and
nothing on the next four — so they are reported.

Several families share this id. Three directives are about the destination the mapper **constructs and
returns**, so only the create map reads them; one is about a destination that **already exists**, so only the
update-into reads it; one is read at **both** of the endpoints that resolve destination members one at a
time, and at neither of the three that do not; and two are about a **copy**, which a query does not make. A method that
maps no object itself reads none that is about the map of one, and on a method that is **written by hand** no directive
is read at all. First the create-map three:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [FlattenGraph("Root", "Flat")]                 // honoured — Flat is a walk of Root's graph
    public partial TreeDto Map(Tree t);

    [FlattenGraph("Root", "Flat")]                 // DWARF092 — Flat is a shallow copy here
    public partial void Update(Tree t, TreeDto d);
}
```

One mapper, one declaration, two answers: `.Map` returns a flattened graph and `.Update` copies the source
collection straight across.

`[MapDerivedType]` joins it, in **both** of its forms, for the same reason: a dispatch arm decides which
destination **type** to construct from the source's runtime type, and only the create map constructs one.
Written elsewhere, a derived instance would be mapped as its base and every member the derived DTO declares
beyond the base one dropped:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [MapDerivedType<Dog, DogDto>]                  // DWARF092 — a Dog is mapped as an Animal here,
    public partial void Update(Animal a, AnimalDto d);  //           and DogDto.Breed is dropped
}
```

The create map also **validates** these arms — [`DWARF035`](#dwarf035) for a type that is not assignable, a
duplicate source type, or a pair that is not mappable. The other four endpoints do not validate them, which is
the second half of the asymmetry below.

`[ReverseMap]` is the third, and the one whose remedy carries no transfer. It makes a **separately-declared**
inverse method inherit the forward renames with their ends swapped, matched by signature — a forward
`TDto Map(TSource s)` against an inverse `TSource Back(TDto d)`, both **create maps**. No other endpoint's
signature is that shape, so elsewhere nothing looks for an inverse and nothing inherits a rename:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [ReverseMap]                                   // DWARF092 — Back inherits nothing, and DWARF052
    [MapProperty("A", "B")]                        //            is not raised here either
    public partial void Update(Src s, Dst d);

    public partial void Back(Dst d, Src s);        // still DWARF001: Src.A has no source on the way back
}
```

`[MapCollectionKey]` is the mirror image, and the reason this id's title names no endpoint. A key-based upsert **merges** the source elements into the list the destination already holds — matching on the
named key, replacing what matches and appending what does not, so untouched elements survive. That needs a
destination to merge **into**, and the create map, the projection, the span map and the async stream all build
a fresh one. Written on any of those four it is not read, and the collection is rebuilt as a whole, as it would
be without the directive:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [MapCollectionKey("Items", "Id")]              // honoured — d.Items is merged by Id
    public partial void Update(Order o, OrderDto d);

    [MapCollectionKey("Items", "Id")]              // DWARF092 — Items is rebuilt wholesale here
    public partial OrderDto Map(Order o);
}
```

[`DWARF074`](#dwarf074) validates this directive at the update-into. The wrong-endpoint case is reported here
rather than there because `DWARF074` is an **Error**, and an error here would suppress the whole class's
emission.

`[MapDenseEnumKeys]` is the third family, and the only one with **two** home endpoints. It fills an
`[InlineArray]` member by looping over an enum-keyed dictionary and indexing — and the create map and the
update-into are the two endpoints that resolve destination members one at a time and can emit a loop. A
projection is translated into an expression tree, which has no statement for one to live in; a span map and
an async stream map each element through a mapper for the *element* pair and read no per-member directive at
all. Written on any of those three it is not read, and a dictionary into an inline array is no conversion at
all — so the member would get the ordinary refusal for a member that cannot be mapped, with nothing saying the
directive you wrote is not in force:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [MapDenseEnumKeys("Counts", Offset = 1)]       // honoured — Counts is filled by index
    public partial StatsDto Map(Stats s);

    [MapDenseEnumKeys("Counts", Offset = 1)]       // DWARF092 — discarded; Counts is refused instead
    public partial IQueryable<StatsDto> Project(IQueryable<Stats> q);
}
```

[`DWARF105`](#dwarf105) proves this directive at its two home endpoints — every declared enum member inside
the array, both ends, in a width that cannot wrap. The other three endpoints do not prove it, which is the same
asymmetry `[MapCollectionKey]` carries above.

`[MapShare]` leaves out a copy and `[Reinterpret]` makes one in a block, so both are about what a map does with the
memory of its source. A query is an expression that its provider runs, and it makes each collection anew from what the
provider reads: there it reads neither. (At a span map and an async stream they are [`DWARF090`](#dwarf090).)

`[FlattenGraph]`, `[MapDenseEnumKeys]` and `[ReverseMap]` are about the map of **one object**. The map of a collection or
of a C# union maps none itself: it hands on each element or case, so none of the three is read there:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    [FlattenGraph("Root", "Flat")]                 // DWARF092 — put it on a `partial TreeDto Map(Tree t)`
    public partial List<TreeDto> MapAll(List<Tree> trees);
}
```

Nor is a query a map of one object when its rows are collections or values (`IQueryable<List<Tree>>`, `IQueryable<int>`). Every
directive of this section is reported there in the same words.

A directive is about a map that is **generated**. On a method that is written by hand — a converter, a hook, or a
partial method whose body you supply — nothing is generated that could go by it:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
public partial class M
{
    public partial List<TownDto> Map(List<Town> towns);

    [MapIgnore("Number")]                          // DWARF092 — the body sets Number, whatever stands above it
    private static TownDto Hand(Town t) => new() { Number = t.Number };
}
```

Such a method carries `[BeforeMap]`, `[AfterMap]` or `[ProvidesMap]`, which say what it is for; any other directive on
it is reported at the directive itself.

**Fix:** declare the directive at its **home** endpoint over the same pair — a create map for the first three and for
the two about a copy, an update-into for `[MapCollectionKey]`, and either a create map or an update-into for
`[MapDenseEnumKeys]`. On the map of a collection or a union, that is the map of the element or the case it is meant for:
the collection's map calls the one you declare. On a method written by hand, move it to the map it is meant for, or do in
the body what it says.
For the create-map three, at the two **element-wise** endpoints that
is more than advice: a span or async-stream map resolves its element pair through a **declared** mapping
method for that pair where one exists, so the create map carrying the directive is what the emitted loop
calls, and the directive reaches the element-wise endpoint through it:

| You wrote | Write instead | Result |
|---|---|---|
| `[FlattenGraph("Root", "Flat")]` on `void MapSpan(ReadOnlySpan<Tree>, Span<TreeDto>)` | the same on a `partial TreeDto Map(Tree t)` beside it | the emitted loop is `d[__i] = Map(s[__i]);` — the walk runs per element |
| `[FlattenGraph("Root", "Flat")]` on `void Update(Tree, TreeDto)` or on a projection | the same on a `partial TreeDto Map(Tree t)` | applied **at the create map**. Nothing carries it to the update or the projection; those resolve their own members and never call a sibling create map |
| `[MapDerivedType<Dog, DogDto>]` on `void MapSpan(ReadOnlySpan<Animal>, Span<AnimalDto>)` | the same on a `partial AnimalDto Map(Animal a)` beside it | the emitted loop is `d[__i] = Map(s[__i]);` and that create map is the runtime-type switch, so the dispatch runs per element |
| `[ReverseMap]` on **any** of the four | the same on a `partial Dst Map(Src s)`, with the inverse declared as a `partial Src Back(Dst d)` | the inverse emits `A = d.B`; without `[ReverseMap]` the same two methods are `DWARF001`. **No transfer**, at any of the four — `[ReverseMap]` does not change what the create map emits, so the element-wise adoption above does not carry it, and the message deliberately does not claim it does |
| `[MapCollectionKey("Items", "Id")]` on **any** of the other four | the same on a `partial void Update(Order o, OrderDto d)` beside it | the update-into emits the key index and the replace-or-append merge, and the method you wrote it on is unchanged. **No transfer**, at any of the four, including element-wise — what a span or stream loop adopts is a declared **create** map for the element pair, and an update-into is not one |
| `[MapDenseEnumKeys("Counts")]` on a projection, a span map or an async stream | the same on a `partial StatsDto Map(Stats s)` or a `partial void Update(Stats s, StatsDto d)` beside it | either home endpoint emits the indexed fill and proves it. **No transfer**, including element-wise — this directive configures a member of the pair the method itself names, so an adopted sibling brings its own applications and not this one |
| `[MapShare("Data")]` or `[Reinterpret("Data")]` on a projection | the same on a `partial Dst Map(Src s)` | applied **at the create map**. Nothing carries it to the query |

The directive is quoted back in the **form you wrote it** — `[MapDerivedType<Dog, DogDto>]` stays generic and
`[MapDerivedType(typeof(Dog), typeof(DogDto))]` stays open — rather than normalized into whichever one the
reader happens to build, so the remedy is text you can paste.

Reported per **application**, malformed ones included. A `[FlattenGraph]` naming members that do not exist is
refused as [`DWARF034`](#dwarf034) at a create map, a `[MapDerivedType]` naming an unassignable type as
[`DWARF035`](#dwarf035), and a `[MapCollectionKey]` naming a member that is not a mapped `List<T>` as
[`DWARF074`](#dwarf074) at an update-into; at the other endpoints the same malformed directive is reported
here, so a wrong endpoint is never quieter than a wrong argument.

> **Why refused rather than honoured.** The create-map three redirect how the destination is **built**, and an
> update-into writes into an instance the caller already constructed — one whose type the caller chose, which
> is precisely what a dispatch arm would be overriding. There is no construction step at the other four
> endpoints for a graph walk to replace or for a dispatch arm to redirect, and no create-map-shaped inverse
> for `[ReverseMap]` to find. `[MapCollectionKey]` is refused for the opposite half of the same fact: a merge
> needs an existing destination collection, and the other four endpoints have none to merge into.

> **Why a Warning.** A blocking error suppresses the whole class's emission, so every partial mapping method on
> it loses its implementing part and this refusal arrives buried under a wall of `CS8795` (see
> [`DWARF078`](#dwarf078)) — the same reasoning as [`DWARF089`](#dwarf089), [`DWARF090`](#dwarf090) and
> [`DWARF091`](#dwarf091). The directive is dropped for this
> endpoint and the rest of the mapper is emitted. Escalate with
> `dotnet_diagnostic.DWARF092.severity = error` in a `.globalconfig` where the stricter reading is wanted.

---

## dwarf093
**[GenerateWrapperMap] has no declared pair to expand** · Warning

`[GenerateWrapperMap(typeof(W<>))]` is an **expansion** of the `[GenerateMap<A, B>]` pair list: for every pair
declared on the class it appends the closed instantiation `W<A> -> W<B>`. On a class that declares **no** such
pair there is nothing to expand, so without this report the attribute would be neither applied nor refused at
any of the five mapper endpoints:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
[GenerateWrapperMap(typeof(Envelope<>))]           // DWARF093 — no [GenerateMap] pair on this class
public partial class M
{
    public partial Dst Map(Src s);                 // a partial METHOD is a different declaration mechanism
}

[DwarfMapper]
[GenerateMap<Src, Dst>]                            // the fix: the pair the wrapper family expands
[GenerateWrapperMap(typeof(Envelope<>))]           // Envelope<Src> -> Envelope<Dst> is emitted
public partial class N
{
}
```

**Fix:** declare the payload pair as `[GenerateMap<A, B>]` on the class — that is the list this attribute
expands, and against it `Envelope<Dst> Map(Envelope<Src> src)` is emitted. One sharp edge:
`[GenerateMap<A, B>]` emits its **own** `B Map(A)`, so adding it to a class that already declares a
`partial B Map(A)` over the same pair is refused as [`DWARF094`](#dwarf094). There, declare the pair with
`[GenerateMap]` *instead of* the partial method — which is why the two classes above are separate.

> **Why refused rather than widened to partial methods.** The attribute is defined *relative to*
> `[GenerateMap]` — "for every `[GenerateMap<A, B>]` declared on the same class". A partial mapping method is
> a different declaration mechanism with a different signature, and four of the five mapping endpoints are not
> create maps at all: an update-into, a projection, a span map and an async-stream map have no
> `W<A> -> W<B>` shape to synthesize, so expanding them would hand the caller a create map they never asked
> for.

> **Why it is reported before the wrapper's shape.** With no pairs to expand, even a perfectly-shaped
> `Envelope<T>` expands nothing, so [`DWARF067`](#dwarf067) would send you to fix something that changes no
> output. `DWARF067` is also an **Error**, and raising it here would strand every partial mapping method on the
> class behind `CS8795`. A class that *does* declare a pair still gets `DWARF067` for a wrapper that does not
> qualify.

---

## dwarf094
**[GenerateMap] duplicates an existing map method** · Error

Every `[GenerateMap]`-synthesized mapping method is named `Map` and overloaded by the **source** (parameter)
type. Two declarations that produce the same signature **and** the same return type therefore collide — emitting
both would give a raw `CS0111` (plus a `CS0121` ambiguity cascade at every call site) inside a generated file you
never wrote. The collision is reported here instead, **before** anything is emitted. It has two shapes:

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
[DwarfMapper]
[GenerateMap<Src, Dst>]
[GenerateMap<Src, Dst>]                 // DWARF094 — the same pair declared twice
public partial class M
{
}

[DwarfMapper]
[GenerateMap<Src, Dst>]                 // DWARF094 — the partial method below already maps this pair
public partial class N
{
    public partial Dst Map(Src s);
}
```

**Fix:** declare each pair exactly once. For the duplicate-attribute shape, remove the duplicate
`[GenerateMap]`. Where a `partial` method already maps the pair, either remove the `[GenerateMap]` and keep
the partial method, or delete the partial method and let `[GenerateMap]` emit the map — with one exception:
a class using `[GenerateWrapperMap]` needs the `[GenerateMap]` form, because the wrapper family expands the
**pair list** and a partial method is not on it (see [`DWARF093`](#dwarf093)).

> **Why refused rather than deduplicated.** [`DWARF087`](#dwarf087)'s reasoning: silently keeping one of two
> identical directives hides the mistake from the only person able to fix it — and here the duplicate is not
> even harmless, because a co-located host's member directives bind to its declared pairs **positionally**, so
> a duplicated pair shifts which pair a directive configures. It sits in the gap between two neighbours:
> [`DWARF060`](#dwarf060) covers the same signature with **different** return types, and
> [`DWARF057`](#dwarf057) covers the generated mapper **type** colliding with another type.

> **Why an Error.** Unlike [`DWARF090`](#dwarf090)–[`DWARF093`](#dwarf093), the build could not succeed either
> way — emitting both members is `CS0111` — so suppressing emission costs nothing and makes this the single
> actionable statement instead of a compiler error in generated code.

## dwarf095
**[MapIgnore] names no destination member** · Warning

An unscoped `[MapIgnore("Name")]` — on a mapping method or on the mapper class — whose name matches no
destination member anywhere it is read. It excludes nothing: the caller believes a member is excluded, the
completeness gate goes on demanding it, and any `DWARF001` that follows names the member rather than the dead
directive. It is the unscoped counterpart of the pair-scoped forms' guard ([`DWARF056`](#dwarf056), "matches
no mapped pair").

Directive names match **exactly, including case** — under `[DwarfMapper(CaseInsensitive = true)]` only
**auto-matching** between source and destination names is case-insensitive, never the binding of a name you
wrote, so `[MapIgnore("id")]` against a property `Id` excludes nothing and reports this id.

A **method-site** name is judged against that method's own destination type, and on a `[MapDerivedType]` dispatch
against those of its arms as well. On a method that maps no object itself, such as the map of a collection, a name that
no element has is [`DWARF090`](#dwarf090)'s report, as every other directive there is.

A **class-site** name is class-wide and judged against **every** pair the class declares — a class-wide ignore that is
about one of the class's pairs legitimately matches nothing on the others and is not reported. A name that only an object
of another pair has, a nested one or an element, is [`DWARF090`](#dwarf090)'s report (the ignore does not reach it), not
this one. While a map of the class is refused with an error, a class-site name is not judged: what that map would have led
to is not known. A member that is not mapped (`DWARF001`) or cannot be set (`DWARF007`) does not hold it back, since the
wrong name can be the reason.

A **pair-scoped** `[MapIgnore<TTarget>("Name")]` whose type argument matches a mapped pair but whose name
matches no member of `TTarget` reports this id too — the message names the attribute as written and the type
it was judged against. Its *type* argument matching no pair is [`DWARF056`](#dwarf056)'s report instead.

**Fix:** fix the name (the message quotes it as written), or remove the attribute. To ignore a member of a
specific pair from the class, prefer the pair-scoped `[MapIgnore<TTarget>("Name")]`, which
[`DWARF056`](#dwarf056) guards against typos in the type argument the same way.

## dwarf096
**Projection method was not generated** · Warning

The per-method twin of [`DWARF078`](#dwarf078). One `Project` method carried an error that belongs to it
alone — [`DWARF028`](#dwarf028), a member with no expression-tree form, or [`DWARF001`](#dwarf001), a
destination member nothing maps — so **that method** was not generated. The rest of the mapper was: every
`Map` method on the same class is emitted normally, and so are the facade extensions, the DI registration and
the ambient registry entries built from them. ([`DWARF097`](#dwarf097) is the same signpost for a `Map`
method; the two exist separately because they prescribe different remedies.)

Exactly one `CS8795: … must have an implementing part` follows, on the `Project` method, and this warning marks
it so it is not mistaken for the other cause of that message (a project missing the analyzer reference — see
[`DWARF078`](#dwarf078)'s table).

Refusing the method rather than emitting a partial one is deliberate: a projection missing the members that did
not resolve would return objects with those members silently unset, which is the failure this endpoint reports
`DWARF028` to prevent.

Only those two errors are scoped, and only when **every** error the method raised is one of them. Anything
else a projection can collect — an ambiguous member name ([`DWARF010`](#dwarf010)), an unknown destination
([`DWARF008`](#dwarf008)) — describes the source model, is equally true of the `Map` methods over the same
pair, and still suppresses the whole class.

You will never see this **and** [`DWARF078`](#dwarf078) on one mapper. If some other method on the class also
has an error, nothing is generated after all — this warning's claim would be false, so it stands down and
`DWARF078` reports the wider scope. The `DWARF028` itself is reported either way.

**Fix:** fix the error(s) above it. For a `DWARF028` that usually means making the destination member
nullable, widening a narrowing numeric target, choosing a translatable collection target, or declaring a query for two types
that `Map` hands to a method of yours — or dropping the `Project` method and mapping those members with a runtime `Map`
method, which has none of these restrictions.
For a `DWARF001` it means mapping the destination member named, or annotating the method with
`[MapIgnore("Name")]`.

## dwarf097
**Mapping method was not generated** · Warning

The per-method twin of [`DWARF078`](#dwarf078) for the `Map` endpoints. One mapping method carried a
[`DWARF001`](#dwarf001) — a destination member with no source — so **that method** was not generated. The rest
of the mapper was: every other method on the same class is emitted normally, and so are the facade extensions,
the DI registration and the ambient registry entries built from them.

Exactly one `CS8795: … must have an implementing part` follows, on that method, and this warning marks it so it
is not mistaken for the other cause of that message (a project missing the analyzer reference — see
[`DWARF078`](#dwarf078)'s table). A method declared without accessibility modifiers — a plain
`partial void Map(S src, D dest);` — is allowed by C# to have no implementing part at all, so there it simply
disappears and this warning is the only thing you see.

**Why completeness is per-method.** It is evaluated over one `(source, target)` pair and honours that method's
own `[MapIgnore]` set — which is why `DWARF001`'s own text tells you to annotate *the method*. Its unit of
evaluation and its unit of remedy are both the method, so an unmapped member on one method says nothing about
the method beside it. Two errors that look similar are deliberately **not** treated this way, because they
describe the source model rather than one mapping: an ambiguous member name ([`DWARF010`](#dwarf010)) and an
unknown destination ([`DWARF008`](#dwarf008)) are equally true of every method over the same pair, so they still
suppress the whole class. A method that raises `DWARF001` *and* one of those keeps the whole-class kill too.

**A `[GenerateMap]` pair keeps the whole-class kill**, and the reason is the boundary of the whole rule:
withholding a method is only safe while its *declaration* survives. A `partial` method is declared by you, so
another method mapping a nested member through it still binds and the single `CS8795` is the whole cost. A
`[GenerateMap]` pair has no declaration — the generator is the only source of that symbol — so withholding it
would leave a sibling calling a method that does not exist (`CS0103`) in a file you cannot edit. Loud collateral
beats generated code that does not compile.

**An incomplete *synthesized* pair also keeps the whole-class kill**, and for a reason rather than an
exception: a nested or element pair is mapped through a helper **shared by every route that reaches it**, so
its incompleteness is true of each of them and pinning it on one method would be wrong. That is why an
incomplete element pair behind a span map or an async-stream map reports [`DWARF078`](#dwarf078), not this.

Refusing the method rather than emitting a partial one is deliberate: a mapping method missing the members that
did not resolve would return objects with those members silently unset, which is the failure the completeness
gate exists to prevent.

You will never see this **and** [`DWARF078`](#dwarf078) on one mapper. If some other method on the class also
has a class-level error, nothing is generated after all — this warning's claim would be false, so it stands
down and `DWARF078` reports the wider scope. The `DWARF001` itself is reported either way.

**Fix:** map the destination member(s) named in the `DWARF001` above (`[MapProperty]`, `[MapValue]`, a matching
source name), or annotate the method with `[MapIgnore("Name")]` if leaving it at its default is intended.


---

## dwarf098
**[DwarfMapperConstructor] names a constructor the mapper cannot use** · Warning

You annotated a constructor and the selector declined it, so the destination was built exactly as it would have
been with no annotation at all. The **construction is safe** — that is why this is a warning and not an error:
selecting the constructor would have emitted a call the compiler rejects, so the selector falls back to its
default policy (the parameterless object-initializer path where one exists) rather than producing broken output.
This warning is what keeps the fallback from being **silent**: without it, a caller who marks a `private`
constructor would get object-initializer mapping with no way to learn why.

The message names the constructor and the **specific** filter that rejected it, because the remedies differ:

| Why it was declined | Remedy |
|---|---|
| Not accessible, and the assembly *can* see it (`internal`, `protected internal`) | Set `[DwarfMapper(AllowNonPublic = true)]`, or make it `public` |
| Not accessible, and the assembly *cannot* see it (`private`, `protected`) | Make it `internal` (with that option set) or `public`. **`AllowNonPublic` does not help here** — it widens the filter only as far as your own assembly can see, and a private member of another type never is |
| Marked `[Obsolete]` | Drop the `[Obsolete]`, or annotate a supported constructor |
| A copy constructor (its single parameter is the destination type) | Annotate a constructor whose parameters come from the source type |
| A `ref` / `out` parameter | Take it by value or by `in` (CS1620 — `ref`/`out` cannot be written as a named argument), or annotate a different constructor |
| A `static` constructor | Move the annotation to an instance constructor — a static constructor never constructs the destination |

**An absent annotation is silent, and that is the rule rather than an oversight.** This reports a directive that
was *written and discarded*; where nothing was written, nothing was discarded. It is raised once per mapping
method that selects the destination, so a mapper with both a `Map` and a `Project` over the same pair reports
it twice — both methods really did ignore the directive.

The `[MapTo]` registry answers the same mistake with its own id, [`DWARFR11`](#registry-diagnostics-mapto): it does not read
`[DwarfMapperConstructor]` at all, which is a different statement from reading it and declining it.

---

## dwarf099
**One pair carries two contradicting [MapNullSkip<TSource, TTarget>] declarations** · Error

`MapNullSkipAttribute<TSource, TTarget>` is `AllowMultiple`, so naming one pair twice compiles. When the two
declarations **disagree**, only declaration order could decide between them — swapping two lines would silently
produce a different mapper — so the combination is refused.

<!-- fence-exempt: the sample must FAIL the build to show the rule — a compiling snippet would be the shape this diagnostic exists to reject -->
```csharp
[DwarfMapper]
[MapNullSkip<Dto, Entity>(true)]
[MapNullSkip<Dto, Entity>(false)]   // DWARF099 — identical scope, opposite answers
public partial class Mappers { ... }
```

**Fix:** delete one of them. To vary the policy per method, use the method-scoped `[MapNullSkip(bool)]`, which
wins over the pair-scoped form by design.

**Why an error and not a warning.** There is nothing to rank. The two declarations have the *same* scope, and
only source order separates them, so any choice the generator made would be an accident rather than a policy.
Contrast the method-versus-pair contradiction, which is **not** an error: those forms have different scopes,
so most-specific-wins is a defensible rule and it is the documented one.

**Two declarations that AGREE are accepted, in silence.** A repeated declaration saying the same thing
discards nothing, so there is nothing to report. Opposite values over *different* pairs are likewise fine —
that is one policy per pair, which is what the attribute is for.

---

## dwarf100
**Array or span pair narrowly missed the blittable fast path** · Info

Your mapping is **correct and complete**. This is a performance hint, and nothing else: an array, list, or
span-map element pair came within one identifiable step of the blittable fast path — a single block copy of
the whole array, or of a `void Map(ReadOnlySpan<S>, Span<D>)` span map's buffer — and took the
element-by-element loop instead.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the hint; it compiles and maps correctly, so there is no assertable behaviour to snippet -->
```csharp
public struct Point { public int X; public int Y; }

[StructLayout(LayoutKind.Auto)]              // DWARF100 — Auto lets the runtime reorder fields
public struct PointDto { public int X; public int Y; }
```

**Fix:** whatever the message names. The reasons it reports are worth knowing in advance:

- **A layout that is not `Sequential`.** `Auto` permits the runtime to reorder fields, so the two layouts are
  not *provably* identical even when they look it. Declaring `[StructLayout(LayoutKind.Sequential)]` is the
  whole fix. This is not hypothetical: `DateTime` and `DateTimeOffset` are `Auto`, which is why they never
  blit however byte-like they appear.
- **A struct declared in metadata.** For a struct DwarfMapper can see the source of, an absent
  `[StructLayout]` reliably means the C# default of `Sequential`; for one from another assembly it does not,
  so the proof cannot be completed.
- **Instance fields spread across more than one `partial` declaration.** The compiler itself defines no field
  order for that shape (CS0282: the layout is whichever order the build fed the files in), so there is nothing
  to prove against. Keep every instance field in one declaration; static members, constants, methods and
  properties without backing fields may live anywhere.
- **A `Pack` that differs.** Same fields, different padding, different bytes.
- **An explicit `[StructLayout] Size` that differs.** `Size` pads the struct up without adding a field, so two
  structs with identical field lists can still occupy different bytes.
- **A fixed-size buffer whose length differs** — or a fixed buffer against a pointer field. `fixed int Buf[4]`
  and `fixed int Buf[8]` have the same field type (`int*`); the length is what the runtime reserves bytes for.
- **A member that is `Nullable<T>` on one side only, whose unwrapped `T`'s are layout-identical.** Unwrap
  the optional and the two sides are byte-identical, so the pair is one `?` away from the fast path.
  A one-sided `Nullable<T>` whose unwrapped types do **not** agree (e.g. `long?` against `int`) is an
  ordinary conversion, not a near-miss, and stays silent.
- **Field names that differ.** DwarfMapper maps **by name**, so a positional reinterpret only agrees with the
  declared mapping when the names line up. Rename to align them — or apply `[Reinterpret]` to say that
  positional semantics are what you actually meant.

Every reason but the last applies to `[Reinterpret]` too: the opt-in waives the name check, not the bytes.

**Why informational, and why it stays that way.** The mapping works. Only speed is lost, and plenty of
callers will not care about an array of four elements. A warning here would become a *build failure* under
`TreatWarningsAsErrors` over code that is correct.

**Why it does not fire more often.** A pair whose field counts differ, or whose field *types* differ, is
silent — except a member that is `Nullable<T>` on one side only whose unwrapped types are
layout-identical, which is the near-miss listed above. Those are not missed fast paths, they are
ordinary mappings, and a hint common enough to appear on every struct mapping would be suppressed
wholesale — taking the cases worth reading down with it. Nor does it fire for an array member under
`ReferenceHandling = Preserve`: Preserve keeps every collection on the helper that registers it — one source
reached twice is one target — so no rename would reach a block copy there.

**Never beside an error.** The hint is given once the element pair maps. A pair that does not map gets its error
alone: under `[AutoNest(false)]` a struct pair with no conversion is [DWARF005](#dwarf005), and an `[InlineArray]`
pair the block copy does not take is [DWARF121](#dwarf121) — which is also why lengths that differ are not a reason
listed above.

---

## dwarf101
**Struct layout pads more than a quarter of its size** · Info

Your mapping is **correct, and so is your struct**. This is a memory hint: a struct used as the element of a
mapped collection spends a quarter or more of its bytes on alignment padding, and the message names the field
order that would not. An element type is allocated once per item, so those wasted bytes are multiplied by the
length of every array of it.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the hint; it compiles and maps correctly, so there is no assertable behaviour to snippet -->
```csharp
public struct Sample                      // DWARF101 — 40 bytes, 20 of them padding
{
    public bool Ok; public long Id; public byte Kind; public double Value; public short Code;
}

// the same struct, in the order the message prints — 24 bytes, and silent
public struct Sample
{
    public long Id; public double Value; public short Code; public bool Ok; public byte Kind;
}
```

**Fix:** declare the fields in the order the message prints — largest alignment first, ties in the order you
already had them. Nothing else changes: not the field names, not the mapping, not one line of generated code.
The hint is reported ON the struct's declaration, not on the member that maps it, because that declaration is
the line you edit — and it is reported once per type however many members reach it.

- **What it buys.** A smaller element makes every array of it smaller, so both the allocation and the copy
  shrink with it, whether the pair takes the block copy or the element loop — see
  [`PERFORMANCE.md`](PERFORMANCE.md) for measurements.
- **Reorder BOTH sides of a pair.** The block copy needs the two element types to be layout-identical, so
  packing only the destination breaks that and drops the pair back to the element loop — and `dwarf100` will
  not say so either, because two field lists that no longer line up positionally are an ordinary mapping
  rather than a near-miss. Both sides are reported for this reason.
- **A field order chosen for readability is a legitimate answer.** Grouping fields by meaning is worth bytes
  to plenty of people. This is a hint; ignoring it is a decision, not a defect.

**When it stays quiet**, which is most of the time:

- **Under either threshold.** Both must hold: at least a quarter of the size wasted, **and** at least 8 bytes.
  `{byte Kind; long Id}` wastes 7 of its 16 — well over a quarter, and one byte under the floor. That shape is
  half the transfer models in existence, and a hint that fired on it would be suppressed wholesale, taking the
  cases worth reading down with it — the same scoping rule `dwarf100` keeps, and for the same reason.
- **A struct declared in metadata.** Its field order is not yours to change, so the remedy would be unusable.
- **A struct another source generator emitted.** Same reason, plus one worse: the hint would land inside a
  `.g.cs`, where you could not suppress it either.
- **A layout this generator cannot compute**: `LayoutKind.Auto` or `Explicit`, an explicit `Pack` or `Size`,
  `[InlineArray]`, a fixed-size buffer, instance fields split across `partial` declarations (CS0282), or a
  field whose width is the platform's — `nint`, `nuint`, `IntPtr`, `UIntPtr`. A number measured on the build
  machine would be a false claim about the machine you deploy to, so nothing is claimed.
- **A padded struct mapped as a scalar member.** It wastes those bytes once. The claim here is about arrays.
- **Padding that lives inside a nested struct.** It is charged to the type that declares those fields, never
  to the one that contains it — reordering the outer fields could not recover it.

---

## dwarf103
**Collection element could be a struct** · Info

Your mapping is **correct, and so is your class**. This is an allocation hint: the collection being mapped
builds one `TargetDto` object per element, and `TargetDto` carries nothing but data — declared as a
`readonly record struct` it would live *inside* the array, so the whole collection is one allocation instead
of one per element. Where the *source* element is transfer-model shaped too and neither type holds a
reference, it adds that the pair could take the block copy as structs.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the hint; it compiles and maps correctly, so there is no assertable behaviour to snippet -->
```csharp
public sealed class OrderDto                      // DWARF103 — 16 bytes as a struct
{
    public long Id { get; set; }
    public int Quantity { get; set; }
}

// the remedy the message names — and the hint goes quiet
public readonly record struct OrderDto(long Id, int Quantity);
```

**Fix:** declare the element type as a `readonly record struct`. The IDE lightbulb offers
*Convert to readonly record struct (may break call sites): 'X' + N nested transfer models*, which does it for
you — **and does it to the nested models too**, because the size in the message counts any transfer model the
type holds as a struct as well, so converting the element alone would leave you a smaller type than the one
you were shown. The rewrite also makes the declaration compile on its own: `set` becomes `init`, an instance
field gains `readonly`, initialisers keep a constructor, and a member the nullable context left oblivious
keeps its `?`.

**It does not update your call sites**, which is why the title says so before it says anything else — that
clause leads because it is the half that has to survive a truncated lightbulb entry. Leaving usages alone is
deliberate rather than an omission: *most* of the ways a struct differs from a class show up there as a
*compile error* rather than as a silent change, and that is what makes the suggestion worth offering at all.
**Read the hazards first** — unlike the other performance hints, this one asks for a change of *meaning*, and
the table says which halves the compiler catches for you and which it does not.

| Hazard | What breaks | How you find out | What to do |
|---|---|---|---|
| **Aliasing is gone** | Two references to one object become **two independent copies**. A write through one is no longer visible through the other, and the two are no longer the same thing. | **Nothing tells you.** | This is the row to check by hand. Before taking the fix, find every place an element is stored twice, passed on and kept, or mutated after being handed somewhere — if any of them relied on sharing, do not convert the type. |
| **`default` instead of `null`** | A struct has no null state. An absent element becomes a **zeroed struct whose constructor never ran**, not a missing one. | Compile error where `null` was written (`CS0037`); **silent** where a slot was simply left unassigned. | Make the member `Nullable<T>` (`OrderDto?` → `Nullable<OrderDto>`) if "absent" is a state you rely on. |
| **`Nullable<T>` boxes through `object`** | A `T?` that crosses an `object`, `dynamic` or non-generic-interface boundary **allocates** — the allocation the conversion just removed, back one per crossing. | Silent; it shows up as a performance regression, not an error. | Keep the optional inside typed code; do not funnel it through `object`-typed caches, `IList`, or a reflective serializer path. |
| **`list[i].X = v` is `CS1612`** | The indexer returns a **copy**, so mutating an element in place cannot compile. | Compile error (`CS1612`). | Read-modify-write the whole element: `list[i] = list[i] with { X = v }`. |
| **Value equality replaces reference equality** | `==`, `Equals` and anything built on them (`Contains`, `Distinct`, a `HashSet`/`Dictionary` keyed by the element) start comparing **fields** instead of identity, so two distinct-but-equal elements become one. | Silent. | **Usually this is the behaviour you wanted** — for a transfer model, value equality is the point, which is why it is a feature rather than a hazard. It is listed so it is not a surprise in a `HashSet` that used to keep duplicates. |
| **System.Text.Json needs `[JsonConstructor]`** | A `readonly record struct` with a parameterized constructor deserializes with **every property silently defaulted** unless the constructor is marked (`dotnet/runtime` [#82929](https://github.com/dotnet/runtime/issues/82929), [#94443](https://github.com/dotnet/runtime/issues/94443)). | **Silent, at run time** — you get a fully-populated-looking object of zeros. | Put `[JsonConstructor]` on the primary constructor of any converted type you deserialize. |
| **EF Core: complex types yes, entities and struct collections no** | EF 8+ maps a value type as a **complex type**, but not as an entity; collections of struct complex types are not supported, and `SqlQuery<T>` requires a reference type. | Error at the EF layer, at model build or query time. | Transfer models on the wire and in memory, yes; persistence models, no. The diagnostic already refuses an entity-shaped type (see *When it stays quiet*), so this is about types you convert by hand. |

So: `list[i].X = v` and a written `null` stop compiling, and that is the safety the fix is built on — but
**aliasing, `Nullable<T>` boxing, value equality and JSON deserialization do not**. The aliasing row is the
one that can change behaviour in complete silence, and it is the reason to read the usages rather than trust
the build. The diagnostic is informational for the same reason: ignoring it is a legitimate answer.

- **What it buys.** An array of structs is one allocation holding every element inline, where an array of
  classes is one allocation per element plus the array of references to them, so the collection costs less
  memory and less garbage-collection work — see [`PERFORMANCE.md`](PERFORMANCE.md) for measurements.
- **The size in the message is the would-be struct's**, not the class object's, and it is stated as a bound
  ("at most N bytes") whenever a member is a reference — a reference is 8 bytes on x64 and 4 on x86, so the
  number can only be an over-estimate. It also counts any transfer model the type *holds* as a struct too,
  because that is the rewrite being suggested.
- **The size is printed for every element the diagnostic names; only one band adds advice about it.** At or
  under **64 bytes** you are told the size and nothing more — a struct that size is still cheaper passed by
  value than the class it replaces, so advising an indirection there would cost more than it saves. **Over 64 bytes** the copy is what dominates, and the message says to pass it by `in`.
  When the size is a bound, so is the comparison — 72 bytes of references is 36 on a 32-bit runtime, under
  the limit — so the clause says so and advises `in` either way, which costs nothing on the smaller reading.
- **The block copy is mentioned only where it is possible AND earned.** Two conditions, both required: the
  *source* element must be transfer-model shaped in its own right (otherwise the sentence would be advising
  that an entity, or a type with behaviour, become a struct — on no evidence, since only the target is
  classified), and neither type may hold a reference (the block copy needs both sides unmanaged, so a DTO
  with a `string` can never blit however it is declared). Even then it says **could**: layout identity and
  field-name alignment are the rest of the proof, and this diagnostic has not run it. An unshaped source is
  still reported — the allocation win does not depend on the source — it just hears nothing about its own
  type.
- **"The derived-type check covered this assembly only."** When the type is `public` and not `sealed`, the
  sweep that looked for subclasses saw *this* compilation. A project that references yours can still derive
  from it, and a struct cannot be a base type — so that is yours to confirm, and the message says so rather
  than implying it was settled. It covers **whichever of the two types earned it**, in one sentence: if the
  message named your source element as well, and both are public and unsealed, both are named here.

**When it stays quiet**, which is nearly always. The code fix declines the same shapes from its own side, so
the lightbulb can never offer a rewrite the diagnostic would not have suggested — including a **generic**
transfer model in any form, and an **entity-shaped or behaviour-bearing** type:

- **The element type is already a struct**, or is not a class at all.
- **The element type is GENERIC**, open or fully constructed, or is nested inside a generic. `Box<int>` has a
  knowable size, so nothing about measurement refuses it — what does is that the only declaration a rewrite
  can change is `Box<T>`. Acting on the hint would convert *every* instantiation, including a `Box<string>`
  elsewhere that was never examined and whose size is not the one printed, and that type would lose its
  reference identity silently. Suggesting a rewrite we would then decline to perform is worse than saying
  nothing.
- **A type that is not a plain transfer model**, which is most types: a class that is derived from, is abstract,
  has a base class, is `static`, is generic, implements any interface other than `IEquatable<T>` of itself,
  implements `IDisposable`, declares an event or a method beyond the record quartet, declares
  `Equals(object)`, `operator ==` or `operator !=` (a record struct synthesises those and a hand-written one
  beside them is CS0111 — `Equals(T)`, `GetHashCode()` and `ToString()` it *does* stand aside for, and those
  stay fine), has a computed property,
  has a constructor that does more than assign its parameters, looks like an EF entity (a `DbSet<T>` in this
  compilation, or a `[Key]`, `[Table]` or `[Owned]` attribute on the type or on any of its members — matched
  by name, with or without the `Attribute` suffix, so it fires without this generator referencing EF Core at
  all; `[Column]` and `[ForeignKey]` are **not** checked, because neither says the type is *tracked*), holds
  no instance data, contains itself, or is declared in a referenced assembly rather than in your source. Each
  refusal is a case where the rewrite would break something you rely on.
- **The elements are not built by this generator.** A hand-written converter, or a user-defined conversion
  operator, owns the construction of every element — the suggestion would be asking you to change code the
  generator does not write. A collection copied element-for-element with no conversion at all
  (`List<Dto>` → `List<Dto>`) copies *references*: nothing is allocated per element, so there is nothing to
  remove.
- **The pair carries a directive or a hook.** A `[BeforeMap]`/`[AfterMap]` matching the pair, or a pair-scoped
  `[MapProperty<S,T>]`/`[MapIgnore<T>]`/`[MapValue<T>]`, is honoured by the element helper — and a hook that
  writes into a value-type target writes into a copy. Silence is the cheap side of that trade.
- **`ReferenceHandling = Preserve` or `OnCycle = SetNull`.** Both are about reference identity: one rebuilds
  the source's topology, the other writes `null` into a back-edge. A value type has neither.
- **A transfer model mapped as a scalar member.** It is allocated once, not once per element. The claim here
  is about collections, which is why this is reported at the mapping site and not on the type — a type-level
  rule would fire on every DTO in your solution.
- **A DTO another generator emitted.** You cannot reorder or rewrite a declaration inside a `.g.cs`, and you
  cannot suppress a diagnostic raised in one either. The same question is asked of the *source* element, but
  there it costs only the block-copy sentence — the target is still yours to change, and that is where the
  allocation is.
- **Once per element pair per mapper**, however many members map that pair.

---

## dwarf104
**Invalid [MapShare] target** · Error

`[MapShare("X")]` asks the mapper to assign the **source's own reference** to `X` instead of copying it, so
the two objects share one instance afterwards. That is a mapping only when nothing reachable through the
reference can be written. This error says the member you named cannot be shared.

You will usually never see it, because **you rarely need the attribute at all**: where the two sides have the
same type and that type is provably immutable — an `ImmutableArray<T>`, an `ImmutableList<T>`, a `sealed`
type whose every instance member is get-only or `init`-only and whose member types are themselves proven —
the generator already shares the reference, with no attribute and no option. A statically decidable
optimization should not have to be asked for.

**What the generator refuses, and what it takes your word for.** Three tiers, and the middle one is why the
attribute exists:

| The proof says | Automatic | `[MapShare]` |
|---|---|---|
| **Proven immutable** — sealed, every member get-only or `init`-only, member types proven | shares | shares (the attribute is redundant, and harmless) |
| **Unprovable** — an interface, an unsealed class, a type whose members the proof cannot follow, a reference cycle | copies | **shares, on your assertion** |
| **Provably mutable** — a settable property, a writable field, an event, or an array anywhere in the graph | copies | **DWARF104** |

`IReadOnlyList<T>` is in the middle row, and that placement is the whole design. It is an **interface, not a
guarantee**: a `List<T>` assigned to it is still a `List<T>` at run time, and if the source mutates it after
the map, the destination sees the change. Two object graphs you believe are independent are not, and nothing
will tell you. So the automatic path does not accept it, and this attribute is where a caller who knows the
instance is never mutated says so — the same bargain `[Reinterpret]` offers for a memory layout the blit
proof declines to confirm.

<!-- fence-exempt: the sample shows the shape that is REFUSED, so it has no compiling counterpart to snippet from -->
```csharp
public sealed class Loose { public string Name { get; set; } = ""; }   // a setter — provably mutable

[DwarfMapper]
public partial class M
{
    [MapShare("Items")]              // DWARF104 — not immutable: sharing would alias mutable state
    public partial Dst Map(Src s);
}
```

**Fix:** remove the attribute. It costs exactly one copy, which is what the member gets without it. If you want the share, make the shape provable: seal the type, make its members get-only or
`init`-only, and use `ImmutableArray<T>` or `ImmutableList<T>` rather than an interface — and then you can
delete the attribute too, because the automatic path takes it from there.

The attribute holds wherever the value comes from — the source member of that name, a `[MapProperty]` that only names
another one, a flattened member, a mapping parameter — and whoever sets the member, a constructor included.

**Every other thing this error says**, all with the same remedy:

- **The member does not exist.** `[MapShare("Bagdes")]` naming no writable destination member is a typo, and
  a typo that copies silently is worse than a build break.
- **The two sides are different types.** A share performs *no conversion at all*, so `ImmutableList<T>` to
  `ImmutableArray<T>` is not something it can do.
- **There is no allocation-free empty value.** The share replaces a helper whose null arm returns an empty
  collection (`NullCollectionStrategy.AsEmpty`), and it reproduces that arm with a cached singleton —
  `ImmutableList<T>.Empty`, `Array.Empty<T>()`. A type exposing no such value would need an allocation to
  answer a null source, and a share whose worst case is the copy it replaced is not worth having.
- **Nothing of the source is copied into the member.** `[MapValue]` supplies its value outright; it is put together
  from dotted targets such as `[MapProperty("City", "Address.City")]`; no source member matches, so the constructor's
  parameter is left to its default; or the pair's `[MapConstructor]` factory sets it. The attribute would change
  nothing, and a directive that quietly changes nothing is the same failure as the typo above.
- **Another directive says how the member is copied.** `[Reinterpret]` copies the bytes of an array and
  `[MapDenseEnumKeys]` fills the slots of one, where a share copies nothing.
- **The member also carries a `[MapProperty]` that modifies its assignment** — `Use=`, `When=`,
  `NullSubstitute=` or `StringFormat=`. A share assigns the source reference and *nothing else*, so it cannot
  also run your converter, guard the write, or format the value; the two directives cannot both apply.

`NullCollectionStrategy.AsNull` is refused for the same family of reasons: its null-preserving contract is
the collection converter's, and the share does not implement it. An `ImmutableArray<T>?` is judged by the array in it, and
is shared under `AsNull` too: it keeps its null in either mode, so there is no empty value to put in its place.

---

## dwarf105
**Invalid [MapDenseEnumKeys] target** · Error

`[MapDenseEnumKeys("X")]` writes an enum-keyed dictionary into a fixed-size `[InlineArray(n)]` struct by
**indexing** it: `slots[(int)key - Offset] = value`. There is no hash, no bucket array and no allocation — the
slots are storage inside the object that declares them. This error says the mapping into them cannot be
proven total, and the generator refuses rather than emitting it.

**There is deliberately no slower fallback.** A shape that cannot be proven is not mapped as an ordinary
dictionary instead: that would leave you believing a directive is in force that is not, and a bounds-checked
slow path would be exactly the "hide an unprovable shape behind a runtime test" this feature must never do.
Deleting the attribute is always a valid fix and costs you one dictionary.

**What is proven, what is refused, and what no proof can reach.** Three tiers, and the third is the one worth
reading:

| | What happens |
|---|---|
| **Every declared enum member lands in `[Offset, Offset + n)`** — both ends, computed in a width that cannot wrap | the dense fill is emitted |
| **Any declared member falls outside it** — including a negative member, which would index in *front* of the array | **DWARF105**, naming that member and its value |
| **A key that is no declared member at all** — `(TEnum)999` is legal C# | not decidable at compile time by anyone; the emitted loop range-checks the index and throws `ArgumentOutOfRangeException` naming the key |

That last row is why the emitted loop carries a check even though the proof passed. For an `int`-width enum
it turns an `IndexOutOfRangeException` thrown from inside a file you cannot edit into a message that names
the key. For an enum whose underlying type is **wider than `int`** it does more than that: a bare `(int)`
cast of such a key *wraps* — `(int)(E)0x1_0000_0001` is `1` — so without the check the write would land in a
slot belonging to a different key, with nothing thrown and nothing to see afterwards.

<!-- fence-exempt: the sample shows the shape that is REFUSED, so it has no compiling counterpart to snippet from -->
```csharp
public enum Platform { Web = 0, Ios = 1, Android = 2, Desktop = 3 }   // four members
[InlineArray(3)] public struct Counts3 { private int _e0; }           // three slots

[DwarfMapper]
public partial class M
{
    [MapDenseEnumKeys("Counts")]     // DWARF105 — Platform.Desktop = 3 is outside [0, 3)
    public partial Dst Map(Src s);
}
```

**Fix:** widen the inline array to `[InlineArray(4)]`, set `Offset` so the window covers the members you
have, or remove the attribute and map the member as an ordinary dictionary. **Adding a member to the enum
later re-runs the proof**, so a fifth platform fails your build rather than reaching the index — that is the
feature's safety argument, and it is why this is an error rather than a warning.

**Every other thing this error says**, all with the same remedy:

- **The key enum is `[Flags]`.** A flags enum's key space is the *power set* of its members: `Read | Write`
  is a legitimate dictionary key that no member declares, and it would land in whatever slot its numeric
  value happens to name. Proving the declared members are in range would prove nothing about the keys the
  dictionary can hold, so the shape is refused outright.
- **A member has no `long` representation** — a `ulong`-backed enum with a value above `long.MaxValue`.
  Converting it would wrap into a negative number a range test could read as in-bounds.
- **The destination is not an `[InlineArray(n)]` struct.** The destination is what *declares* the slot count,
  and that count is the bound every member is proven against. A `TValue[]` is not accepted: its length is not
  declared anywhere, so there is nothing to prove against.
- **The source is not a dictionary**, or is **not keyed by an enum.** The source must yield
  `KeyValuePair<TEnum, TValue>`; an `int`-keyed dictionary declares no finite value set, so the directive
  would be an assertion rather than a proof.
- **The value type does not match the slot type.** The dense path assigns each value straight into its slot
  and performs no conversion — not even a widening one.
- **A nullable reference value is written into a non-nullable slot.** That is CS8601 inside generated code
  you cannot edit. Make the inline array's element type nullable, or the dictionary's value type
  non-nullable.
- **The member does not exist.** `[MapDenseEnumKeys("Cuonts")]` naming no writable destination member is a
  typo, and a typo that maps the dictionary silently is worse than a build break.
- **Nothing of the source is copied into the member.** `[MapValue]` supplies its value outright; no source member
  matches, so the constructor's parameter is left to its default; or the pair's `[MapConstructor]` factory sets it.
- **`[Reinterpret]` names the member as well.** A value is copied in one way only.
- **The member also carries a `[MapProperty]` that modifies its assignment** — `Use=`, `When=`,
  `NullSubstitute=` or `StringFormat=`. The dense fill writes each value straight into its slot and calls
  nothing, so the two directives cannot both apply.
- **The same member is named twice.** Two applications are two different index computations; which one you
  got would depend on the order the attributes were read in.

The directive holds wherever the dictionary comes from — the source member of that name, a `[MapProperty]` that only
names another one, a flattened member, a mapping parameter — and whoever sets the member, a constructor included.

**One thing to know that is not an error.** An inline array reached through a **property** is a struct
*copy*, so `dst.Counts[0] = x` does not compile for a caller; through a **field** it does. The mapper does
not care — it assigns the whole array either way — but it decides what you can do with the destination
afterwards.

---

## dwarf106
**A declared conversion or directive is passed over** · Info

Your mapping is **correct**, and something you wrote for its types does not run at the place the message names. You could
see that only by reading two places at once, so this hint says it. There are two ways to get here:

- the member carries [`[Reinterpret]`](#reinterpret-takes-the-block-copy), and the block copy runs nothing;
- the mapper has a [method that converts the collection as a whole](#a-collection-is-mapped-element-by-element), and
  a collection is mapped element by element.

### [Reinterpret] takes the block copy

The member carries `[Reinterpret]`, and its element pair also has something you wrote that the block copy will not run:

- **a conversion** — a declared method on the mapper, or a user-defined conversion operator between the
  element types. The message names it:

  ```text
  [Reinterpret] on 'Data' takes precedence over the declared conversion method 'Scale', so the block copy fills 'Data' without calling it; remove [Reinterpret] from 'Data' to use it instead
  ```

  An operator has no name to grep for, so it is described by the pair it converts between:

  ```text
  [Reinterpret] on 'V' takes precedence over the user-defined conversion operator from 'SrcV' to 'DstV', so the block copy fills 'V' without calling it; remove [Reinterpret] from 'V' to use it instead
  ```
- **a pair-scoped directive** — `[MapIgnore<T>]`, `[MapProperty<S,T>]`, `[MapValue<T>]` or
  `[MapConstructor<S,T>]`. It has no single symbol to point at, so the message names its spelling and the
  element pair it was **declared for**:

  ```text
  [Reinterpret] on 'Data' takes precedence over the pair-scoped [MapIgnore<T>] declared for 'DirectiveSrc' → 'DirectiveDst', so the block copy fills 'Data' without applying it; remove [Reinterpret] from 'Data' to use it instead
  ```
- **a `[BeforeMap]`/`[AfterMap]` hook** — worded differently on purpose. A hook is not declared for a pair;
  it is **matched to** one, because its parameter types accept the pair by implicit conversion. Saying it was
  "declared for" the pair would send you looking for a declaration that does not exist. A hook is also *run*
  rather than *applied*:

  ```text
  [Reinterpret] on 'V' takes precedence over the [AfterMap] hook matching 'SrcV' → 'DstV', so the block copy fills 'V' without running it; remove [Reinterpret] from 'V' to use it instead
  ```

When both a conversion and a directive apply, the conversion is named — it is the more specific fact, and
the one you can grep for.

Every sentence names the member three times over, which is deliberate: the member is the one thing you go and
edit, and a pronoun could be read as the conversion instead.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the hint; it compiles and maps correctly, so there is no assertable behaviour to snippet -->
```csharp
[DwarfMapper]
public partial class M
{
    public static Dst Scale(Src s) => new Dst { X = s.X * 2 };   // never called for Data's elements

    [Reinterpret("Data")]                                        // DWARF106 — the block copy wins
    public partial Target Map(Source s);
}
```

Everywhere else DwarfMapper resolves this the other way: a conversion you wrote — or a pair-scoped directive
matching the element pair — keeps the element loop and the block copy stands down, because **a proof enables a
fast path, it never changes semantics**. `[Reinterpret]` is the one deliberate exception. It names **one
member, explicitly**, while an auto-adopted converter is *ambient* — matched by type, and quite possibly
written for a different member entirely. The explicit instruction wins.

The directive shape matters for the same reason and is easier to miss: a pair-scoped directive is applied by
the ONE synthesized helper the element pair gets, and a block copy never calls that helper. Your `[MapIgnore]`
still works for every other member that maps the pair — just not behind `[Reinterpret]`, where nothing in the
output would ever tell you.

**Fix:** nothing, if the block copy is what you meant — that is the normal case and the reason this is not a
warning. To get the conversion or the directive instead, remove `[Reinterpret]` from the member the message
names; the pair then takes the element loop, and your method, operator, directive or hook applies per element.

**Why informational, and why not louder.** An error here would be a false positive on correct code: the same
mapper may use that helper legitimately for another member, and refusing the build over an intentional
combination helps no one. A warning becomes a *build failure* under `TreatWarningsAsErrors`, over code that is
correct. An intentional bypass is exactly what an informational
diagnostic is for.

**Why it does not fire more often.** A `[Reinterpret]` member with neither a conversion nor a directive in
sight says nothing at all. This reports the conflict, not the attribute.

### A collection is mapped element by element

A method that takes a whole list, array, set or dictionary and returns one is not called for a member of those types. The
elements are mapped one by one, and the message names the method:

```text
A collection is mapped element by element, so 'MapMany', which converts 'List<Node>' to 'List<NodeDto>' as a whole, is not called for 'Next'; name it with Use in the [MapProperty] of 'Next' to call it instead
```

<!-- fence-exempt: the sample shows the shape that TRIGGERS the hint; it compiles and maps correctly, so there is no assertable behaviour to snippet -->
```csharp
[DwarfMapper]
public partial class M
{
    public partial NodeDto Map(Node n);                                                 // DWARF106: Next is a List<Node>

    public List<NodeDto> MapMany(IEnumerable<Node> all) => all.Select(Map).ToList();    // not called for it
}
```

A method for **one value** is [used wherever its types fit](options.md#how-a-method-becomes-a-converter). This one is not,
because `MapMany` above has the signature of a converter and is a convenience for the callers of the mapper. If `Next` went
through it, the mapper would call itself through your code: a cycle would run until the stack ends, a null list would throw
where it becomes an empty one, and under `ReferenceHandling = Preserve` an object reached twice would be mapped twice.
Nothing in a signature tells such a method from one that is meant to convert.

**Fix:** nothing, if the method is such a convenience. If it is meant for the member, name it there:
`[MapProperty("Next", "Next", Use = nameof(MapMany))]`. Where the elements do not convert at all, the hint stands beside
the error ([`DWARF005`](#dwarf005)), and naming the method is the way out of it.

The message gives that advice only where it can be followed. No converter can be named for an element of another
collection, a value of a dictionary, an arm of a `[MapDerivedType]`, an additional mapping parameter or a member of a
`[FlattenGraph]` node, and under `Preserve` a converter that is named may not make a reference type
([`DWARF032`](#dwarf032)).

A map that you *declare* for the collection (`partial List<NodeDto> Map(List<Node> all)`, or a `[GenerateMap]` of the pair)
says nothing: you asked for that one to be generated. And a target that only a method can make (`string` to
`List<string>`, a `SortedSet<T>`) has no elements to map one by one, so there the method is used by its types.

---

## dwarf107
**A converter's nullable return is stored where null is forbidden** · Warning

A map or converter method you declared is typed to hand back a nullable reference — `partial ChildDto? ToDto(Child c)`
— or a conversion operator is, `implicit operator string?(UserId id)`, and DwarfMapper is writing its result somewhere
that cannot hold null: a member, a collection element, a dictionary key or value, a constructor parameter, a span
element or an async-stream element. An operator is named by what it returns, `operator string?`.

The generated call is **null-forgiven** (`ToDto(s.Inner)!`), because the alternative is `CS8600`/`CS8601`/
`CS8603`/`CS8604` inside a `.g.cs` you cannot edit and cannot suppress. That trade is the whole reason this
warning exists: with the suppression in place, a null actually returned at run time is *stored* in a slot whose
type says it cannot be, and surfaces as a `NullReferenceException` somewhere else entirely. You are told, here,
at the mapping site.

| You want | Use |
|---|---|
| the converter never to return null | declare it non-nullable (`partial ChildDto ToDto(Child c)`, `operator string(UserId id)`) |
| null to be a legal value here | make the destination nullable (`ChildDto? Inner`, `List<ChildDto?>`, `Dictionary<string, ChildDto?>`) |
| to accept the stored null knowingly | `dotnet_diagnostic.DWARF107.severity = none` in a `.globalconfig` |

**Not the same as [`DWARF070`](#dwarf070), and its suppression does not cover this one.** DWARF070 is about a
nullable value going *in* — a source member, a mapping parameter, a collection element. This is about a value
coming back *out* of your converter, and it fires on pairs where nothing on the source side is nullable at all
(`Child Inner` into `ChildDto Inner`). The remedies have nothing in common: `[MapProperty(NullSubstitute = …)]`,
`[DwarfMapper(SkipNullSourceMembers = true)]` and "declare the parameter non-nullable" are all inbound
instruments, and none of them touches a return type. Suppressing DWARF070 is a decision to accept nullable
sources; it is not a decision to accept a converter that can hand back null, which is why the two are
separately suppressible.

It is also the louder-failing half in the wrong direction. When DWARF070 forgives an *argument*, the call still
reaches the callee's own `ArgumentNullException.ThrowIfNull` and a real null throws at the right place. When
this forgives a *result*, nothing throws — the null is stored. Same mechanism, opposite consequence, which is
why it gets its own id rather than a fifth noun on DWARF070's message.

Only fires for a genuinely annotated destination. A destination written in a `#nullable disable` context is
*oblivious*, the compiler raises nothing there, and neither does this.

---

## dwarf108
**OnCycle = SetNull requires a reference-type destination** · Warning

`OnCycle = SetNull` breaks a reference cycle by having the on-stack guard return `null` for a back-edge — and
a **value-type** (`struct`) destination cannot hold `null`. This fires for a specific recursion-capable pair
reached through the option (typically an element type behind a `List<T>`/array edge), not for the whole
mapper: `Node` self-referencing through `List<Node> Children`, mapped onto `struct NodeDto { List<NodeDto>
Children; }`, is exactly the shape.

DwarfMapper **falls back** to the plain depth-guarded body for that pair — the same code an acyclic-only
mapper gets under the default `OnCycle = Throw`. An acyclic source still maps correctly; a genuinely cyclic
source throws `DwarfMappingDepthException` once `MaxDepth` is exceeded, rather than terminating early by
nulling the back-edge. The fallback is for that pair alone: a cycle that also runs through a pair with a
reference-type source and destination is still cut there.

**Fix:** make the destination a reference type (a `class` or a `record class`) to get `SetNull`'s early
termination, or leave it a value type and accept the depth-limited fallback (raise `MaxDepth` if a deep but
acyclic value-type graph needs to map without throwing). Say so with
`[SuppressMessage("DwarfMapper", "DWARF108:…")]` on the mapper class for an in-file, next-to-the-code hatch, or
`dotnet_diagnostic.DWARF108.severity = none` in a `.globalconfig` to accept it everywhere. **`#pragma warning disable DWARF108` does
not work**, and neither does a pragma for any other `DWARF…` id — pragmas are applied by the compiler's
diagnostic filtering, which source-generator-reported diagnostics do not pass through, a Roslyn limitation
rather than something DwarfMapper can fix. `[SuppressMessage]` works anyway: the generator reads it directly
off the class symbol at generation time and skips reporting, the same mechanism [`DWARF076`](#dwarf076) uses —
it needs no compiler-level suppression pipeline, so the pragma limitation does not apply to it.

**Not [`DWARF037`](#dwarf037), and not [`DWARF030`](#dwarf030).** DWARF037 is `OnCycle` losing to a *mapper
option* (`ReferenceHandling = Preserve`); this is `OnCycle` losing to a *type shape* on one specific pair, and
the rest of the mapper is unaffected. DWARF030 is the identical impossibility under `Preserve` mode instead —
there, a constructor argument (not a value type) is what can't hold the back-edge — reported separately
because the two modes have unrelated remedies: DWARF030 says make the member settable, this one says make the
type a reference type.

---

## dwarf109
**[AfterMap] by-ref target type does not exactly match this pair's destination** · Error

An `[AfterMap]` hook that takes its target by `ref` — `[AfterMap] void Finish(ref Dto d)`, needed for a
value-type destination — is matched to a pair by the same rule every hook uses: the hook applies if the
pair's destination type **implicitly converts** to the hook's declared parameter type. That rule is correct
for an ordinary by-value parameter, where the compiler upcasts the argument at the call site. It is the wrong
rule once the parameter is `ref`, because C# has **no `ref` covariance**: `ref DerivedDto` does not bind to a
`ref BaseDto` parameter even though `DerivedDto` converts to `BaseDto` by value.

This surfaces through `[MapDerivedType]`: a hook declared against the dispatch method's own base return type
(`[AfterMap] void Finish(ref AnimalDto d)`) matches the dispatch method itself perfectly — its local really is
typed `AnimalDto` — but the SAME hook also matches every concrete arm's own declared pair by the ordinary
by-value rule (`DogDto` converts to `AnimalDto`), and those pairs' locals are typed `DogDto`, not `AnimalDto`.

DwarfMapper **skips the hook for the mismatched pair only** — the dispatch method (and any other pair whose
destination is exactly the hook's declared type) still calls it normally; this is a fact about one pair, not
the mapper.

**Fix:** take the target by value — a reference-type destination never needs `ref` (`ref` exists for a
value-type destination, whose changes would otherwise be lost, and `AnimalDto`/`DogDto` above are both
classes). A separate `[AfterMap]` overload does **not** fix this: a hook declared against the base type still
matches every derived pair by the same by-value rule, so adding `[AfterMap] void Finish2(ref DogDto d)`
gives `Dog`'s pair a working hook but leaves the base-typed `Finish(ref AnimalDto d)` still mismatched
against it — DWARF109 keeps firing. There is no `ref`-typed overload set that clears this for every pair at
once; dropping `ref` is the only fix that generalizes.

## dwarf110
**Mapper nested out of reach is left out of the generated extensions, DI registration and ambient registry** · Info

A `[DwarfMapper]` class nested inside another type is generated normally — its partial half is emitted inside
the containing type and works wherever the class is visible. Three generated classes, however, live at
namespace scope and hold a `new()` of every mapper: the `x.ToDto()` convenience extensions, `AddDwarfMappers()`
and the ambient registration. When the mapper, or any type it is nested in, is `private`, `protected` or
`private protected`, those classes cannot name it, so DwarfMapper leaves the mapper out of all three and reports
this, naming the type that hides it.

**Fix:** if you want the mapper registered and reachable through the extensions and `IDwarfMapper`, make it and
every type it is nested in `internal`, `protected internal` or `public`. If keeping it private is the point,
suppress this in a `.globalconfig` (`dotnet_diagnostic.DWARF110.severity = none`).

## dwarf111
**[ProvidesMap] method is not registered because its pair is already provided** · Warning

A `[ProvidesMap]` method asks for one thing — an ambient registration — and does not get it, because the same
`(source, destination)` is already registered in this assembly:

- **by a generated map** — including a collection shape a generated map registers, such as `IEnumerable<Src>` →
  `List<Dst>`, and `[ProvidesMap]` on the generated method itself. The generated map is kept whichever mapper
  comes first: `[ProvidesMap]` is for shapes the generator cannot express;
- **by an earlier `[ProvidesMap]`** of the same pair — the first mapper in name order is kept.

Reported without a location, so the message names the method, the pair and what already registers it. A mapper
that cannot self-register ([`DWARF062`](#dwarf062)) is not a competing provider. The same event across
assemblies is [`DWARF063`](#dwarf063).

Two **generated** maps of one pair in one assembly are not reported: mappers that differ only in class-level
policy (`Preserve` vs `SetNull`, say) are the ordinary reason for two, and the registry keeps the first in name
order.

**Fix:** remove the `[ProvidesMap]` attribute — or, for two `[ProvidesMap]` methods, all but one.

## dwarf112
**Projection expression property was not generated** · Info

Every projection method (`IQueryable<D> Project(IQueryable<S> q)`) also exposes the expression tree it applies,
as a static property named after the method — `ProjectExpression` here — so you can compose it into a query of
your own — `db.Orders.Where(o => o.Open).OrderBy(o => o.Id).Select(OrderMapper.ProjectExpression)`.

It is the same instance the method uses, built once per process. It is left out, and this is reported, when the
name is already taken:

- **the mapper or one of its base types declares a member of that name** — emitting it would duplicate or hide
  that member;
- **two projections share the method name** (overloads on different source types) — both would claim the one
  property.

Info, not Warning: the projection itself is generated and works, and a mapper that already owns the name must not
fail a warnings-as-errors build over it.

**Fix:** rename the member, or give the projection a name of its own. To keep things as they are, suppress this in
a `.globalconfig` (`dotnet_diagnostic.DWARF112.severity = none`).

## dwarf113
**A union type cannot be mapped here** · Error

C# 15 (.NET 11) adds union types — `union Pet(Cat, Dog)`, lowered to a struct marked
`System.Runtime.CompilerServices.UnionAttribute` with one constructor per case type and an `object? Value`. A
hand-written `[Union]` type, and a union whose members come from an `IUnionMembers` interface, are unions too.
Handled as an ordinary struct, a union mapped into `object` would box the union **wrapper** rather than its case
value, silently.

The package carries the generator twice, and the compiler decides which one runs:

- **Compilers older than Roslyn 5.12** (the .NET 10 SDKs, Visual Studio before 18.12) run the build that maps no
  union. A mapping between two **different** types where either one is a union is refused everywhere: a member
  (`Pet` → `PetDto`, `Pet` → `object`, `Cat` → `Pet`), a mapping method's own endpoints
  (`partial PetDto Map(Pet p)`), and a member or a row of a projection.
- **Roslyn 5.12 or newer** (the .NET 11 SDK) runs the build that maps unions, in a C# 15 project: one union into
  another case by case (see [Map C# 15 unions](howto/map-unions.md), and DWARF114 for how cases are paired), and a
  case type into its union (`Cat` → `Pet`) by the language's own union conversion. Refused there: a project compiled as C# 14 or older (the generated map would
  need C# 15 and fail with CS9327), a union in a projection, as a member and as the row, a union with no case types, a union into or out of a type
  that is neither a union nor one of its cases (`Pet` → `object`, `string` → `Pet`), a union map declared between
  nullable unions (declare it between the union types; a `Pet?` member maps through it), and an empty source union
  into a non-nullable class union when the source can be empty (one of its case types is nullable).
- The `[MapTo]` registry maps no union in either build: the same union is copied, a case type converts into its union
  under C# 15, and anything else is refused here — map the pair in a `[DwarfMapper]` class.

Not refused anywhere: the **same** union type on both sides (a struct copy, which is exactly right), and a member
with an explicit converter.

**Fix:** what the message names — build with the .NET 11 SDK as C# 15, or convert it yourself
(`[MapProperty(nameof(Src.Pet), nameof(Dst.Pet), Use = nameof(ToDto))]` with a `PetDto ToDto(Pet p)` that switches
over the cases), or keep the same union type on both sides.

## dwarf114
**A closed set of types has a member with no [MapDerivedType] arm** · Error

Two closed sets of types are checked: a C# 15 `closed` class hierarchy, and a C# 15 union's case types.

**A union map** (the build for Roslyn 5.12 or newer, in a C# 15 project) is a switch over the source union's case types,
and every case needs an arm that produces one of the target union's case types. A case is paired, in this order, by an
explicit `[MapDerivedType<Cat, CatDto>]` on the union map; by the same type among the target's cases (the value is
passed through); or by exactly one declared method from the case type to a case type of the target. A case is never
paired by its members or its name — two records that both have a `Name` are not evidence that they mean the same thing.
A case nothing pairs, and a case two declared methods could each pair, is this error; a value of an unpaired case would
fail the switch at run time.

**Fix (union):** name the arm with `[MapDerivedType<Case, TargetCase>]` on the declared union map (the `typeof` form for
a value-type case: `[MapDerivedType(typeof(int), typeof(long))]`), or declare the method that maps the case.

**A closed class hierarchy:**

A C# 15 `closed` class can only be derived from inside its own assembly, so its direct descendants are a known,
complete set. When a `[MapDerivedType]` dispatch maps a closed source type, DwarfMapper checks that every direct
descendant has an arm — its own, or one for an ancestor below the base (an arm matches every subtype of its
source), or, for a descendant that is itself `closed`, arms covering all of *its* direct descendants. A missing
one is a build error naming it, rather than an instance that reaches the dispatch's run-time fallback and throws.

The check reads the `IsClosedTypeAttribute` the C# 15 compiler writes on every closed class, so it applies to closed
hierarchies from **referenced assemblies** (a domain model in its own project). A closed class declared in the same
project as the mapper is not checked yet: the compiler does not expose that attribute on source declarations, and
the API that reports `closed` needs a newer Roslyn than DwarfMapper's floor.

**Fix:** add a `[MapDerivedType<Derived, DerivedDto>]` arm for each descendant the message names.

## dwarf115
**EF Core cannot precompile a query built by a projection method** · Warning

Reported on each projection method (`IQueryable<D> Project(IQueryable<S> q)`) when the project **publishes
NativeAOT** (`PublishAot=true`) **and references EF Core**. On EF Core 10, EF's query precompiler only
analyses a query whose whole operator chain is written at the call site, so a call to a generated
`mapper.Project(db.Orders)` is reported as a dynamic query and is **not** precompiled — and under NativeAOT a query
that was not precompiled fails when it first runs. The same tree composed at the call site **is** precompiled.

The project property reaches the generator through the package's `build/DwarfMapper.props`
(`CompilerVisibleProperty`). Nothing is reported without both conditions: another query provider, or a JIT app,
is unaffected.

**Fix:** compose the exposed tree at the call site —
`db.Orders.Where(...).OrderBy(...).Select(OrderMapper.ProjectExpression)` (see [`DWARF112`](#dwarf112) for the
property) — and keep `Project()` for code that is not precompiled.

## dwarf116
**A statement of intent matches nothing** · Warning

A per-site statement of intent is written where there is nothing for it to accept. For
`[MapProperty(AllowNull = true)]`: the member's source is not a nullable reference, its destination accepts null,
or the null is already handled before it could land (a `NullSubstitute`,
`[DwarfMapper(SkipNullSourceMembers = true)]`, a conversion, or a share, which gives an empty collection). For `[MapClone]`: the method is not a same-type create
map - its types differ, or it is an update-into, span, stream or projection map, none of which
[`DWARF076`](#dwarf076) judges. For `[MapProperty(KeepDefault = true)]`: there is no `When` guard beside it, or no
null default can be left behind - a nullable or value-type member, a member with its own non-null default, or an
update-into, which keeps the current value. The message names the member or method and the reason.

These statements exist so that no DWARF warning ever needs a project-wide `NoWarn`: each one accepts one risk,
at the member it is written on. The price of that is that a dead one is reported, because it is not harmless -
it is an acceptance signed in advance. The day the member's source becomes nullable, the null lands with no
[`DWARF070`](#dwarf070) and nobody having decided it.

One reason means a second warning is still standing: when the member goes through a converter whose own
parameter refuses the null, the `DWARF070` that remains is about that parameter, which a statement about the
member cannot reach - declare the parameter nullable if the converter can take a null. The same goes for a
null *inside* the member (an element, a dictionary value).

**Fix:** remove the statement - or, if it was written ahead of a change that has not happened yet, write it
with that change.

---

## dwarf117
**A scalar map cannot be generated as declared** · Error

A partial mapping method, or a `[GenerateMap<S, T>]` pair, whose destination is an enum or a built-in scalar
(`int`, `string`, `decimal`, `DateTime`, ...) is a **conversion of the value** and is generated as one:
`partial StatusDto Map(Status s)` maps by name, `partial int Parse(string s)` parses, `partial int Narrow(long v)`
is a checked narrowing - the conversions a member of the same pair would get, under the same options and with the
same [`DWARF038`](#dwarf038) where one is lossy. Two kinds of pair have no such body and are refused:

- **nothing to convert** - the same type on both sides, or an implicit conversion (`int` to `long`). The value is
  assigned as it is, so there is no conversion to return. **Fix:** remove the declaration and assign the value.
- **a null to handle first** - a nullable value type on either side (`Status?` to `StatusDto?`, `int?` to `int`), also when
  the destination is a collection that a method of yours makes from the value (`int?` to `string[]` through
  `string[] Digits(int n)`).
  **Fix:** declare the map between the non-nullable types and decide about null where it is called, or write the
  conversion as an ordinary (non-partial) method; the mapper calls a hand-written method of that signature wherever
  the pair appears.

Before 1.1.0-rc.1, a declared method with such a destination was built as an object with no members
(`return new StatusDto { };`) and returned the default for every input; from 1.1.0-rc.1 it returns the converted
value, so its results change.

## dwarf118
**[FlattenGraph] node member leads back to the flatten method** · Error

A `[FlattenGraph]` method walks a graph of nodes and tracks the nodes it has visited - and nothing else. A node
member that is not an edge of the graph is a *leaf*, converted by an ordinary call. This error is reported when
that call leads back to the flatten method: a node that points at the object holding the graph, whose own map
flattens the graph again; or a node member of the flattened type itself.

On data that closes the loop the walk would be entered again from inside itself, with a fresh visited set and no
depth, until the stack ends - a `StackOverflowException`, which cannot be caught, in every reference-handling
mode. That is why this is an error. **Fix:** keep that member out of the flattened node - ignore it for the
node's destination type (`[MapIgnore<NodeDto>("Owner")]` on the mapper), or give it a type that does not lead back (an
identifier in place of the object).

## dwarf119
**A [MapDerivedType] dispatch has no arm for its own instantiable base type** · Error

A method with `[MapDerivedType]` arms maps nothing itself: at run time an instance either matches an arm or reaches
the fallback, which throws `ArgumentException`. An instance of *exactly the base type* matches no derived arm. When
the base is a class that is not abstract, such instances can exist, and the declaration shows it - so the missing
arm is a build error, not an exception for whoever passes one first.

<!-- fence-exempt: illustrates the declaration DWARF119 refuses and its two fixes; a fragment, not a compilable unit -->
```csharp
public class Command { ... }                 // not abstract: `new Command()` is possible
public class AliasCommand : Command { ... }

[MapDerivedType<AliasCommand, AliasCommandDto>]
public partial CommandDto ToDto(Command c);  // DWARF119: nothing maps a plain Command
```

**Fix** - whichever is true of your model:

- **The base is never instantiated:** make it `abstract`. Nothing else changes.
- **The base is instantiated:** add an arm for it, `[MapDerivedType<Command, CommandDto>]`. Arms are tried most
  derived first whatever order they are written in, so the derived arms still win. When the base arm's pair is the
  method's own pair, the method's `[MapProperty]` and `[MapIgnore]` are read for it - which is how a destination
  member only a derived type can fill is ignored for the base. The derived arms still fill it, which
  [`DWARF090`](#dwarf090) states as an information.

Note what an arm for the base matches: every instance that no more derived arm claims, **a subtype without an arm
of its own included**, mapped as the base. If that would drop members you care about, give the subtype its arm.

The same rule holds for the node dispatch of a `[FlattenGraph]` method with `[MapDerivedType]` arms. `object` as
the dispatch's source is not asked for an arm.

## dwarf120
**[DwarfMapper] and [GenerateMap] are not read on a record** · Error

The generator reads **class** declarations. A `record` that carries `[DwarfMapper]`, or `[GenerateMap<S, T>]` in
its co-located form, is not one, so nothing is generated for it: a record mapper's partial methods would fail with
the compiler's `CS8795`, and a record with `[GenerateMap]` would simply have no maps. This error says why. Before
1.1.0-rc.1, such a record was passed over without a diagnostic.

**Fix:** declare the mapper as a `partial class`. A record is as good a source or destination as any other type -
write the map on a mapper class:

<!-- fence-exempt: illustrates the declaration DWARF120 reports and its replacement; a fragment, not a compilable unit -->
```csharp
[GenerateMap<Order, OrderDto>] public record OrderDto(int Id);   // DWARF120

[DwarfMapper]
[GenerateMap<Order, OrderDto>]
public partial class OrderMapper;                                // the same map, on a class
```

## dwarf121
**An inline array cannot be mapped as an object** · Error

An `[InlineArray(n)]` struct declares one field, and that field is its first element: the runtime repeats it `n`
times. An object map works member by member, so it reached element 0 at most - none at all for the usual private
`_e0` - and never the rest. Before 1.2.0-rc.1 that happened without a word wherever DwarfMapper builds an object map:
a mapping method or `[GenerateMap]` between an inline array and another type, an update-into map, a member, a
constructor parameter, a dictionary value, an optional (`Nullable<T>`) member, the elements of a collection that is
not block-copied, a projection, and the `[MapTo]` registry. A plain struct mapped into an inline array filled
element 0 alone.

Not refused:

- **One inline array type on both sides of a member.** It is assigned as it is, every element.
- **A conversion the mapper declares for the pair** - a method of the mapper that takes the one type and returns the
  other, used wherever the pair appears, or a `[MapProperty(Use = nameof(...))]` converter for a single member. An
  operator declared on the inline array type itself is not such a method: write one that applies it.
- **An array, a list or a span map of two inline arrays that line up** - the same length, the same element type, the
  same layout. They are block-copied whole, which moves every element.

A mapping method, `[GenerateMap]` or projection from one inline array type to itself is refused too: it would build
the new instance member by member. The `[MapTo]` registry reads no conversion method, so there the pair belongs in a
`[DwarfMapper]` class.

**Fix:** convert it yourself, or keep one inline array type on both sides:

<!-- fence-exempt: illustrates the pair DWARF121 reports and the method that maps it; a fragment, not a compilable unit -->
```csharp
[InlineArray(4)] public struct Samples { private int _e0; }
[InlineArray(4)] public struct SampleDto { private int _e0; }

public class Reading { public Samples Values { get; set; } }
public class ReadingDto { public SampleDto Values { get; set; } }

[DwarfMapper]
public partial class ReadingMapper
{
    public partial ReadingDto Map(Reading r);   // DWARF121 at 'Values' without the method below

    private static SampleDto Copy(Samples s)   // used wherever Samples -> SampleDto appears
    {
        var d = new SampleDto();
        for (var i = 0; i < 4; i++) d[i] = s[i];
        return d;
    }
}
```

## dwarf122
**A method of a type that hosts its maps cannot be called by the mapper generated for it** · Error

A plain class with `[GenerateMap<S, T>]` hosts its maps, and they are generated into a class of their own,
`<Host>Mapper`. The host's methods take part in them as a mapper's own methods do: a converter named with `Use` or found
by its types, a `When` guard, a `[MapValue]` provider, a `[MapConstructor]` factory, a `[BeforeMap]` or `[AfterMap]`
hook, a `[ProvidesMap]` method. The generated class is another class and has no instance of the host, so it can call a
method that is `static` and at least `internal`, and no other.

A method that a map needs and cannot call is refused, and never passed over: another rule would convert the value while
the code reads as if the method did. A method that no map needs may be anything. A host that no other file can name - a
`file` class, or a class nested privately in another - can lend none of its methods.

Before 1.2.0-rc.1 no such method could be used. The call was written with the method's bare name, and the generated file
did not compile (`CS0103`).

**Fix:** make the method `static` and at least `internal`. If it is not meant for the map and only fits its types, move
it to another type. Or declare the map on a `[DwarfMapper]` class, which calls every method of its own.

<!-- fence-exempt: the shape IS the diagnostic; a compiling sample cannot demonstrate a refusal -->
```csharp
public sealed class Person { public long Phone { get; set; } }

[GenerateMap<Person, PersonDto>]
public sealed class PersonDto
{
    public string Phone { get; set; } = "";

    private static string Format(long phone) => "+" + phone;   // DWARF122 - `internal static` is enough
}
```

## dwarf123
**A mapping hook does not run for an object that a map of other types takes** · Warning

A hook runs in every map whose types convert to its parameters. An object inside another map goes to the map you declared
for its types - or, where there is none, to one you declared for its base type or its interface, and then it is mapped as
that type. A hook for the object's own type has no part in it: what it checks, blanks or fills stays as the other map left
it.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the report; what it maps is exactly what the text says is lost -->
```csharp
[DwarfMapper]
public partial class M
{
    public partial ClubDto Map(Club club);           // Club.Held is a Team
    public partial TeamDto Map(TeamBase team);       // takes it, as a TeamBase

    [AfterMap]
    private void Blank(Team team, TeamDto dto) => dto.Note = "";   // DWARF123: does not run for Club.Held
}
```

It is reported once for a hook and the types it is passed over for, at the hook, however many members and collections hold
such an object. Behind a `[MapDerivedType]` dispatch the map of the arm that takes the object counts.

**Fix:** declare a map for exactly these types, `public partial TeamDto Map(Team team);`. It goes before the wider one, and
it runs every hook that fits, the ones for the base type included. Or let the hook take what the map takes: here a
`TeamBase`, and then it runs for every other `TeamBase` too.

Nothing is reported for an object that a method written by hand makes, or a map that a member names with `Use`: there you
said yourself what makes it.

An object inside a query goes by the same maps, and by the queries of the mapper. A hook for its own type is reported there as
well, with the name of the query. A query runs no hook at all: one that fits what is followed is refused
([`DWARF028`](#dwarf028)). **Fix:** map at runtime where the hook has to run.

## dwarf124
**A path writes into a member, and the rest of the source's is not mapped** · Warning

A dotted target writes one member of an object. It also takes the place of the match by name for the whole object: what else
the source's member of that name holds is mapped nowhere.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the report -->
```csharp
public class Person { public string Town { get; set; } = ""; public Address Address { get; set; } = new(); }
public class PersonDto { public AddressDto Address { get; set; } = new(); }

[DwarfMapper]
public partial class M
{
    [MapProperty("Town", "Address.City")] // DWARF124: Street and Zip of Person.Address go nowhere
    public partial PersonDto Map(Person person);
}
```

**Fix:** map the member as well, behind the path: `[MapProperty("Address", "Address")]`. The object is mapped whole and the
path is written into it. Where the object would be the source's own, because both members are of one class, name a converter
that makes one (`Use`). Or say that the path alone is meant: `[MapIgnoreSource("Address")]`.

To rename a member *inside* the object, write no path: `[MapProperty<Address, AddressDto>("Town", "City")]` on the mapper
class holds for every map of that pair, and the other members keep going by their names. The report advises that one where each
path reads the source's member of that name and the pair's maps have no value for the renamed member without it. Where they
have one, the directive would change it in all of them; there the object is mapped whole and the path stays.

Nothing is reported when every member of the object has a path of its own, or when nothing of the source's is left: each of its
members is read by a path, or all of it goes to another member or into a `[Flatten]`. The elements of a collection are left
whatever the paths read. Nor is it when the source's member is of a type that would not have been mapped there, when a
constructor takes it, or under `AutoMatchMembers = false`.

## dwarf125
**No mapper registers a map of a type that is not public** · Warning

`IDwarfMapper.Map`, `Dwarf.Map` and `[UsesMap]` ask the registry, which serves other assemblies: a map stands in it where
both of its types are public. A call for a type that is `internal`, `private`, or inside one that is, finds no map of that
pair, also right beside a `[GenerateMap]` of it. It is reported in every assembly, with a `[DwarfMapperValidationRoot]` or
without.

<!-- fence-exempt: the sample shows the shape that TRIGGERS the report -->
```csharp
internal class Draft { public string Text { get; set; } = ""; }
internal class DraftDto { public string Text { get; set; } = ""; }

[DwarfMapper]
[GenerateMap<Draft, DraftDto>]
internal partial class DraftMapper;

Dwarf.Map<Draft, DraftDto>(draft);   // DWARF125: throws DwarfMapMissingException
new DraftMapper().Map(draft);        // the mapper itself knows the pair
```

**Fix:** call the mapper itself, or make the type public. When the call runs, the map of a public base type or interface
takes the object, without the members that only its own type has. If there is one and it is the map you mean, ask for it:
`Dwarf.Map<Document, DocumentDto>(draft)`.

A call by an interface is not reported: the object behind it has a type of its own, which is known when the call runs. Nor is
one for a collection class of your own that becomes one of .NET's, such as `internal class Drafts : List<Document>`: all that
it holds is there through its public base type, so the map of that one is asked for, and a validation root looks for it.

`DwarfMapperRegistry.Register` takes any types, and a map you register by hand serves the call. A project that does so is told
nothing. It is a warning because the project that registers can be another one, which sees the internals of this one.

## Runtime exceptions

The diagnostics above are **compile-time**. A generated mapper is **strict at runtime for conversions**: rather
than silently truncating or defaulting, out-of-range or malformed input **throws** — there is no lenient /
non-throwing mode. **DwarfMapper is not an input-validation layer — validate untrusted input (request bodies,
external data) before you map it.**

> **"Strict" is not "total" — a few paths still lose data silently** (no throw, no diagnostic): an in-range but
> **undefined** `integral → enum` value yields an undefined enum; a `Dictionary<K,V>` target is built
> last-writer-wins, so a **lossy key conversion drops entries**; and a `HashSet<T>`/set target **de-duplicates**.

The throws you can encounter:

| When | Exception | Notes |
|---|---|---|
| `null` passed to a **public** map method (or update-into `void Map(S,T)`) | `ArgumentNullException` | public entry points open with `ArgumentNullException.ThrowIfNull(source)` (synthesized nested mappers do not) |
| A **null source member → non-nullable target** under the default `NullStrategy.Throw` | `InvalidOperationException` | the most common case (`int? → int` when null); also a null **collection element**, a null **dictionary entry**, or a null reference-source mapped to a **value-type** target. Avoid with `NullStrategy.SetDefault`, `[MapProperty(NullSubstitute=…)]`, or a nullable target |
| Numeric **narrowing** out of range (`long→int`; `enum`↔integral overflow) | `OverflowException` | `CreateChecked` — never silent truncation |
| `string → int/Guid/DateTime/…` on unparseable input | `FormatException` (or `OverflowException`) | `Parse(…, InvariantCulture)`; there is **no `TryParse`/lenient mode** |
| `string → enum` unrecognized name, or `enum → enum` **by-name** with an undefined/cast source value | `ArgumentOutOfRangeException` | the generated `switch` has a throwing default — these are **not total** (`DWARF015` only checks *declared* members) |
| Nullable **interior hop** on a deep source path (`"Customer.Name"`, `Customer` null) | `NullReferenceException` | only `DWARF044` (Warning) at build; a raw NRE at runtime |
| `[Flatten]` root is `null` | `NullReferenceException` | no diagnostic — guard the root or accept the risk |
| `[MapDerivedType]` dispatch hits a runtime subtype with no registered arm | `ArgumentException` | "no `[MapDerivedType]` registered for runtime type …". An instance of the base type itself is not among these: a base that can be instantiated must have an arm (`DWARF119`) |
| Span/destination too small (span overloads) | `ArgumentException` | |
| A converter, hook or factory on the mapper calls the mapper again, on an input too deep for the stack | `InsufficientExecutionStackException` | catchable; raised by the stack check that opens every declared mapping method of a mapper holding user-written code. `MaxDepth` does not count this loop - the generator cannot see it |
| Cycle under the default depth guard (no `ReferenceHandling`) | `DwarfMappingDepthException` | catchable; carries `MaxDepth`/`ActualDepth` (never a `StackOverflow`) |
| Ambient `IDwarfMapper.Map<T>(src)` with no registered provider (e.g. provider assembly not yet loaded) | `DwarfMapMissingException` | `DWARF061` proves the reference **graph** at build, not runtime **load order** — see [ambient maps](howto/ambient-cross-assembly-maps.md) |
| `DwarfMap.Validate()` finds an unregistered required pair (call it explicitly, via `services.AddDwarfMappers().ValidateDwarfMaps()`, or automatically with `[DwarfMapperValidationRoot(AutoValidate = true)]`) | `DwarfMapValidationException` | reflection-free fail-fast listing the missing pairs |

**Handling.** `DwarfMappingDepthException`, `DwarfMapMissingException`, and `DwarfMapValidationException` are the
DwarfMapper-typed exceptions you catch by type; the rest are standard BCL types (`InvalidOperationException`,
`OverflowException`, `FormatException`, `ArgumentOutOfRangeException`, `ArgumentException`, `NullReferenceException`).
For untrusted input, validate before mapping (or map into a string-shaped DTO and validate after) — do not rely on
the mapper to reject bad data gracefully.
