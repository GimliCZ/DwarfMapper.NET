// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper.Generator.Model
{
    /// <summary>
    ///     A generator-synthesized helper method (e.g. an enum conversion) emitted into
    ///     the mapper class. <see cref="Code" /> is the full, indented method declaration.
    /// </summary>
    public sealed record SynthesizedMethod(string Name, string Code) : IEquatable<SynthesizedMethod>
    {
        /// <summary>
        ///     True when the helper is a collection or dictionary helper that publishes its result into the reference
        ///     context BEFORE filling it (Preserve, mutable target), which is what keeps one shared source collection one
        ///     shared destination collection. A helper re-emitted in place to take the depth context
        ///     (<c>SynthesizeInPlace</c>) reads it from the helper it replaces: the re-emission adds the context and
        ///     must not take the registration away.
        /// </summary>
        public bool RegistersBeforeFill { get; init; }
    }
}
