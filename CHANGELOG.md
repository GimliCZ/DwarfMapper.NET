# Changelog

All notable changes to this project are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Diagnostic ids (`DWARF###`, `DWARFR##`) are part of the public surface: consumers suppress them, document
them, and gate builds on them. Adding, retiring, or changing the severity of one is a user-visible change and
belongs in this file as well as in `src/DwarfMapper.Generator/AnalyzerReleases.*.md`.

The release workflow publishes the section whose heading starts with `## [<version>]` - the tag without its
leading `v` - as the GitHub Release notes. A tag with no such section, or an empty one, fails the release, and a
section must stay under 125,000 characters.

## [Unreleased]

### Breaking changes

- **A member's own `NullSubstitute` now applies under `[MapNullSkip]` and `SkipNullSourceMembers`.** The null
  skip guarded that member like any other, so its substitute never ran: a null source kept the destination's value
  and nothing reported it. The substitute is the more specific statement, so the skip now leaves that member alone,
  as it already did for `When =` and `[MapValue]` members. A null source now stores the substitute. Fix: if a
  mapper relied on the old result, remove that member's `NullSubstitute`.
- **Under `ReferenceHandling = Preserve`, an update-into method keeps one target per source, as a create map does.**
  `Update(src, dest)` created its reference context without the identity map. One source object reached through two
  members became two target objects. A back-reference to the object being updated mapped copies of it until the depth
  bound threw. Now both members get the same target, and a back-reference to the source is the destination instance
  itself. Fix: if a caller relied on separate copies, do that update with a mapper that does not use `Preserve`.
- **`[MapCollectionKey]` now merges by key under a null skip or a `When` predicate.** With `SkipNullSourceMembers`,
  `[MapNullSkip]` or a `When` predicate on the same member, the update replaced the destination list with a copy of the
  source list. That dropped every element the source did not mention and changed the list instance, and nothing
  reported it. The keyed merge now runs under every guard, and a `When` predicate decides whether it runs at all. Fix:
  if a mapper relied on the replacement, remove its `[MapCollectionKey]`.
- **Under `OnCycle = SetNull`, a `[MapConstructor]` factory constructs every node of a recursive pair.** The body that
  guards a cycle built the target with `new T { … }` and never called the factory. Whatever the factory set was lost on
  every node, with no diagnostic, and a target without a usable constructor did not compile (CS7036 in the generated
  file). The factory now constructs the target, as it already did by default and under `Preserve`. Fix: if a mapper
  relied on the skipped factory under `SetNull`, remove its `[MapConstructor]`.
- **A source collection with nullable elements, or a source dictionary with nullable values, gets its own helper.**
  `List<string?>` and `List<string>` mapped to the same destination shared one generated helper, built for whichever
  member was mapped first (`Dictionary<string, string?>` and `Dictionary<string, string>` likewise). After the plain
  member, a null element of the nullable one reached the non-nullable destination without the null handling
  `NullStrategy` asks for (`Throw` by default). The only sign, in either order, was CS8620 inside the generated file.
  Each source now gets its own helper, and a null is handled as it already was when the nullable member was mapped
  first or alone. Fix: if a mapper relied on the null passing through, make the destination element or value nullable
  (`List<string?>`).
- **Two nested types that differ in a nullable type argument get a map each.** `Holder<string?>` and `Holder<string>`
  mapped to one destination shared one generated map, built for whichever member was mapped first; so did two
  destinations such as `Box<string?>` and `Box<string>`, the elements of two lists, the cases of two C# 15 unions and
  the nested types of a `[MapTo]` pair. After the plain member, the null inside the nullable one was stored in a
  non-nullable destination without `DWARF070` (`DWARFR15` in the registry), and a null element of a list inside it was
  copied where `NullStrategy` throws by default. The only sign, in either order, was CS8620 or CS8619 inside the
  generated file. Each pair now has its own map and its own reports, and what is wrong with both is still said once.
  Fix: if a mapper relied on the null passing through, make the destination nullable.
- **A collection of structs is copied in one block only where mapping one element copies it field by field.** An
  array, list, immutable array or span of two structs with the same layout was copied with `MemoryMarshal.Cast` in
  place of the map built for one element, and the copy did not do what that map does. It copied an `[Obsolete]` member
  that `IgnoreObsoleteMembers` leaves at its default, and a private field the map cannot reach. It bypassed property
  accessors with a body (a `field` keyword setter that clamps, a property that stores into another field), the
  constructor the map calls, and a conversion or pair-scoped directive for a nested struct. A pair the map refuses (a
  get-only member, two names that differ only in case) was copied instead of reported. Nothing reported any of it. The
  block copy now runs only where the element map writes every field from the field of the same name and does nothing
  else. Elsewhere each element goes through that map, and a pair it refuses is refused in a collection too. Those
  collections now take the element loop, which is slower. Fix: if a mapper relied on the block copy, mark the
  collection member `[Reinterpret]`, which copies the bytes as instructed.
- **An `[InlineArray]` struct mapped as an object is refused, with the new `DWARF121` (Error).** An inline array
  declares one field, its first element, and the object map worked on that field alone. A map between an inline array
  and another type copied element 0 (a public field) or nothing (the usual private `_e0`), and a plain struct mapped
  into an inline array filled element 0 alone. It happened wherever DwarfMapper builds an object map: a mapping method,
  `[GenerateMap]`, update-into, a member, a constructor parameter, a dictionary value, an optional member, the
  elements of a collection that is not block-copied, a projection, and the `[MapTo]` registry. Nothing reported it.
  One inline array type on both sides of a member is still assigned as it is, a conversion the mapper declares for the
  pair is still used, and an array, list or span map of two inline arrays that line up is still block-copied whole.
  Fix: declare a method on the mapper that takes the one inline array and returns the other (a `[MapTo]` pair moves
  to a `[DwarfMapper]` class), or keep one inline array type on both sides.
