// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static class DictionaryConverter
    {
        // Shared preserve-mode signature suffix.
        private const string CtxDepthParams = ", global::DwarfMapper.DwarfRefContext ctx, int depth";

        // Nullable-aware format — includes ? on nullable reference type arguments.
        private static readonly SymbolDisplayFormat NullableFullyQualifiedFormat =
            SymbolDisplayFormat.FullyQualifiedFormat
                .WithMiscellaneousOptions(
                    SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        /// <summary>Detect a dictionary source/target pair and its key/value element types.</summary>
        public static bool TryResolve(
            ITypeSymbol src,
            ITypeSymbol tgt,
            out ITypeSymbol srcKey,
            out ITypeSymbol srcVal,
            out ITypeSymbol tgtKey,
            out ITypeSymbol tgtVal,
            out bool srcHasCount,
            out DictTargetKind targetKind)
        {
            srcKey = src;
            srcVal = src;
            tgtKey = tgt;
            tgtVal = tgt;
            srcHasCount = false;
            targetKind = DictTargetKind.Dictionary;

            if (!TryGetDictTarget(tgt, out tgtKey, out tgtVal, out targetKind))
            {
                return false;
            }

            return TryGetKeyValue(src, out srcKey, out srcVal, out srcHasCount);
        }

        // Keep old overload for callers that don't need targetKind.
        public static bool TryResolve(
            ITypeSymbol src,
            ITypeSymbol tgt,
            out ITypeSymbol srcKey,
            out ITypeSymbol srcVal,
            out ITypeSymbol tgtKey,
            out ITypeSymbol tgtVal,
            out bool srcHasCount)
        {
            return TryResolve(src,
                tgt,
                out srcKey,
                out srcVal,
                out tgtKey,
                out tgtVal,
                out srcHasCount,
                out _);
        }

        /// <summary>
        ///     Synthesize (or reuse) the dictionary-mapping method and return its name.
        /// </summary>
        /// <param name="synth">
        ///     The mapper's synthesized-method table, keyed by helper name. Consulted first — a helper whose name is
        ///     already present is reused rather than re-emitted — and written to when a new body is built.
        /// </param>
        /// <param name="srcType">
        ///     The source dictionary type. Its fully-qualified form seeds the helper's name hash, and its
        ///     nullable-aware form becomes the emitted parameter type.
        /// </param>
        /// <param name="tgtKey">The destination key type — the first type argument of the dictionary emitted.</param>
        /// <param name="tgtVal">The destination value type — the second type argument of the dictionary emitted.</param>
        /// <param name="srcHasCount">
        ///     Whether the source exposes a cheap <c>Count</c>, in which case the mutable target is pre-sized from it.
        /// </param>
        /// <param name="targetKind">
        ///     Which dictionary shape the destination is. The two immutable kinds build through an
        ///     <c>ImmutableDictionary</c> builder; every other kind builds a mutable <c>Dictionary&lt;K,V&gt;</c>.
        ///     Both assign by INDEXER, so the two paths agree on a duplicate key.
        /// </param>
        /// <param name="keyConverter">
        ///     Name of the helper each source key is passed through, or <see langword="null" /> when the key is
        ///     copied directly.
        /// </param>
        /// <param name="keyNull">
        ///     What the emitted key expression does about a null key — throw, take the underlying default, or lift
        ///     the whole entry to null.
        /// </param>
        /// <param name="valConverter">
        ///     Name of the helper each source value is passed through, or <see langword="null" /> when the value is
        ///     copied directly.
        /// </param>
        /// <param name="valNull">The same decision for a null value.</param>
        /// <param name="nullAsNull">
        ///     The mapper's <c>NullCollections</c> setting: when true a null source dictionary maps to
        ///     <see langword="null" /> rather than to an empty one. It widens the emitted return type and is folded
        ///     into the helper's name, so both variants can coexist in one mapper class.
        /// </param>
        /// <param name="isPreserve">
        ///     When true, mutable dictionaries (Dictionary, IDictionary, IReadOnlyDictionary) register-before-fill
        ///     in the DwarfRefContext identity map; immutable dictionaries still thread ctx/depth to recursion-capable
        ///     value converters.
        /// </param>
        /// <param name="keyNeedsCtx">When true, the key converter requires (ctx, depth+1) extra args.</param>
        /// <param name="valNeedsCtx">When true, the value converter requires (ctx, depth+1) extra args.</param>
        /// <param name="valConverterParamIsNonNullableRef">When true, the value converter's parameter is a non-nullable reference type.</param>
        /// <param name="valConverterReturnIsNullableRef">When true, the value converter's return type is a nullable reference type.</param>
        /// <param name="keyConverterParamIsNonNullableRef">When true, the key converter's parameter is a non-nullable reference type.</param>
        /// <param name="keyConverterReturnIsNullableRef">When true, the key converter's return type is a nullable reference type.</param>
        public static string Synthesize(
            Dictionary<string, SynthesizedMethod> synth,
            ITypeSymbol srcType,
            ITypeSymbol tgtKey,
            ITypeSymbol tgtVal,
            bool srcHasCount,
            DictTargetKind targetKind,
            string? keyConverter,
            NullHandling keyNull,
            string? valConverter,
            NullHandling valNull,
            bool nullAsNull = false,
            bool isPreserve = false,
            bool keyNeedsCtx = false,
            bool valNeedsCtx = false,
            bool valConverterParamIsNonNullableRef = false,
            bool valConverterReturnIsNullableRef = false,
            bool keyConverterParamIsNonNullableRef = false,
            bool keyConverterReturnIsNullableRef = false)
        {
            // Use nullable-aware format for key/value types so the generated dict type args match
            // the actual target type (e.g. Dictionary<string, List<int>?> not Dictionary<string, List<int>>).
            var keyFq = FqTypeArg(tgtKey);
            var valFq = FqTypeArg(tgtVal);
            var srcValIsNullableRef = SourceValueIsNullableRef(srcType);
            var srcKeyIsNullableRef = SourceKeyIsNullableRef(srcType);
            var nullTag = nullAsNull ? "_nn" : "";

            var isMutableDict = targetKind != DictTargetKind.ImmutableDictionary && targetKind != DictTargetKind.IImmutableDictionary;
            var effectivePreserve = isPreserve && isMutableDict;
            // Thread the (ctx, depth) signature whenever we register (Preserve mutable) OR a key/value
            // converter is recursion-capable — the latter now also fires in None/SetNull mode so a cycle
            // routed through a dictionary value breaks via the element's own guard. register-before-fill
            // stays Preserve-only (effectivePreserve), so None/SetNull never registers.
            var threadCtx = effectivePreserve || keyNeedsCtx || valNeedsCtx;
            // Tag preserves Preserve names byte-for-byte ("_p"); "_c" is the new ctx-only (no register)
            // variant used by None/SetNull recursive key/value.
            var preserveTag = isPreserve && (effectivePreserve || keyNeedsCtx || valNeedsCtx) ? "_p"
                : keyNeedsCtx || valNeedsCtx ? "_c" : "";

            string retTypeFq;
            switch (targetKind)
            {
                case DictTargetKind.ImmutableDictionary:
                case DictTargetKind.IImmutableDictionary:
                    retTypeFq = "global::System.Collections.Immutable.ImmutableDictionary<" + keyFq + ", " + valFq + ">";
                    break;

                default:
                    retTypeFq = "global::System.Collections.Generic.Dictionary<" + keyFq + ", " + valFq + ">";
                    break;
            }

            // Keyed on the source's inner annotations too, as the collection helpers are: `Dictionary<string, string?>` and
            // `Dictionary<string, string>` print alike in the plain format but need two bodies and two parameter types
            // (round 37, C-01).
            var name = GeneratedNames.Dictionary + StableHash.Fnv1a(FqNullableKey(srcType) + "=>" + retTypeFq + nullTag + preserveTag);
            if (synth.ContainsKey(name))
            {
                return name;
            }

            // Nullable-aware param type: strips outer nullable, preserves inner nullable type arguments,
            // then adds ? for the outer — avoids CS8620 when source has nullable value/element types.
            var srcParam = FqNullableParam(srcType);
            var retAnnot = nullAsNull ? retTypeFq + "?" : retTypeFq;
            // Round 29 T2.9: the key edge asks the same three questions the value edge asks. It used to ask
            // none of them — every nullability argument was left at its default — so a key routed through a
            // declared converter was emitted with neither the argument nor the result forgiven.
            var keyExpr = Expr("__kv.Key", keyConverter, keyNull, keyFq, keyNeedsCtx, srcKeyIsNullableRef, keyConverterParamIsNonNullableRef, keyConverterReturnIsNullableRef);
            var valExpr = Expr("__kv.Value", valConverter, valNull, valFq, valNeedsCtx, srcValIsNullableRef, valConverterParamIsNonNullableRef, valConverterReturnIsNullableRef);
            var emptyDict = nullAsNull ? "null" : "new " + retTypeFq + "()";
            var ctxParams = threadCtx ? CtxDepthParams : "";

            var w = new CodeWriter(1);
            using (w.Block("private " + retAnnot + " " + name + "(" + srcParam + " src" + ctxParams + ")"))
            {
                if (targetKind == DictTargetKind.ImmutableDictionary || targetKind == DictTargetKind.IImmutableDictionary)
                {
                    var emptyImm = nullAsNull
                        ? "null"
                        : "global::System.Collections.Immutable.ImmutableDictionary<" + keyFq + ", " + valFq + ">.Empty";

                    w.Line("if (src is null) return " + emptyImm + ";");
                    // Build through ImmutableDictionary.CreateBuilder and assign by INDEXER — deliberately NOT
                    // CreateRange (audit ISSUE-005), matching the mutable path exactly. CreateRange THROWS on a
                    // duplicate key, so the two dictionary paths disagreed on the same input: when the key CONVERSION
                    // collapses two source keys onto one target key (enum->string by name, a case change, a narrowing),
                    // a mutable target silently kept the last value while an immutable target threw ArgumentException.
                    // Same mapping, same data, opposite outcome decided only by the destination type. Last-write-wins
                    // matches Dictionary's own indexer and the majority path. (Also drops the intermediate List<KVP>.)
                    w.Line("var __b = global::System.Collections.Immutable.ImmutableDictionary.CreateBuilder<" + keyFq + ", " + valFq + ">();");
                    w.Line("foreach (var __kv in src) { __b[" + keyExpr + "] = " + valExpr + "; }");
                    w.Line("return __b.ToImmutable();");
                }
                else
                {
                    var dictFq = "global::System.Collections.Generic.Dictionary<" + keyFq + ", " + valFq + ">";
                    w.Line("if (src is null) return " + emptyDict + ";");
                    if (effectivePreserve)
                    {
                        w.Line("if (ctx.TryGetReference<" + dictFq + ">(src, out var __cc)) return __cc;");
                    }

                    w.Line("var __r = new " + dictFq + "(" + (srcHasCount ? "src.Count" : "") + ");");
                    if (effectivePreserve)
                    {
                        w.Line("ctx.SetReference(src, __r);");
                    }

                    w.Line("foreach (var __kv in src) { __r[" + keyExpr + "] = " + valExpr + "; }");
                    w.Line("return __r;");
                }
            }

            synth[name] = new SynthesizedMethod(name, w.ToString()) { RegistersBeforeFill = effectivePreserve };
            return name;
        }

        /// <summary>
        ///     Re-emits an EXISTING dictionary helper (keyed by <paramref name="existingName" />) so it threads
        ///     <c>(ctx, depth)</c> and routes the recursion-capable key/value through a ctx-accepting converter
        ///     (typically a <c>__DwarfMap_Depth_*</c> companion). Used by the post-pass when a None-mode
        ///     dictionary's key/value method is discovered self-recursive — overwrites the original body
        ///     (which StackOverflowed on a fresh context) with a depth-guarded one. The helper it replaces keeps its
        ///     register-before-fill (<see cref="SynthesizedMethod.RegistersBeforeFill" />), for the reason
        ///     <c>CollectionConverter.SynthesizeInPlace</c> gives: it used to be dropped, and a dictionary two members
        ///     shared under Preserve came out as two dictionaries.
        /// </summary>
        public static void SynthesizeInPlace(
            Dictionary<string, SynthesizedMethod> synth,
            string existingName,
            ITypeSymbol srcType,
            ITypeSymbol tgtKey,
            ITypeSymbol tgtVal,
            bool srcHasCount,
            DictTargetKind targetKind,
            string? keyConverter,
            NullHandling keyNull,
            bool keyNeedsCtx,
            string? valConverter,
            NullHandling valNull,
            bool valNeedsCtx,
            bool nullAsNull,
            bool valConverterParamIsNonNullableRef = false,
            bool valConverterReturnIsNullableRef = false,
            bool keyConverterParamIsNonNullableRef = false,
            bool keyConverterReturnIsNullableRef = false)
        {
            var keyFq = FqTypeArg(tgtKey);
            var valFq = FqTypeArg(tgtVal);
            var srcValIsNullableRef = SourceValueIsNullableRef(srcType);
            var srcKeyIsNullableRef = SourceKeyIsNullableRef(srcType);
            var isImmutable = targetKind == DictTargetKind.ImmutableDictionary || targetKind == DictTargetKind.IImmutableDictionary;
            var retTypeFq = isImmutable
                ? "global::System.Collections.Immutable.ImmutableDictionary<" + keyFq + ", " + valFq + ">"
                : "global::System.Collections.Generic.Dictionary<" + keyFq + ", " + valFq + ">";

            var srcParam = FqNullableParam(srcType);
            var retAnnot = nullAsNull ? retTypeFq + "?" : retTypeFq;
            // Round 29 T2.9: the key edge asks the same three questions the value edge asks. It used to ask
            // none of them — every nullability argument was left at its default — so a key routed through a
            // declared converter was emitted with neither the argument nor the result forgiven.
            var keyExpr = Expr("__kv.Key", keyConverter, keyNull, keyFq, keyNeedsCtx, srcKeyIsNullableRef, keyConverterParamIsNonNullableRef, keyConverterReturnIsNullableRef);
            var valExpr = Expr("__kv.Value", valConverter, valNull, valFq, valNeedsCtx, srcValIsNullableRef, valConverterParamIsNonNullableRef, valConverterReturnIsNullableRef);
            // Everything but the code is kept: the helper it replaces may register before filling (see the summary).
            var existing = synth[existingName];
            var registerBeforeFill = existing.RegistersBeforeFill;

            var w = new CodeWriter(1);
            using (w.Block("private " + retAnnot + " " + existingName + "(" + srcParam + " src" + CtxDepthParams + ")"))
            {
                if (isImmutable)
                {
                    var emptyImm = nullAsNull
                        ? "null"
                        : "global::System.Collections.Immutable.ImmutableDictionary<" + keyFq + ", " + valFq + ">.Empty";
                    w.Line("if (src is null) return " + emptyImm + ";");
                    // Builder with INDEXER semantics, matching the mutable path exactly. CreateRange THROWS on a
                    // duplicate key, so the two dictionary paths disagreed on the same input: when the key CONVERSION
                    // collapses two source keys onto one target key (enum->string by name, a case change, a narrowing),
                    // a mutable target silently kept the last value while an immutable target threw ArgumentException.
                    // Same mapping, same data, opposite outcome decided only by the destination type. Last-write-wins
                    // matches Dictionary's own indexer and the majority path. (Also drops the intermediate List<KVP>.)
                    w.Line("var __b = global::System.Collections.Immutable.ImmutableDictionary.CreateBuilder<" + keyFq + ", " + valFq + ">();");
                    w.Line("foreach (var __kv in src) { __b[" + keyExpr + "] = " + valExpr + "; }");
                    w.Line("return __b.ToImmutable();");
                }
                else
                {
                    var dictFq = "global::System.Collections.Generic.Dictionary<" + keyFq + ", " + valFq + ">";
                    var emptyDict = nullAsNull ? "null" : "new " + retTypeFq + "()";
                    w.Line("if (src is null) return " + emptyDict + ";");
                    if (registerBeforeFill)
                    {
                        w.Line("if (ctx.TryGetReference<" + dictFq + ">(src, out var __cc)) return __cc;");
                    }

                    w.Line("var __r = new " + dictFq + "(" + (srcHasCount ? "src.Count" : "") + ");");
                    if (registerBeforeFill)
                    {
                        w.Line("ctx.SetReference(src, __r);");
                    }

                    w.Line("foreach (var __kv in src) { __r[" + keyExpr + "] = " + valExpr + "; }");
                    w.Line("return __r;");
                }
            }

            synth[existingName] = existing with { Code = w.ToString() };
        }

        // ─── Helpers ──────────────────────────────────────────────────────────────

        /// <summary>
        ///     The per-entry key/value expression: the entry's null handling COMPOSED with its converter — the
        ///     dictionary twin of <c>CollectionConverter.ElementExpr</c>, and fixed for the same reason. The
        ///     converter branch used to ignore <c>nh</c> and emit <c>Conv(__kv.Value)</c>, handing a
        ///     <c>S?</c> to a helper taking <c>S</c> (CS1503, generator silent — TASKS.md I5 / round 23 N1).
        ///     A null entry whose destination side can hold null is now LIFTED (<c>tgtFq</c> is cast
        ///     onto the non-null arm so the conditional's type never depends on target-typing); one whose
        ///     destination cannot is unwrapped by the documented NullStrategy rule.
        /// </summary>
        /// <summary>
        ///     Whether the source dictionary's VALUE type is a nullable reference (<c>Dictionary&lt;string, Child?&gt;</c>),
        ///     read off the <c>IEnumerable&lt;KeyValuePair&lt;K, V&gt;&gt;</c> the source implements so every admitted
        ///     source shape (concrete, interface, read-only) answers the same way. Drives the per-value null-forgiving
        ///     in <see cref="Expr" />, the dictionary twin of CollectionConverter's nullable-element rule.
        /// </summary>
        /// <summary>
        ///     Whether the source dictionary's KEY type is a nullable reference — the twin of
        ///     <see cref="SourceValueIsNullableRef" />, which round 29 T2.9's audit found did not exist. The key
        ///     expression was built with every nullability argument left at its default, so a key edge answered
        ///     none of the questions the value edge answers: <c>Dictionary&lt;Child, int&gt;</c> to
        ///     <c>Dictionary&lt;ChildDto, int&gt;</c> through a declared <c>ChildDto? ToDto(Child)</c> was CS8600
        ///     on the cast and CS8604 on the indexer, inside the consumer's .g.cs.
        /// </summary>
        // Internal, with its twin below, so the lookup's not-a-pair answers are testable: every dictionary source
        // the converter admits implements IEnumerable<KeyValuePair<K, V>>, so no compilation reaches them.
        internal static bool SourceKeyIsNullableRef(ITypeSymbol srcType)
        {
            var key = srcType.AllInterfaces.Prepend(srcType)
                .OfType<INamedTypeSymbol>()
                .Where(n => n.IsGenericType && n.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                .Select(n => n.TypeArguments[0] as INamedTypeSymbol)
                .FirstOrDefault(kv => kv is { Name: "KeyValuePair", TypeArguments.Length: 2 })
                ?.TypeArguments[0];
            return key is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.Annotated };
        }

        internal static bool SourceValueIsNullableRef(ITypeSymbol srcType)
        {
            // Every admitted dictionary source implements the interface, so the lookup always answers; a
            // single expression keeps that fact from leaving an unreachable fallback behind.
            var value = srcType.AllInterfaces.Prepend(srcType)
                .OfType<INamedTypeSymbol>()
                .Where(n => n.IsGenericType && n.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                .Select(n => n.TypeArguments[0] as INamedTypeSymbol)
                .FirstOrDefault(kv => kv is { Name: "KeyValuePair", TypeArguments.Length: 2 })
                ?.TypeArguments[1];
            return value is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.Annotated };
        }

        private static string Expr(
            string access,
            string? conv,
            NullHandling nh,
            string tgtFq,
            bool needsCtx = false,
            bool srcIsNullableRef = false,
            bool converterParamIsNonNullableRef = false,
            bool converterReturnIsNullableRef = false)
        {
            if (conv is null)
            {
                return nh switch
                {
                    NullHandling.ThrowIfNull => access +
                                                " ?? throw new global::System.InvalidOperationException(\"Dictionary entry was null\")",
                    NullHandling.ValueOrDefault => access + ".GetValueOrDefault()",
                    _ => access
                };
            }

            var extra = needsCtx ? ", ctx, depth + 1" : "";
            // Null-forgive a nullable-reference value into a converter whose parameter is non-nullable. Round 29
            // T2.9: the second operand is the fact IsSynthesized alone could not see — a map method the USER
            // declared has an equally non-nullable parameter and was left un-forgiven, which is CS8604 inside the
            // consumer's .g.cs. Resolved at the dictionary arm and handed down. See CollectionConverter.ElementExpr
            // for the full argument; the two builders answer this the same way on purpose.
            var forgive = srcIsNullableRef && (GeneratedNames.IsSynthesized(conv) || converterParamIsNonNullableRef) ? "!" : "";

            // Round 29 T2.9, the RETURN half — see CollectionConverter.ElementExpr; the two builders answer it
            // identically on purpose.
            var resultBang = converterReturnIsNullableRef ? "!" : "";

            string Call(string arg)
            {
                return conv + "(" + arg + extra + ")" + resultBang;
            }

            return nh switch
            {
                NullHandling.NullableProject =>
                    "(" + access + ".HasValue ? (" + tgtFq + ")" + Call(access + ".Value") + " : null)",
                NullHandling.NullableProjectRef =>
                    "(" + access + " is null ? null : (" + tgtFq + ")" + Call(access + forgive) + ")",
                // See CollectionConverter.ElementExpr: the destination's annotation forbids the preserved null,
                // so the null arm is forgiven rather than leaving CS8601 in the consumer's generated file.
                NullHandling.NullableProjectRefForgiving =>
                    "(" + access + " is null ? null! : (" + tgtFq + ")" + Call(access + forgive) + ")",
                NullHandling.ThrowIfNull => Call(access +
                                                 " ?? throw new global::System.InvalidOperationException(\"Dictionary entry was null\")"),
                NullHandling.ValueOrDefault => Call(access + ".GetValueOrDefault()"),
                _ => Call(access + forgive)
            };
        }

        private static bool TryGetDictTarget(
            ITypeSymbol t,
            out ITypeSymbol key,
            out ITypeSymbol val,
            out DictTargetKind kind)
        {
            key = t;
            val = t;
            kind = DictTargetKind.Dictionary;

            if (t is not INamedTypeSymbol n || n.TypeArguments.Length != 2)
            {
                return false;
            }

            var name = n.Name;

            if (KnownNames.IsNamespace(n.ContainingNamespace, "System.Collections.Generic"))
            {
                switch (name)
                {
                    case "Dictionary":
                        key = n.TypeArguments[0];
                        val = n.TypeArguments[1];
                        kind = DictTargetKind.Dictionary;
                        return true;

                    case "IDictionary":
                        key = n.TypeArguments[0];
                        val = n.TypeArguments[1];
                        kind = DictTargetKind.IDictionary;
                        return true;

                    case "IReadOnlyDictionary":
                        key = n.TypeArguments[0];
                        val = n.TypeArguments[1];
                        kind = DictTargetKind.IReadOnlyDictionary;
                        return true;
                }
            }
            else if (KnownNames.IsNamespace(n.ContainingNamespace, "System.Collections.Immutable"))
            {
                switch (name)
                {
                    case "ImmutableDictionary":
                        key = n.TypeArguments[0];
                        val = n.TypeArguments[1];
                        kind = DictTargetKind.ImmutableDictionary;
                        return true;

                    case "IImmutableDictionary":
                        key = n.TypeArguments[0];
                        val = n.TypeArguments[1];
                        kind = DictTargetKind.IImmutableDictionary;
                        return true;
                }
            }

            return false;
        }

        private static bool TryGetKeyValue(ITypeSymbol src, out ITypeSymbol key, out ITypeSymbol val, out bool hasCount)
        {
            key = src;
            val = src;
            hasCount = false;

            INamedTypeSymbol? kvp = null;
            foreach (var c in Self(src))
                if (c is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T && named.TypeArguments[0] is INamedTypeSymbol elem && elem.Name == "KeyValuePair" && elem.TypeArguments.Length == 2 && KnownNames.IsNamespace(elem.ContainingNamespace, "System.Collections.Generic"))
                {
                    kvp = elem;
                    break;
                }

            if (kvp is null)
            {
                return false;
            }

            key = kvp.TypeArguments[0];
            val = kvp.TypeArguments[1];

            // The SIBLING of B28, fixed with the same predicate rather than the interface test it used to
            // carry: `new Dictionary(src.Count)` is the identical question one file over, and a dictionary type
            // whose Count is an EXPLICIT interface implementation would not bind it either. Length is not a
            // dictionary shape, so only the Count answer is taken here.
            hasCount = CollectionConverter.CountOf(src) == CollectionConverter.CountKind.Count;

            return true;
        }

        /// <summary>
        ///     Returns <c>true</c> and sets <paramref name="valueType" /> if <paramref name="t" /> is a
        ///     dictionary-like type (IDictionary&lt;K,V&gt;, IReadOnlyDictionary&lt;K,V&gt;, or Dictionary&lt;K,V&gt;).
        ///     Used by the FlattenGraph edge-detection logic to identify dict-value graph edges (SF-F3).
        /// </summary>
        public static bool TryGetDictionaryValueType(ITypeSymbol t, out ITypeSymbol valueType)
        {
            valueType = t;
            if (TryGetKeyValue(t, out _, out var val, out _))
            {
                valueType = val;
                return true;
            }

            return false;
        }

        private static IEnumerable<ITypeSymbol> Self(ITypeSymbol t)
        {
            yield return t;
            foreach (var i in t.AllInterfaces)
                yield return i;
        }

        /// <summary>
        ///     Formats a type argument with nullable annotation preserved (e.g. <c>List&lt;int&gt;?</c>).
        ///     Used for key/value type arguments in the generated dict type name.
        /// </summary>
        private static string FqTypeArg(ITypeSymbol t)
        {
            return t.ToDisplayString(NullableFullyQualifiedFormat);
        }

        /// <summary>
        ///     Computes the nullable-outer parameter type for a dict helper: strips outer nullable annotation,
        ///     preserves inner nullable type arguments, then adds <c>?</c> for the outer nullable.
        /// </summary>
        private static string FqNullableParam(ITypeSymbol t)
        {
            return FqNullableKey(t) + "?";
        }

        /// <summary>
        ///     The source type a dict helper's name is keyed on: <see cref="FqNullableParam" /> without the outer
        ///     <c>?</c>. Inner annotations are printed; a type without one prints exactly as the plain fully qualified
        ///     format, which the name was keyed on before round 37 (C-01), so its helper keeps its name.
        /// </summary>
        private static string FqNullableKey(ITypeSymbol t)
        {
            return t.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(NullableFullyQualifiedFormat);
        }

        // the members deliberately carry the BCL interface names they classify
        // ReSharper disable InconsistentNaming
        internal enum DictTargetKind
        {
            Dictionary, // Dictionary<K,V>         — concrete (today)
            IDictionary, // IDictionary<K,V>        → Dictionary<K,V>
            IReadOnlyDictionary, // IReadOnlyDictionary<K,V> → Dictionary<K,V>
            ImmutableDictionary, // ImmutableDictionary<K,V>
            IImmutableDictionary // IImmutableDictionary<K,V> → ImmutableDictionary<K,V>
        }
    }
}
