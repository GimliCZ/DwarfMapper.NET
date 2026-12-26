// SPDX-License-Identifier: GPL-2.0-only

using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Diagnostics;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    // What a map runs of the user's own code for a pair, and a query cannot: a method written by hand, a dispatch, a hook, a factory.
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     Whether a map hands what stands at <paramref name="place" /> to a method: one written by hand, or a dispatch by the type at run time.
        ///     That is refused (DWARF028), once for the pair. The query wrote the object out by its names, or cast the value, and gave something else
        ///     than the map without a word (round 37, P-17).
        /// </summary>
        /// <param name="source">The type of the value.</param>
        /// <param name="target">What it becomes.</param>
        /// <param name="place">Where it stands.</param>
        /// <param name="req">What the mapper declares, and where to report.</param>
        /// <param name="diagnostics">What is reported.</param>
        /// <remarks>
        ///     A query that the mapper declares for the two types says how a query makes one, and is followed. So is a map that builds its object beside a
        ///     method that fits no better: a map finds no choice between the two (DWARF013), and a query has but one, for what the map says can be written
        ///     out. A method that is not for exactly the two types gives way to a query that takes the object as one of a base type.
        /// </remarks>
        private static bool IsForAMethod(ITypeSymbol source, ITypeSymbol target, ProjectionPlace place, ProjectionRequest req, List<DiagnosticInfo> diagnostics)
        {
            var (read, made) = (Unwrapped(source), Unwrapped(target));
            if (QueriesFor(req.Decls, read, made).Any())
            {
                return false;
            }

            // As a map asks (TryResolveConversion): what need not be there goes to a method as it is where one takes exactly that, and where the value
            // has one of its own, which cannot take the null while another can. Else the value goes, and that is asked for where it is written.
            var asked = AsAMapAsks(source, target, req);
            if (IsNullableValue(source, out _) &&
                !WrittenByHandFor(asked).Any(method => SymbolEqualityComparer.Default.Equals(method.ParamType, source)) &&
                !HasOneForExactly(AsAMapAsks(read, made, req)))
            {
                return false;
            }

            var fitting = ThoseThatConvert(asked).ToList();
            var closest = fitting.FindAll(method => IsForExactly(asked, method.ParamType, method.ReturnType));
            if (closest.Count == 0 && !Queries(req.Decls).Any(query => Fits(req.Compilation, (query.Method.Name, query.Read, query.Made), read, made)))
            {
                closest = fitting;
            }

            if (closest.Count == 0 || closest.Exists(method => method.IsMap && DispatchArms(req.Decls.ClassSymbol, method.Name, method.ParamType).Count == 0))
            {
                return false;
            }

            if (req.HandedOver.Add(PairOf(source, target)))
            {
                var called = closest[0];
                var (from, to) = TypeNames.PairInAMessage(source, target);
                var (rows, objects) = TypeNames.PairInAMessage(read, made);
                var what = $"'{called.Name}({TypeNames.InAMessage(called.ParamType)})' " + (called.IsMap
                    ? $"maps {TypeNames.One(from)} to {TypeNames.One(to)} by the type that it has at run time ([MapDerivedType])"
                    : $"converts {TypeNames.One(from)} to {TypeNames.One(to)}");
                EmitDwarf028(diagnostics,
                    req.Location,
                    place.Member,
                    $"{what}, and a query can call no method; declare 'private partial IQueryable<{objects}> <Name>(IQueryable<{rows}> source)', which is followed here, or map at runtime");
            }

            return true;
        }

        /// <summary>
        ///     Refuses (DWARF028) what every map of a pair of objects runs: the hooks for its types, each once for the whole query, and the factory that
        ///     makes its objects (round 37, P-17 and H-09).
        /// </summary>
        /// <param name="source">The type of the object.</param>
        /// <param name="target">What it becomes.</param>
        /// <param name="member">The member it fills, or the query whose row it is.</param>
        /// <param name="req">What the mapper declares, and where to report.</param>
        /// <param name="diagnostics">What is reported.</param>
        /// <returns>Whether its members are the query's to fill all the same. What a factory gives them is not known.</returns>
        private static bool RefuseWhatEveryMapRuns(ITypeSymbol source, ITypeSymbol target, string member, ProjectionRequest req, List<DiagnosticInfo> diagnostics)
        {
            var (from, to) = TypeNames.PairInAMessage(source, target);
            foreach (var hook in HooksOf(req.Decls))
                if (hook.AppliesTo(req.Compilation, source, target) && req.HooksMet.Add(hook))
                {
                    EmitDwarf028(diagnostics,
                        req.Location,
                        member,
                        $"{hook.InAMessage} runs where {TypeNames.One(from)} becomes {TypeNames.One(to)}, and a query can call no method; keep the hook and the query in two mappers, or map at runtime");
                }

            if (!HasDeclaredFactory(req.Decls, source, target))
            {
                return true;
            }

            var factory = req.Decls.PairConstructors.Find(constructor => IsPairCtorMatch(constructor, source, target));
            EmitDwarf028(diagnostics,
                req.Location,
                member,
                $"'{factory.Method}' constructs every '{to}' that {TypeNames.One(from)} becomes ([MapConstructor]), and a query can call no method; keep the factory and the query in two mappers, or map at runtime");
            return false;
        }

        /// <summary>
        ///     Reports the hooks for an object that is made as what <paramref name="followed" /> says of its base type (DWARF123): no map runs them there,
        ///     and no query can.
        /// </summary>
        /// <param name="source">The type of the object.</param>
        /// <param name="target">What it becomes.</param>
        /// <param name="followed">The two types of the map or the query that takes it.</param>
        /// <param name="req">What the mapper declares.</param>
        /// <param name="diagnostics">What is reported, at the hook and once for the query.</param>
        private static void ReportHooksPassedOver(
            ITypeSymbol source,
            ITypeSymbol target,
            (INamedTypeSymbol Source, INamedTypeSymbol Target) followed,
            ProjectionRequest req,
            List<DiagnosticInfo> diagnostics)
        {
            var (from, to) = TypeNames.PairInAMessage(source, target);
            diagnostics.AddRange(HooksOf(req.Decls)
                                 .Where(hook => hook.AppliesTo(req.Compilation, source, target) && !hook.AppliesTo(req.Compilation, followed.Source, followed.Target))
                                 .Select(hook => new DiagnosticInfo(DiagnosticDescriptors.HookPassedOver,
                                     LocationInfo.FromFirst(hook.Method.Locations),
                                     $"{hook.InAMessage} does not run where {TypeNames.One(from)} becomes {TypeNames.One(to)} inside the query '{req.Name}': it is made there as {TypeNames.One(TypeNames.InAMessage(followed.Source))} is, " +
                                     $"and a query can call no method; map at runtime, with a map for exactly '{from}' to '{to}', where it has to run"))
                                 .Where(report => !diagnostics.Contains(report))
                                 .ToList());
        }

        /// <summary>Whether the mapper has a map or a method written by hand for exactly the two types of the pair.</summary>
        private static bool HasOneForExactly(ConversionRequest asked)
        {
            return ThoseThatConvert(asked).Any(method => IsForExactly(asked, method.ParamType, method.ReturnType));
        }

        /// <summary>The pair as a map asks the methods of the mapper for it.</summary>
        private static ConversionRequest AsAMapAsks(ITypeSymbol source, ITypeSymbol target, ProjectionRequest req)
        {
            return new ConversionRequest(req.Compilation,
                source,
                target,
                null,
                req.Decls.AllMethods,
                req.Decls.MapperMethods,
                req.EnumPolicy,
                req.Settings.NullStrategy,
                req.Location,
                "",
                req.Options.AutoNest,
                req.Registry,
                req.Options.NullAsNull,
                req.Options.IsPreserve,
                false,
                req.Options.IsSetNull,
                req.Options.ImplicitConversions,
                req.Settings.ReservedConverters);
        }
    }
}
