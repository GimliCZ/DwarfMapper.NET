; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

 Rule ID  | Category    | Severity | Notes
----------|-------------|----------|----------------------------------
 DWARF001 | DwarfMapper | Error    | Destination member is not mapped
 DWARF002 | DwarfMapper | Error    | Mapper type must be partial
 DWARF003 | DwarfMapper | Error    | Invalid mapping method signature

; DWARF004 — reserved; do not reuse
DWARF005 | DwarfMapper | Error | No implicit conversion between mapped members
; DWARF006 — retired; superseded by DWARF026 (NoMappableConstructor); do not reuse
DWARF007 | DwarfMapper | Error | Destination member is read-only
DWARF008 | DwarfMapper | Error | MapProperty target not found
DWARF009 | DwarfMapper | Error | MapProperty source not found
DWARF010 | DwarfMapper | Error | Ambiguous source member
DWARF011 | DwarfMapper | Error | Duplicate explicit mapping
DWARF012 | DwarfMapper | Error | Conflicting [MapIgnore] and a mapping directive
DWARF013 | DwarfMapper | Error | Ambiguous conversion method
DWARF014 | DwarfMapper | Error | Conversion method not found
DWARF015 | DwarfMapper | Error | Incomplete enum mapping
DWARF016 | DwarfMapper | Error | Invalid flatten source
DWARF017 | DwarfMapper | Error | Ambiguous flattened member
DWARF018 | DwarfMapper | Error | Invalid mapping hook signature
; DWARF019 — retired; superseded by DWARF028 (ProjectionNotTranslatable); do not reuse
DWARF020 | DwarfMapper | Error | No inverse for [RoundTrip]
DWARF021 | DwarfMapper | Error | Ambiguous inverse for [RoundTrip]
DWARF022 | DwarfMapper | Error | Invalid [Reinterpret] target
DWARF023 | DwarfMapper | Error | [AfterMap] value-type target must be passed by ref
DWARF024 | DwarfMapper | Error | Constructor parameter has no mappable source member
DWARF025 | DwarfMapper | Error | Ambiguous constructor
DWARF026 | DwarfMapper | Error | No mappable constructor
DWARF027 | DwarfMapper | Error | Unsupported collection/dictionary target type
DWARF028 | DwarfMapper | Error | Projection member cannot be translated to a database query
; DWARF029 — reserved; do not reuse
DWARF030 | DwarfMapper | Error | Constructor parameter is part of a reference cycle
DWARF031 | DwarfMapper | Error | Mapping nests too deeply
DWARF032 | DwarfMapper | Error | Custom converter can't preserve reference identity
DWARF033 | DwarfMapper | Error | Abstract or interface source type in auto-nested mapping
DWARF034 | DwarfMapper | Error | Invalid [FlattenGraph] configuration
DWARF035 | DwarfMapper | Error | Invalid [MapDerivedType] configuration
DWARF036 | DwarfMapper | Error | Ambiguous [MapDerivedType] dispatch arms
DWARF037 | DwarfMapper | Warning | OnCycle is ignored under ReferenceHandling.Preserve
DWARF038 | DwarfMapper | Info | Implicit type conversion applied (Warning when lossy; Error when ImplicitConversions = false)
DWARF039 | DwarfMapper | Info | Source member is read by no destination member (RequiredMapping = Both)
DWARF040 | DwarfMapper | Error | Constant [MapValue] is not assignable to the destination
DWARF041 | DwarfMapper | Error | [MapValue(Use=)] provider method is invalid
DWARF042 | DwarfMapper | Error | Conflicting or invalid [MapValue]
DWARF043 | DwarfMapper | Error | [MapProperty] source path segment not found
DWARF044 | DwarfMapper | Warning | [MapProperty] source path traverses a nullable member
DWARF045 | DwarfMapper | Error | Invalid [MapProperty] unflatten target path
DWARF046 | DwarfMapper | Error | Conflicting [MapProperty] unflatten target
DWARF047 | DwarfMapper | Info | Additional mapping parameter is unused
DWARF048 | DwarfMapper | Error | Ambiguous member match under NameConvention.Flexible
DWARF049 | DwarfMapper | Error | Invalid [MapProperty(NullSubstitute=)]
DWARF050 | DwarfMapper | Error | Invalid [MapProperty(When=)] predicate
DWARF051 | DwarfMapper | Warning | [ReverseMap] cannot auto-invert this configuration
DWARF052 | DwarfMapper | Error | [ReverseMap] has no inverse mapping method
DWARF053 | DwarfMapper | Error | Generic mapping methods are not supported
DWARF054 | DwarfMapper | Error | Mapping is not supported on a generic class
DWARF055 | DwarfMapper | Info | Mapper is very large; consider splitting it
DWARF056 | DwarfMapper | Warning | Pair-scoped attribute matches no mapped pair
DWARF057 | DwarfMapper | Error | Generated mapper name collides with another type
DWARF058 | DwarfMapper | Info | Convenience extension method was not generated (ambiguous)
DWARF059 | DwarfMapper | Error | Constructor factory method cannot be used
DWARF060 | DwarfMapper | Error | Conflicting map methods from the same source type
DWARF061 | DwarfMapper | Error | Required ambient map is not provided
DWARF062 | DwarfMapper | Info | Mapper not added to the ambient registry
DWARF063 | DwarfMapper | Warning | Ambiguous ambient map provider
DWARF064 | DwarfMapper | Info | [MapValue] shadows an auto-matchable source member
DWARF065 | DwarfMapper | Info | Update-into replaces a nested member instead of merging it
DWARF066 | DwarfMapper | Info | [MapProperty(When=)] can leave a non-nullable member at its default
DWARF067 | DwarfMapper | Error | [GenerateWrapperMap] wrapper is not a single-payload generic
DWARF068 | DwarfMapper | Error | Unsupported MapConfig expression
DWARF069 | DwarfMapper | Error | Conflicting member configuration
DWARF070 | DwarfMapper | Warning | A nullable source is assigned to a non-nullable target member
DWARF071 | DwarfMapper | Info | Source type has derived types whose members would be dropped
DWARF072 | DwarfMapper | Error | Member has a source match but auto-matching is disabled (explicit-only)
DWARF073 | DwarfMapper | Error | [MapProperty(StringFormat=)] is not applicable here
DWARF074 | DwarfMapper | Error | [MapCollectionKey] cannot be applied here
DWARF075 | DwarfMapper | Warning | [FlattenGraph] leaf member was not flattened
DWARF076 | DwarfMapper | Warning | Source and target are the same type
; DWARF077 — retired; superseded by DWARF072 (AutoMatchDisabled); do not reuse
DWARF078 | DwarfMapper | Warning | No code was generated for this mapper
DWARF079 | DwarfMapper | Error | [MapIgnore] cannot ignore a required member
DWARF080 | DwarfMapper | Info | A [MapConstructor] factory cannot assign this member
DWARF081 | DwarfMapper | Info | The same nested pair is synthesized two different ways
DWARF082 | DwarfMapper | Error | [ProvidesMap] method cannot be registered
DWARF083 | DwarfMapper | Info | Enum maps to strings that are not its member identifiers
DWARF084 | DwarfMapper | Error | [RestatesBase] cannot identify the base pair
DWARF085 | DwarfMapper | Warning | Restated base configuration has drifted
DWARF086 | DwarfMapper | Error | Manifest attribute is emitted by the generator
DWARF087 | DwarfMapper | Error | Duplicate [FlattenGraph] destination collection
DWARF088 | DwarfMapper | Error | Member-placement directive written on a mapper
DWARF089 | DwarfMapper | Warning | Directive on a co-located host member cannot be applied
DWARF090 | DwarfMapper | Warning | Directive does not reach an object that is mapped here
DWARF091 | DwarfMapper | Warning | Mapping hook on a partial method with no body
DWARF092 | DwarfMapper | Warning | Directive is not read where it stands
DWARF093 | DwarfMapper | Warning | [GenerateWrapperMap] has no declared pair to expand
DWARF094 | DwarfMapper | Error | [GenerateMap] duplicates an existing map method
DWARF095 | DwarfMapper | Warning | [MapIgnore] names no destination member
DWARF096 | DwarfMapper | Warning | Projection method was not generated
DWARF097 | DwarfMapper | Warning | Mapping method was not generated
DWARF098 | DwarfMapper | Warning | [DwarfMapperConstructor] names a constructor the mapper cannot use
DWARF099 | DwarfMapper | Error | One pair carries two contradicting [MapNullSkip<TSource, TTarget>] declarations
DWARF100 | DwarfMapper | Info | Array or span pair narrowly missed the blittable fast path
DWARF101 | DwarfMapper | Info | Struct layout pads more than a quarter of its size
; DWARF102 — reserved; never shipped; do not reuse
DWARF103 | DwarfMapper | Info | Collection element could be a struct
DWARF104 | DwarfMapper | Error | Invalid [MapShare] target
DWARF105 | DwarfMapper | Error | Invalid [MapDenseEnumKeys] target
DWARF106 | DwarfMapper | Info | A declared conversion or directive is passed over
DWARF107 | DwarfMapper | Warning | A converter's nullable return is stored where null is forbidden
DWARF108 | DwarfMapper | Warning | OnCycle = SetNull requires a reference-type destination
DWARF109 | DwarfMapper | Error | [AfterMap] by-ref target type does not exactly match this pair's destination
DWARF110 | DwarfMapper | Info | Mapper nested out of reach is left out of the generated extensions, DI registration and ambient registry
DWARF111 | DwarfMapper | Warning | [ProvidesMap] method is not registered because its pair is already provided
DWARF112 | DwarfMapper | Info | Projection expression property was not generated
DWARF113 | DwarfMapper | Error | A union type cannot be mapped here
DWARF114 | DwarfMapper | Error | A closed set of types has a member with no [MapDerivedType] arm
DWARF115 | DwarfMapper | Warning | EF Core cannot precompile a query built by a projection method
DWARF116 | DwarfMapper | Warning | A statement of intent matches nothing
DWARF117 | DwarfMapper | Error | A scalar map cannot be generated as declared
DWARF118 | DwarfMapper | Error | [FlattenGraph] node member leads back to the flatten method
DWARF119 | DwarfMapper | Error | A [MapDerivedType] dispatch has no arm for its own instantiable base type
DWARF120 | DwarfMapper | Error | [DwarfMapper] and [GenerateMap] are not read on a record
DWARF121 | DwarfMapper | Error | An inline array cannot be mapped as an object
DWARF122 | DwarfMapper | Error | A method of a type that hosts its maps cannot be called by the mapper generated for it
DWARF123 | DwarfMapper | Warning | A mapping hook does not run for an object that a map of other types takes
DWARF124 | DwarfMapper | Warning | A path writes into a member, and the rest of the source's is not mapped
DWARF125 | DwarfMapper | Warning | No mapper registers a map of a type that is not public