- **The `[MapTo]` registry refuses what it cannot write, instead of mapping it to an empty value.** It builds an
  object with `new T { ... }` and assigns the writable members, and a destination with none went through without a
  word. A nullable value that needs a conversion (`Kind?` to `KindDto?`, `long?` to `int?`, one struct's `Money?` to
  another's `Price?`) arrived as `null` even when the source held one. A `DateTimeOffset` into a `DateOnly`, a
  `TimeSpan` into a `TimeOnly`, a `KeyValuePair` into one of other types and a readonly struct arrived as their
  default. It happened to members and to collection elements. Those are now `DWARFR05`, and such a type named in
  `[MapTo(typeof(...))]` is `DWARFR01`. A read-only member beside writable ones was skipped in the same silence; it is
  now the new `DWARFR18` (Error), the registry's `DWARF007`. What C# converts implicitly (`int?` to `long?`) still
  maps. Fix: map the pair with a `[DwarfMapper]` class, which maps nullable values and takes a converter for the rest;
  for `DWARFR18`, make the member settable or write `[MapIgnore]` on the source member.
- **An `[AfterMap]` hook that takes a struct target by value is refused by every map that would call it (`DWARF023`).**
  A declared map already said so. A `[GenerateMap]` pair, a nested member, a collection element and a `[MapDerivedType]`
  dispatch left the hook out without a word, and the value it was to fix stayed as mapped. Take the target by `ref`, or
  declare a parameter type the struct does not convert to. The report no longer withholds the whole mapper.
- **Hooks run for nested objects under `ReferenceHandling = Preserve` and `OnCycle = SetNull` as they do by default.**
  Under `Preserve` a `[BeforeMap]` or `[AfterMap]` hook ran for the object handed to the mapping method alone. It was
  left out for every member, collection element and dictionary value below it, and nothing reported it: a validation did
  not validate, and a member the hook fills stayed empty. Under `SetNull` the same happened to the before-hooks of
  elements, dictionary values and objects whose type leads back to itself. Both kinds now run once for each object. An
  object reached again under `Preserve` is not mapped again and runs none. Fix: if a mapper relied on the hook running
  for the outermost object only, declare the hook for that object's type.
- **A hook runs once for an object behind a `[MapDerivedType]` dispatch.** A hook that takes the base types applies to
  the dispatch and to the map of each arm, and both ran it: twice for every object, three times behind a dispatch in a
  dispatch. A hook that adds to a value added it twice. The map of the arm now runs it, together with the hooks declared
  for the derived type, in the order the mapper declares them. The dispatch runs a hook only for an arm that leads to a
  method written by hand. A C# 15 union map and the maps of its cases follow the same rule. Fix: if a mapper relied on
  the second run, do the work twice in the hook.
- **Under `ReferenceHandling = Preserve`, a target type and one that derives from it get an object each.** An `Order`
  whose `Buyer` and `Payer` are the same `Customer`, mapped to a `CustomerDto` and to its base type `CustomerRef`, got one
  `CustomerDto` for both, or two objects, depending on which member came first in the alphabet. The member of the base
  type then held everything the derived type adds, and its own map did not run: a `[MapIgnore]` or a hook declared for it
  had no effect. The same happened to one source array (`CustomerDto[]` as `CustomerRef[]`), and a `[MapDerivedType]`
  dispatch handed out what another map had made of its source. Nothing reported it. Each target type now gets its own
  object, and members of one target type still share theirs. Fix: if a mapper relied on the shared object, declare both
  members with the same type.
- **Under `ReferenceHandling = Preserve`, an object held twice is one target, also where a declared map converts it.** A
  mapping method that another map calls opened an identity map of its own for each call. One object in two members or two
  constructor arguments came out as two objects when a declared map converted it (with `AutoNest = false`), a
  `[GenerateMap]` pair, a `[FlattenGraph]` map, a map of a struct that holds the object, or a `[MapDerivedType]` dispatch
  whose arm is a declared map or a method written by hand. For the last two it happened in lists and dictionaries too, and
  for every declared map in a span or an async stream. Nothing reported it. The maps one call leads to now share its
  identity map, and a method written by hand behind a dispatch, with the hooks around it, runs once for each object. A
  null that reaches such a map through a nullable member is now handed on, as a nested map does, where it was an
  `ArgumentNullException`; `DWARF070` still reports it. Fix: if a mapper relied on separate objects, do that map with a
  mapper that does not use `Preserve`.
- **A struct nothing can be set of is converted or refused, instead of being mapped to its default.** A struct that holds
  a value but has no settable member and no constructor that takes one (`JsonElement`, `Half`, a readonly struct with a
  private constructor) was built as an empty object: `new JsonElement { }`, whatever the source held, with no diagnostic.
  It happened to a member, a constructor argument, the elements of a collection, a span or an async stream, a declared
  map, a `[GenerateMap]` pair, the element type of a projection and the nodes of a `[FlattenGraph]`. Such a struct is now
  a value: a method of the mapper that takes the one type and returns the other converts it, or the type's own conversion
  operator, which was not asked before. Without either the pair is `DWARF005` (`DWARF028` in a projection), also where a
  read-only member of the same name made it `DWARF007` until now. An array or list of two such structs is refused like a
  single one; `[Reinterpret]` still copies its bytes. A flattened graph refuses every node type it cannot fill, a number,
  an enum, `string` and `object` included (`DWARF034`, an arm of a mixed graph `DWARF035`). A struct that an `[AfterMap]`
  takes by `ref`, or that a `[MapConstructor]` factory builds, is still mapped. Fix: write a method on the mapper that
  takes the source type and returns the struct.
- **A `[MapProperty]` that names a member applies when a constructor parameter sets that member.** A parameter is matched
  to its member without regard to case, but a directive reached the parameter only under the parameter's own name. For a
  class with `Dst(string text)` and a get-only `Text`, `[MapProperty(nameof(Src.Other), nameof(Dst.Text))]` was dropped,
  its `Use` with it, and `Text` got the source member of its own name. Nothing reported it. The parameter now takes the
  directive under either name; two directives for one parameter are `DWARF011`, and one in a third spelling, which was
  dropped as well, is `DWARF008`. A positional record, whose parameter and member are spelled alike, was not affected.
  Fix: if a mapper relied on the dropped directive, remove it.
- **Beside a member that is spelled as the constructor's parameter, one that differs in case alone is mapped by itself.** For
  a class with `Dst(string text)`, a property `text` and a settable `Text`, both counted as set by the parameter: a
  directive for `Text` was dropped by `.Map`, and without one `Text` stayed at its default, with nothing reported. It is
  assigned now, and a map that has nothing for it is `DWARF001`. Fix: map the member, or name it in a `[MapIgnore]`.
- **What a directive says of a member holds for the parameter that `NameConvention.Flexible` finds for it.** A query follows
  the convention to a constructor's parameter: `first_name` sets `FirstName`. A `[MapIgnore]` for `FirstName` was dropped
  there and is `DWARF079` or `DWARF028` now, as for a parameter `firstName`. A `[MapProperty]` for it, which was `DWARF008`
  for a get-only member and applied after the constructor for a settable one, gives the parameter its value. A `required`
  member is set in the initializer as well, where the generated file did not compile. Fix: give the parameter a source, or
  mark a constructor without it `[DwarfMapperConstructor]`.
- **A method a member names with `Use` is for the members that name it, wherever a value is converted.** A method named
  with `Use`, or as a `[MapConstructor]` factory, is not taken for another member whose types it fits. Constructor
  parameters matched by name, dotted targets and the leaves of a `[FlattenGraph]` node took it all the same, and every
  member did when a `MapConfig` method named it: with a `string Mask(int)` named for one member, a record's `string`
  parameter got the mask of its `int`, where a property of the same types got the number. When the method named is a
  mapping method, its own `[MapIgnore]`, `[MapProperty]` and other directives also applied to every other member and
  element of its pair, so what it leaves out was left out there too; they hold for the object it maps and for those of
  the pair inside it. A factory could also make a record's parameter ambiguous (`DWARF013`). A conversion that had only such a method to go by is now `DWARF005`, as it already was for a
  property. Fix: name the method on each member it is meant for, or on none; a method no `Use` names is found by its
  types.
- **A `Use` or a `[MapConstructor]` holds back the overload it means and no other.** Every method of the name was kept from
  other members, so an `InDto Conv(In i)` beside the `string Conv(int i)` a member names was never asked for an `In`: the
  object was mapped member by member, or it was `DWARF005`. Such a method is found by its types again, like every other
  method of the mapper, and beside a map of the same types it is `DWARF013`. Fix: move a method that should not convert
  anything by itself to another class.
- **The method that is chosen for a value is the one that is called.** A converter that the mapper found by its types, or
  that a `Use` names, was called by its name alone, and C# can find another method of that name closer to the value. Beside
  `int Conv(Shape s)`, a member of a derived type got what `int Conv(Circle c, int digits = 2)` made of it, or a `params` or
  a generic method, and nothing reported it. None of these is a converter for the member, and none is called any more. Fix:
  where the other method is the one you want, give it the member's type as its only parameter and name it with `Use`.
- **A map with further parameters follows what it says about its pair inside the object it makes as well, and each of two
  dispatches for one pair follows its own.** A method that takes further parameters, `Map(User u, int tenant)`, was
  followed for the user it is called with and for no user inside: a member that it ignores, renames or sets was mapped by
  its name there, and nothing reported it. Of two `[MapDerivedType]` methods for one pair, the second took the directives
  of the first for the arm of its own type. Both follow their own now, as a method that takes the source alone does. What
  another mapping method of the mapper takes over on the way is mapped by that one, as before, with all that is in it.
  Under `ReferenceHandling = Preserve` one object has one counterpart, so a mapper in which one call would map objects of
  the pair in two ways, to different values, is refused (`DWARF032`). Fix: to have the directives for all of them, write
  them for the pair on the mapper class (`[MapIgnore<TTarget>("…")]`, `[MapProperty<TSource, TTarget>("…", "…")]`); to map
  the objects inside without them, declare a mapping method for the pair that has none.
- **`RequiredMapping = Both` asks every map the mapper declares.** A `[GenerateMap]` pair, a map of a collection or a
  dictionary, a `[MapDerivedType]` method and the map of a union never reported a source member that nothing reads
  (`DWARF039`), nor did a span or stream map whose elements are collections. A pair answers for itself now, a map of a
  collection for its elements, a dispatch for its arms and a union map for its cases, unless the mapper declares a map for
  those, which answers there. The report names the type the member belongs to. It is still a hint, so this concerns a
  mapper that has raised `DWARF039` to an error. Fix: map the member, or accept it with `[MapIgnoreSource("…")]` on the
  method or the mapper.
- **`[MapIgnore]` holds for a member that a constructor sets.** The constructor was given the source's value for the
  member all the same, in every form an ignore is written in (on the method, on the mapper, `[MapIgnore<TTarget>]`,
  `MapConfig`, on the member itself), and nothing reported that the ignore did nothing. That is every member of a
  positional record, and any member that a constructor parameter sets. The parameter of an ignored member is now left
  out of the call and takes its default, and a constructor that can do without it is preferred to one that cannot. A
  parameter without a default cannot be left out, so the ignore is refused with `DWARF079` (Error), which used to be
  about `required` members alone. A `[MapProperty]` for the ignored member, under either of its two names, is `DWARF012`
  as it is elsewhere. A projection can leave no argument out, so a member that its method or the mapper ignores is
  refused there although the parameter has a default (`DWARF028`). Fix: give the parameter a default, map it from
  another source member, or mark a constructor without it `[DwarfMapperConstructor]`. An ignore written for the whole
  mapper but meant for one map belongs on the method of that map, or in `[MapIgnore<TTarget>("…")]`.
- **A `[MapIgnore]` on the mapper holds where `.Map` meets a pair the mapper declares inside another object.** A member,
  an element or a dictionary value of the pair is mapped by a method of its own where the declared one cannot be called:
  under `ReferenceHandling = Preserve` and `OnCycle = SetNull`, and in every mode when the pair is declared by a method
  that updates an object or takes further parameters. That method looked at the ignore only for a pair declared by a
  partial method that takes the source alone, so for a `[GenerateMap]` pair and for the other methods it set the member
  that the declared map leaves alone. Fix: if the nested object is meant to have the member, write the ignore for the
  pairs it is about, `[MapIgnore<TTarget>("…")]`.
- **`IgnoreObsoleteMembers` holds for a member that a constructor sets, and inside the objects of a projection.** The
  option leaves an `[Obsolete]` member out of the map, but a constructor's parameter for such a member was given the
  source's value all the same, by `.Map` and by `.Project`, and nothing reported it. Below its top level a projection
  did not look at the option at all, and filled the member of a nested object that `.Map` leaves alone. Such a parameter
  is now left out of the call and takes its default, and a constructor that can do without it is preferred to one that
  cannot. A parameter without a default is refused (`DWARF079`), as is any in a projection, whose expression tree can
  leave no argument out (`DWARF028`). Fix: give the parameter a default, name the member in a `[MapProperty]`, which maps
  it all the same, or mark a constructor without the parameter `[DwarfMapperConstructor]`.
- **A `When` guard on a member that is set while the object is built is refused with `DWARF050` (Error).** A guard leaves
  an assignment out, and such a member has none: a constructor's parameter sets it, as with every member of a positional
  record, or it is `init`-only or `required` and stands in the object initializer. For a constructor's argument the
  guard was dropped without a report, and the source's value was passed although the predicate said no. For an
  `init`-only or a `required` member the generated file did not compile (`CS8852`, `CS9035`). An update-into, which writes
  into an object that is there, still guards a `required` member. Fix: remove the guard, or give the member an ordinary
  setter and no parameter; a converter named with `Use` can decide by the value alone what is written.
- **A `[MapProperty]` for a member that a `[MapConstructor]` factory sets is reported as a warning (`DWARF080`).** The
  factory builds the object, so the generated map cannot write an `init`-only, `required` or read-only member
  afterwards, and what the directive asks for is not done. It was reported only where the source happened to have a member
  of the same name as well, as a hint. That hint stays one, and is now given for a read-only member too. Beside a
  `[MapIgnore]` for the same member the directive is `DWARF012`, as it is elsewhere. Fix: bind the constructor's parameters
  with `[MapProperty]` instead of naming a factory, let the factory take the value over itself, or put `[MapIgnore]` in
  place of the directive.
- **A `[MapConstructor]` factory that is itself a mapping method is refused where it leads back to its pair
  (`DWARF059`).** A factory constructs the target, and the map that calls it sets the members. A mapping method in that
  place, such as `partial NodeDto Make(Node n)` for `Node` to `NodeDto`, sets them as well, so with a `Node` that holds a
  `Node` every level down was mapped twice as often as the one above it. Fix: let the factory only construct the target,
  or remove the `[MapConstructor]` and the pair's `[GenerateMap]` and let the mapping method map the pair.
- **`[MapShare]`, `[Reinterpret]` and `[MapDenseEnumKeys]` hold wherever the member's value comes from and whoever sets
  the member, or are refused.** The first two did nothing, without a report, for a member that a constructor sets, for a
  flattened one and for one that a mapping parameter fills; `[Reinterpret]` did nothing beside any `[MapProperty]` for its
  member. `[MapDenseEnumKeys]` was an error there that did not say why. All three are followed now, so such a share hands
  over the source's own object where it was copied, and such a block copy the bytes of an array whose elements were
  converted one by one. What cannot be followed is an error (`DWARF104`, `DWARF022`, `DWARF105`) that says why: a parameter
  left to its default, a member the `[MapConstructor]` factory sets, one put together from dotted targets, a `[MapProperty]`
  with `Use`, `When`, `NullSubstitute` or `StringFormat` beside it, or two of the three directives for one member. Fix:
  remove the directive where you want the copy the member had.
- **A directive for a pair of collections or of values is reported beside a `[GenerateMap]` too (`DWARF056`, Warning).** A
  collection is mapped by its elements and a value is converted, so `[MapIgnore<List<OrderDto>>("Capacity")]` has no member
  to leave out. Beside a method that maps the list it was reported; beside `[GenerateMap<List<Order>, List<OrderDto>>]` it
  was taken for followed, as a `[MapProperty<List<Order>, List<OrderDto>>]` was. Fix: write the directive for the pair of
  the elements, or remove it.
- **What the mapper class says of a pair holds for an update-into of the pair.** `void Put(Order o, OrderDto into)` read
  the directives on the method, and of those on the class the plain `[MapIgnore]` alone. A `[MapProperty<Order, OrderDto>]`,
  a `[MapIgnore<OrderDto>]` or a `[MapValue<OrderDto>]` was not followed there, and where no other map had the pair it was
  said to match none (`DWARF056`). They are followed now. What the update itself says of a member goes before them, but for
  an ignore: an update that maps a member which the class ignores is refused (`DWARF012`, `DWARF042`, `DWARF074`), as every
  other map is. So is a path of its own into a member that the class gives a value (`DWARF042`). A member that the class maps
  and an update cannot write, because a constructor sets it, is `DWARF007` there.
  Look through the updates of a mapper whose class has a `[MapIgnore<OrderDto>]`: it is for every map into `OrderDto`, whatever
  the source. A member that an update took from its source by name is left as it is now, and nothing reports that.
  Fix: to have the update differ, say on it what holds there; a `[MapIgnore]` leaves a member as it is. An ignore of the class
  that is meant for another map goes on the method of that map. For a `[GenerateMap<Row, OrderDto>]`, which has none, declare
  the pair as a method: `[MapIgnore("Note")] partial OrderDto ToDto(Row r);`.
- **Two directives on the mapper class for one member of a pair are reported beside a mapping method too.** Two
  `[MapProperty<Order, OrderDto>]` for the same member are `DWARF011` (Error) and two `[MapValue<OrderDto>]` are `DWARF042`
  (Error). Where a method maps the pair the second one was dropped, and nothing said which of the two held. Fix: remove the
  one that is not meant.
- **`[RestatesBase]` compares what a constructor sets and what the base pair ignores too, and so reports drift it passed
  over (`DWARF085`, Warning).** It read the members a map assigns and nothing else. A pair of positional records was never compared, a
  `[MapIgnore]` of the base pair was not looked for in the derived one, a dotted target was left out, and of a derived
  pair's `Map` and `Update` the first alone was checked. A base pair that only dispatches, a `[MapDerivedType]` map over
  abstract types, has no member to compare; the attribute did nothing there, and is now refused with `DWARF084`. Fix:
  restate what the message names, or list the member in `Overrides` when the difference is meant.
- **A null in a collection that is a nullable struct is answered as any null collection is, by `NullCollections`.**
  `ImmutableArray<int>?` mapped to an array went by the rule for nullable values. A null threw
  `InvalidOperationException`, and where the array was written `int[]?` it gave null, whatever `NullCollections` said. It
  gives an empty array now, as a null `List<int>?` does, and null under `NullCollections = AsNull` where the destination can
  hold it. `.Project` gave null for a nullable array, list or sequence too, and for an `IEnumerable<T>` that is not
  nullable; it answers as `.Map` does. A destination written `ImmutableArray<T>?` keeps the null in either mode, as before.
  Fix: where the null is wanted, set `NullCollections = NullCollectionStrategy.AsNull`; where the exception was relied on,
  check the source before it is mapped.
- **An `ImmutableArray<T>?` on both sides is copied where what is in it can change.** It was handed over whatever it held.
  So the destination of an `ImmutableArray<List<int>>?` held the source's own lists, and a change to one showed in both,
  while an `ImmutableArray<List<int>>` or a `List<List<int>>` was copied. It is copied as they are now. `[MapShare]` on it is
  refused (`DWARF104`), and so is a projection of it (`DWARF028`), as they are without the `?`. One in which nothing can
  change is still handed over. Fix: where the lists are meant to be shared, name a method with `Use` that returns what it
  is given.
- **Under `SkipNullSourceMembers` and `[MapNullSkip]` an `ImmutableArray<T>` nobody has set leaves the destination alone.**
  The skip guarded nullable members only. So an array that a request had not mentioned replaced the destination's with an
  empty one where it was shared or copied in one block, and threw where its elements were converted. It is no more a
  value to take over than a null is. The nodes of a `[FlattenGraph]` follow neither of the two, as before. Fix: where the
  destination is to be emptied, set the source to `ImmutableArray<T>.Empty`.
- **What the mapper says of a pair holds in a query of the pair, and for an object of the pair inside a query.** A query
  followed what stands on its own method, and nothing else. What the class says of the pair with
  `[MapProperty<Order, OrderDto>]`, `[MapIgnore<OrderDto>]` or `[MapValue<OrderDto>]` was reported as matching no pair
  (`DWARF056`), and an object inside the query was filled by the names of its members alone, whatever its map or the class
  says. The projected object now goes by its method, then by the class. An object inside goes, member by member, by a query
  for its pair, then by the pair's map, then by the class. None of them goes before an ignore of the class: what maps the
  member all the same is refused (`DWARF012`, `DWARF042`). A `[MapIgnore]` on the class holds for a pair that only a query
  declares as well, and there for the objects of the pair inside the mapper's other maps too. What a query cannot do is
  refused inside as it is for the projected object: a `Use =`, a `When =`, a
  `NullSubstitute`, a value provider, a null skip and an ignored parameter that has a default are `DWARF028`, an ignored
  parameter without one is `DWARF079`. Two maps of one pair that say different things about its members, or two queries, are
  `DWARF028` there. Fix: say on a query for the pair how the member is filled in queries, which goes before the map and the
  class. Where the class ignores the member, write that ignore on the pair's map in place of the class. A
  `[MapIgnore<OrderDto>]` of the class is for every source, so a query can now leave out a member that it took from its own by
  name, without a report. One that is meant for another source goes on the method that maps that source.
- **A node of a `[FlattenGraph]` leaves out what is left out for its pair.** The walk filled a node with every member that the
  two types share. A `[MapIgnore<NodeDto>]` was reported as matching no pair (`DWARF056`), one on the pair's own map or on a
  mapper that declares the pair was passed over, and `IgnoreObsoleteMembers` did not reach a node. They hold for the nodes now
  as they do for any other object of the pair. That goes for a member that leads to other nodes too: an ignored one is no
  longer set to `null`, but keeps what the DTO starts out with, and the walk goes on through it all the same. An ignored
  `required` member is `DWARF079`. Where the mapper has two maps for the pair and only one of them leaves a member out, a node
  cannot follow both, and the walk is refused (`DWARF034`). Fix: where the nodes should have a member that the pair's maps
  leave out, or the two maps are to differ, flatten the graph in a mapper of its own.
- **A `[MapIgnore]` beside a directive that writes into the member is `DWARF012`.** Beside a `[MapProperty]` for the member
  itself it always was. A path into the member, `[MapProperty("Town", "Address.City")]` beside `[MapIgnore("Address")]`, and a
  `[FlattenGraph]` that fills it were followed and the ignore was not, without a word. That goes for two directives of one
  method or of the class, and for an ignore of the class beside a path on a method. Fix: remove one of the two.
- **What a mapping method says of a member holds over what the mapper class says of it, whichever directives say it.** It did
  between two `[MapProperty]` and between two `[MapValue]`. A `[MapIgnore]` on the method beside the class's
  `[MapProperty<S, T>]` or `[MapValue<T>]`, and one of these beside the other, was a contradiction (`DWARF012`, `DWARF042`).
  Beside a path of the class into the member, `[MapProperty<S, T>("Zip", "Address.Zip")]`, the `[MapIgnore("Address")]` of the
  method was passed over without a word. It holds now, for all that is inside the member. A path of the method's own replaces
  that same path alone, and what the class says of the rest of the object stays. An ignore of the class is the exception. It is
  for every map, and a method that maps the member all the same is refused, as before. Fix: where the class's path is wanted,
  remove the `[MapIgnore]` from the method.
- **A rename that `[ReverseMap]` brings to the inverse method is for a member that nothing else speaks of.** It took the place
  of what the mapper class says of the member for the pair, so a `[MapProperty<S, T>]` with another source or with a `Use` was
  not followed. A `[MapIgnore]` or a `[MapValue]` for the member, on the method or on the class, was a contradiction
  (`DWARF012`, `DWARF042`) of a directive that nobody had written. All of these go before the inherited rename now. Fix: to
  keep the rename, write it on the inverse method.
- **A path into a member that is assigned the source's own object is `DWARF046` in either order.** Where `Home` and `Address`
  are of one class, `[MapProperty("Home", "Address")]` assigns the object that the source holds. With
  `[MapProperty("Town", "Address.City")]` before it, the map wrote the town into that object, and so into its source. Behind it,
  the path was refused already. It is so too for a member that a constructor sets, where the names alone can hand the object
  over: `[MapProperty("Town", "Address.City")]` beside a source member `Address` and a constructor `To(Place address)`. Fix:
  keep one of the two, or give the member an object of its own with a converter (`Use`).
- **A parameter that takes its default no longer leads to another constructor.** One that nothing gives a value was left out of
  the call, and C# chose a constructor for the call that was left. For `Order(int id, string note = "none")` beside
  `Order(int id)` it called the second, and for a struct whose parameters all have defaults, the constructor that every struct
  has, which leaves zeros and nulls. One that `[DwarfMapperConstructor]` marks was passed over in the same way. Where two would
  have done, or a `required` member was left unset, the generated code did not compile (CS0121, CS9035). The default is
  now written into the call where another constructor could take the call without it. Fix: mark the constructor that is wanted
  with `[DwarfMapperConstructor]`.
- **A `TimeOnly` and a `DateOnly` are written to a string in full.** A `TimeOnly` became `14:35`, without its seconds, and a
  `DateOnly` became `12/04/2026`, the month first. They get the round-trip format now, as a `DateTime` and a `DateTimeOffset`
  did before: `14:35:59.1230000` and `2026-12-04`. Either form is read back. Fix, where the short text is wanted:
  `[MapProperty(…, StringFormat = "HH:mm")]`, or `"MM/dd/yyyy"` for the date.
- **A converter that is written for a nullable value gets the null.** With `string Describe(int? score)` on the mapper, the
  value of an `int?` member was taken out first. A null threw, stayed a null in a `string?` member, or came out as the text of
  `0` under `NullStrategy.SetDefault`, and the converter was never asked. One that gives a nullable value too,
  `Spot? Far(Point? point)`, was not called at all: the struct was mapped member by member. A method whose parameter is the
  member's own nullable type is called for the null now, also for `int?` to `int` or `long`, which asked no method before, and
  two such methods for one pair are `DWARF013`. A member with a `NullSubstitute` has its answer and asks none of them. Fix:
  where the old answer is wanted, let the method take the value that is not nullable, or name it in the `Use` of the member it
  is meant for.
- **An object that is null although its type does not say so becomes a null string.** A class that implements `IFormattable`,
  mapped to a `string`, threw a `NullReferenceException` out of the generated code when it was null at run time. The null is
  stored now, as it is for a nested object and for a converter of the mapper, and the same goes for a string that is parsed into
  an object. Declared nullable, such a source still throws where the destination is not. Fix: declare it so where a null has to
  be noticed.
- **A member that an interface inherits has to be mapped or ignored.** With `interface IOrder : IEntity`, an update-into of an
  `IOrder` said nothing of a member of `IEntity` for which the source has no value, and nor did a map whose `[MapConstructor]`
  factory gives an `IOrder`. It is `DWARF001` (Error), as it is for a member that `IOrder` declares itself. A member that the
  interface inherits from two others, of which neither inherits the other, is `DWARF007` (Error): C# cannot tell which is meant
  (`CS0229`), so nothing can write it. Fix: map the member, or put a `[MapIgnore("Id")]` on the method. A member that is
  inherited twice can be written once `IOrder` declares it itself (`new int Id { get; set; }`).
- **An array of two dimensions is not taken for a list of its elements.** `int[,]` into a `List<int>` gave code that does not
  compile, into an `int[]` an `InvalidCastException` for each object mapped, and `[MapTo]` wrote the rows one after another,
  which leaves out how many there are. It is refused as a source now, as it was as a destination: DWARF005, DWARF027, DWARF028
  in a query, DWARFR05 in the registry. Give the mapper a method that converts it, which a `[MapTo]` type needs the class model
  for; a query can take it into the same type only.
- **`[MapTo]` builds a collection again instead of handing over the source's own.** Where both sides had one type, or C# assigns
  the one to the other, the two objects held the same list, and what was added to the one stood in the other. An array, a list,
  a set, a queue, a stack or a dictionary is a new one now, as a mapper has always made it, and so is each collection that is an
  element or a value of it. One that nobody can change, nor what it holds (`ImmutableList<int>`), is still handed over. So is an
  object of the destination's own type, in a list as beside it, with the collections it holds; a tuple and a `KeyValuePair` are
  such objects too.
- **`[MapTo]` makes an empty collection of a null one**, and of an `ImmutableArray<T>` nobody has set. It handed them on as they
  were. `[assembly: DwarfMapperDefaults(NullCollections = NullCollectionStrategy.AsNull)]` keeps the null where the member can
  hold it. `AllowNull = true` on such a member has nothing left to accept (DWARF116).
- **`[MapTo]` refuses a collection it cannot build** (DWARFR05) where it handed over the source's own: the sorted ones,
  `LinkedList<T>`, `ObservableCollection<T>`, `Collection<T>`, `ReadOnlyCollection<T>`, `ReadOnlyDictionary<K, V>`, the
  concurrent ones, `ArraySegment<T>`, `T[,]`, `ILookup<K, V>`, `IGrouping<K, V>`, `IQueryable<T>`, those that are not generic,
  and your own. A frozen collection, and an immutable queue, stack or sorted one, is refused only where what it holds can change
  (`FrozenDictionary<string, int[]>`). Two different ones of your own that implement only the `IEnumerable` that is not generic
  were mapped by their members, and what they held was lost. Make the destination a type it builds, or use the class model with
  a method that copies it.
- **`[MapTo]` does not take a `string` for a list of its characters.** `"red"` became `["r", "e", "d"]` in a `string[]` without
  a word. It is DWARFR05 now, as the class model refuses it.
- **The `[MapTo]` registry reads the directives on the members of a nested type.** It followed those on the type that a map
  begins at. On a type met inside it, as a member or as the element of a list or an array, a `[MapProperty]` and a
  `[MapIgnore]` were passed over without a word, and the members went by their own names. They hold there now as they do at
  the type's own `[MapTo]`: one directive for every target, stacked ones by the targets that this `[MapTo]` lists. Where the
  target is none of those, stacked directives with a `[MapIgnore]` among them are `DWARFR04` (Error), as they are on a type
  without a `[MapTo]`. A destination member whose source is left out is `DWARFR02`, a name that the destination does not have
  `DWARFR17`. `AllowNull = true` accepts a null there as well. On a type that hosts the map into itself
  (`[GenerateMap<Order, OrderDto>]` on `OrderDto`) the directives speak of that map and are still not read here. Fix: remove
  the directive where the member should go by its own name.
- **A type that hosts its map follows the directives on the members it inherits or overrides.** With `[GenerateMap]` on a
  DTO, `[MapProperty]` and `[MapIgnore]` were read on the members that the DTO declares itself. On a member of its base
  class, or on one that it overrides, they were read by nothing, and nothing said so. Now they hold for each map into the
  host, unless the host says something of the member itself. A map that cannot follow one is `DWARF089` at the host. The
  `[MapTo]` registry read inherited members already; it now asks the member that an override overrides as well. Fix: if a
  host relied on the old result, say on its class what holds, `[MapProperty<S, T>("Member", "Member")]` for instance.
- **A declared map of a base type is used for what derives from it in every mode, in a query and in a flattened graph.**
  With `partial TeamDto Map(TeamBase t)`, a member of type `Team`, which derives from `TeamBase`, went to that map by
  default. Under `ReferenceHandling = Preserve` and `OnCycle = SetNull` it was filled by the names of its members
  instead, and so were the elements of a list or a dictionary and the arm of a dispatch. An object inside a query and a
  node of a `[FlattenGraph]` were in every mode. What the declared map says, a `[MapIgnore]` for one, had no effect
  there, and nothing reported it. The same happened to a map that takes an interface of the source, to one that makes a
  type derived from the destination's, and to a `[GenerateMap]` pair. All of them now go by that map; a node takes from it
  what it leaves out, and nothing else. In a query, an object that more than one such map takes, with none for exactly its
  types, is `DWARF028`; a node on which they differ is `DWARF034`. What is declared for exactly the object's types has no
  part in the other map: a hook is reported (`DWARF123`), and so is a `[MapProperty<S, T>]` or a `[MapNullSkip<S, T>]`
  (`DWARF056`). Fix: where such an object is to be mapped otherwise, declare a map for exactly its types, or a query.
- **`AutoMatchMembers = false` holds for every object a mapper makes.** It was asked of the members that a mapping method maps
  itself, and of nothing else. The objects, elements and dictionary values inside, what a `[Flatten]` takes apart and a
  `[FlattenGraph]` collects, and the parameters of a constructor were matched by name all the same, without a report. Each
  of them is `DWARF072` (Error) now, and `DWARFR10` for an object inside a `[MapTo]` target. For a pair that no method of the
  class maps, the directive stands on the mapper class and names the pair:
  `[MapProperty<Address, AddressDto>("City", "City")]`, or `[MapIgnore<AddressDto>("City")]`. The report says which one, and
  its code fix writes it: *Fix all* with *Add [MapProperty]* gives what the mapper did before, to be read through then. The
  elements of a span or async-stream map are asked for like any other object, so `DWARF077`, which refused the option there,
  is retired. A mapper without the option is not affected.
- **A query is refused where it cannot make what a row should become.** A row that is no object was made as one, and what it
  held was lost without a word. From `IQueryable<string>` to `IQueryable<int>`, or from `long` to `int`, every row was 0; from
  one enum to another by name, it was the enum's default; a list of texts became an empty list of numbers, and a dictionary an
  empty one. Each is `DWARF028` (Error) now, as the same member of a row is. A C# union into any other type became a bare
  object, or one that held the union's `Value`; that is `DWARF113` now. Fix: state `EnumStrategy = EnumStrategy.ByValue` for
  enums, and map the rest at runtime, after the query has run.
- **A query is refused where a map would run your own code.** `Map` hands a value inside an object to the method that you wrote
  for it, or to a `[MapDerivedType]` dispatch. It runs the hooks for the types of every object in there, and makes one with the
  factory of its pair (`[MapConstructor]`). A query did none of that: it wrote the object out by its members, or cast the enum,
  and said nothing, so `Project` and `Map` gave different values. Each is `DWARF028` (Error) now, and so is the factory of the
  rows themselves, as their hooks were before. Fix: for a method or a dispatch, declare a query for the two types, such as
  `private partial IQueryable<TownDto> Towns(IQueryable<Town> source);`, which says that a query makes them member by member. A
  hook or a factory is for every map of its pair: keep it and the query in two mappers, or map at runtime. A hook for a type
  whose objects a query makes as those of a base type is reported at the hook (`DWARF123`).
- **A method that gives an optional value is called for one, and only what says so is handed a null.** `int? Read(string
  text)` was passed over for a `string` that becomes an `int?`: the text was parsed. The same went for a number that was
  checked, and for an enum and a struct that were converted by their members, without a word. Such a method is called now, in
  the methods, the constructors, the lists and the updates of a mapper; a query, which can call none, is refused
  (`DWARF028`). For an `int?`, a `string?` or an object that may be null, the method is chosen by one rule: one that you
  wrote and whose parameter admits a null (`int?`, `long?`, `string?`, `object?`) gets the null; else the value goes to the
  method that fits it, and a null stays one, or is what the `NullStrategy` says where the member takes none. A method for
  `object`, or a map for an interface, got the null before as well, although it takes none. What you may see: another result
  where such a method stands beside the built-in conversion; of `int Conv(string)` and `int? Own(string)` an `int?` goes to
  the second; two methods that fit equally well are `DWARF013`. Fix: name the method that is meant with `Use`, or let its
  signature say what it takes and gives.

### New diagnostics

- `DWARF121` (Error) - an `[InlineArray]` struct cannot be mapped as an object.
- `DWARF122` (Error) - a map of a type that hosts its own maps needs a method of the type that the mapper generated for it
  cannot call. Such code did not compile before either.
- `DWARFR18` (Error) - a source member of a `[MapTo]` pair matches a read-only destination member, so its value would
  be lost.
- `DWARF123` (Warning) - a `[BeforeMap]` or `[AfterMap]` method takes the type of an object that a map declared for its base
  type or its interface takes, so it does not run for that object. It never did, and nothing said so. Fix: declare a map for
  exactly the object's types, or let the hook take what the map takes.
- `DWARF124` (Warning) - a path such as `[MapProperty("Town", "Address.City")]` takes the place of the match by name for the
  whole `Address`, so the rest of the source's `Address` was not mapped, and nothing said so. What the map does is as before.
  Fix: map it as well, behind the path, or say that the path alone is meant with `[MapIgnoreSource("Address")]`.
- `DWARF125` (Warning) - `IDwarfMapper.Map`, `Dwarf.Map` or `[UsesMap]` asks for a map of a type that is not public. Only maps
  between public types are registered, so the call threw `DwarfMapMissingException` when it ran, also beside a mapper that
  declares the pair, and nothing said so. Fix: call the mapper itself, or make the type public. A project that registers maps by
  hand is told nothing, since such a map is for any types.

### Changed

- **Generated code:** inside the `[MapNullSkip]` / `SkipNullSourceMembers` guard (`if (src.X is not null) dst.X = ...;`)
  the value no longer tests the source for null a second time. The lifts' `is null ? null :` and
  `.HasValue ? ... : null`, the unwrap's `?? throw`, a shared collection's `?? Array.Empty<T>()` and the `!` on a
  converter's argument are gone there. They were branches no input could take. Behaviour is unchanged.
- **Generated code:** one collection helper per container the generator builds. A source mapped to `List<T>`,
  `IList<T>` and `IReadOnlyList<T>` shares one helper instead of getting three identical ones, and likewise the set
  kinds and each immutable interface beside its concrete type. Behaviour is unchanged.
- **Generated code:** a member whose type is proven immutable (an `ImmutableList<string>` on both sides) takes the source's
  own object also where it is a constructor's argument, a flattened member or filled by a mapping parameter. There it was
  copied, where every other member is shared without being asked.
- **Generated code:** under `NullCollections = AsNull`, a list or an immutable array that the destination cannot hold as a
  null takes the block copy and the vector widening too, as an array did. Behaviour is unchanged.
- **`DWARF106` (Info) names a method for a whole collection that is not called.** `List<Dto> Convert(List<Order> all)` has
  the signature of a converter, and a method for one value is used by its signature. A collection is mapped element by
  element all the same, which nothing said. The hint names the method and, where a `[MapProperty]` can name a converter, the
  way to have it called. What is mapped does not change.
- **A list or an array made from an `ImmutableArray<T>` is allocated at its size.** A struct that is a collection was taken for
  one that does not say how many it holds, so a list grew as it was filled, and the struct was boxed to be asked for an array.
- **`[MapTo]` maps dictionaries, sets, queues, stacks and immutable collections**, and any of them inside another, as the class
  model does; it knew arrays and lists. A dictionary or a set tells its keys apart as the source's does
  (`StringComparer.OrdinalIgnoreCase`), where they are of one type and the type of the source shows how: an interface and a
  sorted collection do not. An array of converted elements is allocated once; it was a list that was copied.
- **A map under `ReferenceHandling = Preserve` allocates less.** What it keeps of the objects that are mapped already is a table
  of its own now, not a `Dictionary`, and takes 0.6 of the memory on average over the sizes of a graph. Right behind a power of
  two it can take more, 1.4 times as much for 17 objects. The time is the same.
- **A mapping method for exactly the two types goes before others that could take the value.** With `Map(Team)` beside
  `Map(TeamBase)`, or `Show(Guid)` beside `Show(object)`, a member was refused with `DWARF013` as if the two fitted equally
  well, and under `ReferenceHandling = Preserve` there was no way out: a `Use` is `DWARF032` there. C# calls the exact one, and
  so does the mapper now. Where none is exact, `DWARF013` says that declaring one settles it. Nothing that built before
  changes: an `int?` still goes to the method that takes its null where one for `int` cannot.
- **`DWARF056` also names a `[MapNullSkip<TSource, TTarget>]` that is about no pair the mapper maps.** It was the one
  pair-scoped attribute whose loss nothing reported: with a mistyped pair, or one turned round, nulls went on to overwrite
  what they were meant to leave alone. A warning, so a build with warnings as errors can stop on it. Fix: name the pair
  that is mapped, or remove the attribute.
- **A directive on a method that is written by hand is reported** (`DWARF092`). A directive is about a map that is
  generated: a converter, a hook, or a partial method whose body you supply goes by its body alone, so a member left out
  with `[MapIgnore]` above it was mapped as before, without a word. The same for `[MapShare]` and `[Reinterpret]` on a
  query, which makes no copy they could be about. To move on, put the directive on the map it is meant for, or do in the
  body what it says.
- **A directive on a method that hands objects to another map is reported where it does not reach them (`DWARF090`).** The
  map of a collection, a `[MapDerivedType]` dispatch, the map of a union, and an update for an object of its own types inside
  the one it is given leave objects to the map of their pair, which does not know what stands on the method: a `[MapIgnore]`,
  a rename or a `[MapNullSkip]` there had no effect on them, and nothing said so. Span and async-stream maps had this
  report. It names the pair now, what becomes of the member there, and what to write instead. In the same way,
  `[FlattenGraph]`, `[MapDenseEnumKeys]` and `[ReverseMap]` on the map of a collection or a union are `DWARF092`, and a
  `[MapIgnore]` on a dispatch whose name no object there has is `DWARF095`. All three are warnings. Only where an arm has
  something for the member and the object of the method's own pair has nothing, the shape that `DWARF119` advises, `DWARF090`
  is an information. What is mapped does not change.
- **A `[MapIgnore]` on the mapper class is reported where it does not hold (`DWARF090`).** It speaks of the pairs of types
  that the class declares, by a mapping method, a query or a `[GenerateMap]`. An object of any other pair, one that a member, a
  collection, an arm, a query or a flattened graph leads to, is mapped without it, and nothing said so where a declared pair
  has the member too; where none has, `DWARF095` said that no such member exists. The report names the pair and what to
  write: `[MapIgnore<Dst>("Member")]`, which holds for every map into a `Dst`, or a
  `[MapProperty<Src, Dst>("Member", "Member")]` where the member is meant to be mapped. An ignore whose name nothing has is
  `DWARF095` now in a class with a map of a collection or a dispatch as well. Both are warnings; what is mapped does not
  change.
- **`[MapProperty<S, D>("Member", "Member")]` costs an array of structs its fast copy no longer**, where that is what the copy
  gives the member anyway.

### Fixed

- **A null stays null in a nullable struct whose type converts from a reference.** A null `string? Id` mapped to a
  `UserId? Id`, where `UserId` declares `implicit operator UserId(string)`, came out as `UserId(null)`: C# passed the
  `null` in the generated conditional to that operator. Any implicit operator of the struct that takes a reference or a
  nullable value did it, whether or not the map used it. Members, constructor arguments, mapping parameters, flattened
  and unflattened members and the nodes of a `[FlattenGraph]` were affected; collections, dictionaries and projections
  were not. The null now stays null, as documented, and no operator is called for it.
- **A converter the mapper declares for a nullable struct pair is no longer refused by the attempts it replaces.**
  With `[AutoNest(false)]`, a `Money? Price` mapped to a `MoneyDto? Price` through `MoneyDto? Conv(Money? m)` got
  `DWARF005` twice and no code: the pair was first tried unwrapped (`Money` to `MoneyDto`), and those failed
  attempts were still reported after `Conv` had been adopted for the pair as written. Their reports are now
  withdrawn once a converter maps the pair; a pair that nothing converts is reported as before.
- **`DWARF100` is no longer reported beside the error of the pair it describes.** An array member whose element pair
  was refused, such as a struct pair under `[AutoNest(false)]` (`DWARF005`), also got the hint that it "takes the
  element-by-element copy". The hint is now given once the element pair maps, as the span map already did.
- **A release candidate's GitHub Release is marked as a pre-release.** The release workflow created every GitHub
  Release as a full release, so v1.1.0-rc.1 showed as the repository's latest release while nuget.org listed it as
  a pre-release (that Release was corrected by hand). A version with a pre-release part, such as 1.2.0-rc.1, now
  becomes a GitHub pre-release; only a version without one is a full release.
- **Under `ReferenceHandling = Preserve`, one source object can be mapped to two target types.** An `Order` whose
  `Buyer` and `Payer` are the same `Customer`, mapped to a `CustomerDto` and a `CustomerRef`, threw
  `InvalidCastException`: the reference-identity map kept one target per source, and the second type was handed the
  first type's target. The same happened to one source collection mapped to a list and to a set, an array, or a list
  or dictionary of another element type, and to a `[MapDerivedType]` dispatch reached after another map of its
  source. The map now keeps every target of a source and each lookup asks for its own type: members of the same
  target type still share one instance, and cycles are still rebuilt. Code generated by earlier versions keeps
  working against this runtime; regenerating it is what fixes the cast.
- **`NullSubstitute` and `StringFormat` apply where a constructor sets the member.** For a positional record, or any member
  that a constructor parameter sets, both were dropped: a null reached a parameter that forbids one, with a `DWARF070`
  that recommends the very `NullSubstitute` already written, and a number came out as the default text or through
  whatever method of the mapper takes an `int` and returns a `string`. They now apply to the argument as they do to a
  member, with the same checks (`DWARF049`, `DWARF073`). `KeepDefault` on such a member accepts nothing and is `DWARF116`.
- **A `StringFormat` on a dotted target is refused with `DWARF045`**, as `When` and `NullSubstitute` are. It was dropped
  without a report, and the member got whatever conversion its two types have. A `KeepDefault` there without a guard is
  `DWARF116`.
- **A `NullSubstitute` for a value that is never null is `DWARF049`.** For an `int` source it was written as
  `source.Count ?? 5`, which does not compile (`CS0019` in the generated file).
- **A `Use` is checked against the overload C# calls.** The first overload declared that takes the member and gives what
  the destination holds was accepted, while the call in the generated file goes to the closest one. Where that one gives
  something else, the generated file did not compile (`CS0029`); it is `DWARF014` now.
- **A converter runs although another method of its name fits the value more closely.** The call was written by the name
  alone. Beside a closer method that gives something else, or nothing, the generated file did not compile (`CS0029`), nor
  beside one that is as close (`CS0121`), nor in a mapper whose `[GenerateMap]` pairs, all called `Map`, take a type and
  one derived from it. A map that shares its name with the method that converts for it, `partial string Map(int n)` beside
  `string Map(long n)`, compiled and called itself, so every value ended in an `InsufficientExecutionStackException`.
- **`IgnoreObsoleteMembers` asks the member that a name means.** A member declared `new` was left out for an `[Obsolete]` one
  that it hides, and a public one for a private `[Obsolete]` one of its name further down, so its value was not mapped and
  nothing reported it. An `[Obsolete]` member that an interface inherits from another is left out now like one of its own:
  a map into the interface was refused for it (`DWARF007`), and one out of it had to read it (`DWARF039`).
- **A `[MapConstructor]` factory is checked against the overload C# calls**, in the same way. Where that one gives something
  else, the generated file did not compile; it is `DWARF059` now.
- **A project that lists interceptor namespaces of its own keeps the package's.** A plain
  `<InterceptorsNamespaces>My.Own</InterceptorsNamespaces>` in the project file replaced the entry `Dwarf.Map` needs, and every
  call bound at compile time stopped the build with `CS9137`. The package adds its entry after the project's own text now,
  in `build/DwarfMapper.targets`; a project that builds DwarfMapper from source imports that file beside the `.props`.
- **A settable member is mapped behind a `[MapConstructor]` factory whatever a field is called.** For a class with a
  `private readonly` field or a constant `items` and a property `Items`, the source's `Items` was left out, with nothing
  reported: a field that only the constructor can set was taken for the property of that name in another case.
- **A projection initializes a `required` member that a constructor parameter sets.** C# wants such a member in the
  object initializer too, unless the constructor says `[SetsRequiredMembers]`. `.Map` wrote it there and `.Project` did
  not, so the generated file did not compile (`CS9035`), for the projected type and for one nested in it.
- **A recursive map can share its name with a map that updates an object.** `partial NodeDto Map(Node n)` beside
  `partial void Map(Node n, NodeDto t)`, with a `Node` that holds a `Node`, did not compile: the generator wrote a second
  `private partial` method nobody declared (`CS0759`). The same happened beside a map with a parameter of its own
  (`CS0111`, `CS0121`) and to a stream map held by a member or a list (`CS0759`, `CS1503`). A map that `DWARF001` refuses
  is now called by its own name, so the other maps no longer add `CS0103` to its error. The elements of a span map and a
  stream map share one context per call whether or not the name of their map is overloaded.
- **Two maps no longer hand an object back and forth.** An arm of a `[MapDerivedType]` dispatch could be mapped by
  another dispatch whose arm was mapped by this one: `[MapDerivedType<Dog, DogDto>]` on both `DogDto One(IPet)` and
  `DogDto Two(IBark)` was enough, and so was a dispatch over `Dog` beside one over `Animal` that both return `PetDto`.
  Two maps of one enum, number or text under two names used each other in the same way. The build was clean and no object
  ever got through. An arm now uses another dispatch only when that one is declared for the arm's own source type or gives
  it a more derived target; what is left is a map of its own. An arm is also no longer handed to a dispatch that has an arm
  for some of its objects only, or for none, and throws for the rest, and dispatches that share an arm can stand beside a
  map declared for it (`DWARF013` before).
- **A map of a number, text or enum does the conversion it is declared for.** It used another map of the mapper that takes
  a wider type or gives a narrower one: beside `string Two(int)`, `string One(char)` gave `"97"` for `'a'`, and beside
  `float Two(string)`, `double One(string)` gave what a `float` can hold. A method written by hand is still used.
- **A dictionary whose key and value both lead to a recursive map compiles.** A `Dictionary<Node, Section>`, where `Node`
  holds a `Node` and `Section` a `List<Node>`, called the map of the value (or of the key, the other way round) without the
  depth counter that map takes (`CS7036` in the generated file).
- **Under `ReferenceHandling = Preserve`, a map can call a `[MapDerivedType]` dispatch over siblings.** A member held by a
  dispatch with an arm for an `Oak` and one for an `Elm`, neither target derived from the other, did not compile (`CS8506`).
  Nor did a member mapped by another method of the dispatch's name: its call was turned to the dispatch (`CS1503`).
- **A `[BeforeMap]` or `[AfterMap]` hook runs although another method of its name fits the map more closely.** The hook
  was called by its name alone, and C# chose among the methods of that name by the map's own types. Of two hooks
  `Finish(Animal, AnimalDto)` and `Finish(Dog, DogDto)` the second ran twice for a `Dog` and the first never; a plain
  method `Finish(Dog, DogDto)` ran in place of the hook. Nothing reported it. Two hooks neither of which fits better were
  a `CS0121` in the generated file, and a hook called `Map` beside a `[GenerateMap]` pair called the generated map without
  end. The call now writes the types the hook declares where its name is shared.
- **An `[AfterMap]` hook runs on a `readonly` struct or a C# 15 union it takes by value, and through an `in` parameter.**
  Nothing it does could be lost there. A declared map refused it (`DWARF023`), every other map left it out.
- **Under `ReferenceHandling = Preserve`, a second reference to a source mapped to a struct gets the mapped value.** The
  map kept the struct before it was filled, and what it kept is a copy: with one `Body` in `A`, `B` and a list, `A` was
  right, and `B` and the list elements were the struct's default, with no diagnostic. A struct filled through its
  constructor or `init` properties alone was right. A cycle through such a struct was cut by the same empty copy; it is
  reconstructed now, because the list, array, dictionary or class that holds the struct closes it. Only a cycle through
  immutable collections and structs alone cannot be built, and throws `DwarfMappingDepthException`.
- **Under `OnCycle = SetNull`, an update-into method cuts a cycle where the create map cuts it.** Its reference context
  had no on-stack guard behind it. A back-reference to the object being updated, or any other cycle below the update,
  ran to `DwarfMappingDepthException` instead of being set to null. The update's own source is now on the stack from
  the start.
- **Under `OnCycle = SetNull`, a method whose source or destination is a struct cuts the cycles below it.** The context
  that method created had no on-stack guard, so a cycle in one of its members ran to `DwarfMappingDepthException`
  instead of being set to null. No diagnostic said so when the source was the struct. A pair with a struct destination
  still falls back to the depth bound itself (`DWARF108`), but every pair below it with a reference source and a
  reference destination now cuts its cycles.
- **A `[MapConstructor]` factory beside an unflatten target (`[MapProperty("City", "Address.City")]`) no longer throws.**
  The map wrote `Address.City` straight after the factory call and threw `NullReferenceException` when the factory left
  `Address` null. The intermediate is now created first when it is null, as it already was without a factory. An
  intermediate the factory did create is kept.
- **`[MapDenseEnumKeys]` with a nullable reference value no longer warns in the generated file.** A
  `Dictionary<Platform, string?>` into slots that admit null raised CS8620, because the generated helper declared its
  parameter as `Dictionary<Platform, string>`. A generic inline array such as `Buf3<string?>` also raised CS8619. The
  helper now declares both types with their annotations, and a plain and a nullable source each get their own helper.
- **`[FlattenGraph]` from a dictionary into an array compiles.** `Dictionary<string, Node> Entries` flattened into
  `NodeDto[] Nodes` gave CS1503 twice in the generated file, with or without `[MapDerivedType]`: the array wrapper took
  an `IEnumerable<Node>` where the walk takes the dictionary. Into a `List<NodeDto>` it already worked.
- **`DWARF081` no longer compares maps of two different pairs.** One mapper reaching `Holder<string>` and another
  reaching `Holder<string?>` were reported as one pair mapped two ways.
- **`RequiredMapping = Both` checks every span and async-stream method.** Two methods over the same element types share
  the element's map, and only the first was checked for source members nothing reads: a `[MapIgnoreSource]` on that one
  hid the member for the other. Nullable struct elements (`ReadOnlySpan<Src?>`) were not checked at all. Both now report
  `DWARF039`.
- **`DWARF039` no longer names a member that a constructor reads.** In a span map, a stream map and a projection, an
  element that is built through its constructor, as every positional record is, was reported as leaving unread the
  members its parameters take.
- **A `[MapDerivedType]` method with a mapping parameter after the source is refused by name (`DWARF003`).** It was left
  to the compiler (`CS0759` and `CS8795` in the generated file), as the map of a collection was before.
- **The `[MapTo]` registry reports a nested pair it cannot map once.** Every further member that needed the pair repeated
  the same report at the same place.
- **A conversion operator of a generic type no longer warns in the generated file.** A `Wrapper<string>` and a
  `Wrapper<string?>` member converted by the same operator shared one generated call, typed for `Wrapper<string>`
  (CS8620), and an operator returning `Box<string?>` was called through a method returning `Box<string>` (CS8619).
- **A conversion operator that returns a nullable reference no longer warns in the generated file.** Calling
  `implicit operator string?(UserId id)` was CS8600 and CS8603 there, even for a `string?` member. Into a
  destination that forbids null the operator is now reported as `DWARF107`, as a converter method is.
- **A null on its way into a conversion operator is handled as it is for a converter method.** The operator was given
  the null with nothing said: a null `string?` mapped through `implicit operator Tag(string text)` reached the operator,
  which usually threw on it, even for a `Tag?` that could hold the null. Where the destination is a nullable reference
  the null now stays null and the operator is not called; where it is not nullable the member is reported as
  `DWARF070`. An operator whose own parameter is nullable is still given the null.
- **`DWARF070` covers a converter into a value type.** `string? Count` into `int Count` through your own
  `static int Parse(string text)` was CS8604 inside the generated file, on a member, an element, a dictionary value,
  a constructor argument or a mapping parameter. It is now reported at the mapper, as it already was for a converter
  into a reference type.
- **`DWARF070` covers an unflattened member (`[MapProperty("City", "Address.City")]`).** A nullable source there was
  CS8601 inside the generated file, or CS8604 through a converter.
- **A `[MapDerivedType]` arm over a C# 15 union takes the case as the union declares it.** An attribute cannot write
  `Holder<string?>`, so an arm naming `Holder<string>` mapped that case as if its value could not be null, without
  `DWARF070`. An arm's target case had the same gap, with CS8620 in the generated file.
- **A `[MapDerivedType]` method whose parameter is named with a keyword compiles under `ReferenceHandling = Preserve`.**
  `AnimalDto Map(Animal @class)` was repeated without the `@` in the private copy of the dispatch that a member's
  mapping calls, so the generated file did not parse.
- **A `KeepDefault = true` with no guard is reported (`DWARF116`) beside a shared or densely filled member too.** It is
  accepted for a default that nothing leaves in place, and was passed over where the value is not converted.
- **`[RestatesBase]` no longer refuses pairs that are declared, or reports members that agree.** An `Update` beside a
  `Map` made the base pair ambiguous with itself, and a map with a mapping parameter or only an `Update` was "not
  declared". Either was `DWARF084`, an error, so the mapper got no code at all. A member that one target assigns and the
  other takes through its constructor was `DWARF085` ("does not map"), although both maps gave it the same value. And a
  pair whose own map is refused is no longer called undeclared beside the error that says why.
- **A constant that is infinite or no number compiles, and a negative zero keeps its sign.** `[MapValue("Ratio", double.NaN)]`,
  and a `NullSubstitute` like it, was written as `NaN`, a name that the generated file does not know, and `-0.0` like an int.
- **A projection compiles where the object of a member has a member named with a keyword.** `@class` was written as `class`
  in the initializer of such an object, and the generated file did not parse.
- **A projection that ignores a `required` member is refused with `DWARF079`**, as a map is. It left the member out of the
  initializer, and the only sign was CS9035 inside the generated file.
- **A type that hosts its own maps can use its own methods in them.** `[GenerateMap]` on a DTO generates a mapper of its
  own beside it, and that mapper called the DTO's converters, `When` guards, `[MapValue]` providers, factories, hooks and
  `[ProvidesMap]` methods by their bare names, which mean nothing in another class: CS0103 in the generated file. They are
  called through the DTO now. One that is not `static`, or not at least `internal`, is refused with `DWARF122`. A partial
  method of the DTO is no longer written into the generated mapper (CS0759).
- **A converter whose name is a keyword converts the elements of a collection.** `static string @class(int value)` worked
  for a member, and for a list, an array, a dictionary key or a dictionary value it was called without the `@`, so the
  generated file did not parse.
- **A `When` guard is checked against the overload C# calls.** `string Check(Order o)` beside `bool Check(object o)` was
  accepted and gave CS0029 inside the generated file. It is `DWARF050` now.
- **A partial method with both halves written by hand is not implemented again.** It got a second body in the generated file
  (CS0757). It is a method like any other now, and converts what it converts.
- **A method makes the collection that only a method can make.** `string` to `List<string>`, or a `SortedSet<T>`, was
  `DWARF027` beside a method on the mapper with exactly those types, unless a member named it with `Use`; for a `string[]`
  the same method was used. It is used for both now, and so is a map declared for a type that is a collection too.
- **A map from `int?` to an array by a method that takes `int` is refused.** `partial string[] Map(int? n)` beside
  `string[] Digits(int n)` gave CS1503 inside the generated file. It is `DWARF117` now, as for a single value.
- **Arrays of arrays of arrays compile.** A `long[][][]` made from an `int[][][]`, and an `IEnumerable<long[]>` made from a
  `List<int[]>`, were created with the size in the wrong brackets (`new long[][][n]`): CS0178 and CS1586 inside the generated
  file.
- **A collection that is a struct maps wherever a list does.** An `ImmutableArray<int>?`, or a nullable struct of your own
  that is a collection, was refused with `DWARF027` for every destination but an array. A map declared for one into an array
  whose elements are widened or copied as a block did not compile (`CS1503`), nor, under `NullCollections = AsNull`, did a
  map of an `ImmutableArray<T>` to an array or a `Stack<T>` (`CS0411`), or of any collection to an `ImmutableArray<T>` that
  is not nullable (`CS0266`). A struct that is an `IReadOnlyDictionary<TKey, TValue>` did not compile into a
  `Dictionary<TKey, TValue>` or one of its interfaces (`CS1061`). `.Project` handed such a dictionary on as it is, where it
  refuses every other (`DWARF028`).
- **An `ImmutableArray<T>` nobody has set is mapped as a null collection is.** A member that a request does not mention is
  left as `default(ImmutableArray<T>)`, a struct around no array. Mapping it threw `NullReferenceException` or
  `InvalidOperationException` wherever its elements were converted, and gave an empty collection where they were copied in
  one block. It gives an empty collection now, or null where `NullCollections = AsNull` or the destination asks for one. A
  node of a `[FlattenGraph]` gets an empty one under `AsNull` too, as it does for a null list. A query is as it was: it reads
  the array as it is, so one that runs in memory throws.
- **Each `[FlattenGraph]` walk goes by its own directive.** Two methods of a mapper that flatten the same nodes shared one
  walk. With `[MapDerivedType]` arms of its own the second method used those of the first: it made the first one's DTOs, or
  threw `ArgumentException` for a node it has an arm for. And where one starts from a `Node` and the other from a
  `List<Node>`, on two methods or on one, the generated file did not compile (CS1503).
- **A query sets a `required` member whose constructor parameter has the same spelling.** For
  `Dto(int Number) { public required int Number { get; set; } }` the generated query left the member out of the
  initializer and did not compile (CS9035). `.Map` and an object inside a query had it.
- **A query over a type that leads back to itself is refused at once.** One member that leads back (`Node.Next`) was
  followed for 32 levels and then reported by all of them (`Next.Next.Next…`). Two (`Left` and `Right`, or an order and its
  customer that refer to each other in two places) doubled the work at every level: the build never finished, and its memory
  grew for as long as it ran. The member is named where it first leads back now (`DWARF028`), and what is wrong with a type
  inside a refused query is said once, not for every way there is to it.
- **A `[MapProperty]` on a mapping method takes nothing from the one it replaces.** Where the mapper class says how a
  member of the pair is mapped (`[MapProperty<S, T>(…, When = …)]`) and the pair's method maps the member itself, the
  method's directive holds. It was given the class's `When` or `NullSubstitute` all the same, so a value the method asks
  for was left out, or replaced, without a word.
- **What only a map can follow is refused for the query, not for the mapper.** On a projection method, a `[MapProperty]` into
  an object inside the destination (`"Address.City"`), and under `AllowNonPublic` a directive that names a non-public member,
  was reported as a name that does not exist (`DWARF008`, `DWARF009`, `DWARF016`, `DWARF042`). That was not true, and it kept
  the whole mapper from being generated. It is `DWARF028` now, which withholds that query alone.
- **A report about a member of an object inside a query names the way to it.** `DWARF010`, `DWARF017`, `DWARF024`, `DWARF028`
  and `DWARF079` gave the member's name alone, `Id` for `One.Id`, which may be a name of the projected object too.
- **What `DWARF075` and `DWARF118` advise for a node of a `[FlattenGraph]` works.** `DWARF118` says to ignore the member that
  leads back for the node's destination type, which nodes did not follow. `DWARF075` said to map the member explicitly, for
  which a node has no way; it names the `[MapIgnore<NodeDto>]` that says the member is left out on purpose.
- **`DWARF090` no longer says that a `[MapIgnore]` on the mapper does not reach the elements of a span or stream map when it
  does.** Where the mapper declares a map of the element pair, the ignore holds for the elements too. The warning denied it,
  and advised a `[MapIgnore<Dst>]` for what had been done.
- **A text in an attribute may hold a line break.** `StringFormat = "HH:mm\ndd.MM."`, and the `[Description]` or
  `[EnumMember(Value = …)]` of an enum member, was written into the generated file with only a backslash and a quote escaped. A
  line break in it did not compile (CS1010).
- **A type that implements `IFormattable` or `IParsable<T>` explicitly converts to and from a string.** The generated code
  called the public method of that name, which such a type does not have, so mapping a `Uri`, a `Version`, a `Rune` or an
  `IPAddress` to a string did not compile (`CS1501`), and neither did parsing into such a type (`CS0117`). Where C# finds no
  method for the call, the interface is asked now. The same holds where the method it finds gives something else (`CS0029`) or
  is retired (`CS0618`), and where two are equally close (`CS0121`).
- **`StringFormat` on an enum no longer gives `CS0618` in the generated file, and on a `char` it is `DWARF073`.** A `char` takes
  no notice of a format; the generated code did not compile (`CS1501`).
- **A null object that becomes a string stays null, and so does a null string that is parsed into an object.** With a class that
  implements `IFormattable`, or `IParsable<T>`, the null went into the generated conversion and came out as a
  `NullReferenceException`, although the member could hold it. That goes for members, elements, dictionary values and
  constructor arguments, with a `StringFormat` too. The null is kept now, as `string?` to `int?` and a nested object keep it.
  A nullable source whose destination is not nullable still throws. At the `[MapTo]` registry every nullable source of such a
  conversion, `string?` to `int` included, was `CS8604` in the generated file.
- **A map writes the members that an interface inherits.** Where a map writes through an interface, the target of an
  update-into or what a `[MapConstructor]` factory gives, only the members were seen that the interface declares itself. With
  `interface IOrder : IEntity`, the `Id` of `IEntity` was called read-only (`DWARF007`). A `[MapProperty]` for it found no
  target (`DWARF008`), a `[MapValue]` neither (`DWARF042`), and a list there could not be merged with `[MapCollectionKey]`
  (`DWARF074`).
- **A property with a public `set` or `init` counts where it hides one of a base class, and the hidden one does not.** With
  `public new int Id { get; set; }` over an `init`-only `Id`, an update said that the member is read-only (`DWARF007`), and a
  map with a factory left it out. With a settable `Id` hidden by an `init`-only one, the generated file did not compile under
  `SkipNullSourceMembers` (`CS8852`).
- **A null is skipped for a `required` member too, where nothing has to set it.** Under `SkipNullSourceMembers` or
  `[MapNullSkip]`, an update-into wrote a null over the value of a `required string?` member, and threw for a `required int`
  whose source is an `int?`. So did a map whose constructor has `[SetsRequiredMembers]`. The member keeps its value now, as
  any other does. Where an object initializer has to set it, the null is still written.
- **`[MapClone]` was not read on a map of a whole collection or on a `[MapDerivedType]` method.** `DWARF076` told the reader to
  state the clone on the method, and stating it there changed nothing. It is read now, and the report points at the method,
  where it pointed at no line.
- **A `[GenerateMap]` pair of `internal` types on a `public` mapper did not compile.** Its `Map` was `public` whatever the
  types were (CS0050 and CS0051 in the generated file). It is now as visible as the types let it be: `internal`, or `private`
  where they are private or protected in the class around the mapper, and those get no `ToTarget()` extension. Everything that
  compiled stays `public`.
- **A map whose parameter is named `ctx` or `depth` did not compile when its types lead back to it** (CS0100 in the generated
  file). The private copy that counts the depth has two parameters of its own by those names.
- **Two `[MapTo]` sources of one simple name left the whole project without `[MapTo]` extensions.** The same entity in two
  namespaces, or an `Item` in each of two classes, asked for two generated files of one name, and the compiler ended the
  generator with a warning (CS8785). Every file has a name of its own now, and so has the class generated for a nested source.
- **A validation root reported calls of the facade that work, and refused to start for them.** In an assembly marked
  `[DwarfMapperValidationRoot]`, the documented `mapper.Map<ICollection<Dst>>(list)` was `DWARF061` and `DwarfMap.Validate()`
  threw for it, because the types of the call were compared with the provided pairs word for word. A collection is now looked
  up the way the registry does it at run time, a nullable value as the value it holds, and a root knows the collection shapes
  and the `[ProvidesMap]` methods of its own assembly, so a pair that such a method and another assembly both provide is a
  `DWARF063` too. An object that only the map of its base class or of an interface would take is still reported: that map
  leaves out what only the object's own type has. A class of your own that can be enumerated is such an object as well,
  unless an array or a collection of .NET's is asked for.
- **A query over what may be null compiles without a warning.** A `Project` method over an optional object, list or array
  (`Address?`, `List<Line>?`) wrote a null test that warned inside the generated file (`CS8600`), and one over a list of
  optional elements (`List<Line?>`, `List<string?>`) three more (`CS8620`, `CS8603`, `CS8619`). Nobody can silence a warning
  there, so with warnings as errors such a query did not build. The rows a query returns are the same.
- **A directive that names a pair is about it whatever the elements of a tuple in its types are called.** An attribute cannot
  write those names (CS8970), and `[MapIgnore<CrateDto<ValueTuple<int, int>>>("Number")]` was said to match no mapped pair
  (`DWARF056`) where the class maps a `Crate<(int A, int B)>`: there was no way to write a directive for such a pair. The same
  holds for the pair forms of `[MapProperty]`, `[MapValue]` and `[MapNullSkip]`.
- **The code fixes of `DWARF001` and `DWARF072` write the directive that the report advises.** For a member of an object inside
  another one they wrote `[MapIgnore("Member")]` on the method, which speaks of the method's own object alone, and for a pair
  of a `[GenerateMap]` they offered nothing. They write the form that names the pair on the mapper class now, as the message
  of `DWARF001` does too, and *Fix all* writes all of them at once.
- **What a report about a member advises can be followed.** `DWARF001` and `DWARF072` offered a `[MapIgnore]` for a member that
  is `required`, which is refused (`DWARF079`), and their code fixes wrote it. They offer a `[MapValue]` now, where one is
  followed. Under `AutoMatchMembers = false` an `init`-only member of an update was to be mapped, which no update can do: it is
  `DWARF007`, as where names match. A member of a `[MapTo]` type has to be named there, and the name was an error (`DWARFR17`)
  for a second destination that has no such member, so no directive was right for both: that destination leaves the member
  unread now. And a `[MapValue]` is not said to override the source's member any more (`DWARF064`), which nothing would have
  mapped.
- **A report says which types it means, and how far its advice reaches.** Where the two types of a pair have one name,
  `Api.Person` and `Domain.Person`, a report called both `Person`, and the `[MapIgnore<Person>("Member")]` it advised did not
  compile, or named the wrong one. They are written as far as it takes to tell them apart. A `[MapIgnore<T>]` or `[MapValue<T>]`
  that is advised on the mapper class comes with the note that it holds for every map into `T`. A read-only member of an object
  inside another one (`DWARF007`) comes with the ignore for its type, no longer with one for the method, which had no effect
  there. And where one directive on a member of a nested `[MapTo]` type is an error for a second destination (`DWARFR17`), the
  report says how each destination gets its own.
- **The report about a null among the elements of a list in a query names the list.** `DWARF070` called the element a source
  member by the name of a lambda's parameter, `'__i0'`, and when an object had two such lists it spoke of the first alone. It
  says `The source element mapped into 'Lines'` now, once for each list.
- **A tuple that C# converts element by element is refused in a query.** For `(int, string)` into `(long, string)` the generated
  file did not compile (`CS8144`), and with both tuples optional it did, and the query threw at its first use. It is `DWARF028`
  now. A map converts such a tuple as before, and a query hands over one whose elements have the same types.
- **A null object that a query stores where its type forbids one is reported.** `Child?` into `ChildDto`, as a member, a
  constructor's argument or an element of a collection, was stored without a word from the generator, and the generated file
  had the compiler's own warning for it (`CS8601`, `CS8603`, `CS8604`), which nobody can fix or silence there and which breaks
  a build that treats warnings as errors. It is `DWARF070` now, as for a `string?`, and `AllowNull = true` accepts it. The
  generated file has no such warning either where the source's class says nothing of nulls (`#nullable disable`).
- **A query over numbers, enums, lists and rows that may be null gives them.** `Project` made every row as an object, by its
  members. So `IQueryable<long>` out of `IQueryable<int>` and an enum by its value came out as zeros,
  `IQueryable<List<OrderDto>>` out of `IQueryable<List<Order>>` as empty lists and `IQueryable<object>` as bare objects, and
  nothing was reported. A null row, as `DefaultIfEmpty()` or a left join makes one, threw a `NullReferenceException`, and a
  query over texts or arrays was refused for the parameters of a constructor. A row now becomes what a member of its type
  becomes, and a null one stays null (`IQueryable<OrderDto?>`) or is reported where the type forbids it (`DWARF070`, and
  `DWARF028` for a value type). What stands on such a query about the members of an object does not hold for the elements of
  its rows, and is reported (`DWARF090`, `DWARF092`) as it is on the map of a list.
- **A query names the types it makes with the nulls that they allow.** An enum declared inside a `Page<string?>`, and an
  object that goes by the map of a base type, were cast to the same type without the `?`. The compiler warned of that inside
  the generated file, where nobody can answer it.
- **A hook for any object does not refuse a query over numbers, texts or lists.** With a `[BeforeMap]` method that takes an
  `object`, a query over such rows was `DWARF028`, although no map runs a hook for them. The objects that a row holds are asked
  about each for itself.
- **The comparison of two structs for a block copy has a bound.** For a struct that contains itself, which is an error of
  its own (`CS0523`) and what a file holds while it is typed, the comparison had no end, and the compiler ended with it.
  Structs more than 16 levels deep in one another are mapped one by one now, as they already were where they are measured.
- **A mapper in a namespace with a keyword in its name is generated.** For `namespace Shop.@event` the generator ended with a
  warning (`CS8785`), and no mapper of the project was generated. A type there that brings its own map now also gets `DWARF057`
  where the name of its mapper is taken.
- **A generated file that would get the name of another one no longer costs the project all of its maps.** The compiler ends a
  generator that adds a second file of one name, whatever the case of its letters, with a mere warning (`CS8785`). That happened
  to code that is in order: to two mappers called `OrderMap` and `Ordermap`, to `[MapTo]` or `[GenerateMap]` on two parts of a
  partial type, to a mapper called as one of the library's own files. Each of these is generated now, and stacked directives on
  a member go by the order of the files' names where the parts stand in several files.
- **Two types of one name that each bring their map, `One.Order` and `Two.Order`, are reported (`DWARF057`).** Both would get
  an `OrderMapper`; the generator ended the same way, and now everything else is generated.
- **What a `[MapTo]` lists and nothing can be made of is reported (`DWARFR01`).** An array, a pointer or a `null` among the
  types was passed over without a word, and the names of a member, one for each type of the list, were counted without it.
  `[MapTo(null)]` ended the generator with a warning (`CS8785`), and no map of the project was generated.
- **An operator that gives an optional value is called for one.** `implicit operator int?(Number n)` was called with a cast to
  `int`: its null threw at run time where the member could hold it, the operator was reported as an explicit one (`DWARF038`,
  an error under `ImplicitConversions = false`), and an `explicit operator int` beside it was called instead. It is the
  operator now that C# calls for the member's own type, and its null stays one.
- **A path is written after the object it leads into, also where a condition lets that object in.** With
  `[MapProperty("Town", "Address.City")]` beside a `[MapProperty("Home", "Address", When = …)]` or under a null skip, the town
  was written first and the object was then replaced, so the town was gone and nothing said so.
- **A path into an object that C# lets be set only while it is built is an error, `DWARF045`.** `[MapProperty("Town",
  "Address.City")]` on a record, or where `Address`, `City` or another member of the address is `init`-only or `required`,
  gave a generated file that did not compile (CS8852, CS9035). The report writes the directive down that works.
- **`DWARF046` warns where a path could be written into the source and the map cannot see it.** A factory can put an object of
  the source into the member, and so can a constructor with what it is given for a parameter that no member goes by. The path
  then changed the source, without a word. The map does what it did; the report says how to be on the safe side.
- **`[UsesMap]` on a record is followed.** It was read on a `class` alone. On a `record` the pair was left out of what the
  assembly asks for, so a `[DwarfMapperValidationRoot]` did not look for it, without a word.

## [1.1.0-rc.1] - 2026-12-06

The first release since 1.0.2-rc.1, and the first with this changelog: every entry below describes a change made
after 1.0.2-rc.1 was packed. A detailed per-change record is kept in the repository's maintainers' history.

### Highlights

- **C# 15 union mapping.** With the .NET 11 SDK, one union maps into another case by case - as a declared map, a
  member, a collection or dictionary element, in update-into, span and async-stream maps, under every
  reference-handling mode. A case is paired only by an explicit arm, the same type or a declared method, never by
  its members or its name.
- **One package, two generator builds.** The package carries a generator built against Roslyn 5.0 (loaded by every
  .NET 10 SDK) and one built against Roslyn 5.12 (loaded by the .NET 11 SDK, which adds union mapping). The SDK
  loads exactly one; on code without unions both emit identical output. `net11.0` projects are supported.
- **`Dwarf.Map`**, a static ambient call that the generator binds at compile time to the generated mapper when the
  calling project registers the pair, and falls back to the registry otherwise.
- **New mapping capabilities:** automatic sharing of provably immutable members and `[MapShare]`, enum-keyed
  dictionaries written into inline arrays (`[MapDenseEnumKeys]`), `[MapNullSkip]`, `[ProvidesMap]`,
  `[RestatesBase]`, a static `{Method}Expression` on every projection, and block copies and vectorised widening
  for lists, `ImmutableArray<T>`, enum arrays and span maps.
- **Statements of intent instead of `<NoWarn>`:** `[MapClone]`, `[MapProperty(AllowNull = true)]` and
  `[MapProperty(KeepDefault = true)]` accept one deliberate case per member or method.
- **Security hardening:** a converter, hook or factory that calls the mapper again, a `[FlattenGraph]` cycle through
  a node member, and a `[MapDerivedType]` cycle through a collection no longer end the process with a
  `StackOverflowException`. `[MapIgnore]` now reaches nested members and elements under reference handling, and the
  assembly-wide explicit-only mode now covers the `[MapTo]` registry.
- **Fifty new diagnostics**, most of them replacing a silent drop or a compiler error inside a generated file with
  a report against the code you wrote.

### Breaking changes

- **The generator needs Roslyn 5.0 (SDK 10.0.100 or later).** 1.0.2-rc.1 was built against Roslyn 4.14. Every
  released .NET 10 SDK carries Roslyn 5.0, so this affects a .NET 10 preview SDK or another older compiler, which
  refuses to load the generator (`CS9057`). Fix: build with a .NET 10 SDK, 10.0.100 or later.
- **`IDwarfMapper` gained `void Map<TSource, TDestination>(TSource source, TDestination destination)`**, the
  update-into call, with no default implementation. A class of yours that implements `IDwarfMapper` (a decorator,
  a test double) stops compiling with `CS0535`. Fix: implement the member, for example by forwarding to the
  wrapped mapper.
- **The `[MapTo]` extension class is `internal` unless the assembly opts in.** It used to be `public` whenever
  the source and targets were, ignoring the documented default of `DwarfMapperOptions.PublicExtensions`. Fix: if
  another assembly calls your `[MapTo]` extensions, add `[assembly: DwarfMapperOptions(PublicExtensions = true)]`.
- **A declared mapping method whose destination is an enum or a built-in scalar now converts its value.**
  `partial StatusDto Map(Status s)` (and `string` to enum, enum to `int`, `long` to `int`, `string` to `int`)
  returned the default for every input. It now returns the conversion `[GenerateMap]` of the same pair always
  produced, with `DWARF038` where it is lossy. Fix: review callers that worked around the default.
- **Under `ReferenceHandling = Preserve` or `OnCycle = SetNull`, a mapping method's own directives now apply
  when its pair is mapped as a nested member or collection element.** A member the method `[MapIgnore]`s was
  mapped anyway in those positions; renames, `[MapValue]`, guards and formats on the method were not applied
  there either. Fix: check what those mappers produce; nothing changes without reference handling.
- **The array block copy no longer bypasses a declared element converter or a pair-scoped directive.** A
  layout-identical `SrcV[]` member skipped the mapper's own `Convert(SrcV)`, an `implicit operator`, and a
  `[MapIgnore<T>]`/`[MapProperty<S,T>]`/`[MapValue<T>]` or hook for the element pair; they now run, so the
  elements can differ. Two shapes that built now fail: two methods converting the same element pair report
  `DWARF013` (fix: `[MapProperty(Use = nameof(...))]` on the member), and `[AutoNest(false)]` with a pair-scoped
  directive on a blittable element pair reports `DWARF005` (fix: drop the directive or re-enable auto-nesting).
- **A `[MapDerivedType]` dispatch over a base that can be instantiated needs an arm for that base (`DWARF119`).**
  Such a dispatch used to build and throw `ArgumentException` at run time for an instance of exactly the base type.
  Fix: make the base `abstract`, or add `[MapDerivedType<Base, BaseDto>]`. Nested under `Preserve` or `SetNull`, a
  concrete-base dispatch also now runs: a `Dog` held as an `Animal` becomes a `DogDto`, not an `AnimalDto`.
- **A `[FlattenGraph]` node member that leads back to the flatten method no longer builds (`DWARF118`).** Data
  that closed that loop overflowed the stack. Fix: keep that member out of the flattened node - ignore it for the
  node's destination type, or give it a type that does not lead back (an identifier in place of the object).
- **`[FlattenGraph]` under `Preserve` leaves a widened or block-copied collection member at its default and
  reports `DWARF075`.** It used to copy it once per node, losing the sharing `Preserve` promises. Fix: map the
  member explicitly, or use `ReferenceHandling = None` for that mapper.
- **Under `NullCollections = AsNull`, a null source array on the block-copy and widen paths stays null.** A nullable
  `int[]?` to `long[]?`, a block-copied struct array or a `ByValue` enum array came back as an empty array, unlike
  every other collection member of the same mapper. Fix: if a caller relied on the empty array, make that
  destination member non-nullable (it then gets an empty array) or use `NullCollections = AsEmpty`.
- **A `Dictionary<K, string?>` mapped into a `Dictionary<K, string>` throws `InvalidOperationException` on a null
  value** ("Dictionary entry was null"), as a null list or array element already did, instead of storing the null.
  Fix: make the destination value type nullable if nulls are expected.
- **A null nested value is lifted to null wherever the destination can hold it**, across every pairing of struct,
  class and record on the two sides, per collection element and dictionary value. Several of those pairings threw
  `InvalidOperationException`; code that caught it now receives a null. `NullStrategy` still governs a nullable
  value going into a non-nullable target. Fix: handle the null where it arrives, or declare that destination
  non-nullable to keep the `NullStrategy` behaviour.
- **Projections honour `NullCollections`.** A null source collection came back `null` through `Project` and empty
  through `Map`; under the default `AsEmpty`, `Project` now yields an empty collection too. Fix: to keep the null,
  set `NullCollections = AsNull` and make the destination member nullable.
- **`ImplicitConversions = false` is enforced in projections and on `Nullable<T>` members.** A lossy conversion
  through `Project`, or wrapped in `Nullable<T>` (`long?` to `double?`, `long?` to `int?`, `string` to `int?`),
  reported nothing or only a Warning; it is now the `DWARF038` Error the option promises. Under the permissive
  default `Project` now reports the same `DWARF038` Warning as `Map`. Fix: `[MapProperty(Use = nameof(...))]`.
- **Directives that were silently ignored now take effect.** Member-level `[MapProperty]`/`[MapIgnore]` on a
  co-located `[GenerateMap]` host type; `[DwarfMapperConstructor]`, `[Flatten]` and constant `[MapValue]` in
  projections; `ImplicitConversions = false` in span and async-stream maps and `[FlattenGraph]` leaves;
  `AutoNest = false` on one projection path; `AllowNonPublic` on twenty member-lookup paths, which can change the
  constructor chosen. A projection of a `struct` with an explicit constructor now calls it, as `Map` does. Fix:
  check the output of mappers that carry these directives.
- **Directives written where they cannot work are now Errors.** The member form of `[MapProperty]`/`[MapIgnore]` on
  a mapper class, method or mapper member (`DWARF088`; its arguments, `Use` included, were dropped); the two-name
  form on a `[MapTo]` source member (`DWARFR04`); a `[MapTo]` `[MapProperty]` naming no destination member
  (`DWARFR17`); a `[MapTo]` member auto-matched while the assembly sets `AutoMatchMembers = false` (`DWARFR10`); a
  hand-written `[assembly: DwarfProvidesMap]` or `DwarfRequiresMap` (`DWARF086`); a scalar map with no conversion
  to return - the same type, an implicit conversion, or a nullable value type - which generated nothing or a silent
  default (`DWARF117`). Fix: the remedy each message names.
- **New Warnings fail builds that use `TreatWarningsAsErrors`.** `DWARF089`-`DWARF093`, `DWARF095`, `DWARF098`,
  `DWARFR11`, `DWARFR12` and `DWARFR16` report directives that did nothing; `DWARF115` reports a projection method
  EF Core cannot precompile in a NativeAOT project; `DWARF070` now also covers collection elements, dictionary keys
  and values, constructor parameters, mapping parameters, `[FlattenGraph]` leaves and `[MaybeNull]`/`[DisallowNull]`
  members. Fix: the remedy in each message, or a severity in a `.globalconfig`.
- **A convenience extension for a map declared to return a nullable reference now returns it nullable.**
  `src.ToDst()` is `Dst?` when the method is `partial Dst? Map(Src s)`, so `src.ToDst().Member` can raise `CS8602`
  in your own code (where it can be suppressed) instead of `CS8603` inside a generated file. Fix: handle the null,
  or declare the map's return non-nullable if it never returns null.

### Security

- **A converter, hook or factory that calls the mapper again can no longer overflow the stack.** The depth guard
  counts only the calls the generator emits, so a `[MapProperty(Use = ...)]` converter, an adopted method, a
  `[MapConstructor]` factory or a `[BeforeMap]`/`[AfterMap]` hook that calls a mapping method was an unbounded loop
  on deep input: a `StackOverflowException`, which cannot be caught and ends the process, in every
  reference-handling mode and through the ambient facade. Every declared mapping method of a mapper with a method
  body of its own now starts with `RuntimeHelpers.EnsureSufficientExecutionStack()`, so the same input ends in a
  catchable `InsufficientExecutionStackException`; a mapper with no method of its own is emitted as before.
  `MaxDepth` still does not count that loop, and code outside the mapper that reaches one by itself (a property
  getter or conversion operator on a mapped type) is not covered. This is the failure class of AutoMapper's
  CVE-2026-128081.
- **A `[FlattenGraph]` node member that leads back to the flatten method is refused at build time (`DWARF118`).**
  Data that closed the loop overflowed the stack in every reference-handling mode.
- **A `[MapDerivedType]` method reached as a collection element or dictionary value keeps the shared context.**
  With an abstract or interface base, a cycle through the collection overflowed the stack in every mode; it is now
  `DwarfMappingDepthException`, the shared instance under `Preserve`, or `null` on the back edge under `SetNull`.
- **Span and async-stream maps over recursive or reference-tracked element pairs are bounded by `MaxDepth`**: such
  a map allocates one reference context per call and threads it into every element.
- **`[AfterMap]` on an update-into method no longer recurses forever.** The mapping method itself was accepted as
  its own hook, so `Update` ended by calling `Update`; such a hook is now dropped and reported (`DWARF091`).
- **`[MapIgnore]` keeps a member out of nested members and elements.** Under `Preserve` or `SetNull`, a member a
  method ignores was copied when its pair was mapped as a nested member or element, and an array block copy skipped
  a pair-scoped `[MapIgnore<T>]` (see Breaking changes).
- **The explicit-only trust boundary covers the `[MapTo]` registry.**
  `[assembly: DwarfMapperDefaults(AutoMatchMembers = false)]` was ignored there, so registry maps kept
  auto-matching same-named members; that is now `DWARFR10`.
- **The default `MaxDepth` (64) ends AutoMapper CVE-2026-32933's uncontrolled-recursion shapes in a catchable
  `DwarfMappingDepthException`**, now verified at the advisory's own depth for self-referential, list- and
  dictionary-routed recursion in both reference modes and recorded in `SECURITY.md`.
- **A threat model ships in the repository** (`.oss-scanner/threat_model.md`): where untrusted values enter, what is
  out of scope, and how a finding is rated.

### New diagnostics

Severities are the defaults; each id's trigger and remedy are in `docs/diagnostics.md`.

- `DWARF078` (Warning) - no code was generated for a mapper that has a DwarfMapper error; signposts the `CS8795`s
  that follow.
- `DWARF079` (Error) - `[MapIgnore]` on a `required` destination member, which the initializer cannot omit.
- `DWARF080` (Info) - a `[MapConstructor]` factory owns construction, so a mapped value for an `init`-only or
  `required` member is discarded.
- `DWARF081` (Info) - two mappers synthesize the same nested pair two different ways (each helper takes the policy
  of the mapper that reached it).
- `DWARF082` (Error) - a `[ProvidesMap]` method cannot be registered (it must be public, take one parameter and
  return a value, with publicly nameable types).
- `DWARF083` (Info) - a declared enum-to-string map writes `[EnumMember]`/`[Description]` values, not member
  identifiers.
- `DWARF084` (Error) - `[RestatesBase]` cannot identify the base pair.
- `DWARF085` (Warning) - a pair declared with `[RestatesBase]` no longer maps a member the way its base pair does.
- `DWARF086` (Error) - a hand-written `[assembly: DwarfProvidesMap]`/`[assembly: DwarfRequiresMap]`; those are
  generator output.
- `DWARF087` (Error) - two `[FlattenGraph]` directives fill the same destination collection.
- `DWARF088` (Error) - the member form of `[MapProperty]`/`[MapIgnore]` written on a mapper class, mapping method
  or member of the mapper.
- `DWARF089` (Warning) - a directive on a co-located `[GenerateMap]` host member cannot be applied; it is dropped.
- `DWARF090` (Warning) - an unscoped member directive on a span or async-stream map, which only pair-scoped
  directives configure; the message names the pair-scoped form.
- `DWARF091` (Warning) - `[BeforeMap]`/`[AfterMap]` on a partial method with no body, the mapping method itself
  included; the hook is dropped.
- `DWARF092` (Warning) - a directive is not read at this mapping endpoint (`[FlattenGraph]`, `[MapDerivedType]`,
  `[ReverseMap]`, `[MapCollectionKey]`, `[MapDenseEnumKeys]`); the message names the endpoint that reads it.
- `DWARF093` (Warning) - `[GenerateWrapperMap]` on a mapper with no `[GenerateMap]` pair to expand.
- `DWARF094` (Error) - a `[GenerateMap]` pair duplicates another one or a partial method over the same pair.
- `DWARF095` (Warning) - a `[MapIgnore]` names no destination member, unscoped or pair-scoped.
- `DWARF096` (Warning) - one `Project` method was not generated because a member cannot be translated; the rest of
  the mapper was.
- `DWARF097` (Warning) - one mapping method was not generated because a destination member has no source; the
  rest of the mapper was.
- `DWARF098` (Warning) - `[DwarfMapperConstructor]` names a constructor the mapper cannot use (inaccessible,
  obsolete, copy constructor, `ref`/`out` parameter, static); the message names the reason.
- `DWARF099` (Error) - one pair carries two contradicting `[MapNullSkip<TSource, TTarget>]` declarations.
- `DWARF100` (Info) - an array, list or span pair narrowly missed the block copy; the message names the blocker.
- `DWARF101` (Info) - a transfer-model struct spends a quarter or more of its size on padding; the message prints
  the field order that packs it.
- `DWARF103` (Info) - a mapped collection's class element could be a `readonly record struct`; a code fix performs
  the rewrite.
- `DWARF104` (Error) - `[MapShare]` names a member that cannot be shared.
- `DWARF105` (Error) - `[MapDenseEnumKeys]` names a member whose dense index cannot be proven.
- `DWARF106` (Info) - `[Reinterpret]` takes the block copy over a declared conversion or a pair-scoped directive.
- `DWARF107` (Warning) - a declared converter returns a nullable reference that is stored where null is forbidden.
- `DWARF108` (Warning) - `OnCycle = SetNull` reaches a value-type destination, which cannot hold the null; the pair
  falls back to the depth-guarded body.
- `DWARF109` (Error) - an `[AfterMap]` hook taking its target `by ref` matched a pair whose destination is a
  different type; the hook is skipped for that pair.
- `DWARF110` (Info) - a mapper nested as `private`/`protected` is left out of the extensions, `AddDwarfMappers()`
  and the ambient registry.
- `DWARF111` (Warning) - a `[ProvidesMap]` method is not registered because its pair is already provided.
- `DWARF112` (Info) - a projection's `{Method}Expression` property was not generated because the name is taken.
- `DWARF113` (Error) - a union type cannot be mapped here; the message names the missing condition (compiler,
  language version, endpoint, pair shape).
- `DWARF114` (Error) - a closed set of types (a C# 15 `closed` hierarchy or a union) has a member with no
  `[MapDerivedType]` arm. A `closed` hierarchy is checked when it comes from a referenced assembly; one declared in
  the mapper's own project is not checked yet.
- `DWARF115` (Warning) - a projection method in a NativeAOT project that references EF Core; the message names the
  precompilable shape.
- `DWARF116` (Warning) - a statement of intent (`AllowNull`, `KeepDefault`, `[MapClone]`) matches nothing.
- `DWARF117` (Error) - a scalar map cannot be generated as declared (no conversion to return, or a nullable value
  type on either side).
- `DWARF118` (Error) - a `[FlattenGraph]` node member leads back to the flatten method.
- `DWARF119` (Error) - a `[MapDerivedType]` dispatch has no arm for its own instantiable base type.
- `DWARF120` (Error) - `[DwarfMapper]` and `[GenerateMap]` are not read on a record.
- `DWARFR10` (Error) - a `[MapTo]` member is auto-matched while the assembly sets `AutoMatchMembers = false`.
- `DWARFR11` (Warning) - `[DwarfMapperConstructor]` is not read by the `[MapTo]` registry.
- `DWARFR12` (Warning) - the argument of `[MapIgnore("x")]` on a `[MapTo]` source member is not read (the member
  is still ignored).
- `DWARFR13` (Error) - a `[MapTo]` source type cannot be generic.
- `DWARFR14` (Error) - a `[MapTo]` target type cannot be an open generic.
- `DWARFR15` (Warning) - the `[MapTo]` registry assigns a nullable source where the destination forbids null.
- `DWARFR16` (Warning) - a `[MapProperty]` argument (`Use`, `When`, `NullSubstitute`, `StringFormat`,
  `KeepDefault`) is not read by the `[MapTo]` registry.
- `DWARFR17` (Error) - a `[MapTo]` `[MapProperty]` names a destination member that does not exist or is not
  writable.

### Added

- **Union mapping (C# 15, .NET 11 SDK).** A map between two unions is a `switch` over the source union's case types
  whose arms produce the target union's case types. A case is paired by an explicit `[MapDerivedType]` arm, by the
  same type, or by the one declared method that maps it; anything else is `DWARF114`. An empty union maps to an
  empty union, a nullable union keeps null apart from an empty one, and a case type converts into its union by the
  language's union conversion. See `docs/howto/map-unions.md` and `samples/DwarfMapper.Unions`.
- **`Dwarf.Map<TSource, TDestination>(source)` and `Dwarf.Map(source, destination)`.** They resolve like
  `IDwarfMapper.Map`, but when the calling project registers the pair the generator binds the call to the generated
  mapper with a C# interceptor: no registry lookup. A pair from another assembly, a create pair a referenced
  assembly also provides, and a call over type parameters use the registry; for an update pair that two assemblies
  register, the bound call uses the local map (`IsUpdateAmbiguous` reports it). `IDwarfMapper` calls are never bound,
  so decorators and test doubles keep working. The package enables interceptors for the `DwarfMapper.Generated`
  namespace through `build/DwarfMapper.props`; the consuming project sets nothing. Works under NativeAOT.
- **Update-into through the ambient registry.** `IDwarfMapper.Map(source, destination)`,
  `DwarfMapperRegistry.RegisterUpdate`, `Update`, `IsUpdateProvided` and `IsUpdateAmbiguous`; update maps have a
  key space of their own, so a pair can have both a create and an update map.
- **Ambient registry:** lookups resolve through interfaces; each declared map also registers six collection shapes
  keyed on `IEnumerable<TSource>` (`RegisterCollectionShapes`, on by default); `DwarfMapperRegistry.RegisterMany`
  registers a batch, and generated module initializers use it, so startup allocation no longer grows with the
  square of the map count.
- **`[ProvidesMap]`** registers a hand-written method into the ambient registry, for shapes the generator cannot
  express. A generated map of the same pair takes precedence (`DWARF111`).
- **`[RestatesBase<TSource, TTarget>]`** marks a pair that restates its base pair's configuration; the generator
  compares the two member by member and reports drift (`DWARF085`).
- **`[MapNullSkip]` and `[MapNullSkip<TSource, TTarget>]`** scope `SkipNullSourceMembers` to one method or one pair,
  most specific first: method, pair, mapper, assembly. Span and async-stream maps take the pair form; a projection
  refuses an untranslatable skip with `DWARF028`.
- **`EnumStringSource = Identifier`** maps enum members to and from strings by their C# names instead of
  `[EnumMember]`/`[Description]` values.
- **Provably immutable members are shared, not copied.** A same-typed member of an immutable collection type,
  `string`, or a `sealed` type whose members are all get-only or `init`-only gets the source's reference. Null
  handling is unchanged, and a `default(ImmutableArray<T>)` source now gives an empty array instead of throwing.
  Interfaces such as `IReadOnlyList<T>` are still copied.
- **`[MapShare("Member")]`** shares a reference the automatic proof cannot see through; a member the generator
  can see is mutable is refused (`DWARF104`).
- **`[MapDenseEnumKeys("Member")]`** writes an enum-keyed dictionary into an `[InlineArray(n)]` member with no
  allocation, after proving at build time that every declared enum member lands in range (`Offset` moves the
  window). A shape that fails the proof is `DWARF105`; `[Flags]` enums are refused; a key the enum does not
  declare throws `ArgumentOutOfRangeException` at run time. The emitted code is verifiable IL.
- **Statements of intent:** `[MapClone]` accepts a same-type map (`DWARF076`) for one method;
  `[MapProperty(AllowNull = true)]` accepts a deliberate null (`DWARF070`, `DWARFR15`) for one member;
  `[MapProperty(When = ..., KeepDefault = true)]` accepts a guarded member's unset default (`DWARF066`). Each
  changes nothing that is generated, and one with nothing to accept is `DWARF116`.
- **`{Method}Expression` on every projection**: the static `Expression<Func<S, D>>` the method applies, for
  composing EF queries as `db.Orders.Where(...).Select(OrderMapper.ProjectExpression)`.
- **Block copies for more shapes.** `array`/`List<T>` in every combination (and the interface types that
  materialise to `List<T>`), `ImmutableArray<T>`, enum arrays where the conversion is a reinterpret (`ByValue` over
  the same underlying type, or an enum against its underlying primitive), `Nullable<T>` pairs of layout-identical
  `T`, and span maps (`void Map(ReadOnlySpan<S>, Span<D>)`) all take one block copy when the build-time proof holds.
  `ByName` enum arrays are excluded, since their switch rejects undeclared values.
- **Vectorised widening for more shapes.** A lossless primitive widen (`int` to `long`, `float` to `double` and
  the five other `Vector.Widen` pairs) into or out of a `List<T>` or `ImmutableArray<T>`, or between spans, takes
  the vectorised loop that array-to-array widening uses. Results are identical element for element.
- **Transfer models as structs.** `DWARF103` suggests a `readonly record struct` for a mapped collection's element
  and its code fix rewrites the type and the transfer models it inlines; `DWARF101` names a padding-free field
  order. `docs/diagnostics.md` lists the hazards of the conversion, and `docs/PERFORMANCE.md` the measurements.
- **DwarfMapper.Testing is not published with this release.** The toolkit is built and tested in the repository
  and will be published with a later one: `ObjectFactoryV2` (seeded fixtures for every type, abstract and
  interface substitution, `[Flags]` combinations), `Fuzzer`, `RoundTrip.Verify`, `StructuralComparer`,
  `GraphOracleComparer`, and `LensLaws.VerifyIdempotent`/`VerifyLastWriteWins`, which check an update-into map
  against a destination that already holds data and report one replay seed (`LensLawException`). Reflection-based
  and test-only.
- **.NET 11:** a `net11.0` project references the `net10.0` assembly as it is. CI builds the repository with SDK
  11.0.100, builds and tests the samples as `net11.0`, and publishes the NativeAOT sample with the .NET 11 compiler.

### Changed

- **`IDwarfMapper.Map<TSource, TDestination>` and `Dwarf.Map` declare `[DisallowNull]` on the source (and, for
  update-into, the destination).** A null was refused with `ArgumentNullException` on every path already; now an
  annotated caller hears it from the compiler. A generic method that forwards its own unconstrained parameter gets
  `CS8607` until it states the same contract - which, under `TreatWarningsAsErrors`, stops its build.
- **Package layout:** the generator ships as `analyzers/dotnet/roslyn5.0/cs` and `analyzers/dotnet/roslyn5.12/cs`
  (1.0.2-rc.1 had one build in `analyzers/dotnet/cs`). The package also carries `build/DwarfMapper.props` and
  `buildTransitive/`, which enable interceptors for `DwarfMapper.Generated` and make `PublishAot` visible to the
  generator.
- **One incomplete method no longer takes the whole mapper down.** An unmapped destination member (`DWARF001`) or an
  untranslatable projection member (`DWARF028`) withholds only that method, signposted by `DWARF097` or `DWARF096`;
  the build still fails on the error, but the other methods are generated. Class-level errors still stop the class.
- **Diagnostics point at your code.** A diagnostic from a nested pair is placed at the declared method that reached
  it instead of having no location; `DWARF058`, `DWARF061`, `DWARF062`, `DWARF063` and `DWARF081`, which are
  reported without a location, now start their message with the id; no message names a generated helper as yours.
- **Existing diagnostics:** `DWARF012` names the directive actually written and is titled "Conflicting [MapIgnore]
  and a mapping directive"; `DWARF070` says "source member" or "mapping parameter", names elements and dictionary
  values, carries the destination in its `Member` property and is titled "A nullable source is assigned to a
  non-nullable target member"; `DWARF063` counts and names distinct providing assemblies; `DWARF044` fires only for
  a nullable root that a destination member reads; `DWARF066` no longer fires on an update-into, on a member with a
  non-null initializer, or on a parameter of a positional record; `DWARF070` no longer reports a converter argument
  that `[MapNullSkip]` or `SkipNullSourceMembers` guards; `DWARFR09` covers every type the `[MapTo]` registry
  constructs, nested and element types included; `DWARF035` also reports an invalid union arm; `DWARF098` also
  reports a static constructor; `DWARF068` and `DWARF069` have readable titles.
- **`[MapTo]` refuses union pairs with `DWARF113`** instead of mapping the union as an ordinary struct; the same union
  is still copied.
- **Suppression guidance.** DWARF diagnostics are reported where neither `#pragma` nor a per-file `.editorconfig`
  severity reaches them; a `.globalconfig` (`is_global = true`) does, in both directions, and the docs and messages
  say so. The statements of intent above replace every `<NoWarn>` recommendation.
