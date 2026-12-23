// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper.Generator.Model
{
    /// <summary>
    ///     The parameter of the DECLARED method a converter is: one of the mapper's maps or a method written by hand, adopted by
    ///     its signature or named with <c>[MapProperty(Use = …)]</c>. A converter the generator writes has a name of its own and
    ///     none of these.
    /// </summary>
    /// <param name="TypeFqn">
    ///     Its fully-qualified type.
    ///     <para>
    ///         Never emitted — it is the call-graph edge's disambiguator. An overloaded name is one method per
    ///         parameter type, and the recursion-cycle phase used to fan a bare name out to every overload except
    ///         the caller: a helper's edge to <c>Map(Child)</c> also reached <c>Map(Holder)</c> (a manufactured
    ///         cycle, and a needless context allocation), while <c>Map(Node)</c>'s own <c>Next = Map(n.Next)</c> was
    ///         the one edge excluded (a real cycle hidden, so no depth guard and a stack overflow on cyclic data).
    ///     </para>
    /// </param>
    /// <param name="ArgumentCast">
    ///     The type the argument is cast to where a call by the name alone could reach another method: C# calls the one that is
    ///     closest to the argument, whatever it returns and whoever it was written for. Nothing is closer than a parameter of
    ///     the argument's own type. <see langword="null" /> where the name or the argument leaves no choice, and where the
    ///     choice is meant to be C#'s (round 37 C-29).
    /// </param>
    public sealed record ConverterParameter(string TypeFqn, string? ArgumentCast) : IEquatable<ConverterParameter>;
}