; ── Registry front door ([MapTo]) ──────────────────────────────────────────────
; These ship in the same package and surface in the same IDE error list as the DWARF0xx rules, so a
; consumer suppressing or documenting them needs them release-tracked too. They keep the DWARFR prefix
; and their own category because the DWARF0xx self-validation scans key on `^DWARF\d{3}$`; a separate
; scan (Scan1f/1g/1h in AssemblyScanTests) enforces this table for the DWARFR family.
DWARFR01 | DwarfMapper.Registry | Error | Invalid [MapTo] target
DWARFR02 | DwarfMapper.Registry | Error | Destination member is not mapped
DWARFR03 | DwarfMapper.Registry | Error | Conflicting sources for one destination member
DWARFR04 | DwarfMapper.Registry | Error | [MapProperty] value count does not match the targets
DWARFR05 | DwarfMapper.Registry | Error | No conversion between mapped members
DWARFR06 | DwarfMapper.Registry | Error | Recursive nested mapping is not supported by the registry
DWARFR07 | DwarfMapper.Registry | Info | Lossy implicit numeric conversion
DWARFR08 | DwarfMapper.Registry | Error | Two [MapTo] targets generate the same method name
DWARFR09 | DwarfMapper.Registry | Error | A type the [MapTo] registry constructs has no accessible parameterless constructor
DWARFR10 | DwarfMapper.Registry | Error | Member has a source match but auto-matching is disabled
DWARFR11 | DwarfMapper.Registry | Warning | [DwarfMapperConstructor] is not read by the [MapTo] registry
DWARFR12 | DwarfMapper.Registry | Warning | [MapIgnore] argument is not read by the [MapTo] registry
DWARFR13 | DwarfMapper.Registry | Error | A [MapTo] source type cannot be generic
DWARFR14 | DwarfMapper.Registry | Error | A [MapTo] target type cannot be an open generic
DWARFR15 | DwarfMapper.Registry | Warning | A nullable source is assigned where the destination forbids null
DWARFR16 | DwarfMapper.Registry | Warning | [MapProperty] argument is not read by the [MapTo] registry
DWARFR17 | DwarfMapper.Registry | Error | [MapProperty] destination member not found
DWARFR18 | DwarfMapper.Registry | Error | Destination member is read-only
