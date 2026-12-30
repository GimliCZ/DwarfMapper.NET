// SPDX-License-Identifier: GPL-2.0-only

using System;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Core;

namespace DwarfMapper.Generator.Model
{
    /// <summary>The call of a hook: <c>Name(source)</c> before the map, <c>Name(target)</c> or <c>Name(source, target)</c> after it.</summary>
    /// <param name="Name">Name of the hook method to invoke.</param>
    /// <param name="TakesSource">When <see langword="true"/> the source is passed, first.</param>
    /// <param name="TakesTarget">When <see langword="true"/> the target is passed, last.</param>
    /// <param name="TargetByRef">When <see langword="true"/> the target argument is emitted with <c>ref</c> — required for value-type targets.</param>
    /// <param name="SourceCast">
    ///     The type the hook declares for the source, when the argument has to be written as that type; otherwise
    ///     <see langword="null" />. Among methods that share a name C# chooses by the arguments, and a map's own types are
    ///     closer to an overload for them than to a hook that takes their base.
    /// </param>
    /// <param name="TargetCast">The same for the target. A <paramref name="TargetByRef" /> argument has the declared type already.</param>
    /// <param name="Declaration">
    ///     Which of the mapper's before-hooks, or of its after-hooks, this calls, counted in the order they are declared: the
    ///     hook's identity across maps, which its name is not where overloads share it.
    /// </param>
    /// <param name="Arms">
    ///     On a dispatch some of whose arms lead to a map that runs the hook itself: for each arm, whether the dispatch runs
    ///     it. The null arm of a union is not among them, because the dispatch always does. Empty everywhere else.
    /// </param>
    public sealed record HookCall(
        string Name,
        bool TakesSource,
        bool TakesTarget,
        bool TargetByRef = false,
        string? SourceCast = null,
        string? TargetCast = null,
        int Declaration = 0,
        EquatableArray<bool> Arms = default) : IEquatable<HookCall>
    {
        /// <summary><see cref="Name" /> as it must be written into emitted C#.</summary>
        /// <remarks>
        ///     A hook is a method the CONSUMER declared and named, so it may legally be <c>@class</c>;
        ///     <c>ISymbol.Name</c> hands back <c>class</c> and the generated body calls it.
        /// </remarks>
        public string EmitName => Identifiers.Escape(Name);
    }
}
