// SPDX-License-Identifier: GPL-2.0-only

using System;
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
        /// <param name="Method">The method.</param>
        /// <param name="Source">The type its source parameter declares, or <see langword="null" /> when it takes the target alone.</param>
        /// <param name="Target">The type its target parameter declares, or <see langword="null" /> for a <c>[BeforeMap]</c> method.</param>
        /// <param name="TargetRefKind">How it takes the target.</param>
        /// <param name="Index">Its place among the mapper's hooks of its kind (<see cref="HookCall.Declaration" />).</param>
        private sealed record HookDeclaration(IMethodSymbol Method, ITypeSymbol? Source, ITypeSymbol? Target, RefKind TargetRefKind, int Index)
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

            /// <summary>What a report calls it, by its attribute and by what it takes.</summary>
            public string InAMessage => $"[{(Target is null ? "BeforeMap" : "AfterMap")}] method '{Method.Name}({string.Join(", ", Method.Parameters.Select(p => TypeNames.InAMessage(p.Type)))})'";
        }

        /// <summary>The mapper's hooks, those that run before the assignments first.</summary>
        private static IEnumerable<HookDeclaration> HooksOf(MapperDeclarations decls)
        {
            return decls.BeforeHookDefs.Concat(decls.AfterHookDefs);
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
                if (!IsWrittenByHand(m))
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
                        before.Add(new HookDeclaration(m, m.Parameters[0].Type, null, RefKind.None, before.Count));
                    }
                }

                if (isAfter)
                {
                    if (m.Parameters.Length == 1)
                    {
                        after.Add(new HookDeclaration(m, null, m.Parameters[0].Type, m.Parameters[0].RefKind, after.Count));
                    }
                    else if (m.Parameters.Length == 2)
                    {
                        after.Add(new HookDeclaration(m, m.Parameters[0].Type, m.Parameters[1].Type, m.Parameters[1].RefKind, after.Count));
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
        private static (EquatableArray<HookCall> Before, EquatableArray<HookCall> After) HooksFor(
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
                    after.Add(CallOf(decls, hook, source, target, diagnostics));
                }
                else if (!diagnostics.Contains(refusal))
                {
                    // A dispatch and the arms synthesized for it are several maps into one type, declared at one method.
                    diagnostics.Add(refusal);
                }

            var before = decls.BeforeHookDefs.Where(h => h.AppliesTo(compilation, source, target)).Select(h => CallOf(decls, h, source, target, diagnostics));
            return (EquatableArray.From(before), EquatableArray.From(after));
        }

        /// <summary>
        ///     The hooks for an object of <paramref name="source" /> that becomes a <paramref name="target" /> which
        ///     <paramref name="map" /> does not run (DWARF123): it takes the object as the type it is declared for.
        /// </summary>
        /// <remarks>
        ///     A dispatch hands the object to the map of an arm, which runs the hooks for the arm's types. The report is about the hook
        ///     and the two pairs and names no member, so that it is said once, however many objects the hook does not run for.
        /// </remarks>
        private static List<DiagnosticInfo> HooksPassedOver(
            MapperDeclarations decls,
            ITypeSymbol source,
            ITypeSymbol target,
            (string Name, ITypeSymbol ParamType, ITypeSymbol ReturnType) map)
        {
            var compilation = decls.Own.Compilation;
            var arms = DispatchArms(decls.ClassSymbol, map.Name, map.ParamType).FindAll(arm => HasImplicitConversion(compilation, source, arm.Src));
            var (from, to) = TypeNames.PairInAMessage(source, target);
            var taken = TypeNames.InAMessage(map.ParamType);
            return HooksOf(decls)
                        .Where(hook => hook.AppliesTo(compilation, source, target) &&
                                       !hook.AppliesTo(compilation, map.ParamType, map.ReturnType) &&
                                       !arms.Exists(arm => hook.AppliesTo(compilation, arm.Src, arm.Tgt)))
                        .Select(hook => new DiagnosticInfo(DiagnosticDescriptors.HookPassedOver,
                            LocationInfo.FromFirst(hook.Method.Locations),
                            $"{hook.InAMessage} does not run where {TypeNames.One(from)} becomes {TypeNames.One(to)} inside another map: '{map.Name}({taken})' does that, and it runs the hooks for {TypeNames.One(taken)}; " +
                            $"declare a map for exactly '{from}' to '{to}', or let the hook take {TypeNames.One(taken)}"))
                        .ToList();
        }

        /// <summary>
        ///     The call that reaches <paramref name="hook" /> from a map of <paramref name="source" /> to
        ///     <paramref name="target" />, and no other method of its name.
        /// </summary>
        private static HookCall CallOf(MapperDeclarations decls, HookDeclaration hook, ITypeSymbol source, ITypeSymbol target, List<DiagnosticInfo> diagnostics)
        {
            return new HookCall(decls.Own.Call(hook.Method, diagnostics),
                hook.Source is not null,
                hook.Target is not null,
                hook.TargetRefKind == RefKind.Ref,
                CastTo(hook.Source, source),
                CastTo(hook.Target, target),
                hook.Index);

            string? CastTo(ITypeSymbol? declared, ITypeSymbol argument)
            {
                return declared is not null && !SymbolEqualityComparer.Default.Equals(declared, argument) && SharesItsName(decls, hook.Method.Name)
                    ? TypeNames.Emitted(ResolvedAsWritten(decls.Own.Compilation, declared))
                    : null;
            }
        }

        /// <summary>
        ///     Whether a call of <paramref name="name" /> could reach another method than the hook or the converter of that name:
        ///     one the mapper declares or inherits, or the <c>Map</c> a <c>[GenerateMap]</c> pair adds, which no symbol shows. An
        ///     override counts with the method it overrides - C# resolves the call in that one's class, among its overloads.
        /// </summary>
        private static bool SharesItsName(MapperDeclarations decls, string name)
        {
            if (decls.GenPairs.Count > 0 && string.Equals(name, GeneratedNames.PairMap, StringComparison.Ordinal))
            {
                return true;
            }

            var found = 0;
            for (INamedTypeSymbol? type = decls.ClassSymbol; type is not null; type = type.BaseType)
                found += type.GetMembers(name).Length;

            return found > 1;
        }

        /// <summary>
        ///     Leaves to the map an arm leads to the hooks that map runs itself. A dispatch and the map of its arm are two maps
        ///     of one object, a hook declared for the base applies to both, and it ran twice (round 37, M-05). The dispatch keeps
        ///     what no arm's map runs, and asks which arm it is where they differ: a method written by hand runs none.
        /// </summary>
        /// <remarks>
        ///     Runs while a call still carries the name it was resolved to, before the recursion phases turn some to companions
        ///     - which copy the dispatch, and so what it kept. Every dispatch is compared with the hooks the other maps were
        ///     GIVEN: an arm can lead to another dispatch, which answers for a hook whether it runs it or leaves it to an arm.
        /// </remarks>
        private static void LeaveHooksToTheMapsOfTheArms(List<MapMethodModel> methods)
        {
            var given = methods.ToArray();
            for (var i = 0; i < given.Length; i++)
            {
                var dispatch = given[i];
                var maps = dispatch.DerivedTypeArms.Select(arm => MapCalled(given, arm)).ToList();
                // An empty union is mapped by the dispatch itself, through a null arm that leads to no map.
                var mapsNull = dispatch.UnionEmpty == UnionEmptyArm.Default;
                methods[i] = dispatch with
                {
                    BeforeHooks = Kept(dispatch.BeforeHooks, maps.Select(map => map?.BeforeHooks), mapsNull),
                    AfterHooks = Kept(dispatch.AfterHooks, maps.Select(map => map?.AfterHooks), mapsNull)
                };
            }

            static EquatableArray<HookCall> Kept(EquatableArray<HookCall> own, IEnumerable<EquatableArray<HookCall>?> ofTheArms, bool mapsNull)
            {
                var kept = new List<HookCall>();
                foreach (var hook in own)
                {
                    var arms = ofTheArms.Select(hooks => hooks is not { } run || !run.Any(h => h.Declaration == hook.Declaration)).ToArray();
                    if (arms.All(runsHere => runsHere))
                    {
                        kept.Add(hook);
                    }
                    else if (mapsNull || arms.Any(runsHere => runsHere))
                    {
                        kept.Add(hook with { Arms = EquatableArray.From(arms) });
                    }
                }

                return EquatableArray.From(kept);
            }
        }

        /// <summary>
        ///     The map <paramref name="arm" /> leads to, or <see langword="null" /> when the generator writes none for it: a
        ///     method written by hand, a conversion, a union case handed on as it is.
        /// </summary>
        private static MapMethodModel? MapCalled(IEnumerable<MapMethodModel> maps, DerivedTypeArm arm)
        {
            return MapCalled(maps, arm.ConverterMethod, arm.ConverterParameter?.TypeFqn);
        }

        /// <summary>The map that a call of <paramref name="name" /> leads to, by the type it <paramref name="takes" /> where that is known.</summary>
        private static MapMethodModel? MapCalled(IEnumerable<MapMethodModel> maps, string name, string? takes)
        {
            return maps.FirstOrDefault(map => string.Equals(map.MethodName, name, StringComparison.Ordinal) &&
                                              (takes is null || string.Equals(map.ParameterTypeFullName, takes, StringComparison.Ordinal)) &&
                                              TakesItsSourceAlone(map));
        }

        /// <summary>
        ///     What to report for an after-hook that applies to a map of <paramref name="target" /> and cannot do its work
        ///     there, or <see langword="null" /> when it can. Scoped to the method: it is a fact about one pair, and the
        ///     mapper's other maps are complete without it.
        /// </summary>
        private static DiagnosticInfo? WhyItCannotRun(HookDeclaration hook, ITypeSymbol target, LocationInfo? location)
        {
            if (hook is { TargetRefKind: RefKind.Ref, Target: { } declared })
            {
                // C# has no ref covariance: a DerivedDto converts to BaseDto, `ref DerivedDto` does not bind to `ref BaseDto`.
                return SymbolEqualityComparer.Default.Equals(target, declared)
                    ? null
                    : new DiagnosticInfo(DiagnosticDescriptors.AfterMapRefTargetTypeMismatch,
                        location,
                        hook.Method.Name,
                        ScopedToMethod: true,
                        MessageArg2: $"the hook declares 'ref {TypeNames.Identity(declared)}', this pair's destination is '{TypeNames.Identity(target)}'");
            }

            // By value the hook gets a copy of a struct. Nothing is lost where the copy cannot be changed: an `in`
            // parameter, a readonly struct, and a union, which holds one reference and shares the object behind it.
            return target.IsValueType && hook.TargetRefKind == RefKind.None && !target.IsReadOnly && !IsUnionType(target)
                ? new DiagnosticInfo(DiagnosticDescriptors.AfterMapValueTargetByValue,
                    location,
                    hook.Method.Name,
                    ScopedToMethod: true,
                    MessageArg2: target.ToDisplayString())
                : null;
        }
    }
}
