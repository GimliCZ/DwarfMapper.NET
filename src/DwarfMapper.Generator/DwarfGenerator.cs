// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using DwarfMapper.Generator.Pipeline;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DwarfMapper.Generator
{
    /// <summary>
    ///     Incremental source generator for DwarfMapper. Resolves each [DwarfMapper]
    ///     partial class via sort -> pair -> prove -> emit, reporting completeness and
    ///     conversion-safety diagnostics, and emitting direct-assignment mapping bodies.
    ///     A second pipeline handles co-located [GenerateMap]-on-plain-class hosts, emitting their mapping into
    ///     a separate generated &lt;Host&gt;Mapper type. Both pipelines also feed the assembly-wide aggregate
    ///     outputs: the convenience extension facade and the AddDwarfMappers() DI registration.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class DwarfGenerator : IIncrementalGenerator
    {
        internal const string MarkerAttributeFullName = KnownNames.DwarfMapperFqn;

        /// <summary>
        ///     Metadata name (with generic arity) of <c>DwarfMapper.GenerateMapAttribute&lt;TSource,TTarget&gt;</c>,
        ///     used to drive the co-located pipeline: a class bearing this attribute but no <c>[DwarfMapper]</c> gets a
        ///     separate generated <c>&lt;Host&gt;Mapper</c>.
        /// </summary>
        internal const string GenerateMapAttributeFullName = "DwarfMapper.GenerateMapAttribute`2";

        /// <summary>
        ///     Tracking name for the per-mapper extraction step. Labels the pipeline node so incremental-caching
        ///     tests can assert (via <c>GeneratorDriverOptions.TrackIncrementalGeneratorSteps</c>) that an unrelated
        ///     edit leaves this step <c>Cached</c>/<c>Unchanged</c>. Has no effect on generated output.
        /// </summary>
        internal const string ExtractStepName = "DwarfMapperExtract";

        /// <summary>Tracking name for the co-located ([GenerateMap]-on-plain-class) extraction step.</summary>
        internal const string CoLocatedExtractStepName = "DwarfMapperCoLocatedExtract";

        /// <summary>Tracking name for the names of generated mappers that more than one host takes, which have to stay equal for the others to stay cached.</summary>
        internal const string HostsOfOneNameStepName = "DwarfMapperHostsOfOneName";

        /// <summary>Tracking name for what is known of the names of all files, which has to stay equal for them to stay cached.</summary>
        internal const string FileNamesStepName = "DwarfMapperFileNames";

        internal const string AggregateStepName = "DwarfMapperAggregate";
        internal const string RequiresManifestStepName = "DwarfMapperRequiresManifest";
        internal const string NoMapIsRegisteredStepName = "DwarfMapperNoMapIsRegistered";
        internal const string AmbientRegistrationStepName = "DwarfMapperAmbientRegistration";

        /// <summary>Tracking name for the DWARF086 scan over hand-written manifest attributes.</summary>
        internal const string HandWrittenManifestStepName = "DwarfMapperHandWrittenManifest";

        /// <summary>Tracking name for the DWARF115 check (projection methods under EF Core + NativeAOT).</summary>
        internal const string EfAotProjectionStepName = "DwarfMapperEfAotProjection";

        /// <summary>Tracking name for the <c>Dwarf.Map</c> call-site scan (round 31 T26).</summary>
        internal const string DwarfCallSiteStepName = "DwarfMapperDwarfCallSites";

        /// <summary>Tracking name for the compile-time binding of those call sites (round 31 T26).</summary>
        internal const string InterceptorStepName = "DwarfMapperInterceptors";

        /// <summary>Tracking name for the DWARF120 scan: a mapper attribute written on a record (round 35 T22).</summary>
        internal const string RecordDeclarationStepName = "DwarfMapperRecordDeclarations";

        /// <summary>Every tracked step in this generator, for the cacheability battery.</summary>
        internal static readonly string[] AllStepNames =
        {
            ExtractStepName, CoLocatedExtractStepName, HostsOfOneNameStepName, FileNamesStepName, AggregateStepName, RequiresManifestStepName, NoMapIsRegisteredStepName, AmbientRegistrationStepName,
            HandWrittenManifestStepName, EfAotProjectionStepName, DwarfCallSiteStepName, InterceptorStepName, RecordDeclarationStepName
        };

        /// <summary>Where a mapper attribute sits on a record: value-equatable, so the DWARF120 node caches.</summary>
        private static (LocationInfo? Location, string Name, string Attribute) RecordSite(GeneratorAttributeSyntaxContext ctx, string attribute)
        {
            var declaration = (RecordDeclarationSyntax)ctx.TargetNode;
            return (LocationInfo.From(declaration.Identifier.GetLocation()), ctx.TargetSymbol.Name, attribute);
        }

        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            // Primary pipeline: classes marked [DwarfMapper]. The mapping is emitted into the marked partial class.
            var mappers = context.SyntaxProvider.ForAttributeWithMetadataName(
                    MarkerAttributeFullName,
                    static (node, _) => node is ClassDeclarationSyntax,
                    static (ctx, ct) => MapperExtractor.Extract(ctx, ct))
                .WithTrackingName(ExtractStepName)
                .Where(static m => m is not null)
                .Select(static (m, _) => m!);

            // Co-located pipeline: a class that carries [GenerateMap<>] but is NOT a [DwarfMapper] (e.g. a DTO that
            // declares its own mapping). The mapping is emitted into a SEPARATE generated `<Host>Mapper` type, so the
            // host needs neither `partial` nor [DwarfMapper]. ExtractGenerateMapHost returns null for [DwarfMapper]
            // classes (handled above), so those are filtered out before emit/aggregation.
            var hosted = context.SyntaxProvider.ForAttributeWithMetadataName(
                    GenerateMapAttributeFullName,
                    static (node, _) => node is ClassDeclarationSyntax,
                    static (ctx, ct) => MapperExtractor.ExtractGenerateMapHost(ctx, ct))
                .Where(static m => m is not null)
                .Select(static (m, _) => m!);

            // Settled here, before the first of the outputs below reads the models: a mapper that is refused is left out of each.
            var coLocated = hosted
                .Combine(hosted.Collect().Select(static (all, _) => HostedMapper.TakenTwice(all)).WithTrackingName(HostsOfOneNameStepName))
                .Select(static (pair, _) => pair.Left.Among(pair.Right))
                .WithTrackingName(CoLocatedExtractStepName);

            var files = mappers.Collect().Combine(coLocated.Collect())
                .Select(static (pair, _) => FileNames.Of(pair.Left.AddRange(pair.Right).Where(static m => !m.HasBlockingError).Select(static m => m.HintName)))
                .WithTrackingName(FileNamesStepName);

            context.RegisterSourceOutput(mappers.Combine(files), static (spc, pair) => Execute(spc, pair.Left, pair.Right));
            context.RegisterSourceOutput(coLocated.Combine(files), static (spc, pair) => Execute(spc, pair.Left, pair.Right));

            // DWARF120 (round 35 T22): both pipelines above, and every other one below, read CLASS declarations. A
            // record carrying [DwarfMapper] or [GenerateMap] was therefore passed over without a diagnostic: a
            // record mapper's partial methods then failed with CS8795 and no word from DwarfMapper, and a record
            // host's maps simply did not exist. Collected like the DWARF115 check: no per-declaration work to track.
            var recordMappers = context.SyntaxProvider.ForAttributeWithMetadataName(
                MarkerAttributeFullName,
                static (node, _) => node is RecordDeclarationSyntax,
                static (ctx, _) => RecordSite(ctx, "[DwarfMapper]"));
            var recordHosts = context.SyntaxProvider.ForAttributeWithMetadataName(
                GenerateMapAttributeFullName,
                static (node, _) => node is RecordDeclarationSyntax,
                static (ctx, _) => RecordSite(ctx, "[GenerateMap]"));
            context.RegisterSourceOutput(recordMappers.Collect().Combine(recordHosts.Collect()).WithTrackingName(RecordDeclarationStepName),
                static (spc, pair) =>
                {
                    foreach (var site in pair.Left.Concat(pair.Right))
                        spc.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticDescriptors.MapperOnRecord,
                            LocationInfo.ToLocationOrNone(site.Location),
                            site.Name,
                            site.Attribute));
                });

            // Assembly-wide convenience outputs aggregated across EVERY mapper (both pipelines): the extension-method
            // facade (always) and the DI registration (only when Microsoft.Extensions.DependencyInjection is
            // referenced). Collect()'d so cross-mapper name collisions can be de-duplicated in one place.
            // Assembly-wide options projected to value-equatable bools (keeps incremental caching): whether DI is
            // referenced, and whether [assembly: DwarfMapperOptions(PublicExtensions = true)] opts the facade public.
            var aggregateOptions = context.CompilationProvider.Select(static (compilation, _) =>
            {
                var di = compilation.GetTypeByMetadataName(
                    "Microsoft.Extensions.DependencyInjection.IServiceCollection") is not null;
                // Read through AssemblyConfiguration, not inline: the [MapTo] registry emits an extension class of
                // its own and must reach the same answer, and two readers of one option drift.
                var publicExtensions = AssemblyConfiguration.PublicExtensions(compilation);

                return (Di: di, PublicExtensions: publicExtensions, AsmNs: SanitizeNamespace(compilation.AssemblyName));
            });

            context.RegisterSourceOutput(
                mappers.Collect().Combine(coLocated.Collect()).Combine(aggregateOptions)
                    .WithTrackingName(AggregateStepName),
                static (spc, pair) => EmitAggregates(
                    spc,
                    pair.Left.Left.AddRange(pair.Left.Right),
                    pair.Right.Di,
                    pair.Right.PublicExtensions,
                    pair.Right.AsmNs));

            // DWARF086: the Provides/Requires manifests are the generator's OUTPUT, and the validation root reads
            // them as a description of what each assembly actually registers or consumes. A hand-written entry
            // describes a map nothing produced, and it is the one falsehood the root cannot detect — so it is
            // refused here, in the compilation that wrote it. The generator's own emission carries a `.g.cs` path
            // and is excluded; see AmbientValidator.HandWrittenManifests.
            var handWrittenManifests = context.CompilationProvider
                .Select(static (compilation, _) =>
                    EquatableArray.From(AmbientValidator.HandWrittenManifests(compilation)));

            context.RegisterSourceOutput(handWrittenManifests.WithTrackingName(HandWrittenManifestStepName),
                static (spc, entries) =>
                {
                    foreach (var entry in entries)
                        spc.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticDescriptors.HandWrittenManifestAttribute,
                            LocationInfo.ToLocationOrNone(entry.Location),
                            entry.AttributeName));
                });

            // DWARF115 (round 31 T17): a projection method in a project that publishes NativeAOT and references EF Core.
            // Both halves are value-equatable (a bool; an array of records), so the node caches like the ones above.
            var efAot = context.CompilationProvider.Combine(context.AnalyzerConfigOptionsProvider)
                .Select(static (pair, _) => EfAotProjectionCheck.IsEfAot(pair.Left, pair.Right.GlobalOptions));
            var projectionSites = context.SyntaxProvider.ForAttributeWithMetadataName(
                MarkerAttributeFullName,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, _) => EfAotProjectionCheck.ProjectionsOf(ctx));
            // Collected first: the compile-cost battery anchors its per-mapper claims on the ONE tracked step that
            // outputs one model per mapper (the extraction), and this check has no per-mapper work worth tracking.
            context.RegisterSourceOutput(projectionSites.Collect().Combine(efAot).WithTrackingName(EfAotProjectionStepName),
                static (spc, pair) => EfAotProjectionCheck.Report(spc, pair.Left, pair.Right));

            // Ambient REQUIRES manifest: the cross-assembly maps this assembly consumes through IDwarfMapper —
            // auto-detected from Map<TDest>(src) call sites + declared via [UsesMap] — emitted as
            // [assembly: DwarfRequiresMap(...)] for the validation root to cross-check against the Provides set.
            var facadeRequires = context.SyntaxProvider
                .CreateSyntaxProvider(AmbientRequiresCollector.IsFacadeMapCall,
                    AmbientRequiresCollector.ExtractFacadeRequire)
                .Where(static r => r is not null)
                .Select(static (r, _) => r!.Value);

            var assemblyUsesMap = context.CompilationProvider
                .Select(static (compilation, ct) => AmbientRequiresCollector.ReadAssemblyUsesMap(compilation, ct));

            var classUsesMap = context.SyntaxProvider.ForAttributeWithMetadataName(
                KnownNames.UsesMapFqn,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => AmbientRequiresCollector.ReadClassUsesMap(ctx, ct));

            var classUsesMapGeneric = context.SyntaxProvider.ForAttributeWithMetadataName(
                "DwarfMapper.UsesMapAttribute`2",
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => AmbientRequiresCollector.ReadClassUsesMap(ctx, ct));

            var ambientUses = facadeRequires.Collect()
                .Combine(assemblyUsesMap)
                .Combine(classUsesMap.Collect())
                .Combine(classUsesMapGeneric.Collect())
                .Select(static (data, _) =>
                {
                    var (((facade, assembly), classLevel), classLevelGeneric) = data;
                    // EquatableArray (not raw ImmutableArray): this node feeds off assemblyUsesMap (a
                    // CompilationProvider that re-runs every keystroke), so its output must be value-equatable or
                    // every downstream SourceOutput re-emits on unrelated edits. See the caching regression test.
                    return EquatableArray.From(facade.Concat(assembly).Concat(classLevel.Concat(classLevelGeneric).SelectMany(static uses => uses)));
                });

            // DWARF125 has a place, and an edit above moves it: kept apart from the pairs, which have none.
            var registersByHand = context.SyntaxProvider.CreateSyntaxProvider(AmbientRequiresCollector.IsRegistration, AmbientRequiresCollector.RegistersByHand)
                .Collect()
                .Select(static (calls, _) => calls.Contains(true));
            context.RegisterSourceOutput(
                ambientUses.Combine(registersByHand)
                    .Select(static (data, _) => EquatableArray.From(data.Left.Where(_ => !data.Right).Select(static use => use.Refused).OfType<DiagnosticInfo>()))
                    .WithTrackingName(NoMapIsRegisteredStepName),
                static (spc, refused) =>
                {
                    foreach (var one in refused) spc.ReportDiagnostic(one.ToDiagnostic());
                });

            // This assembly's own consumed (required) ambient pairs — sorted + distinct. Reused by both the
            // Requires manifest emit and the root validation.
            var ownRequired = ambientUses.Select(static (uses, _) =>
                EquatableArray.From(new SortedSet<(string, string)>(uses.Where(static use => use.Refused is null).Select(static use => (use.Source, use.Destination)), AmbientValidator.OrdinalPair)));

            context.RegisterSourceOutput(ownRequired.WithTrackingName(RequiresManifestStepName),
                static (spc, pairs) => EmitRequiresManifest(spc, pairs));

            // Round 31 T26: Dwarf.Map calls whose pair this assembly registers are bound at compile time to the
            // registration's own expression. Kept apart from the aggregate output: an interceptor location carries a
            // checksum of its file, so every edit to a calling file changes it, and that must not re-emit the mappers.
            var dwarfCalls = context.SyntaxProvider
                .CreateSyntaxProvider(DwarfCallSites.IsCandidate, DwarfCallSites.Extract)
                .Where(static c => c is not null)
                .Select(static (c, _) => c!.Value)
                .WithTrackingName(DwarfCallSiteStepName)
                .Collect();

            var interceptTargets = mappers.Collect().Combine(coLocated.Collect())
                .Select(static (pair, _) =>
                {
                    // Same filter as the registration itself (EmitAggregates / ownProvided), so a target always names a
                    // mapper instance the registration declares.
                    var usable = pair.Left.AddRange(pair.Right)
                        .Where(static m => !m.HasBlockingError && m.IsNameableFromAssembly)
                        .ToList();
                    return EquatableArray.From(AggregateEmitter.InterceptTargets(usable));
                });

            // What referenced assemblies provide, read only when there is a call to bind: the scan walks every
            // reference's attributes, and a CompilationProvider node re-runs on every keystroke.
            var noProviders = EquatableArray.From(Array.Empty<(string, string, string)>());
            var referencedProvided = dwarfCalls.Combine(context.CompilationProvider)
                .Select((data, _) => data.Left.IsEmpty
                    ? noProviders
                    : EquatableArray.From(AmbientValidator.ReadReferenced(data.Right).Provided));

            context.RegisterSourceOutput(
                dwarfCalls.Combine(interceptTargets).Combine(referencedProvided).WithTrackingName(InterceptorStepName),
                static (spc, data) =>
                {
                    var ((calls, targets), provided) = data;
                    var source = DwarfCallSites.EmitInterceptors(calls, targets, provided);
                    if (source is not null)
                    {
                        spc.AddNormalizedSource(FileNames.Interceptors, source);
                    }
                });

            // Root-only whole-graph view: is this the validation root (+ its AutoValidate/DI settings), and the
            // Provides/Requires of referenced assemblies.
            // NB: CompilationProvider re-runs on every keystroke, so this node's OUTPUT must be value-equatable or
            // the downstream root-validation SourceOutput re-emits Validate.g.cs on every unrelated edit. The bools
            // are value types; the pair sets are wrapped in EquatableArray (raw ImmutableArray has REFERENCE
            // equality on its backing array). Guarded by Unrelated_edit_leaves_the_root_validation_output_cached.
            var emptyPairs = EquatableArray.From(Array.Empty<(string Source, string Destination)>());
            var emptyProviders = EquatableArray.From(Array.Empty<(string Source, string Destination, string Assembly)>());
            var rootInfo = context.CompilationProvider.Select((compilation, _) =>
            {
                var (isRoot, autoValidate) = AmbientValidator.GetRootConfig(compilation);
                if (!isRoot)
                {
                    return (IsRoot: false, AutoValidate: false, DiAvailable: false,
                        Provided: emptyProviders, Required: emptyPairs, OwnAssembly: string.Empty);
                }

                var (provided, required) = AmbientValidator.ReadReferenced(compilation);
                var diAvailable = compilation.GetTypeByMetadataName(
                    "Microsoft.Extensions.DependencyInjection.IServiceCollection") is not null;
                return (IsRoot: true, AutoValidate: autoValidate, DiAvailable: diAvailable,
                    Provided: EquatableArray.From(provided), Required: EquatableArray.From(required),
                    // Carried so DWARF063 can name THIS assembly alongside the referenced ones. A string is
                    // value-equatable, so the incremental cache is unaffected.
                    OwnAssembly: compilation.AssemblyName ?? string.Empty);
            });

            // What this assembly's own module initializer registers; asked in the validation root alone, which cannot read the
            // manifest it is about to write.
            var notRegistered = EquatableArray.From(Array.Empty<(string Source, string Destination, bool IsShape)>());
            var ownProvided = mappers.Collect().Combine(coLocated.Collect()).Combine(rootInfo.Select(static (root, _) => root.IsRoot))
                .Select((data, _) =>
                {
                    var ((own, hosted), isRoot) = data;
                    // Same filter as EmitAggregates' registration, so no pair is taken as provided that is not registered.
                    return isRoot
                        ? EquatableArray.From(AggregateEmitter.CollectProvidedPairs(
                            own.AddRange(hosted).Where(static m => !m.HasBlockingError && m.IsNameableFromAssembly).ToList()))
                        : notRegistered;
                });

            // Every consumed map, own and referenced, with what serves it. The lookup asks the compiler about the types, so it
            // runs with every edit as rootInfo does, and what it finds is compared by value.
            var nothingConsumed = EquatableArray.From(Array.Empty<(string Source, string Destination, string? ServedBy)>());
            var lookedUp = ownProvided.Combine(ownRequired).Combine(rootInfo).Combine(context.CompilationProvider)
                .Select((data, _) =>
                {
                    var (((own, req), root), compilation) = data;
                    return root.IsRoot
                        ? EquatableArray.From(AmbientValidator.LookUp(
                            own.Select(static p => (p.Source, p.Destination)).Concat(root.Provided.Select(static p => (p.Source, p.Destination))),
                            req.Concat(root.Required), compilation))
                        : nothingConsumed;
                });

            context.RegisterSourceOutput(
                ownProvided.Combine(lookedUp).Combine(rootInfo).WithTrackingName(AmbientRegistrationStepName),
                static (spc, data) =>
                {
                    var ((own, consumed), root) = data;
                    if (!root.IsRoot)
                    {
                        return;
                    }

                    // DWARF061: a consumed ambient map that nothing in the graph provides.
                    foreach (var (source, destination, _) in consumed.Where(static c => c.ServedBy is null))
                        spc.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticDescriptors.RequiredMapNotProvided,
                            Location.None,
                            source,
                            destination));

                    // DWARF063: a pair provided by more than one assembly (first registration wins). Its collection shapes
                    // have the same two providers, which the report for the pair says already.
                    foreach (var (source, destination, providers) in AmbientValidator.AmbiguousProviders(
                                 own.Where(static p => !p.IsShape).Select(static p => (p.Source, p.Destination)), root.Provided, root.OwnAssembly))
                        spc.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticDescriptors.AmbiguousAmbientProvider,
                            Location.None,
                            source,
                            destination,
                            providers));

                    // Runtime fail-fast fallback: DwarfMap.Validate() over every consumed pair (own + referenced).
                    // The checked set IS the consumed link flow, so round-trip vs one-way is covered automatically.
                    // AutoValidate additionally emits a [ModuleInitializer] that calls it on load.
                    var validate = AmbientValidator.EmitValidateMethod(consumed, root.AutoValidate, own.Count > 0);
                    if (validate.Length != 0)
                    {
                        spc.AddNormalizedSource(FileNames.Validate, validate);

                        // DI-configurable counterpart: services.AddDwarfMappers().ValidateDwarfMaps() runs the
                        // check synchronously at the call site (chain it after the AddDwarfMappers that load providers).
                        if (root.DiAvailable)
                        {
                            spc.AddNormalizedSource(FileNames.ValidateDi, AmbientValidator.EmitValidateDiExtension());
                        }
                    }
                });
        }

        private static void EmitRequiresManifest(
            SourceProductionContext spc,
            EquatableArray<(string Source, string Destination)> pairs)
        {
            if (pairs.Count == 0)
            {
                return;
            }

            var sb = new StringBuilder();
            sb.Append("// <auto-generated/>\n// SPDX-License-Identifier: GPL-2.0-only\n#nullable enable\n\n");
            foreach (var (source, destination) in pairs)
                sb.Append("[assembly: global::DwarfMapper.DwarfRequiresMap(typeof(")
                    .Append(source).Append("), typeof(").Append(destination).Append("))]\n");

            spc.AddNormalizedSource(FileNames.AmbientRequires, sb.ToString());
        }

        /// <summary>
        ///     Turns an assembly name into a valid C# namespace for the generated <c>AddDwarfMappers()</c> DI class.
        ///     Emitting it in the assembly's own namespace (rather than the universally-imported
        ///     <c>Microsoft.Extensions.DependencyInjection</c>) stops the extension method colliding across assemblies
        ///     when one assembly references several mapper-bearing assemblies (CS0121). An in-assembly DI extension
        ///     still calls <c>services.AddDwarfMappers()</c> with no <c>using</c> via enclosing-namespace lookup.
        /// </summary>
        private static string SanitizeNamespace(string? assemblyName)
        {
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                return "DwarfMapperGenerated";
            }

            var segments = assemblyName!.Split('.');
            for (var i = 0; i < segments.Length; i++)
            {
                var sb = new StringBuilder(segments[i].Length);
                foreach (var ch in segments[i]) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');

                var s = sb.Length == 0 ? "_" : sb.ToString();
                if (char.IsDigit(s[0]))
                {
                    s = "_" + s;
                }

                // A segment that is a RESERVED C# keyword is a legal assembly-name segment but not a legal namespace
                // identifier: an assembly called "Acme.class" produced `namespace Acme.class;`, which does not parse.
                // Non-identifier characters and leading digits were already handled; keywords were not. Prefixing
                // "_" keeps the transform in the same shape as the other two (and stays a valid identifier, unlike a
                // bare "@" escape inside a dotted namespace).
                // Contextual keywords (value, record, from, …) are deliberately NOT escaped — they are perfectly
                // valid identifiers, so renaming them would change the emitted namespace for no reason.
                if (SyntaxFacts.GetKeywordKind(s) != SyntaxKind.None)
                {
                    s = "_" + s;
                }

                segments[i] = s;
            }

            return string.Join(".", segments);
        }

        /// <summary>
        ///     <c>DWARF081</c> — one logical nested pair auto-synthesized into two mappers that do not agree.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The comparison is between the auto-nested <c>__DwarfMap_Obj_*</c> entries of every mapper. Their
        ///         NAME is a hash of <c>(srcFqn, tgtFqn)</c> alone (see <c>NestedMappingRegistry.BuildMethodName</c>),
        ///         so the same name in two mappers means the same logical pair, while <c>MapMethodModel</c> is a
        ///         value-equatable record, so "same name, different record" means the two copies genuinely map
        ///         those types differently. That catches divergence from ANY cause — null-skip, null strategy,
        ///         case-insensitivity, enum strategy, a converter reserved in one mapper and not the other —
        ///         rather than only the options someone thought to enumerate.
        ///     </para>
        ///     <para>
        ///         An earlier attempt compared <c>MapperClassModel.SynthesizedMethods</c> and was reverted because
        ///         it measured empty: the auto-nested object mappers are not in that collection at all. They are
        ///         private, non-partial entries in <c>Methods</c>, which is what this reads.
        ///     </para>
        /// </remarks>
        private static void ReportDivergentSynthesizedPairs(
            SourceProductionContext spc,
            List<MapperClassModel> models)
        {
            if (models.Count < 2)
            {
                return;
            }

            // name -> the distinct model variants seen, and which mappers produced each.
            var byName = new Dictionary<string, List<(MapMethodModel Method, List<string> Owners)>>(
                StringComparer.Ordinal);

            foreach (var model in models)
            foreach (var method in model.Methods)
            {
                if (method.Withheld || method.IsPartial || !GeneratedNames.IsObjectMap(method.MethodName))
                {
                    continue;
                }

                if (!byName.TryGetValue(method.MethodName, out var variants))
                {
                    variants = [];
                    byName[method.MethodName] = variants;
                }

                var existing = variants.Find(v => v.Method == method);
                if (existing.Owners is not null)
                {
                    if (!existing.Owners.Contains(model.ClassName))
                    {
                        existing.Owners.Add(model.ClassName);
                    }
                }
                else
                {
                    variants.Add((method, [model.ClassName]));
                }
            }

            foreach (var pair in byName.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                var variants = pair.Value;
                if (variants.Count < 2)
                {
                    continue;
                }

                var first = variants[0].Method;
                var owners = variants
                    .SelectMany(static v => v.Owners)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static n => n, StringComparer.Ordinal)
                    .ToList();

                spc.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DivergentSynthesizedPair,
                    Location.None,
                    "'" + string.Join("' and '", owners) + "'",
                    first.ParameterTypeFullName,
                    first.ReturnTypeFullName,
                    DescribeDivergence(variants.Select(static v => v.Method).ToList())));
            }
        }

        /// <summary>
        ///     Says WHAT differs between the copies, not merely that something does.
        /// </summary>
        /// <remarks>
        ///     A diagnostic reading "these disagree" would leave the reader diffing two private helpers they never
        ///     wrote and cannot see without dumping the generated output. Naming the members whose treatment
        ///     differs points straight at the option responsible.
        /// </remarks>
        private static string DescribeDivergence(List<MapMethodModel> variants)
        {
            var differing = new List<string>();

            foreach (var name in variants
                         .SelectMany(static v => v.Members.Select(static m => m.TargetName))
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(static n => n, StringComparer.Ordinal))
            {
                var treatments = variants
                    .Select(v => v.Members.FirstOrDefault(m =>
                        string.Equals(m.TargetName, name, StringComparison.Ordinal)))
                    .Distinct()
                    .Count();

                if (treatments > 1)
                {
                    differing.Add(name);
                }
            }

            if (differing.Count == 0)
                // Construction, hooks or the depth signature rather than a member — still a real difference, and
                // saying "some member" would be a lie.
            {
                return "they differ in construction or hooks rather than in a single member";
            }

            var shown = differing.Count <= 3
                ? string.Join(", ", differing)
                : string.Join(", ", differing.Take(3)) + $", … ({differing.Count} in total)";

            return "they treat " + shown + " differently";
        }

        private static void EmitAggregates(
            SourceProductionContext spc,
            ImmutableArray<MapperClassModel> models,
            bool diAvailable,
            bool publicExtensions,
            string assemblyNamespace)
        {
            // Mirror Execute: a mapper with a blocking error emits no body, so it must not be referenced by the
            // facade/DI either.
            var usable = models.Where(static m => !m.HasBlockingError).ToList();
            if (usable.Count == 0)
            {
                return;
            }

            ReportDivergentSynthesizedPairs(spc, usable);

            // The three aggregates below are top-level classes that NAME each mapper. One nested as private,
            // protected or private protected cannot be named from there (CS0122 in a generated file), so it is left
            // out of all three — as the ambient registry already leaves out a map whose types it cannot name.
            usable = usable.Where(static m => m.IsNameableFromAssembly).ToList();

            var (facade, facadeCollisions) = AggregateEmitter.EmitExtensions(usable, publicExtensions);
            if (facade is not null)
            {
                spc.AddNormalizedSource(FileNames.Extensions, facade);
            }

            foreach (var (sourceType, extName) in facadeCollisions)
                // DWARF058 (Info): two mappers would produce the same x.ToTarget() extension, so it was dropped.
                spc.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DuplicateFacadeExtension,
                    Location.None,
                    $"more than one mapper maps from '{sourceType}', so the '{extName}(this {sourceType})' convenience " + "extension was not generated (it would be ambiguous) — call the mapper instance method, or " + "disable one mapper's extensions with [DwarfMapper(GenerateExtensions = false)]"));

            if (diAvailable)
            {
                var di = AggregateEmitter.EmitServiceCollection(usable, assemblyNamespace);
                if (di is not null)
                {
                    spc.AddNormalizedSource(FileNames.ServiceCollectionExtensions, di);
                }
            }

            // Ambient cross-assembly registry: a module initializer self-registers this assembly's stateless,
            // public-typed create-maps into DwarfMapperRegistry, plus the [assembly: DwarfProvidesMap] manifest.
            var (ambient, unregisterable, shadowed) = AggregateEmitter.EmitAmbientRegistration(usable);
            if (ambient is not null)
            {
                spc.AddNormalizedSource(FileNames.AmbientRegistration, ambient);
            }

            foreach (var mapper in unregisterable)
                spc.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.AmbientMapperNotRegistered,
                    Location.None,
                    mapper));

            // DWARF111: a [ProvidesMap] whose pair this assembly already registers, so the method is not registered.
            foreach (var message in shadowed)
                spc.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.ProvidesMapAlreadyProvided,
                    Location.None,
                    message));
        }

        private static void Execute(SourceProductionContext spc, MapperClassModel model, FileNames files)
        {
            // DWARF096 and DWARF097 say "the rest of this mapper WAS generated", and when a CLASS-level error
            // is also present that is false: DWARF078 is about to say nothing was. Both would be reported, and
            // one of them would be lying to the reader. Reachable without contriving — a refused-clean
            // projection beside a Map method with an ambiguous member is enough — so a scoped signpost stands
            // down and lets the class-wide one speak. The error underneath it is still reported either way;
            // only the signpost, which exists solely to describe the SCOPE of the damage, is suppressed when
            // the scope is no longer what it claims.
            //
            // Both ids, and the list is the whole guard: DWARF097 (I17) arrived after this check was written
            // for DWARF096 alone, and a per-method signpost added without being named here would repeat, word
            // for word, the defect the check exists to prevent.
            var suppressScopedSignpost = model.HasBlockingError;

            foreach (var diagnostic in model.Diagnostics)
            {
                if (suppressScopedSignpost && (ReferenceEquals(diagnostic.Descriptor, DiagnosticDescriptors.ProjectionMethodNotGenerated) || ReferenceEquals(diagnostic.Descriptor, DiagnosticDescriptors.MappingMethodNotGenerated)))
                {
                    continue;
                }

                spc.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            if (CascadeSignpost(model) is { } signpost)
            {
                spc.ReportDiagnostic(signpost);
                return;
            }

            if (files.For(model.HintName) is { } name)
            {
                spc.AddNormalizedSource(name, MapEmitter.Emit(model));
            }
        }

        /// <summary>
        ///     Explains the <c>CS8795</c> wall that is about to appear, because nothing else can.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Suppressing emission for the whole class is the right call for a CLASS-level error —
        ///         half-generated code would produce worse errors than none. But it means every partial mapping
        ///         method loses its implementing part at once, and the resulting pile of <c>CS8795</c> looks
        ///         identical to the OTHER cause of that wall: a project that never wired the analyzer at all. One
        ///         signpost, at the first real error's location, separates them.
        ///     </para>
        ///     <para>
        ///         What no longer reaches here is a PROJECTION-METHOD error. An untranslatable projected member
        ///         says nothing about the <c>Map</c> methods beside it, and used to take them down anyway
        ///         (TASKS.md I14); <c>MapperExtractor.TryScopeProjectionRefusalToItsMethod</c> now drops that one
        ///         method, marks its DWARF028 method-scoped so <c>HasBlockingError</c> ignores it, and signposts
        ///         the single CS8795 that follows with DWARF096. The ids listed below therefore exclude scoped
        ///         errors: DWARF096 has already named them, at the method they belong to.
        ///     </para>
        /// </remarks>
        /// <returns>
        ///     The DWARF078 signpost, or <see langword="null" /> when the class has no class-level error — which is the
        ///     same predicate as <see cref="MapperClassModel.HasBlockingError" />, so the caller asks this once and lets
        ///     the answer decide emission, rather than asking <c>HasBlockingError</c> first and then carrying an
        ///     "errors, but none to name" exit no model can take.
        /// </returns>
        private static Diagnostic? CascadeSignpost(MapperClassModel model)
        {
            // Distinct ids, in report order, so the message names the causes rather than repeating one id per
            // affected member. Ordinal comparison: these are ASCII identifiers, never user text.
            var ids = new List<string>();
            LocationInfo? first = null;

            foreach (var d in model.Diagnostics)
            {
                if (!d.IsError || d.ScopedToMethod)
                {
                    continue;
                }

                first ??= d.Location;
                var id = d.Descriptor.Id;
                if (!ids.Contains(id, StringComparer.Ordinal))
                {
                    ids.Add(id);
                }
            }

            return ids.Count == 0
                ? null
                : Diagnostic.Create(
                    DiagnosticDescriptors.NoCodeGenerated,
                    LocationInfo.ToLocationOrNone(first),
                    model.ClassName,
                    string.Join(", ", ids));
        }
    }
}