- **Generated code:** null guards call `ArgumentNullException.ThrowIfNull`; `DwarfRefContext` flags are passed by
  name; a switch that names an `[Obsolete]` enum member is wrapped in a scoped `#pragma warning disable CS0612, CS0618`
  (an `[Obsolete(error: true)]` member is skipped); `DwarfRefContext` is `[EditorBrowsable(Never)]`.
- **Faster:** the generator semantically binds only invocations shaped like `Dwarf.Map`, not every `.Map(...)`
  call; ambient collection shapes pre-size from the source count; collection lookups through the ambient registry
  stay flat as an application adds maps; a projection builds its expression tree once and maps an in-memory
  `IQueryable` (`list.AsQueryable()`) through a compiled delegate; value-element lists are filled through a span.
- **The public API is tracked:** a rename or removal is a declared break.

### Fixed

- **A `[FlattenGraph]` walk over a node type that other types derive from reports `DWARF071` (Info).** Without a
  `[MapDerivedType]` arm every node is built from the declared node type, so a derived node lost the members
  declared below it with no diagnostic. Fix: `[MapDerivedType]` arms on the flatten method, one per derived node
  type and one for the node type itself (`DWARF119`), dispatch each node on its runtime type.
- **Generated code that did not compile, with no DwarfMapper diagnostic:** identifiers named after keywords
  (`@class`, `@event`) in mapper, method, parameter, hook, converter, enum-member and registry positions (and
  `[MapCollectionKey]` now finds a keyword-named member instead of reporting `DWARF074`); a mapper
  nested as `private` or `protected` (`CS0122` in the assembly-wide extensions); `[FlattenGraph]` into a `struct`
  node; `[MapTo]` on a `struct` source or with a value-type collection member; a collection whose `Count` is an
  explicit interface implementation; a nullable element over a value-type source; a projection with a nullable
  object into a value-type member (now `DWARF028`); span
  and async-stream maps under `Preserve`, over recursive pairs or with self-referencing elements; a span map over
  nullable elements; a `SetNull` dispatch whose arm leads back into the graph; on a Roslyn 5.9 or newer compiler, a
  C# 14 project with a union-typed converter, hook or member (`CS9327`).
