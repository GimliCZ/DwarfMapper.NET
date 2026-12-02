<!-- SPDX-License-Identifier: GPL-2.0-only -->
# Security posture & threat model

DwarfMapper is a **compile-time, reflection-free** Roslyn source generator; the optional test-only
`DwarfMapper.Testing` package is the one exception (see [the caveat below](#caveat-dwarfmappertesting)). This
document records how it handles the security/robustness issues that have affected the runtime-reflection mappers,
so we don't repeat them. Each row is cross-checked against a real advisory or documented pitfall of the reference
libraries (AutoMapper / Mapperly / Mapster), studied license-safely: Mapperly and Mapster are MIT, and AutoMapper
14.0.0 (the last MIT release) is referenced only by three projects that are never shipped, as the comparison or the "before" side.

The supported versions, how to report a vulnerability and the trust model - each guarantee with the test that
holds it - are in the root [SECURITY.md](../SECURITY.md). The threat model the automated security scanner reads,
with where untrusted input enters and how to rate a finding, is
[`.oss-scanner/threat_model.md`](../.oss-scanner/threat_model.md).

## How DwarfMapper avoids the known mapper failure modes

| Issue class | Reference-library precedent | DwarfMapper stance |
|---|---|---|
| **Uncontrolled recursion → uncatchable `StackOverflowException` (DoS)** | **AutoMapper 14.0.0 — CVE-2026-32933 / GHSA-rvv3-g6hj-g44x** (CWE-674, CVSS 7.5): a self-referential graph (~25–30k levels) crashes the process; a `StackOverflowException` cannot be caught in modern .NET. The free branch is won't-fix. | **Default-on, catchable depth guard.** Recursion-capable type pairs carry a depth counter; cyclic/over-deep data throws a **catchable** `DwarfMappingDepthException` at `MaxDepth` (default 64, hard cap 1000) — through direct, `List<T>`, *and* `Dictionary<K,V>` edges. `ReferenceHandling=Preserve` reconstructs topology via an identity map; `OnCycle=SetNull` breaks cycles to null. From 1.1.0-rc.1 there is **no mapper configuration in which untrusted cyclic input produces an uncatchable StackOverflow**: a converter, hook or factory that calls the mapper again ends in a catchable `InsufficientExecutionStackException`. Not covered: code outside the mapper that reaches it again by itself, such as a property getter or conversion operator on a mapped type. Up to and including 1.0.2-rc.1, that re-entry, a `[FlattenGraph]` cycle and a `[MapDerivedType]` cycle through a collection still overflowed the stack; see the 1.1.0-rc.1 Security notes in the [CHANGELOG](../CHANGELOG.md#security). |
| **Generator-side compile-time StackOverflow on recursive types** | Mapperly #1751/#785 (generator/projection SO on recursive properties). | The generator enforces a **nesting cap (`DWARF031`)** when synthesizing nested mappers, so mutually-recursive / self-referential type graphs terminate generation with a diagnostic rather than hanging or crashing the compiler. Regression-tested. |
| **Silent numeric narrowing / overflow (data-integrity)** | C# default `unchecked` context silently wraps `long→int`, `double→int`, etc. | Every cross-width narrowing emits `T.CreateChecked(...)` → throws **`OverflowException`** (fail-loud), never a silent wrap. Lossless widening is silent; non-lossless conversions also surface `DWARF038`. Verified at runtime (overflow throws inside collections, nested members, ctor params, and dictionary values). |
| **Culture-sensitive parsing footgun** | `Parse`/`ToString` without an `IFormatProvider` pick up ambient `CurrentCulture` — `"1.234"` parses differently under `de-DE` vs `en-US`, silently changing values per deployment/thread. | All generated `Parse`/`ToString` conversions pass **`CultureInfo.InvariantCulture`** (or a user-specified provider) — the generator emits **zero** `CurrentCulture`/`CurrentUICulture` calls. |
| **Reflection / dynamic-code / untrusted-type instantiation** | Runtime mappers compile expression trees and walk types reflectively; mapping to `object`/`dynamic`/polymorphic destinations from untrusted input can instantiate attacker-influenced types. | The shipped generator and runtime library are **reflection-free**: generated code instantiates only statically-known destination types. No `Activator.CreateInstance`, `Type.GetType(string)`, `Expression.Compile`, or `MakeGenericType` anywhere in the production path. This eliminates the type-confusion class structurally (and keeps trim/NativeAOT safety — CI AOT gate). |
| **Vulnerable transitive dependencies** | AutoMapper 14.0.0 carries its CVE in its own engine; supply-chain advisories generally flow through deps. | The runtime library (`DwarfMapper`) has **zero NuGet dependencies**. The generator's package references are Roslyn (`Microsoft.CodeAnalysis.*`) and build-time analyzers, all `PrivateAssets="all"`, so none of them becomes a consumer dependency; the generator itself ships in the package's analyzer folders, runs inside the compiler at build time, and is never a runtime dependency of your app. For the shipped projects, `dotnet list package --vulnerable --include-transitive` reports **no vulnerable packages**. Three projects that are never shipped (`IsPackable=false`) — the benchmarks, the differential tests and the consumer tests' clean corpus — reference AutoMapper 14.0.0 (as the comparison or the "before" side). Its three advisories are suppressed in those project files only, each with its reason stated: [GHSA-rvv3-g6hj-g44x](https://github.com/advisories/GHSA-rvv3-g6hj-g44x) (CVE-2026-32933, uncontrolled recursion), and [GHSA-6vhm-j9h7-f9gh](https://github.com/advisories/GHSA-6vhm-j9h7-f9gh) and [GHSA-gpwp-5797-mjff](https://github.com/advisories/GHSA-gpwp-5797-mjff), published 2026-11-13 - recursion that AutoMapper's `MaxDepth` does not stop (CVE-2026-128082, through constructor parameters and positional records; CVE-2026-128081, through derived maps, interface-typed members, dictionary sources and recursive converters), fixed only in the RPL-licensed 15.1.4 and 16.3.0. None of the three reaches a shipped package. |
| **Trim / NativeAOT unsafety** | AutoMapper (reflection) and Mapster (runtime mode) are not cleanly trim/AOT-safe (`IL2026`/`IL3050`). | Reflection-free generated code is trim- and AOT-safe; a `DwarfMapper.AotSample` + CI gate verifies a `PublishAot` build. |

## Claim register (mechanised)

Every claim in the table above is bound to something that **executes**. `ClaimMechanismScanTests` parses this
register, reads the test sources, and fails the build when a claim names a mechanism that no longer exists — so a
claim cannot outlive the thing that makes it true. Prose is not executable; a binding is.

| Id | Claim | Mechanised by |
|---|---|---|
| SEC-01 | Cyclic/over-deep input throws a **catchable** `DwarfMappingDepthException`, never an uncatchable `StackOverflowException` | `DepthSafetyRuntimeTests` |
| SEC-08 | A converter, hook or factory on the mapper that calls the mapper again - a loop the depth guard cannot count - ends in a **catchable** `InsufficientExecutionStackException`, never a `StackOverflowException` | `ReentryStackCheckRuntimeTests` |
| SEC-02 | The **generator** terminates on recursive type graphs via the `DWARF031` nesting cap instead of hanging or crashing the compiler | `NestedAutoMapTests` |
| SEC-03 | Cross-width narrowing emits `CreateChecked` and throws `OverflowException` — never a silent wrap | `NumericConversionRuntimeTests` |
| SEC-04 | Generated `Parse`/`ToString` always pass an explicit culture; the generator emits zero `CurrentCulture` calls | `DeterminismSourceScanTests` |
| SEC-05 | The shipped generator and runtime are reflection-free — no `Activator`, `Type.GetType`, `Expression.Compile`, `MakeGenericType` | `ReflectionFreeMetaTests` |
| SEC-06 | Over-posting is structural: only members the generator resolved are ever written, at every endpoint | `MassAssignmentGuardRuntimeTests` |
| SEC-07 | Generated code is trim/NativeAOT-safe | `CI:aot-trim-gate` |

`CI:`-prefixed entries are mechanised by a CI job rather than a test. They are the weakest bindings in this
table — the scan checks only that a job of that name is defined in `ci.yml`, and a job can be skipped.
`aot-trim-gate` itself publishes the sample with `-warnaserror`, asserts the output is a native image (no
managed assembly, no `runtimeconfig.json`), and then executes it as a behavioural gate, on `linux-x64` and
`win-x64`.

## Over-posting / mass-assignment guidance (consumer responsibility)

The classic mapper security risk is **mass assignment / over-posting**: mapping an untrusted input object
directly onto a domain entity can set protected fields (`IsAdmin`, `Id`, `Balance`, `RowVersion`). No
mapper makes this "safe by default" — and per the
[OWASP Mass Assignment Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Mass_Assignment_Cheat_Sheet.html),
**the mitigation is exactly a narrow DTO mapped via a mapper**. To use DwarfMapper safely with untrusted
input:

1. **Map untrusted input into a narrow input DTO, never directly onto a domain entity.** If the DTO has no
   `IsAdmin`/`Id` member, there is nothing for an attacker to set — the protected field cannot flow. This is
   the primary mitigation, and it needs no special mode.
2. **At a trust boundary, turn off by-name auto-matching:
   `[DwarfMapper(AutoMatchMembers = false)]`.** Be clear about what the completeness gate does and does
   *not* do here. `DWARF001` fires only for a destination that is mapped by **nothing** — it does **not**
   catch a protected field that happens to share a name with a source member, because by-name auto-matching
   *maps* it (silently, and the gate then reports success). By-name matching is exactly the mass-assignment
   vector. With `AutoMatchMembers = false`, nothing is auto-wired: every member must be an explicit
   `[MapProperty]`/`[MapValue]` or an explicit `[MapIgnore]`, and a member that would have auto-matched
   raises **`DWARF072`** (build error) instead. Adding a protected field to the entity then forces a visible,
   reviewable decision rather than a silent auto-wire. Put untrusted-input maps in their own explicit-only
   mapper class; keep convenient auto-matching for output mapping elsewhere.

   **This guard applies at every endpoint, including `Project`.** Stated plainly because it did not always:
   up to and including 1.0.1-rc.1 the option was threaded into the runtime resolver only, so the same mapper
   refused the implicit wire through `.Map` and performed it through `.Project` with no diagnostic — a trust
   boundary that silently did not exist at one endpoint. If you relied on `AutoMatchMembers = false` for an
   `IQueryable` projection on an earlier build, re-check that mapper: it will now report `DWARF072` for the
   members it had been wiring for you. Endpoint parity is asserted by `OptionContractTests`.
3. **Enable `RequiredMapping = Both`** to additionally flag *unused source* members (`DWARF039`), so a
   too-wide input DTO — one carrying fields nothing consumes — is visible rather than quietly ignored.
4. **For update-into-existing entities**, map only the fields a request is allowed to change — use
   `[MapIgnore]` for protected members so they are never assigned, and prefer explicit `[MapProperty]`
   (or the explicit-only mode above) over broad by-name auto-mapping.

> **Note on the completeness gate as an amplifier.** DwarfMapper's completeness gate is a correctness feature
> — it stops you *forgetting* a field. At a trust boundary that same pressure ("map everything") points the
> wrong way: the path of least resistance to a green build is to wire the field up, which is precisely
> over-posting. `AutoMatchMembers = false` inverts the incentive so the easy path (do nothing → `DWARF072`)
> forces an explicit, safe decision. Structurally, DwarfMapper is already *less* exposed than a reflective
> binder — the source is a compile-time type, so an attacker cannot introduce new fields — but a field that
> is *already* on the DTO and lines up by name is the real risk, and that is what this mode addresses.

## Caveat: `DwarfMapper.Testing`

The optional `DwarfMapper.Testing` fixture helper (round-trip / object-factory verification) **does** use
reflection (`Activator.CreateInstance`, `MakeGenericType`) to synthesize random test instances. This is a
**test-time** aid operating over the consumer's *own* compile-time types — it is **not** part of the
production mapping path, carries no untrusted input, and is not referenced by generated mappers. It is the
one component that is not trim/AOT-safe, by design (testing code). The core generator + runtime library
remain fully reflection-free.

## Auditing what the generator actually emits

A source generator writes code into your assembly at compile time. You do not have to take our word for what that
code is — the compiler will write it to disk for you:

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)generated</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
```

Rebuild, and every file DwarfMapper contributed appears under that path, grouped by generator. It is ordinary,
readable C#: assignments, null checks, and helper methods. There is no reflection, no runtime emit, no `unsafe`
code, and nothing that reaches the network or the filesystem. The one byte-level copy, a blit
(`MemoryMarshal.Cast(...).CopyTo(...)`), appears only where the generator proved the two element types
layout-identical, or where `[Reinterpret]` asserts it and the byte-width check still passes.

Two things worth knowing when you audit:

- **Output is deterministic.** The same inputs produce byte-identical output, including under member reordering,
  so you can diff two builds and expect silence. A diff that is not silent is worth reporting.
- **Generated files are build output, not sources.** Do not add the directory to source control or to the compile
  item group — it is emitted for reading, and including it produces duplicate definitions.

If the emitted code and the documented behaviour disagree, that is a report we want, whether or not it is
exploitable.

## Reporting

Security issues: please report them privately by email to **dwarfmapper@seznam.cz** (the policy is in the root
[SECURITY.md](../SECURITY.md)) rather than as a public issue. The shipped
surface is small (a build-time generator + a dependency-free runtime library), which is itself the primary
mitigation.
