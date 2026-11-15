// SPDX-License-Identifier: GPL-2.0-only

using System.ComponentModel;

// a polyfill has to live where the compiler looks for it
// ReSharper disable once CheckNamespace
namespace System.Diagnostics.CodeAnalysis
{
    /// <summary>
    ///     Polyfill for the nullable-analysis attribute netstandard2.0 does not provide: the <c>out</c> argument is
    ///     not null when the method returns <see cref="ReturnValue" />. It lets a <c>TryX(…, out T? x)</c> helper
    ///     state its contract to the compiler, so a caller that reads <c>x</c> after a successful call needs neither
    ///     a <c>!</c> nor a comment.
    ///     <para>
    ///         Read by the compiler only; nothing constructs it at run time, hence the coverage exclusion below.
    ///         netstandard2.0's coverage-exclusion attribute has no <c>Justification</c> property, so the
    ///         justification invariant R3 requires is carried in the comment beside it.
    ///     </para>
    ///     <para>
    ///         The test projects this assembly grants <c>InternalsVisibleTo</c> also see the runtime's public
    ///         attribute of the same name, so a test that writes <c>[NotNullWhen]</c> itself gets CS0433 (ambiguous
    ///         type). Such a test states its contract without the attribute instead, as
    ///         <c>EfAotProjectionTests.Options</c> does.
    ///     </para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [AttributeUsage(AttributeTargets.Parameter)]
    [ExcludeFromCodeCoverage] // Justification = "compile-time-only attribute, consumed by the compiler's nullable analysis (owner ruling 2026-11-15: nullable polyfills on netstandard2.0)"
    internal sealed class NotNullWhenAttribute : Attribute
    {
        /// <param name="returnValue">The return value under which the argument is not null.</param>
        public NotNullWhenAttribute(bool returnValue) => ReturnValue = returnValue;

        /// <summary>The return value under which the argument is not null.</summary>
        public bool ReturnValue { get; }
    }
}