- **Projections:** a nested member's null guard is written `(object)x == null`, so it no longer calls a user
  `operator ==` (which also gave `CS0034` for a type with two of them); a nullable nested member whose source and
  destination types are declared as different kinds (struct, class, record) now projects with the same null lift as
  `Map` instead of failing with `DWARF028`.
- **A `[FlattenGraph]` method's pair can be mapped inside another map under `Preserve` and `OnCycle = SetNull`.** It
  stopped with `DWARF001` on the flattened collection; the nested use now goes through the flatten method, and under
  `Preserve` one source graph is one target wherever it is met.
- **Collisions reported where they were a raw compiler error:** a `[GenerateMap]` duplicating a map (`DWARF094`),
  two `[FlattenGraph]` directives on one collection (`DWARF087`), a constructor-only nested `[MapTo]` type
  (`DWARFR09`), `SetNull` into a value-type destination (`DWARF108`), a `by ref` hook on a derived pair
  (`DWARF109`), a generic `[MapTo]` source (`DWARFR13`), an open generic target (`DWARFR14`, previously misreported
  as `DWARFR09`), a record carrying `[DwarfMapper]` or `[GenerateMap]` (`DWARF120`, previously a bare `CS8795` or
  nothing).
- **Nullable warnings inside generated files, which no consumer setting can suppress:** nullable source, return and
  destination parameters (`CS8611`, `CS8819`, `CS8603` in the extensions and the ambient registration); nullable
  extra mapping parameters (`CS8611`, `CS8604`, `CS8601`, and `CS0266` for `int?` into `int`); collection elements,
  dictionary keys and values, constructor parameters, async-stream elements and nested members routed through a
  converter you declared (`CS8600`, `CS8604`); nullable-value array elements (`CS8629`); nullable source
  collections on the block-copy and widen paths (`CS8604`); immutable targets with nullable elements (`CS8619`);
  `[MaybeNull]`/`[DisallowNull]` members; the `[MapTo]` registry (`CS8601`, `CS8604`, `CS8619`, `CS8620`, now
  `DWARFR15`). Where a null could be stored, the code now reports `DWARF070` or `DWARF107`.
