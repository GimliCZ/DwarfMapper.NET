// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Diagnostics;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;

namespace DwarfMapper.Generator.Pipeline
{
    internal static partial class MapperExtractor
    {
        /// <summary>
        ///     The offset each <c>[MapDenseEnumKeys]</c> states for its member. What its target and its value say about a name is
        ///     judged with the other two copy directives (<see cref="ReportCopiesOfNothing" />).
        /// </summary>
        /// <remarks>
        ///     Duplicate applications are refused rather than resolved. <c>[MapDenseEnumKeys("C", Offset = 1)]</c> beside
        ///     <c>[MapDenseEnumKeys("C", Offset = 2)]</c> is a contradiction with two different emitted index computations behind
        ///     it; picking one by declaration order would emit arithmetic the consumer never chose, and which one they got would
        ///     depend on the order Roslyn happened to return the attributes in.
        /// </remarks>
        /// <param name="directives">Every application, in source order, from <c>ReadDenseEnumKeys</c>.</param>
        /// <param name="location">Where a refusal is reported.</param>
        /// <param name="diagnostics">Refusal sink.</param>
        /// <returns>The member→offset table, keyed ordinally, with the first application for each member.</returns>
        private static Dictionary<string, int> DenseOffsets(List<(string Member, int Offset)> directives, LocationInfo? location, List<DiagnosticInfo> diagnostics)
        {
            var byMember = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (member, offset) in directives)
            {
                if (byMember.ContainsKey(member))
                {
                    diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.DenseEnumInvalid,
                        location,
                        $"[MapDenseEnumKeys] names member '{member}' more than once; the two applications would " +
                        "index the same array differently and only one of them can be emitted — keep the one " +
                        "whose Offset you meant",
                        MemberName: member));
                    continue;
                }

                byMember[member] = offset;
            }

            return byMember;
        }

        /// <summary>
        ///     Decides whether one member takes the dense index, and synthesizes the helper that fills it.
        ///     <para>
        ///         <b>There is no automatic path, deliberately.</b> Unlike the share — where the generator can
        ///         prove immutability and act on it unasked — nothing here is decidable without the consumer: an
        ///         <c>[InlineArray(n)]</c> destination member is a DECLARATION they write, and whether they want
        ///         one is not the generator's judgement to make. So the directive is the trigger, and this
        ///         method's whole job is to prove the mapping into it is total and to refuse loudly when it is
        ///         not.
        ///     </para>
        ///     <para>
        ///         <b>Refused, never downgraded.</b> A member this refuses is skipped by the caller and the
        ///         <c>DWARF105</c> error stops the output — it does NOT fall through to an ordinary dictionary
        ///         copy. Falling through would leave a consumer believing a directive is in force that is not,
        ///         and it is the "bounds-checked fallback hiding an unprovable shape" this feature must never
        ///         emit.
        ///     </para>
        /// </summary>
        /// <param name="srcType">The source member's type.</param>
        /// <param name="tgtType">The destination member's type.</param>
        /// <param name="offset">The enum value that maps to slot 0.</param>
        /// <param name="synth">The mapper's synthesized-helper table.</param>
        /// <param name="location">Where a refusal is reported.</param>
        /// <param name="targetName">The destination member's name, for the refusal message.</param>
        /// <param name="diagnostics">Refusal sink.</param>
        /// <param name="converter">The synthesized helper's name, when the proof holds.</param>
        /// <returns>True when the dense fill was planned; false when it was refused (and reported).</returns>
        private static bool TryPlanDense(
            ITypeSymbol srcType,
            ITypeSymbol tgtType,
            int offset,
            Dictionary<string, SynthesizedMethod> synth,
            LocationInfo? location,
            string targetName,
            List<DiagnosticInfo> diagnostics,
            out string converter)
        {
            converter = "";

            if (!DenseEnumProof.TryProve(srcType, tgtType, offset, out var plan, out var reason))
            {
                diagnostics.Add(new DiagnosticInfo(DiagnosticDescriptors.DenseEnumInvalid,
                    location,
                    $"[MapDenseEnumKeys] member '{targetName}' " + reason,
                    MemberName: targetName));
                return false;
            }

            converter = DenseEnumProof.Synthesize(synth, srcType, tgtType, plan, offset);
            return true;
        }
    }
}
