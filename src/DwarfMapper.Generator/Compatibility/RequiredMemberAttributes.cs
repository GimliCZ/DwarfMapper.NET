// SPDX-License-Identifier: GPL-2.0-only

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

// a polyfill has to live where the compiler looks for it
// ReSharper disable once CheckNamespace
namespace System.Runtime.CompilerServices
{
    /// <summary>
    ///     Polyfill enabling C# <c>required</c> members on netstandard2.0, where this type is not provided by the
    ///     runtime: the compiler marks a type that has required members with it. A <c>required</c> member makes
    ///     every object initializer state the value, so a member that has no sensible default needs neither a
    ///     placeholder nor a <c>= null!</c>.
    ///     <para>
    ///         Read by the compiler only; nothing constructs it at run time — the coverage justification is the
    ///         one <see cref="System.Diagnostics.CodeAnalysis.NotNullWhenAttribute" /> carries, for the same reason.
    ///     </para>
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
    [ExcludeFromCodeCoverage] // Justification = "compile-time-only attribute, consumed by the compiler's required-member check (owner ruling 2026-11-15: polyfills on netstandard2.0)"
    internal sealed class RequiredMemberAttribute : Attribute
    {
    }

    /// <summary>
    ///     Polyfill the compiler needs beside <see cref="RequiredMemberAttribute" />: it marks the constructors of a
    ///     type with required members so a compiler that does not understand them refuses the type instead of
    ///     ignoring the requirement.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    [ExcludeFromCodeCoverage] // Justification = "compile-time-only attribute, consumed by the compiler's required-member check (owner ruling 2026-11-15: polyfills on netstandard2.0)"
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        /// <param name="featureName">The name of the compiler feature a consumer must understand.</param>
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;

        /// <summary>The name of the compiler feature a consumer must understand.</summary>
        public string FeatureName { get; }
    }
}