- **A nested member mapped through your own map method follows the null policy:** null in, null out where the
  destination can hold it, instead of `CS8604` or an `ArgumentNullException` depending on which converter the
  resolver picked.
- **Directives that were dropped without a word are reported:** `[MapIgnore]` naming nothing (`DWARF095`), with an
  ordinal name match under every option; the wrong overload or placement of `[MapProperty]`/`[MapIgnore]`
  (`DWARF088`, `DWARF089`); unscoped directives, `[Reinterpret]`, `[Flatten]` and `[MapValue]` on span and
  async-stream maps (`DWARF090`); `[FlattenGraph]`, `[MapDerivedType]`, `[ReverseMap]` and `[MapCollectionKey]` on
  endpoints that do not read them (`DWARF092`); `[GenerateWrapperMap]` with nothing to expand (`DWARF093`);
  `[DwarfMapperConstructor]` on a static constructor (`DWARF098`) or under `[MapTo]` (`DWARFR11`); `[MapTo]`
  arguments the registry does not apply (`DWARFR12`, `DWARFR16`); a null directive name, now treated as the empty
  name.
- **`DWARF064`'s remedy works:** `[MapIgnoreSource]` now silences it at the create map and the projection, and the
  message names the shadowed member as the source spells it.
- **A `[FlattenGraph]` with `[MapDerivedType]` arms no longer drops a derived node's nested-object or collection
  member** (it is flattened, and reported as `DWARF075` under `Preserve`).
