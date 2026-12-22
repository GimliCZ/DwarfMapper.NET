// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    // The mapper's [BeforeMap] and [AfterMap] methods: which there are, and which of them run for a pair.
    internal static partial class MapperExtractor
    {
        /// <summary>A hook method, by what it takes.</summary>
        /// <param name="Name">The method's name.</param>
        /// <param name="Source">The type its source parameter declares, or <see langword="null" /> when it takes the target alone.</param>
        /// <param name="Target">The type its target parameter declares, or <see langword="null" /> for a <c>[BeforeMap]</c> method.</param>
        /// <param name="TargetRefKind">How it takes the target.</param>
        private sealed record HookDeclaration(string Name, ITypeSymbol? Source, ITypeSymbol? Target, RefKind TargetRefKind)
        {
            /// <summary>
            ///     The rule the attributes document: a hook belongs to every map whose types convert to its parameters. Whether
            ///     it can do its work there is <see cref="WhyItCannotRun" />.
            /// </summary>
            public bool AppliesTo(Compilation compilation, ITypeSymbol source, ITypeSymbol target)
            {
                return (Source is null || HasImplicitConversion(compilation, source, Source)) &&
                       (Target is null || HasImplicitConversion(compilation, target, Target));
            }
        }

        private static (List<HookDeclaration> Before, List<HookDeclaration> After) CollectHooks(INamedTypeSymbol classSymbol, List<DiagnosticInfo> diagnostics)
        {
            var before = new List<HookDeclaration>();
            var after = new List<HookDeclaration>();
            foreach (var m in classSymbol.GetMembers().OfType<IMethodSymbol>())
            {
                var isBefore = m.GetAttributes()
                    .Any(a => KnownNames.IsAttributeClass(a.AttributeClass, KnownNames.BeforeMapFqn));
                var isAfter = m.GetAttributes()
                    .Any(a => KnownNames.IsAttributeClass(a.AttributeClass, KnownNames.AfterMapFqn));
                if (!isBefore && !isAfter)
                {
                    continue;
                }

                var loc = LocationInfo.FromFirst(m.Locations);

                // A partial declaration whose implementing part is absent has no body: C# erases it and every call
                // to it, and where THIS generator supplies the missing part the call is into the method being
                // generated. Either way there is nothing for a hook to run, so it is refused (DWARF091) before the
                // signature is looked at — the shape is wrong regardless of what the signature happens to be, and
                // checking void-ness first produced three different wrong answers for one mistake: DWARF018 on the
                // create map, silence on the span map, and `Update(s, d);` emitted inside `Update` on the update
                // map. See the descriptor's remarks, and surface-matrix finding D16.
                if (m.IsPartialDefinition && m.PartialImplementationPart is null)
                {
                    // Once per attribute written, not once per method: the two are separate mistakes with
                    // separate remedies, and a method can carry both.
                    if (isBefore)
                    {
                        diagnostics.Add(NoBodyHook("BeforeMap", "void Hook(TSource)"));
                    }

                    if (isAfter)
                    {
                        diagnostics.Add(NoBodyHook("AfterMap", "void Hook(TTarget) or void Hook(TSource, TTarget)"));
                    }

                    continue;

                    DiagnosticInfo NoBodyHook(string attribute, string shape)
                    {
                        return new DiagnosticInfo(
                            DiagnosticDescriptors.HookOnMethodWithNoBody,
                            loc,
                            $"[{attribute}] is written on '{m.Name}', a partial method with no implementing part, so " +
                            "it has no body to run — C# erases such a method and every call to it, and where " +
                            "DwarfMapper supplies the missing part the call would re-enter the method being " +
                            $"generated. The hook is not registered. Move [{attribute}] to an ordinary method on the " +
                            $"mapper with the hook shape ({shape}), or remove it.");
                    }
                }

                if (!m.ReturnsVoid)
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.InvalidHook, loc, m.Name));
                    continue;
                }

                if (isBefore)
                {
                    if (m.Parameters.Length != 1)
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.InvalidHook, loc, m.Name));
                    }
                    else
                    {
                        before.Add(new HookDeclaration(m.Name, m.Parameters[0].Type, null, RefKind.None));
                    }
                }

                if (isAfter)
                {
                    if (m.Parameters.Length == 1)
                    {
                        after.Add(new HookDeclaration(m.Name, null, m.Parameters[0].Type, m.Parameters[0].RefKind));
                    }
                    else if (m.Parameters.Length == 2)
                    {
                        after.Add(new HookDeclaration(m.Name, m.Parameters[0].Type, m.Parameters[1].Type, m.Parameters[1].RefKind));
                    }
                    else
                    {
                        diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.InvalidHook, loc, m.Name));
                    }
                }
            }

            return (before, after);
        }

        /// <summary>
        ///     The hooks that run for a map of <paramref name="source" /> to <paramref name="target" />, in the order the
        ///     mapper declares them. An after-hook that applies and cannot do its work is reported and left out.
        /// </summary>
        /// <remarks>
        ///     Every map asks here: a declared create or update-into map, a <c>[GenerateMap]</c> pair, a nested member or
        ///     element, a <c>[MapDerivedType]</c> or C# 15 union dispatch. There were five copies of this, and what one of
        ///     them reported the others left out in silence (round 37, H-02).
        /// </remarks>
        private static (EquatableArray<string> Before, EquatableArray<HookCall> After) HooksFor(
            Compilation compilation,
            MapperDeclarations decls,
            ITypeSymbol source,
            ITypeSymbol target,
            LocationInfo? location,
            List<DiagnosticInfo> diagnostics)
        {
            var after = new List<HookCall>();
            foreach (var hook in decls.AfterHookDefs.Where(h => h.AppliesTo(compilation, source, target)))
                if (WhyItCannotRun(hook, target, location) is not { } refusal)
                {
                    after.Add(new HookCall(hook.Name, hook.Source is not null, hook.TargetRefKind == RefKind.Ref));
                }
                else if (!diagnostics.Contains(refusal))
                {
                    // A dispatch and the arms synthesized for it are several maps into one type, declared at one method.
                    diagnostics.Add(refusal);
                }

            return (EquatableArray.From(decls.BeforeHookDefs.Where(h => h.AppliesTo(compilation, source, target)).Select(h => h.Name)),
                EquatableArray.From(after));
        }

        /// <summary>
        ///     What to report for an after-hook that applies to a map of <paramref name="target" /> and cannot do its work
        ///     there, or <see langword="null" /> when it can. Scoped to the method: it is a fact about one pair, and the
        ///     mapper's other maps are complete without it.
        /// </summary>
        private static DiagnosticInfo? WhyItCannotRun(HookDeclaration hook, ITypeSymbol target, LocationInfo? location)
        {
            if (hook.TargetRefKind == RefKind.Ref)
            {
                // C# has no ref covariance: a DerivedDto converts to BaseDto, `ref DerivedDto` does not bind to `ref BaseDto`.
                return SymbolEqualityComparer.Default.Equals(target, hook.Target)
                    ? null
                    : new DiagnosticInfo(DiagnosticDescriptors.AfterMapRefTargetTypeMismatch,
                        location,
                        hook.Name,
                        ScopedToMethod: true,
                        MessageArg2: $"the hook declares 'ref {(hook.Target is null ? "" : TypeNames.Identity(hook.Target))}', this pair's destination is '{TypeNames.Identity(target)}'");
            }

            // By value the hook gets a copy of a struct. Nothing is lost where the copy cannot be changed: an `in`
            // parameter, a readonly struct, and a union, which holds one reference and shares the object behind it.
            return target.IsValueType && hook.TargetRefKind == RefKind.None && !target.IsReadOnly && !IsUnionType(target)
                ? new DiagnosticInfo(DiagnosticDescriptors.AfterMapValueTargetByValue,
                    location,
                    hook.Name,
                    ScopedToMethod: true,
                    MessageArg2: target.ToDisplayString())
                : null;
        }
    }
}
