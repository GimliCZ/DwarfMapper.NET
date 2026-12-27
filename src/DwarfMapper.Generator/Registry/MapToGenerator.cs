// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator.Registry
{
    /// <summary>
    ///     The <c>[MapTo]</c> front door: scans the assembly for <c>[MapTo]</c> on plain types and emits static
    ///     extension methods (<c>src.MapTo&lt;TTarget&gt;()</c> / <c>src.To{Target}()</c>) — no user
    ///     <c>partial</c>. A multi-target map is N independent single-target resolutions, each running the
    ///     completeness gate. Conversions reuse the core engine (numeric / parse / enum / collections and dictionaries),
    ///     plus self-contained nested-object mapping. Cyclic graphs are rejected (DWARFR06) — use the
    ///     <c>[DwarfMapper]</c> class model for those.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class MapToGenerator : IIncrementalGenerator
    {
        /// <summary>
        ///     Tracking name for the extraction step. Without one the step is anonymous, so a test cannot address
        ///     this pipeline at all — which is why DwarfGenerator had six incremental-caching tests and this
        ///     generator had none. Its model could stop being value-equatable and nothing would notice.
        /// </summary>
        internal const string ExtractStepName = "MapToExtract";

        /// <summary>Tracking name for what is known of the names of all files, which has to stay equal for them to stay cached.</summary>
        internal const string FileNamesStepName = "MapToFileNames";

        /// <summary>
        ///     The registry front door has no <c>AllowNonPublic</c> equivalent: <c>[MapTo]</c> takes no options, and
        ///     the extension methods it generates are ordinary public code. So its member enumeration is
        ///     public-only, and it has no compilation context to reason about <c>[InternalsVisibleTo]</c> with.
        ///     ISSUE-044 removed the defaults from <see cref="MemberFacts" /> so this stays a stated decision
        ///     rather than an inherited one — if <c>[MapTo]</c> ever grows the option, these two are what change.
        /// </summary>
        private const Compilation? RegistryCompilation = null;

        /// <inheritdoc cref="RegistryCompilation" />
        private const bool RegistryAllowNonPublic = false;

        private const string MapToAttr = KnownNames.MapToFqn;

        /// <summary>Every tracked step in this generator, for the cacheability battery.</summary>
        internal static readonly string[] AllStepNames =
        {
            ExtractStepName, FileNamesStepName
        };

        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var models = context.SyntaxProvider.ForAttributeWithMetadataName(
                    MapToAttr,
                    static (node, _) => node is TypeDeclarationSyntax,
                    static (ctx, _) => Extract(ctx))
                .WithTrackingName(ExtractStepName)
                .Where(static model => model is not null)
                .Select(static (model, _) => model!);
            var files = models.Collect()
                .Select(static (all, _) => FileNames.Of(all.Select(static model => model.FileName)))
                .WithTrackingName(FileNamesStepName);

            context.RegisterSourceOutput(models.Combine(files),
                static (spc, pair) =>
                {
                    var (model, files) = pair;
                    foreach (var d in model.Diagnostics) spc.ReportDiagnostic(d.ToDiagnostic());

                    if (!model.HasError && model.Targets.Count > 0 && files.For(model.FileName) is { } name)
                    {
                        spc.AddNormalizedSource(name, Emit(model));
                    }
                });
        }

        /// <summary>
        ///     Whether <paramref name="type" /> is <c>typeof(Dto&lt;&gt;)</c>, or is nested in a type written unbound
        ///     (<c>typeof(Outer&lt;&gt;.Dto)</c>) — which is not generic itself and is just as open (DWARFR14).
        /// </summary>
        private static bool IsOpenGeneric(INamedTypeSymbol type)
        {
            for (INamedTypeSymbol? t = type; t is not null; t = t.ContainingType)
                if (t.IsUnboundGenericType)
                {
                    return true;
                }

            return false;
        }

        private static Model? Extract(GeneratorAttributeSyntaxContext ctx)
        {
            if (!AttributeApplications.IsTheFirstPart(ctx))
            {
                return null;
            }

            var source = (INamedTypeSymbol)ctx.TargetSymbol;
            var compilation = ctx.SemanticModel.Compilation;
            var location = LocationInfo.FromFirst(source.Locations);
            var diags = new List<DiagnosticInfo>();
            var hasError = false;
            var ns = source.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : null;

            // A simple name is one type's alone in its namespace, and only where the type is nested in none. The class of a nested
            // source needs more than that name, and so does every file: Roslyn ends a generator that adds a second file of one
            // name, whatever its letters' case is (round 37, R-01).
            var extClassName = "__DwarfRegistry_" + source.Name;
            var uniqueName = extClassName + "_" + StableHash.Fnv1a(TypeNames.Identity(source));
            if (source.ContainingType is not null)
            {
                extClassName = uniqueName;
            }

            // The extension methods below are written ON the source type, and `this Src<T> source` declares no T: a
            // generic source (or one nested in a generic type) failed as CS0246 in the generated file with nothing
            // naming the cause. Refused before anything else is read, as the class model refuses a generic mapper
            // with DWARF054 — nothing is generated for the type.
            if (source.IsGenericType)
            {
                diags.Add(new DiagnosticInfo(RegistryDiagnostics.GenericSource, location, source.ToDisplayString()));
                return new Model(
                    TypeNames.Identity(source),
                    TypeFacts.CanBeNull(source),
                    ns,
                    extClassName,
                    uniqueName,
                    false,
                    new EquatableArray<TargetPlan>(Array.Empty<TargetPlan>()),
                    new EquatableArray<SynthesizedMethod>(Array.Empty<SynthesizedMethod>()),
                    new EquatableArray<DiagnosticInfo>(diags.ToArray()),
                    true);
            }

            // Assembly-level configuration, through the SAME reader the [DwarfMapper] class model resolves its
            // defaults with. [MapTo] takes no options of its own, so the assembly defaults are the whole option
            // list here — there is no per-mapper layer above them. Reading the shared resolution rather than
            // re-parsing the attribute is what brings the mapper path's guards along for free: a non-bool value
            // falls through to the built-in default in one place, and an option DwarfMapperDefaults does not
            // declare at all (MaxDepth, GenerateExtensions) is refused by the compiler before this runs.
            var assemblyOptions = AssemblyConfiguration.OptionsFor(compilation);
            var explicitOnly = !MapperExtractor.ReadAutoMatchMembers(assemblyOptions);
            var nullAsNull = MapperExtractor.ReadNullCollections(assemblyOptions) == NullCollectionsBehavior.AsNull;
            var resolver = new Resolver(CodePlace.Beside(ctx.SemanticModel), diags, location, nullAsNull, explicitOnly);

            var targets = TargetsOf(source);
            var targetCount = targets.Count;

            // Per-member directives in source order; each aligns positionally to a [MapTo] target.
            var members = new List<(ISymbol Symbol, ITypeSymbol Type, List<MemberDirective> Directives)>();
            foreach (var (symbol, _, type) in MemberFacts.Readable(source, RegistryCompilation, RegistryAllowNonPublic))
            {
                var directives = MemberDirectives.Read(symbol);
                var shown = "'" + symbol.Name + "'";
                if (!resolver.CanFollow(directives, shown, targetCount, location))
                {
                    hasError = true;
                    directives = new List<MemberDirective>();
                }

                resolver.ReportUnreadArguments(directives, shown);
                members.Add((symbol, type, directives));
            }

            var plans = new List<TargetPlan>();

            for (var ti = 0; ti < targetCount; ti++)
            {
                var (listed, isRefused) = targets[ti];
                if (isRefused)
                {
                    continue;
                }

                if (listed is not INamedTypeSymbol target)
                {
                    diags.Add(new DiagnosticInfo(RegistryDiagnostics.InvalidTarget, location, listed?.ToDisplayString() ?? "null"));
                    hasError = true;
                    continue;
                }

                // Before every other target check: an unbound type's constructors and members describe no type that
                // exists, so the parameterless-constructor check below used to answer for it — with the wrong reason.
                if (IsOpenGeneric(target))
                {
                    diags.Add(new DiagnosticInfo(RegistryDiagnostics.OpenGenericTarget, location, target.ToDisplayString()));
                    hasError = true;
                    continue;
                }

                if (!IsMappableTarget(target, source))
                {
                    diags.Add(new DiagnosticInfo(RegistryDiagnostics.InvalidTarget, location, target.ToDisplayString()));
                    hasError = true;
                    continue;
                }

                // DWARF121 (round 37 P-03): the target is built with an object initializer from the source's members, and
                // an [InlineArray] struct on either side has one member, its element 0.
                if (MapperExtractor.InlineArrayRefusal(source,
                        target,
                        "[MapTo(typeof(" + target.ToDisplayString() + "))]",
                        MapperExtractor.InlineArrayRegistryRemedy) is { } inlineArrayMessage)
                {
                    diags.Add(new DiagnosticInfo(DiagnosticDescriptors.InlineArrayNotMapped, location, inlineArrayMessage));
                    hasError = true;
                    continue;
                }

                if (MemberFacts.IsUnwritableStruct(target, RegistryCompilation, RegistryAllowNonPublic))
                {
                    diags.Add(new DiagnosticInfo(RegistryDiagnostics.InvalidTarget, location, target.ToDisplayString()));
                    hasError = true;
                    continue;
                }

                if (!HasParameterlessCtor(target))
                {
                    diags.Add(new DiagnosticInfo(RegistryDiagnostics.NoParameterlessConstructor,
                        location,
                        $"[MapTo] target '{target.ToDisplayString()}' has no public parameterless constructor; the " + "registry constructs the types it builds with an object initializer — add one, or map " + "the pair with the [DwarfMapper] class model, which supports constructor mapping"));
                    hasError = true;
                    continue;
                }

                ReportUnreadConstructorDirective(target, diags, location);

                var targetFqn = TypeNames.Identity(target);
                var given = new List<Given>(members.Count);
                foreach (var m in members) given.Add(new Given(m.Symbol, m.Type, Said(m.Directives, ti), true));

                var assignments = new List<Assignment>();
                if (!resolver.Fill(new Filled(source, target, false), given, assignments))
                {
                    hasError = true;
                }

                plans.Add(new TargetPlan(targetFqn,
                    "To" + target.Name,
                    new EquatableArray<Assignment>(assignments.ToArray())));
            }

            // Two targets with the same SIMPLE name (Foo.Order + Bar.Order) both yield `ToOrder(this Src)` in one
            // static class → CS0111 out of generated code. Say so instead.
            foreach (var dup in plans.GroupBy(p => p.MethodName, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                diags.Add(new DiagnosticInfo(RegistryDiagnostics.DuplicateTargetMethodName,
                    location,
                    $"[MapTo] targets {string.Join(", ", dup.Select(p => p.TargetFqn))} share a simple name, so each " + $"would generate '{dup.Key}(this …)' — rename one target, or use the [DwarfMapper] class model " + "where every method is named explicitly"));
                hasError = true;
            }

            var helpers = resolver.Synth.Values.OrderBy(h => h.Name, StringComparer.Ordinal).ToArray();
            // Public extension class only when the assembly OPTED IN with
            // [assembly: DwarfMapperOptions(PublicExtensions = true)] and the source and every target are
            // effectively public — a public method on an internal type would not compile, so the type check
            // narrows the opt-in rather than substituting for it.
            //
            // The opt-in used to be missing here: this front door read no assembly configuration and chose public
            // whenever the types allowed it. That contradicted the option's own documented contract ("Defaults to
            // false — all generated extensions are assembly-internal") and meant a caller got the assembly default
            // honoured for their [DwarfMapper] classes and quietly overridden for their [MapTo] types. Making the
            // registry read the SAME resolution the facade reads is what closes that; the cost is that a library
            // shipping [MapTo] types for another assembly to consume must now say so, exactly as one shipping
            // [DwarfMapper] classes always had to.
            var isPublic = AssemblyConfiguration.PublicExtensions(compilation) && IsAccessiblePublic(source) && targets.Select(target => target.Type).OfType<INamedTypeSymbol>().All(IsAccessiblePublic);
            return new Model(
                TypeNames.Identity(source),
                // Carried as a bool rather than re-derived in Emit, which sees only the cache-safe model and no
                // symbols at all. [MapTo] is legal on a struct, and a struct source cannot be null — see
                // TypeFacts.CanBeNull for why "can be null" is not the same question as "is a reference type".
                TypeFacts.CanBeNull(source),
                ns,
                extClassName,
                uniqueName,
                isPublic,
                new EquatableArray<TargetPlan>(plans.ToArray()),
                new EquatableArray<SynthesizedMethod>(helpers),
                new EquatableArray<DiagnosticInfo>(diags.ToArray()),
                hasError);
        }

        // ── member enumeration / helpers ─────────────────────────────────────────────
        private static bool IsAccessiblePublic(INamedTypeSymbol t)
        {
            for (var cur = t; cur is not null; cur = cur.ContainingType)
                if (cur.DeclaredAccessibility != Accessibility.Public)
                {
                    return false;
                }

            return true;
        }

        private static bool IsMappableTarget(INamedTypeSymbol target, INamedTypeSymbol source)
        {
            return !SymbolEqualityComparer.Default.Equals(target, source) && (target.TypeKind == TypeKind.Class || target.TypeKind == TypeKind.Struct) && !target.IsAbstract && !IsBuiltIn(target);
        }

        /// <summary>
        ///     Whether <paramref name="type" /> is one of the language's own types, a nullable value (<c>int?</c>,
        ///     <c>Price?</c>) included: C# converts such a value or it does not, and there is no member to assign. Asked of
        ///     the DEFINITION, because a constructed <c>Nullable&lt;T&gt;</c> has no SpecialType of its own. It used to pass for
        ///     an object with nothing to map, so <c>Money?</c> into <c>Price?</c> became <c>new Price?()</c>, a null whatever
        ///     the source held (round 37, R-07).
        /// </summary>
        private static bool IsBuiltIn(INamedTypeSymbol type)
        {
            return type.OriginalDefinition.SpecialType != SpecialType.None;
        }

        /// <summary>The names of the members of <paramref name="type" /> a source value would be lost on (DWARFR18).</summary>
        private static HashSet<string> ReadOnlyNames(INamedTypeSymbol type)
        {
            return new HashSet<string>(
                MemberFacts.ReadOnly(type, RegistryCompilation, RegistryAllowNonPublic).Select(m => m.Name),
                StringComparer.Ordinal);
        }

        /// <summary>DWARFR18's text: DWARF007's statement, with the remedy that exists where it is reported.</summary>
        private static string ReadOnlyMessage(string member, INamedTypeSymbol type, string remedy)
        {
            return "Destination member '" + member + "' on '" + type.Name + "' is read-only; a matching source value cannot " +
                   "be assigned and would be lost (make it settable, or " + remedy + ")";
        }

        /// <summary>
        ///     The registry emits <c>new T { … }</c>, so the target needs an accessible parameterless constructor.
        ///     A struct always has one. Reported as DWARFR09 rather than left to CS1729, which is what a ctor-only
        ///     target produced before: it has no writable members either, so the completeness gate never fired.
        /// </summary>
        private static bool HasParameterlessCtor(INamedTypeSymbol target)
        {
            return target.TypeKind == TypeKind.Struct ||
                   target.InstanceConstructors.Any(c =>
                       c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);
        }

        /// <summary>
        ///     Says so when a type this front door is about to build with <c>new T { … }</c> carries
        ///     <c>[DwarfMapperConstructor]</c> — a directive the registry has never read, because it selects no
        ///     constructor anywhere (<c>DWARFR11</c>).
        ///     <para>
        ///         One function with a call site at EVERY type the registry constructs, which is two: the
        ///         <c>[MapTo]</c> target itself, and the nested-object helper <c>SynthNested</c> synthesizes —
        ///         which is also the path a collection ELEMENT reaches, so a <c>List&lt;LeafDto&gt;</c> member
        ///         whose element type is annotated is covered by the same call. Reporting only at the target would
        ///         have left the identical silence one level down, which is the shape this branch has had to
        ///         unpick repeatedly.
        ///     </para>
        ///     <para>
        ///         The predicate is <see cref="ConstructorSelector.HasAnnotatedConstructor" />, i.e. the very
        ///         selector this front door does not call, so "an annotated constructor exists" cannot come to
        ///         mean one thing here and another there.
        ///     </para>
        /// </summary>
        private static void ReportUnreadConstructorDirective(
            INamedTypeSymbol target,
            List<DiagnosticInfo> diags,
            LocationInfo? location)
        {
            if (ConstructorSelector.HasAnnotatedConstructor(target))
            {
                diags.Add(new DiagnosticInfo(RegistryDiagnostics.ConstructorDirectiveNotRead,
                    location,
                    target.ToDisplayString()));
            }
        }

        private static bool IsObjectType(INamedTypeSymbol t)
        {
            return (t.TypeKind == TypeKind.Class || t.TypeKind == TypeKind.Struct) &&
                   !IsBuiltIn(t) &&
                   !t.IsAbstract &&
                   !t.AllInterfaces.Any(i =>
                       i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        }

        /// <summary>
        ///     Whether some <c>[MapProperty]</c> on this member was written with an overload OTHER than the
        ///     one-name member form — in practice the class model's <c>[MapProperty(source, target)]</c>, the only
        ///     other constructor the attribute has.
        ///     <para>
        ///         Keyed on "not one argument" rather than on "exactly two", so a constructor added later is
        ///         refused here by default instead of being silently accepted and discarded, which is the failure
        ///         this check exists to end.
        ///     </para>
        ///     <para>
        ///         Asked of the PARSED directives rather than of the attribute list a second time, so the arity
        ///         this check judges is the one <see cref="MemberDirectives.Read" /> actually recorded. The
        ///         <c>[MapIgnore]</c> half is judged separately (<c>DWARFR12</c>, decided with B15): the registry
        ///         still accepts <c>[MapIgnore("x")]</c> as a plain ignore of the annotated member, but the
        ///         discarded argument is now reported instead of dropped in silence.
        ///     </para>
        /// </summary>
        private static bool HasNonMemberFormMapProperty(List<MemberDirective> directives)
        {
            return directives.Exists(d => !d.Ignore && d.ArgumentCount != 1);
        }

        /// <summary>
        ///     The named arguments of a member-form <c>[MapProperty]</c> this front door does not read, in the order the
        ///     attribute declares them ("Use", "Use and When", "Use, When and StringFormat"), or null when there are
        ///     none. <c>AllowNull</c> is read (it accepts DWARFR15) and is never listed.
        /// </summary>
        private static string? UnreadNamedArguments(MemberDirective directive)
        {
            var names = new List<string>(5);
            if (directive.Use is not null)
            {
                names.Add("Use");
            }

            if (directive.HasNullSub)
            {
                names.Add("NullSubstitute");
            }

            if (directive.When is not null)
            {
                names.Add("When");
            }

            if (directive.StringFormat is not null)
            {
                names.Add("StringFormat");
            }

            if (directive.KeepDefault)
            {
                names.Add("KeepDefault");
            }

            return names.Count switch
            {
                0 => null,
                1 => names[0],
                _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1]
            };
        }

        /// <summary>
        ///     Why a registry member's <c>AllowNull</c> accepted nothing - the reason DWARF116 prints. A null inside the
        ///     member is the one case where DWARFR15 still stands beside it, so that reason says so.
        /// </summary>
        private static string NothingToAccept(NullLanding landing, ITypeSymbol sourceType)
        {
            return landing switch
            {
                NullLanding.Element or NullLanding.DictionaryValue =>
                    "the nullable reference is inside it - an element or a value, which a statement about the member does " +
                    "not reach; the DWARFR15 beside this names it",
                NullLanding.Value => "its value is converted rather than assigned, and the conversion decides what a null becomes",
                _ => sourceType.IsReferenceType && sourceType.NullableAnnotation == NullableAnnotation.Annotated
                    ? "its destination accepts null"
                    : "its source is not a nullable reference"
            };
        }

        private static string Emit(Model model)
        {
            var w = new CodeWriter();
            w.Line("// <auto-generated/>");
            w.Line("#nullable enable");

            using (model.Namespace is not null ? w.Block("namespace " + model.Namespace) : null)
            {
                var classHeader = (model.Public ? "public static class " : "internal static class ") + model.ExtClassName;
                using (w.Block(classHeader))
                {
                    using (w.Block("public static TTarget MapTo<TTarget>(this " + model.SourceFqn + " source)"))
                    {
                        // Only a source that CAN be null gets the guard. Emitted unconditionally, it made every
                        // [MapTo] on a struct produce CS0037 — `is null` against a non-nullable value type is not
                        // a check the compiler will even parse. See Model.SourceCanBeNull.
                        if (model.SourceCanBeNull)
                        {
                            w.Line(
                                "global::System.ArgumentNullException.ThrowIfNull(source);");
                        }

                        foreach (var t in model.Targets)
                            w.Line("if (typeof(TTarget) == typeof(" + t.TargetFqn + ")) return (TTarget)(object)" + t.MethodName + "(source);");
                        w.Line("throw new global::System.NotSupportedException(\"No [MapTo] mapping from " + model.SourceFqn + " to \" + typeof(TTarget).FullName + \".\");");
                    }

                    foreach (var t in model.Targets)
                    {
                        w.Line();
                        using (w.Block("public static " + t.TargetFqn + " " + t.MethodName + "(this " + model.SourceFqn + " source)"))
                        {
                            // Same rule as the generic dispatcher above, and the reason it is one flag on the
                            // model rather than a test repeated here: the two sites disagreeing is exactly how
                            // this path came to differ from the nested-helper one.
                            if (model.SourceCanBeNull)
                            {
                                w.Line(
                                    "global::System.ArgumentNullException.ThrowIfNull(source);");
                            }

                            w.Line("return new " + t.TargetFqn);
                            w.Line("{");
                            using (w.Indent())
                            {
                                foreach (var a in t.Assignments)
                                    w.Line(a.EmitDestMember + " = " + a.Expr + ",");
                            }

                            w.Line("};");
                        }
                    }

                    foreach (var h in model.Helpers)
                    {
                        w.Line();
                        w.Raw(h.Code);
                    }
                }
            }

            return w.ToString();
        }

        // ── equatable, symbol-free model (cache-safe) ───────────────────────────────
        /// <param name="DestMember">
        ///     The destination member's own name, unescaped — it is compared against the source member's name
        ///     and against the resolver's refusal bookkeeping, so it stays the name Roslyn gave.
        /// </param>
        internal sealed record Assignment(string DestMember, string Expr) : IEquatable<Assignment>
        {
            /// <summary><see cref="DestMember" /> as it must be written into emitted C#.</summary>
            /// <remarks>
            ///     The <c>[MapTo]</c> registry is a SECOND shipped generator with its own emission, and it has
            ///     been outside every scan in this repository — which is why a member the consumer called
            ///     <c>@class</c> emitted <c>class = source.class,</c> here long after the class model stopped
            ///     doing so.
            /// </remarks>
            public string EmitDestMember => Identifiers.Escape(DestMember);
        }

        internal sealed record TargetPlan(string TargetFqn, string MethodName, EquatableArray<Assignment> Assignments)
            : IEquatable<TargetPlan>;

        internal sealed record Model(
            string SourceFqn,
            bool SourceCanBeNull,
            string? Namespace,
            string ExtClassName,
            string FileName,
            bool Public,
            EquatableArray<TargetPlan> Targets,
            EquatableArray<SynthesizedMethod> Helpers,
            EquatableArray<DiagnosticInfo> Diagnostics,
            bool HasError) : IEquatable<Model>;

        /// <summary>
        ///     A readable member of a source, with what the directives on it say of one target (<c>null</c>: nothing), and whether
        ///     the registry reads the directives on it at all.
        /// </summary>
        private readonly record struct Given(ISymbol Symbol, ITypeSymbol Type, MemberDirective? Said, bool IsRead);

        /// <summary>
        ///     An object the registry fills from the members of another one: the <c>[MapTo]</c> target at the top, the object of
        ///     a nested pair below it.
        /// </summary>
        private sealed record Filled(INamedTypeSymbol Source, INamedTypeSymbol Target, bool Nested)
        {
            /// <summary>What the source is called in the body that fills the object.</summary>
            public string From => Nested ? "s" : "source";

            /// <summary>
            ///     How a report calls a member of the source. Most registry diagnostics stand at the <c>[MapTo]</c> source, so a
            ///     bare 'Name' of a nested type would point at a member that type may not even have.
            /// </summary>
            public string Shown(string member)
            {
                return Nested ? "'" + member + "' of nested type '" + Source.Name + "'" : "'" + member + "'";
            }

            /// <summary><see cref="Shown" />, as the beginning of a sentence.</summary>
            public string Subject(string member)
            {
                return (Nested ? "Member " : "Source member ") + Shown(member);
            }

            /// <summary>
            ///     What to do about a member that nothing but its name would match (DWARFR10). The registry fills every member of a
            ///     destination, so there is no directive that leaves one out.
            /// </summary>
            public string WayToNameIt(Given matched)
            {
                var member = matched.Symbol.Name;
                var (source, target) = TypeNames.PairInAnAttribute(Source, Target);
                var leaveOut = "[MapIgnore<" + target + ">(\"" + member + "\")] leaves it out";
                return matched.IsRead
                    ? "Name the destination deliberately with [MapProperty(\"" + member + "\")] on " + (Nested ? Shown(member) : "the source member") + "; one that has to stay unwritten goes from '" +
                      Target.Name + "', or the pair to the [DwarfMapper] class model, where " + leaveOut + "."
                    : "Map the pair with the [DwarfMapper] class model, where [MapProperty<" + source + ", " + target + ">(\"" + member + "\", \"" + member +
                      "\")] names it and " + leaveOut + ": a directive on " + Shown(member) + " is about the map that the type hosts.";
            }

            /// <summary>
            ///     What to do where the name that is <paramref name="given" /> for a member is meant for another type that the source is mapped to as
            ///     well (DWARFR17). One directive holds for all of them; several go by the order of the types in the list of a <c>[MapTo]</c>.
            /// </summary>
            public string WayToNameOneForEach(Given given)
            {
                var listed = TargetsOf(Source).Count;
                return listed == 1 || MemberDirectives.Read(given.Symbol).Count > 1
                    ? ""
                    : "; where it is meant for another type that '" + Source.Name + "' is mapped to, " + (listed == 0 ? "list the types in a [MapTo] on '" + Source.Name + "' and " : "") +
                      "give the member one directive for each, in the order of the list";
            }

            /// <summary>What to do about a value that would be lost on the read-only member it is meant for (DWARFR18).</summary>
            public string WayOutOfTheLoss(Given lost)
            {
                var member = lost.Symbol.Name;
                return lost.IsRead
                    ? "write [MapIgnore] on " + (Nested ? Shown(member) : "the source member") + " if that is intentional"
                    : "map the pair with the [DwarfMapper] class model, where [MapIgnore<" + TypeNames.PairInAnAttribute(Source, Target).Target + ">(\"" + member + "\")] states that losing it is intentional";
            }
        }

        /// <summary>
        ///     What the <c>[MapTo]</c> applications on <paramref name="source" /> list, in source order. Stacked directives on a member
        ///     go by it, so each entry is there in its place, whatever can be made of it: an array, a pointer, or
        ///     <see langword="null" /> for a <c>null</c>, in the list or instead of one, and for what the compiler refuses.
        /// </summary>
        private static List<(ITypeSymbol? Type, bool IsRefused)> TargetsOf(INamedTypeSymbol source)
        {
            return MemberDirectives.MapToOn(source)
                                   .SelectMany(application => application.ConstructorArguments)
                                   .SelectMany(list => list.IsNull ? ImmutableArray.Create(list) : list.Values)
                                   .Select(entry => (entry.Kind == TypedConstantKind.Type ? entry.Value as ITypeSymbol : null, entry.Kind == TypedConstantKind.Error))
                                   .ToList();
        }

        /// <summary>
        ///     Whether the directives on the members of <paramref name="type" /> are about the map INTO it: it hosts that map
        ///     (<c>[GenerateMap&lt;S, T&gt;]</c> with itself as T), where a name is the source's and not a destination's. A type
        ///     with a <c>[MapTo]</c> of its own is read as that reads it, whatever else it declares.
        /// </summary>
        private static bool HostsTheMapIntoItself(INamedTypeSymbol type)
        {
            return MemberDirectives.SourcesHostedBy(type).Count > 0 && !MemberDirectives.MapToOn(type).Any();
        }

        /// <summary>The way a value goes, as the reports tell it.</summary>
        /// <param name="Route">The two members and the object that is filled: <c>'Items' → 'Items' on 'Dst'</c>.</param>
        /// <param name="Target">The member of the destination.</param>
        /// <param name="Subject">What the value of the member is called: <c>Source member 'Name'</c>.</param>
        /// <param name="AllowNull">
        ///     The <c>[MapProperty(AllowNull = …)]</c> of the member: true or false where the registry reads <c>[MapProperty]</c>, and
        ///     null for a member of a type that hosts the map into itself, on which no statement can be written.
        /// </param>
        private readonly record struct Edge(string Route, string Target, string Subject, bool? AllowNull)
        {
            /// <summary>
            ///     What a null of the value lands as in a destination that forbids it: the value of the member, or something in the
            ///     collection that the member is, which its statement does not speak of.
            /// </summary>
            public NullLanding Lands { get; init; } = NullLanding.Value;
        }

        /// <summary>The directive that holds for the target at <paramref name="slot" />: the one for every target, or the one in its place.</summary>
        private static MemberDirective? Said(List<MemberDirective> directives, int slot)
        {
            return directives.Count switch
            {
                0 => null,
                1 => directives[0],
                _ => directives[slot]
            };
        }

        /// <summary>Chains the core conversion engine, then collections, then self-contained nested objects.</summary>
        private sealed class Resolver
        {
            public readonly Dictionary<string, SynthesizedMethod> Synth = new(StringComparer.Ordinal);
            private readonly Compilation _comp;
            private readonly CodePlace _place;
            private readonly List<DiagnosticInfo> _diags;
            private readonly HashSet<string> _inProgress = new(StringComparer.Ordinal);

            // The nested pairs asked for so far, without the annotations of their type arguments, and whether what is wrong
            // with one was reported and refused it. It refuses every other member that needs the pair as well, and every
            // other spelling of it (Holder<string> and Holder<string?>), and is not to be said again for each.
            private readonly Dictionary<string, bool> _refusedPairs = new(StringComparer.Ordinal);
            private readonly LocationInfo? _loc;
            private readonly bool _nullAsNull;

            // The trust boundary: a match by name is refused (DWARFR10), exactly as MapperExtractor does for
            // [DwarfMapper(AutoMatchMembers = false)] - the completeness gate would never notice, because the member IS mapped.
            // Asked of every object that is filled: what a nested one holds comes from outside as much as what leads to it.
            private readonly bool _explicitOnly;

            public Resolver(CodePlace place, List<DiagnosticInfo> diags, LocationInfo? loc, bool nullAsNull, bool explicitOnly)
            {
                _place = place;
                _comp = place.File.Compilation;
                _diags = diags;
                _loc = loc;
                _nullAsNull = nullAsNull;
                _explicitOnly = explicitOnly;
            }

            /// <summary>
            ///     Set by a LOUD refusal inside <see cref="Resolve" /> (<c>DWARFR06</c> recursive nesting,
            ///     <c>DWARFR09</c> unconstructible nested type) to tell the caller that the null it is about to
            ///     receive is already explained.
            ///     <para>
            ///         Without it the caller adds <c>DWARFR05</c> —
            ///         <i>
            ///             "the source and destination member types are
            ///             incompatible"
            ///         </i>
            ///         — on top, which is false: the types are perfectly compatible and the
            ///         registry's own construction strategy is what cannot express the map. Two diagnostics about
            ///         one member, one of them a lie, is how a caller ends up reading the wrong one — the same rule
            ///         that already keeps <c>DWARFR02</c> off a destination the trust boundary refused.
            ///     </para>
            ///     <para>
            ///         A field rather than an out parameter because the refusal propagates up through however many
            ///         levels <see cref="Resolve" /> recursed; each caller clears it immediately before its own
            ///         call, so a genuine no-conversion after an earlier member's refusal still reports.
            ///     </para>
            /// </summary>
            public bool RefusalReported { get; private set; }

            /// <summary>Clears <see cref="RefusalReported" />; call immediately before each <see cref="Resolve" />.</summary>
            public void ClearRefusalReported()
            {
                RefusalReported = false;
            }

            /// <summary>
            ///     Set when the last <see cref="Resolve" /> made with an <c>AllowNull</c> statement accepted a null on
            ///     its strength. The caller reads it to tell a statement that did something from one that matched
            ///     nothing (<c>DWARF116</c>); each such call resets it.
            /// </summary>
            public bool NullAccepted { get; private set; }

            /// <summary>
            ///     RHS expression assigning <paramref name="srcExpr" /> (of <paramref name="srcType" />) into a member of
            ///     <paramref name="tgtType" />, or null.
            /// </summary>
            private string? Resolve(ITypeSymbol srcType, ITypeSymbol tgtType, string srcExpr, Edge edge)
            {
                if (edge.AllowNull == true)
                {
                    NullAccepted = false;
                }

                // Round 35 T23: before any conversion is classified, because the registry classifies them itself and a
                // union conversion reads as implicit even in C# 14, while a union into object reads as plain boxing.
                if (MapperExtractor.RegistryUnionRefusal(srcType, tgtType, edge.Target, _comp) is { } unionMessage)
                {
                    _diags.Add(new DiagnosticInfo(DiagnosticDescriptors.UnionTypeNotMapped, _loc, unionMessage));
                    RefusalReported = true;
                    return null;
                }

                var conv = _comp.ClassifyCommonConversion(srcType, tgtType);

                // Before the assignments below, which would leave one list in both objects (round 37, R-04). A list that an
                // operator of the user's makes is one of its own.
                if (conv is not { IsImplicit: true, IsUserDefined: true } && TryCollection(srcType, tgtType, srcExpr, edge, conv.IsImplicit, out var collection))
                {
                    return collection;
                }

                if (conv.IsIdentity)
                {
                    return DirectAssignment(srcType, tgtType, srcExpr, edge);
                }

                if (conv.IsImplicit)
                {
                    // An implicit conversion is a free direct assignment — EXCEPT across numeric categories
                    // (long→double, int→float, long→decimal), which the compiler accepts silently while losing
                    // precision. The class model reports DWARF038 here; without this the registry stayed silent, so
                    // the same mapping was loud through [DwarfMapper] and quiet through [MapTo].
                    if (NumericConverter.IsCrossCategoryLossy(srcType, tgtType))
                    {
                        _diags.Add(new DiagnosticInfo(RegistryDiagnostics.LossyImplicitConversion,
                            _loc,
                            $"'{srcType.ToDisplayString()}' → '{tgtType.ToDisplayString()}' for '{edge.Target}'"));
                    }

                    return DirectAssignment(srcType, tgtType, srcExpr, edge);
                }

                var n = NumericConverter.TryCreate(srcType, tgtType, Synth);
                if (n is not null)
                {
                    return $"{n}({srcExpr})";
                }

                var p = ParsableConverter.TryCreate(_place, srcType, tgtType, Synth);
                if (p is not null)
                {
                    return Call(p, srcType, tgtType, srcExpr);
                }

                var e = EnumConverter.TryCreate(srcType, tgtType, EnumPolicy.Default, Synth, _loc, edge.Target, _diags);
                if (e is not null)
                {
                    return Call(e, srcType, tgtType, srcExpr);
                }

                if (srcType is INamedTypeSymbol ns &&
                    tgtType is INamedTypeSymbol nt &&
                    IsObjectType(ns) &&
                    IsObjectType(nt))
                {
                    var m = SynthNested(ns, nt, edge.Target);
                    // The helper null-propagates (`s is null ? default! : …`).
                    return m is null ? null : $"{m}({Forgiven(srcType, srcExpr)})";
                }

                return null;
            }

            /// <summary>
            ///     The call of <paramref name="helper" />, which makes a value of a text or a text of a value and takes no null. The null
            ///     of a reference that becomes a reference stays one, as in the class model.
            /// </summary>
            private static string Call(string helper, ITypeSymbol srcType, ITypeSymbol tgtType, string srcExpr)
            {
                return MapperExtractor.NullGuardOf(srcType, tgtType) switch
                {
                    NullHandling.NullableProjectRef => $"{srcExpr} is null ? null : {helper}({srcExpr})",
                    NullHandling.NullableProjectRefForgiving => $"{srcExpr} is null ? null! : {helper}({srcExpr})",
                    _ => $"{helper}({Forgiven(srcType, srcExpr)})"
                };
            }

            /// <summary>
            ///     <paramref name="srcExpr" /> as the argument of a helper whose parameter is not nullable: a nullable reference is
            ///     null-forgiven rather than left as a CS8604 the consumer cannot suppress in a generated file — one element or
            ///     member at a time, exactly as the class model's emitter does for its synthesized helpers.
            /// </summary>
            private static string Forgiven(ITypeSymbol srcType, string srcExpr)
            {
                return srcType.NullableAnnotation == NullableAnnotation.Annotated ? srcExpr + "!" : srcExpr;
            }

            /// <summary>
            ///     The direct assignment an identity or implicit conversion is, null-forgiven where the two types'
            ///     annotations disagree in a way C# would warn about inside the generated file, and reported as
            ///     <c>DWARFR15</c> where that disagreement lets a null land in a destination that forbids one. It used to
            ///     be the bare <paramref name="srcExpr" /> everywhere - CS8601/CS8619 in a file the consumer cannot edit.
            /// </summary>
            private string DirectAssignment(ITypeSymbol srcType, ITypeSymbol tgtType, string srcExpr, Edge edge)
            {
                var landing = NullabilityLanding.Find(srcType, tgtType);
                if (landing == NullLanding.None)
                {
                    return srcExpr;
                }

                // The value of a member lands in the member, what a collection holds in the collection.
                if (landing == NullLanding.Value)
                {
                    landing = edge.Lands;
                }

                // The member's OWN value only: a statement about the member never accepts a null inside it (an element
                // or a dictionary value), which the class model's AllowNull cannot reach either.
                if (landing == NullLanding.Value && edge.AllowNull == true)
                {
                    NullAccepted = true;
                }
                else if (landing != NullLanding.WarnsOnly)
                {
                    _diags.Add(new DiagnosticInfo(RegistryDiagnostics.NullableSourceToNonNullableDestination,
                        _loc,
                        NullLandingMessage(landing, edge)));
                }

                return srcExpr + "!";
            }

            /// <summary>
            ///     DWARFR15's text for one landing: the edge named as the consumer would find it, and its remedy - which
            ///     names <c>AllowNull</c> only where one can be written.
            /// </summary>
            private static string NullLandingMessage(NullLanding landing, Edge edge)
            {
                var (subject, remedy) = landing switch
                {
                    NullLanding.Element => ("The source element mapped into '" + edge.Target + "'",
                        "make the destination's element type nullable (List<T?>, T?[]), or the source's non-nullable if it never holds null"),
                    NullLanding.DictionaryValue => ("The source value mapped into '" + edge.Target + "'",
                        "make the destination's value type nullable (Dictionary<K, V?>), or the source's non-nullable if it never holds null"),
                    _ => (edge.Subject,
                        "make the destination nullable, or the source non-nullable if it never holds null" +
                        (edge.AllowNull is null
                            ? ""
                            : "; if the null is deliberate, [MapProperty(\"" + edge.Target + "\", AllowNull = true)] on the " +
                              "source member accepts it for this member alone") +
                        "; mapping the pair with the [DwarfMapper] class model instead offers " +
                        "[MapProperty(NullSubstitute = …)] for a fallback value")
                };
                return subject + " is a nullable reference but its destination is non-nullable, so a null would be " +
                       "stored where the type forbids it. The generated assignment is null-forgiven so no CS8601/CS8619 " +
                       "reaches a file you cannot edit - which means a null at run time is STORED rather than refused. " +
                       "Fix it at the declaration: " + remedy + ".";
            }

            /// <summary>
            ///     Whether the directives on one source member can be followed: written in the member form, and as many as there
            ///     are targets to go by. The caller drops them where not (<c>DWARFR04</c>).
            /// </summary>
            /// <param name="directives">The directives, in source order.</param>
            /// <param name="shown">The member as a report names it.</param>
            /// <param name="targets">How many targets the <c>[MapTo]</c> of the type lists.</param>
            /// <param name="at">Where the report stands.</param>
            public bool CanFollow(List<MemberDirective> directives, string shown, int targets, LocationInfo? at)
            {
                // TWO arities can be wrong here and only one of them was checked. The second — how many values
                // ONE [MapProperty] carries — reached this place as a directive with no name at all, because
                // ParseDirectives reads a name only off a one-argument application and yields null for anything
                // else; the member then fell back to binding its OWN name. So the caller who wrote the class
                // model's two-name METHOD form on a registry member got a binding they did not ask for, or (where
                // the fallback happened to satisfy the destination) exactly the mapping they would have had with no
                // attribute at all — and in neither case a word from the build.
                //
                // Same descriptor, deliberately: DWARFR04's TITLE already says "the value count does not match
                // the targets", which is precisely this statement made about one attribute's values rather than
                // about how many attributes were stacked. (The MessageFormat itself is a report-time pass-through
                // now — each branch below composes its own remedy — but the one descriptor covers both mistakes.)
                // Checked BEFORE the stacked-count rule so a member that gets both wrong reports the arity that is
                // actually the mistake, and reported once either way.
                if (HasNonMemberFormMapProperty(directives))
                {
                    ReportOnce(new DiagnosticInfo(RegistryDiagnostics.MapPropertyArity,
                        at,
                        $"[MapProperty] on {shown} uses the [DwarfMapper] class model's two-argument method form; the registry's " +
                        "member form takes only the single destination name this member supplies — drop the first argument."));
                    return false;
                }

                if (directives.Count > 1 && targets > 0 && directives.Count != targets)
                {
                    ReportOnce(new DiagnosticInfo(RegistryDiagnostics.MapPropertyArity,
                        at,
                        $"[MapProperty] on {shown} must have either one value (all targets) or exactly one value per [MapTo] target, in order."));
                    return false;
                }

                return true;
            }

            /// <summary>Reports what is wrong with a directive, once: a type may be met in several pairs, and the directive is the same.</summary>
            private void ReportOnce(DiagnosticInfo report)
            {
                if (!_diags.Contains(report))
                {
                    _diags.Add(report);
                }
            }

            /// <summary>Reports the arguments on a member's directives that this front door does not read.</summary>
            public void ReportUnreadArguments(List<MemberDirective> directives, string shown)
            {
                foreach (var d in directives)
                    if (UnreadArguments(d, shown) is { } report)
                    {
                        ReportOnce(report);
                    }
            }

            private DiagnosticInfo? UnreadArguments(MemberDirective d, string shown)
            {
                // The [MapIgnore] half of the arity question, decided with B15 (round 22 W1): an argument on the
                // registry's member-form [MapIgnore] was accepted and DISCARDED — the annotated member was
                // ignored, the argument named nothing, and nobody said so, while the identical text on a
                // co-located host member is refused as DWARF089. A Warning that keeps the behaviour: the ignore
                // still acts, the discard is just no longer silent.
                if (d.Ignore)
                {
                    var written = d.Name is null ? "[MapIgnore(…)]" : $"[MapIgnore(\"{d.Name}\")]";
                    return d.ArgumentCount == 0
                        ? null
                        : new DiagnosticInfo(RegistryDiagnostics.MapIgnoreArgumentNotRead,
                            d.Loc ?? _loc,
                            $"{written} on {shown} carries an argument the [MapTo] registry does not read: " +
                            "the registry's member form ignores the ANNOTATED source member itself, so the " +
                            "argument names nothing here (the member is still ignored). Write the bare " +
                            "[MapIgnore], or map the pair with the [DwarfMapper] class model, where " +
                            "[MapIgnore(\"Member\")] names a destination member to exclude.");
                }

                // The [MapProperty] half of B15's rule (DWARFR16): the member form's named arguments other than AllowNull
                // are class-model features this front door does not read, and discarding them in silence meant a
                // converter, a guard or a substitute the caller wrote simply did not happen.
                if (UnreadNamedArguments(d) is not { } unread)
                {
                    return null;
                }

                var one = unread.IndexOf(" and ", StringComparison.Ordinal) < 0;
                return new DiagnosticInfo(RegistryDiagnostics.MapPropertyArgumentNotRead,
                    d.Loc ?? _loc,
                    $"[MapProperty(\"{d.Name ?? "…"}\", …)] on {shown} sets {unread}, which the [MapTo] " +
                    $"registry does not read: the member is mapped as if {(one ? "it were" : "they were")} not " +
                    "written. Map the pair with the [DwarfMapper] class model, where [MapProperty] honours " +
                    $"{(one ? "it" : "them")}, or remove {(one ? "it" : "them")}.");
            }

            /// <summary>
            ///     Collects the members of a nested pair's source, each with what the directives on it say of the pair's target,
            ///     and answers whether all of them could be followed. They hold here as at the type's own <c>[MapTo]</c>: one
            ///     directive for every target, several by the place of the target in that list. The registry read them at the type
            ///     a map begins at and nowhere else, so a member left out was mapped inside another object (round 37).
            /// </summary>
            private bool ReadNested(Filled place, List<Given> members)
            {
                var listed = TargetsOf(place.Source);
                var slot = listed.FindIndex(t => SymbolEqualityComparer.Default.Equals(t.Type, place.Target));
                var legible = true;
                foreach (var (symbol, _, type) in MemberFacts.Readable(place.Source, RegistryCompilation, RegistryAllowNonPublic))
                {
                    if (HostsTheMapIntoItself(MemberDirectives.SpeakerFor(symbol).ContainingType))
                    {
                        members.Add(new Given(symbol, type, null, false));
                        continue;
                    }

                    var directives = MemberDirectives.Read(symbol);
                    var shown = place.Shown(symbol.Name);
                    var at = directives.Count == 0 ? _loc : directives[0].Loc ?? _loc;
                    MemberDirective? said = null;
                    if (!CanFollow(directives, shown, listed.Count, at))
                    {
                        legible = false;
                    }
                    else if (slot >= 0 || directives.Count < 2)
                    {
                        said = Said(directives, slot);
                        // One name for the targets that the type lists, and this is none of them: where it has no such member,
                        // the name is not about it.
                        if (slot < 0 && listed.Count > 0 && said is { Ignore: false, Name: { } name } && !IsWritable(place.Target, name))
                        {
                            said = null;
                        }
                    }
                    else if (listed.Count == 0 || directives.Exists(d => d.Ignore))
                    {
                        // Which of several is meant cannot be told. Names for the targets of a list say nothing of another one,
                        // but a member that is left out somewhere is not mapped here on a guess.
                        _diags.Add(new DiagnosticInfo(RegistryDiagnostics.MapPropertyArity,
                            at,
                            $"The directives on {shown} are stacked, one for each target of the type's own [MapTo], and '{place.Target.Name}' is not one " +
                            "of its targets: name it there, with a directive of its own, or keep one directive, which holds for every target."));
                        legible = false;
                    }

                    // The type's own [MapTo] reports them where it has one.
                    if (listed.Count == 0)
                    {
                        ReportUnreadArguments(directives, shown);
                    }

                    members.Add(new Given(symbol, type, said, true));
                }

                return legible;
            }

            private static bool IsWritable(INamedTypeSymbol type, string member)
            {
                return MemberFacts.Writable(type, RegistryCompilation, RegistryAllowNonPublic).Any(w => w.Name == member);
            }

            /// <summary>
            ///     Gives every writable member of the target the source member that is meant for it, or reports why it has none,
            ///     and answers whether the object is complete. The one place that decides this, for a <c>[MapTo]</c> target and
            ///     for the object of a nested pair alike.
            /// </summary>
            /// <param name="place">The object to fill.</param>
            /// <param name="members">The readable members of its source.</param>
            /// <param name="assignments">Receives what is assigned, for an incomplete object as well.</param>
            public bool Fill(Filled place, List<Given> members, List<Assignment> assignments)
            {
                var complete = true;
                var target = place.Target;
                var writables = MemberFacts.Writable(target, RegistryCompilation, RegistryAllowNonPublic).ToList();
                var readOnly = ReadOnlyNames(target);

                // destName -> chosen source member (resolved per target, independently).
                var chosen = new Dictionary<string, Given>(StringComparer.Ordinal);
                // Destinations the trust boundary refused below. Kept so the completeness gate does not go on to
                // report DWARFR02 about them: "has no source member" would be false — it has one, and refusing to
                // wire it is the entire point. Two diagnostics about one member, one of them a lie, is how a caller
                // ends up reading the wrong one.
                var autoMatchRefused = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in members)
                {
                    if (m.Said is { Ignore: true })
                    {
                        continue;
                    }

                    // Whether the caller NAMED this destination, as opposed to the names happening to line up. That
                    // distinction is the trust boundary: an explicit binding is a decision, a by-name match is the
                    // mass-assignment surface. A [MapProperty] whose one argument is not a usable constant string names
                    // nothing (see MemberDirectives.Name), so its binding is still the member's own name — an implicit
                    // match, and treated as one here rather than credited to the attribute's presence.
                    var (named, destName) = m.Said is { Name: { Length: > 0 } name } ? (m.Said, name) : (null, m.Symbol.Name);

                    if (!writables.Exists(w => w.Name == destName))
                    {
                        // A name the caller wrote binds nothing: DWARFR17, at the directive. A member's OWN name finding
                        // nothing is only a source member the target does not use. Under the trust boundary that name is
                        // written for the targets that have the member, and says no more of the others.
                        if (named is not null && !(_explicitOnly && destName == m.Symbol.Name))
                        {
                            _diags.Add(new DiagnosticInfo(RegistryDiagnostics.MapPropertyUnknownTarget,
                                named.Loc ?? _loc,
                                $"'{destName}' on '{target.Name}'",
                                MessageArg2: place.WayToNameOneForEach(m)));
                            complete = false;
                        }
                        else if (readOnly.Contains(destName))
                        {
                            _diags.Add(new DiagnosticInfo(RegistryDiagnostics.ReadOnlyDestinationMember,
                                _loc,
                                ReadOnlyMessage(destName, target, place.WayOutOfTheLoss(m))));
                            complete = false;
                        }

                        continue;
                    }

                    if (_explicitOnly && named is null)
                    {
                        _diags.Add(new DiagnosticInfo(RegistryDiagnostics.AutoMatchDisabled,
                            _loc,
                            $"'{destName}' on '{target.Name}'",
                            MessageArg2: place.WayToNameIt(m)));
                        complete = false;
                        autoMatchRefused.Add(destName);
                        continue;
                    }

                    if (chosen.ContainsKey(destName))
                    {
                        _diags.Add(new DiagnosticInfo(RegistryDiagnostics.ConflictingSource,
                            _loc,
                            $"'{destName}' on '{target.Name}'"));
                        complete = false;
                    }
                    else
                    {
                        chosen[destName] = m;
                    }
                }

                // Completeness + conversion: every writable destination must be satisfied by a convertible source.
                foreach (var w in writables)
                {
                    if (!chosen.TryGetValue(w.Name, out var src))
                    {
                        // Already refused by the trust boundary; DWARFR02 would contradict DWARFR10 about the same member.
                        if (autoMatchRefused.Contains(w.Name))
                        {
                            continue;
                        }

                        _diags.Add(new DiagnosticInfo(RegistryDiagnostics.UnmappedDestination,
                            _loc,
                            $"'{w.Name}' on '{target.Name}'"));
                        complete = false;
                        continue;
                    }

                    // [MapProperty("Dest", AllowNull = true)]: the null this member may carry into its destination is
                    // declared, so DWARFR15 is not reported for it - read off the directive that binds THIS target. Null
                    // for a member on which no such statement is read.
                    bool? allowNull = src.IsRead ? src.Said is { AllowNull: true } : null;
                    var edge = new Edge($"'{src.Symbol.Name}' → '{w.Name}' on '{target.Name}'", w.Name, place.Subject(src.Symbol.Name), allowNull);
                    ClearRefusalReported();
                    var expr = Resolve(src.Type, w.Type, place.From + "." + Identifiers.Escape(src.Symbol.Name), edge);
                    if (expr is null)
                    {
                        // Silent when the refusal already said why (see RefusalReported): the types are compatible, so
                        // "incompatible member types" would send the caller to fix the wrong thing. A recursive nesting
                        // used to draw one DWARFR05 per level on the way back up.
                        if (!RefusalReported)
                        {
                            _diags.Add(new DiagnosticInfo(RegistryDiagnostics.NoConversion,
                                _loc,
                                edge.Route + "; the source and destination member types are incompatible (use the [DwarfMapper] class model for a custom converter)"));
                        }

                        complete = false;
                        continue;
                    }

                    // An AllowNull the member's own value gave nothing to accept is reported, as the class model reports
                    // one (DWARF116); a member that did not resolve already has the diagnostic saying why.
                    if (allowNull == true && !NullAccepted)
                    {
                        _diags.Add(MapperExtractor.IntentMatchesNothing(w.Name,
                            NothingToAccept(NullabilityLanding.Find(src.Type, w.Type), src.Type),
                            src.Said?.Loc ?? _loc));
                    }

                    assignments.Add(new Assignment(w.Name, expr));
                }

                return complete;
            }

            private string? SynthNested(INamedTypeSymbol src, INamedTypeSymbol tgt, string targetName)
            {
                // DWARF121 (round 37 P-03): the helper below is an object initializer, which reaches an [InlineArray]
                // struct's element 0 at most. One inline array type on both sides was assigned before this was asked.
                if (MapperExtractor.InlineArrayRefusal(src, tgt, targetName, MapperExtractor.InlineArrayRegistryRemedy) is { } inlineArrayMessage)
                {
                    _diags.Add(new DiagnosticInfo(DiagnosticDescriptors.InlineArrayNotMapped, _loc, inlineArrayMessage));
                    RefusalReported = true;
                    return null;
                }

                // Left to the caller to report: DWARFR05 says there is no conversion, which is the whole truth here.
                if (MemberFacts.IsUnwritableStruct(tgt, RegistryCompilation, RegistryAllowNonPublic))
                {
                    return null;
                }

                // One helper per spelling: Holder<string?> stores a null that Holder<string> never meets, and either one's
                // member passed to the other's helper is CS8620 in the generated file.
                var name = "__DwarfMapObj_" + StableHash.Fnv1a("Obj|" + TypeNames.Emitted(src) + "|" + TypeNames.Emitted(tgt));
                if (Synth.ContainsKey(name))
                {
                    return name;
                }

                var pair = TypeNames.Identity(src) + "|" + TypeNames.Identity(tgt);
                var seen = _refusedPairs.TryGetValue(pair, out var refused);
                if (refused)
                {
                    RefusalReported = true;
                    return null;
                }

                if (!_inProgress.Add(name))
                {
                    _diags.Add(new DiagnosticInfo(RegistryDiagnostics.RecursiveNesting,
                        _loc,
                        $"'{src.Name}' → '{tgt.Name}'"));
                    _refusedPairs[pair] = true;
                    RefusalReported = true;
                    return null;
                }

                var reported = _diags.Count;
                var built = BuildNested(src, tgt, name, targetName);
                _inProgress.Remove(name);
                _refusedPairs[pair] = !built;
                if (seen)
                {
                    DiagnosticInfo.DropRepeats(_diags, reported);
                }

                return built ? name : null;
            }

            /// <summary>
            ///     Writes the helper <paramref name="name" /> for one nested pair into <see cref="Synth" />, or reports why it
            ///     cannot be written and answers false. <paramref name="targetName" /> is the member that needed it first.
            /// </summary>
            private bool BuildNested(INamedTypeSymbol src, INamedTypeSymbol tgt, string name, string targetName)
            {
                // The second — and last — type this front door constructs. Same object initializer, so the SAME
                // two questions the target is asked have to be asked here, or the answer only holds one level up.
                ReportUnreadConstructorDirective(tgt, _diags, _loc);

                // B30: `new {fqTgt} { … }` below needs an accessible parameterless constructor exactly as the
                // target's does. Without this check a nested member — or a collection ELEMENT, which reaches here
                // through TryCollection → Resolve → SynthNested — whose type is a positional record or otherwise
                // ctor-only emitted CS1729 out of a generated file with no diagnostic at all: DWARFR09's own
                // reason for existing, one level down. Refused before the member walk, so the caller is told the
                // one true thing rather than a list of members that cannot be assigned into a type that cannot be
                // built.
                if (!HasParameterlessCtor(tgt))
                {
                    _diags.Add(new DiagnosticInfo(RegistryDiagnostics.NoParameterlessConstructor,
                        _loc,
                        // The annotation is dropped: `LeafDto?` names the MEMBER's nullability, not the type whose
                        // constructors are at fault, and reads as though the '?' were the problem.
                        $"nested type '{tgt.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString()}' " +
                        $"(reached through member '{targetName}') has no " +
                        "public parameterless constructor; the [MapTo] registry constructs every nested object " +
                        "— and every collection element — with an object initializer, so it cannot build this " +
                        "one. Add a public parameterless constructor, or map the pair with the [DwarfMapper] " +
                        "class model, which supports constructor mapping"));
                    RefusalReported = true;
                    return false;
                }

                var place = new Filled(src, tgt, true);
                var given = new List<Given>();
                var assignments = new List<Assignment>();
                // What a member in here accepts is no answer for the one that led here, which is asked about its own null.
                var accepted = NullAccepted;
                var complete = ReadNested(place, given) & Fill(place, given, assignments);
                NullAccepted = accepted;
                if (!complete)
                {
                    // Every reason is reported by now, at the nested type it belongs to; DWARFR05 about the member that
                    // led here would call the two types incompatible, which they are not.
                    RefusalReported = true;
                    return false;
                }

                var fqTgt = TypeNames.Emitted(tgt);
                var fqSrc = TypeNames.Emitted(src);
                // A source that can be null null-propagates; one that cannot has no null to propagate — and
                // `s is null` against it would not compile. The SAME predicate the extension methods use, which
                // is the point: this path had the discrimination and the other did not.
                var header = TypeFacts.CanBeNull(src)
                    ? $"private static {fqTgt} {name}({fqSrc} s) => s is null ? default! : new {fqTgt}"
                    : $"private static {fqTgt} {name}({fqSrc} s) => new {fqTgt}";

                var bodyWriter = new CodeWriter(1);
                bodyWriter.Line(header);
                using (bodyWriter.Indent())
                {
                    bodyWriter.Line("{");
                    using (bodyWriter.Indent())
                    {
                        foreach (var a in assignments) bodyWriter.Line($"{a.EmitDestMember} = {a.Expr},");
                    }

                    bodyWriter.Line("};");
                }

                Synth[name] = new SynthesizedMethod(name, bodyWriter.ToString());
                return true;
            }

            /// <summary>
            ///     Collections. The two objects do not share one that either can change, in itself or in a collection it holds: each is
            ///     built again, as a mapper builds it. One that nobody can change is handed over, as an object of the destination's own
            ///     type is. What the registry cannot build is refused where it could only be handed over.
            /// </summary>
            /// <param name="srcType">The type of the source.</param>
            /// <param name="tgtType">The type of the destination.</param>
            /// <param name="srcExpr">The source.</param>
            /// <param name="edge">The way it goes.</param>
            /// <param name="assignable">Whether C# would assign the one to the other.</param>
            /// <param name="expr">What the destination gets, or null where that cannot be written.</param>
            /// <returns>
            ///     Whether both are collections, which settles it: mapped by their members, as two objects are, they would lose what
            ///     they hold.
            /// </returns>
            private bool TryCollection(ITypeSymbol srcType, ITypeSymbol tgtType, string srcExpr, Edge edge, bool assignable, out string? expr)
            {
                expr = null;
                var from = MapperExtractor.Unwrapped(srcType);
                if (!IsCollection(from) || !IsCollection(MapperExtractor.Unwrapped(tgtType)))
                {
                    return false;
                }

                var keepsNull = MapperExtractor.KeepsTheNull(tgtType, _nullAsNull);
                var stays = assignable && CannotChange(from);
                if (stays && HandedOver(srcType, tgtType, srcExpr, edge, keepsNull) is { } same)
                {
                    expr = same;
                    return true;
                }

                if (DictionaryConverter.TryResolve(from, tgtType, out var fromKey, out var fromValue, out var toKey, out var toValue, out _, out var kind))
                {
                    // No dictionary takes a null for a key, so none lands there.
                    if (Resolve(fromKey, toKey, DictionaryConverter.EntryKey, edge with { Lands = NullLanding.WarnsOnly }) is { } key &&
                        Resolve(fromValue, toValue, DictionaryConverter.EntryValue, edge with { Lands = NullLanding.DictionaryValue }) is { } value)
                    {
                        expr = DictionaryConverter.SynthesizeStatic(Synth, from, kind, new(fromKey, toKey, key), new(fromValue, toValue, value), keepsNull) + "(" + srcExpr + ")";
                    }
                }
                else if (CollectionConverter.TryResolve(from, tgtType, out var fromElement, out var toElement, out var shape))
                {
                    if (Resolve(fromElement, toElement, CollectionConverter.ItemLocal, edge with { Lands = NullLanding.Element }) is { } element)
                    {
                        expr = CollectionConverter.SynthesizeStatic(Synth, from, shape with { NullAsNull = keepsNull }, new(fromElement, toElement, element)) + "(" + srcExpr + ")";
                    }
                }
                else if (stays)
                {
                    // An empty one is wanted for a null and there is none to be had.
                    expr = DirectAssignment(srcType, tgtType, srcExpr, edge);
                }
                else if (assignable)
                {
                    // Where the type does not tell what the source holds, no destination takes it.
                    var instead = CollectionConverter.TryGetEnumerableElement(from, out _, out _)
                        ? "make the destination a type it can build, such as T[], List<T>, HashSet<T>, Dictionary<K, V>, ImmutableList<T>, " +
                          "ImmutableDictionary<K, V> or a generic collection interface, or "
                        : "";
                    _diags.Add(new DiagnosticInfo(RegistryDiagnostics.NoConversion,
                        _loc,
                        $"{edge.Route}; the registry cannot build a '{tgtType.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString()}', and to hand " +
                        $"over the source's own would leave one collection in both objects ({instead}use the [DwarfMapper] class model with a method that copies it)"));
                    RefusalReported = true;
                }

                return true;
            }

            /// <summary>
            ///     The source's own collection for both objects, with what <c>NullCollections</c> gives for one that is none, or null
            ///     where that is an empty one and the type has none of its own to give.
            /// </summary>
            private string? HandedOver(ITypeSymbol srcType, ITypeSymbol tgtType, string srcExpr, Edge edge, bool keepsNull)
            {
                var canBeUnset = ImmutabilityProof.GuardsOnDefault(srcType);
                if (!canBeUnset && (keepsNull || !TypeFacts.CanBeNull(srcType)))
                {
                    return DirectAssignment(srcType, tgtType, srcExpr, edge);
                }

                // The null of the collection is answered here, so only one in it can land.
                var held = srcType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                if (keepsNull)
                {
                    // C# converts the null and the array each on its own, so it is the array that is forgiven.
                    return $"{srcExpr}.IsDefault ? null : {DirectAssignment(held, tgtType, srcExpr, edge)}";
                }

                if (ImmutabilityProof.TryEmptyExpression(srcType) is not { } empty)
                {
                    return null;
                }

                var guarded = canBeUnset ? $"{srcExpr}.IsDefault ? {empty} : {srcExpr}" : $"{srcExpr} ?? {empty}";
                var assigned = DirectAssignment(held, tgtType, guarded, edge);
                return assigned == guarded ? guarded : "(" + guarded + ")!";
            }

            /// <summary>
            ///     Whether a type says that it is a collection. A text does not, and neither do <c>object</c> and the
            ///     <c>IEnumerable</c> that is not generic: the destination that is one of them takes a list for what it is.
            /// </summary>
            private static bool IsCollection(ITypeSymbol type)
            {
                return type is IArrayTypeSymbol || MapperExtractor.IsUnsupportedCollectionTarget(type);
            }

            /// <summary>
            ///     Whether nobody can change a collection, nor one that it holds. What else it holds is no matter of the collection:
            ///     an object of the destination's own type is one in both, in a list as beside it.
            /// </summary>
            private static bool CannotChange(ITypeSymbol type)
            {
                return !IsCollection(type) ||
                       ImmutabilityProof.Classify(type, out _) == ImmutabilityVerdict.Proven ||
                       (type is INamedTypeSymbol { ContainingType: null } named &&
                        (KnownNames.IsNamespace(named.ContainingNamespace, "System.Collections.Immutable") ||
                         KnownNames.IsNamespace(named.ContainingNamespace, "System.Collections.Frozen")) &&
                        named.TypeArguments.All(a => CannotChange(MapperExtractor.Unwrapped(a))));
            }
        }
    }
}