- **Block-copy soundness:** the proof could accept two structs whose fields were split across partial files in
  opposite orders, and the copy swapped their values; a struct whose instance fields span partial declarations is
  now never block-copied, by proof or by `[Reinterpret]`. `[StructLayout(Size = ...)]`, `[InlineArray(n)]` and
  fixed-buffer lengths are now compared too; a mismatch threw or left the destination partly zeroed.
- **Block copies under `Preserve`** are no longer taken where they would give two members sharing one source
  collection two target collections. `DWARF100` is no longer reported where no block copy could be taken, and is
  reported on a span map whose names are reconciled by `[MapProperty<S,T>]`.
- **The generator could crash in an IDE** on a stale source location and silently contribute no output (reported only
  as `CS8785`); it now drops the location and carries on.
- **`[MapProperty(StringFormat = ...)]`** no longer emits an unused private helper.
- **Documentation:** the blit is guarded by its build-time proof alone (no run-time size guard, as earlier text
  claimed); `DwarfMap.Validate()` checks that a map is provided, not that it is provided once (`DWARF063` and
  `DwarfMapperRegistry.IsAmbiguous` answer that).

## [1.0.2-rc.1] - 2026-08-04

Published to nuget.org by hand, before this changelog was kept and before releases were tagged: there is no
per-change record, and no SBOM or provenance attestation for this version. The package carried one generator build
(in `analyzers/dotnet/cs`) and the following 82 diagnostic ids, listed here as its diagnostic surface. Severities are
the defaults.

