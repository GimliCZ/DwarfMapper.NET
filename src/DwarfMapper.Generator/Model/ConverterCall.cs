// SPDX-License-Identifier: GPL-2.0-only

using System;
using DwarfMapper.Generator.Core;

namespace DwarfMapper.Generator.Model
{
    /// <summary>
    ///     The call of a converter. Every place that converts a value — a member, a constructor argument, an element, a key, a
    ///     leaf of a flattened node, an arm of a dispatch — writes it through <see cref="EmitFor" />, so what one of them has to
    ///     know about a call the others cannot leave out.
    /// </summary>
    /// <param name="Method">The converter, by what calls it. It may be a method of the consumer's, so it is escaped when it is written.</param>
    /// <param name="Parameter">The parameter of the declared method it is, or <see langword="null" /> for one the generator writes.</param>
    /// <param name="TakesContext">Whether it takes the shared context and the depth after the value.</param>
    /// <param name="ForgivesArgument">
    ///     Whether an argument that may be null needs a <c>!</c> for a parameter of a declared method that takes none. What it is
    ///     true for has been reported (DWARF070).
    /// </param>
    /// <param name="ForgivesResult">
    ///     Whether what it returns needs a <c>!</c>: it is declared to return a nullable reference and the destination takes none.
    ///     What it is true for has been reported (DWARF107).
    /// </param>
    public sealed record ConverterCall(
        string Method,
        ConverterParameter? Parameter,
        bool TakesContext,
        bool ForgivesArgument,
        bool ForgivesResult) : IEquatable<ConverterCall>
    {
        /// <summary>
        ///     The call of <paramref name="method" />, or <see langword="null" /> when that is null: the value is then taken as it is.
        /// </summary>
        public static ConverterCall? To(string? method, ConverterParameter? parameter, bool takesContext, bool forgivesArgument, bool forgivesResult)
        {
            return method is null ? null : new ConverterCall(method, parameter, takesContext, forgivesArgument, forgivesResult);
        }

        /// <summary>
        ///     The call with <paramref name="argument" /> as the value, followed by <paramref name="context" /> where the converter
        ///     takes one. A <c>!</c> of the argument's own belongs into <paramref name="argument" />: <c>(T)(x)!</c> is no cast.
        /// </summary>
        public string EmitFor(string argument, string context)
        {
            var given = Parameter is { ArgumentCast: { } cast } ? "(" + cast + ")(" + argument + ")" : argument;
            return Identifiers.Escape(Method) + "(" + given + (TakesContext ? context : "") + ")" + (ForgivesResult ? "!" : "");
        }
    }
}