**Errors:**
- `DWARF001` - a destination member is not mapped.
- `DWARF002` - a class annotated `[DwarfMapper]` is not `partial`.
- `DWARF003` - a mapping method's signature matches no supported shape.
- `DWARF005` - a paired source and destination member have no implicit conversion and no converter applies.
- `DWARF007` - a mapping targets a read-only destination member.
- `DWARF008` - `[MapProperty]`'s destination member does not exist or is not writable.
- `DWARF009` - `[MapProperty]`'s source member does not exist or is not readable.
- `DWARF010` - under `CaseInsensitive = true`, a destination member matches more than one source member.
- `DWARF011` - a destination member has more than one `[MapProperty]`.
- `DWARF012` - a member is both `[MapIgnore]`d and `[MapProperty]`-mapped.
- `DWARF013` - more than one mapping method can convert the member's types.
- `DWARF014` - a named conversion method was not found.
- `DWARF015` - by-name enum mapping found a source member with no same-named destination member.
- `DWARF016` - `[Flatten]`'s root does not exist, is not readable, or exposes no readable members.
- `DWARF017` - a destination member is flattened from more than one source root.
- `DWARF018` - a `[BeforeMap]`/`[AfterMap]` hook has the wrong shape.
- `DWARF020` - a `[RoundTrip]` method has no inverse mapping method.
- `DWARF021` - a `[RoundTrip]` method has more than one candidate inverse.
- `DWARF022` - `[Reinterpret]` must map an array to an array of an unmanaged element type.
- `DWARF023` - an `[AfterMap]` on a value-type target takes it by value; take it by `ref`.
- `DWARF024` - a required constructor parameter has no mappable source member.
- `DWARF025` - several constructors tie, or more than one carries `[DwarfMapperConstructor]`.
- `DWARF026` - the destination type has no accessible, non-obsolete instance constructor.
- `DWARF027` - the collection or dictionary target type is not supported.
- `DWARF028` - a projection member has no database-query translation.
- `DWARF030` - a constructor-bound or `init`-only member takes part in a reference cycle under `Preserve`.
- `DWARF031` - the generator reached its limit of 512 synthesized nested mappers.
- `DWARF032` - a `[MapProperty(Use=)]` converter is opaque, so `Preserve` cannot track the value's identity.
- `DWARF033` - auto-nesting an abstract or interface source would drop members of derived runtime types.
- `DWARF034` - a `[FlattenGraph]` is misconfigured.
- `DWARF035` - a `[MapDerivedType]` arm is invalid.
- `DWARF036` - two `[MapDerivedType]` arms overlap.
- `DWARF040` - a constant `[MapValue]` is not assignable to the destination type.
- `DWARF041` - a `[MapValue(Use=)]` provider must be parameterless and return an assignable value.
- `DWARF042` - a `[MapValue]` conflicts with another directive, names an unknown member, or targets a constructor
  parameter.
- `DWARF043` - a dotted `[MapProperty]` source path names a segment that does not exist.
- `DWARF045` - a `[MapProperty]` unflatten target path is invalid.
- `DWARF046` - a `[MapProperty]` unflatten target conflicts with a direct mapping of the same root.
- `DWARF048` - under `NameConvention.Flexible`, two source members normalize to the same destination member.
- `DWARF049` - a `[MapProperty(NullSubstitute=)]` value is not assignable to the destination member.
- `DWARF050` - a `[MapProperty(When=)]` predicate must be a `bool` method taking the source.
- `DWARF052` - a `[ReverseMap]` has no inverse mapping method to attach to.
- `DWARF053` - a mapping method declares type parameters.
- `DWARF054` - the class carrying the mapping is generic.
- `DWARF057` - the generated `<Host>Mapper` type name collides with an existing type.
- `DWARF059` - a `[MapConstructor]` factory method does not exist or is incompatible.
- `DWARF060` - two maps from the same source type would overload `Map` by return type alone.
- `DWARF061` - a required ambient map is provided by no assembly in the graph.
- `DWARF067` - a `[GenerateWrapperMap]` wrapper is not a single-payload generic type.
- `DWARF068` - a `MapConfig<S,T>` call uses an unsupported selector or argument.
- `DWARF069` - the same destination member is configured more than once.
- `DWARF072` - under `AutoMatchMembers = false`, a destination member has a same-named source match.
- `DWARF073` - `[MapProperty(StringFormat=)]` is not applicable to the member.
- `DWARF074` - `[MapCollectionKey]` is outside the key-based upsert's scope.
- `DWARF077` - explicit-only mapping cannot be enforced on a span or async-stream method.
- `DWARFR01` - invalid `[MapTo]` target.
- `DWARFR02` - a `[MapTo]` destination member is not mapped.
- `DWARFR03` - conflicting sources for one `[MapTo]` destination member.
- `DWARFR04` - a `[MapProperty]` value count does not match the `[MapTo]` targets.
- `DWARFR05` - no conversion between `[MapTo]` mapped members.
- `DWARFR06` - recursive nested mapping is not supported by the `[MapTo]` registry.
- `DWARFR08` - two `[MapTo]` targets generate the same method name.
- `DWARFR09` - a `[MapTo]` target has no accessible parameterless constructor.

**Warnings:**
- `DWARF037` - `OnCycle` is set together with `ReferenceHandling = Preserve`, where it has no effect.
- `DWARF044` - a dotted source path traverses a nullable member and can throw at run time.
- `DWARF051` - a forward `[MapProperty]` cannot be auto-inverted by `[ReverseMap]`.
- `DWARF056` - a pair-scoped attribute matches no mapped pair.
- `DWARF063` - an ambient map is provided by more than one assembly.
- `DWARF070` - a nullable source member is assigned to a non-nullable target member.
- `DWARF075` - a `[FlattenGraph]` leaf could not be flattened under `Preserve` and is left at its default.
- `DWARF076` - a declared create map maps a type to itself.

**Info:**
- `DWARF038` - an implicit type conversion is applied (Warning for lossy kinds; Error under
  `ImplicitConversions = false`).
- `DWARF039` - under `RequiredMapping = Both`, a source member is read by no destination member.
- `DWARF047` - an additional mapping parameter matched no destination member.
- `DWARF055` - a single mapper resolves a very large number of members.
- `DWARF058` - two mappers would produce the same convenience extension, so neither got it.
- `DWARF062` - a mapper with constructor dependencies is left out of the ambient registry.
- `DWARF064` - a `[MapValue]` shadows a same-named readable source member.
- `DWARF065` - an update-into replaces a nested object instead of merging into it.
- `DWARF066` - a `[MapProperty(When=)]` guards a non-nullable member, which keeps its default when false.
- `DWARF071` - the source member's type has derived types whose extra members would be dropped.
- `DWARFR07` - a `[MapTo]` member uses a lossy implicit numeric conversion.

## [1.0.1-rc.1] - 2026-07-05

Published to nuget.org by hand, before this changelog was kept and before releases were tagged: there is no
per-change record, and no SBOM or provenance attestation for this version.

## [1.0.0-rc.1] - 2026-07-04

The first published version. Published to nuget.org by hand, before this changelog was kept and before releases
were tagged: there is no per-change record, and no SBOM or provenance attestation for this version.

<!--
Cutting a release: rename `## [Unreleased]` to `## [X.Y.Z] - YYYY-MM-DD` (pre-release suffix included, e.g.
`## [1.1.0-rc.1] - 2026-12-06`) and open a fresh, empty `## [Unreleased]` above it. The release workflow
(.github/workflows/release.yml) matches a heading that starts with `## [` + the tag without its leading `v`, takes
everything up to the next `## [`, and fails if that section is missing, empty, or longer than 125,000 characters.

Every live diagnostic id must appear somewhere in this file. Scan9 in
tests/DwarfMapper.Generator.Tests/SelfValidation/AssemblyScanTests.cs fails the build for a DWARF### id it cannot
find, exempting only the reserved ids listed there; the DWARFR## registry ids are not scanned, but each is named
here as well. Write each id in full - a substring search does not read a range such as "DWARFR10-DWARFR17". A new
id belongs under `### New diagnostics` of the section being prepared.
-->
