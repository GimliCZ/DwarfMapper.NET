// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DwarfMapper.Generator.Core;
using DwarfMapper.Generator.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DwarfMapper.Generator.Pipeline
{
    /// <summary>
    ///     Handles automatic string↔T conversions using .NET generic-type interfaces:
    ///     <list type="bullet">
    ///         <item>
    ///             <term>string → T</term>
    ///             <description>
    ///                 when T : IParsable&lt;T&gt; (and T is not an enum).
    ///                 Emits <c>T.Parse(v, global::System.Globalization.CultureInfo.InvariantCulture)</c>, or
    ///                 <c>T.Parse(v)</c> for <c>bool</c> and <c>char</c>, which no culture changes.
    ///                 Throws <c>FormatException</c> / <c>OverflowException</c> on bad input.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <term>T → string</term>
    ///             <description>
    ///                 when T : IFormattable (and T is not an enum, not string itself).
    ///                 Emits <c>v.ToString(null, global::System.Globalization.CultureInfo.InvariantCulture)</c>, and with
    ///                 the format <c>"o"</c> for a date or a time, so that what is parsed again is the same value.
    ///                 Uses InvariantCulture for culture-independence (e.g. decimal separator is always '.').
    ///             </description>
    ///         </item>
    ///     </list>
    ///     A type for which C# finds no such method, because it implements the interface explicitly, is asked through the
    ///     interface (<see cref="TypeInterfaces.CanBeCalledByName" />).
    ///     Both paths are concrete static/instance calls — reflection-free and AOT/trim-safe.
    ///     This converter is wired AFTER <see cref="NumericConverter" /> and BEFORE
    ///     <see cref="EnumConverter" /> (enum↔string still routes through EnumConverter's by-name
    ///     switch; ParsableConverter explicitly excludes enum operands).
    /// </summary>
    internal static class ParsableConverter
    {
        /// <summary>
        ///     Returns a synthesized method name if (src, tgt) is a string↔T pair where T
        ///     satisfies IParsable or IFormattable; null otherwise.
        ///     Never intercepts enum↔string (enums are NOT IParsable and are guarded by TypeKind check).
        /// </summary>
        public static string? TryCreate(
            Compilation compilation,
            ITypeSymbol src,
            ITypeSymbol tgt,
            Dictionary<string, SynthesizedMethod> synthesized)
        {
            // ── string → T (T : IParsable<T>) ────────────────────────────────────────
            if (src.SpecialType == SpecialType.System_String && tgt.TypeKind != TypeKind.Enum && TypeInterfaces.ImplementsIParsable(compilation, tgt))
            {
                return AddStringToT(compilation, synthesized, tgt);
            }

            // ── T → string (T : IFormattable, or bool/char which are culture-invariant) ───
            if (tgt.SpecialType == SpecialType.System_String &&
                src.SpecialType != SpecialType.System_String // identity handled elsewhere
                &&
                src.TypeKind != TypeKind.Enum) // enum→string via EnumConverter
            {
                var isBoolOrChar = src.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char;
                if (isBoolOrChar || TypeInterfaces.ImplementsIFormattable(src))
                {
                    return AddTToString(compilation, synthesized, src);
                }
            }

            return null;
        }

        private static string AddStringToT(Compilation compilation, Dictionary<string, SynthesizedMethod> synth, ITypeSymbol tgt)
        {
            var name = MethodName("StrParse", tgt);
            if (!synth.ContainsKey(name))
            {
                var fqTgt = Fq(tgt);
                string code;

                if (tgt.SpecialType == SpecialType.System_DateTime)
                    // Use ISO-8601 round-trip parsing so DateTimeKind ("Z" suffix → Utc) is preserved.
                    // Plain Parse with InvariantCulture treats "Z" as Local on .NET 10; RoundtripKind fixes that.
                {
                    code =
                        $"    private static {fqTgt} {name}(string v) => {fqTgt}.Parse(v, global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind);\n";
                }
                else if (IsDateTimeOffset(tgt))
                    // DateTimeOffset: RoundtripKind preserves the offset from "o" format strings.
                {
                    code =
                        $"    private static {fqTgt} {name}(string v) => {fqTgt}.Parse(v, global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind);\n";
                }
                else if (tgt.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char)
                    // bool and char implement IParsable<T> explicitly; their public Parse only
                    // takes a single string argument (culture-independent by nature).
                    // e.g.: global::System.Boolean.Parse(v)
                {
                    code = $"    private static {fqTgt} {name}(string v) => {fqTgt}.Parse(v);\n";
                }
                else if (TypeInterfaces.CanBeCalledByName(compilation, tgt, fqTgt + ".Parse(default(string), global::System.Globalization.CultureInfo.InvariantCulture)", tgt))
                    // Most types (int, Guid, decimal, TimeSpan, …) expose a public
                    // static Parse(string, IFormatProvider) — use it with InvariantCulture.
                    // e.g.: global::System.Int32.Parse(v, global::System.Globalization.CultureInfo.InvariantCulture)
                {
                    code =
                        $"    private static {fqTgt} {name}(string v) => {fqTgt}.Parse(v, global::System.Globalization.CultureInfo.InvariantCulture);\n";
                }
                else
                    // A static method of an interface can be called on a type parameter only.
                {
                    code = $"    private static {fqTgt} {name}(string v)\n    {{\n        return __Parse<{fqTgt}>(v);\n" +
                           "        static TValue __Parse<TValue>(string text) where TValue : global::System.IParsable<TValue> => TValue.Parse(text, global::System.Globalization.CultureInfo.InvariantCulture);\n    }\n";
                }

                synth[name] = new SynthesizedMethod(name, code);
            }

            return name;
        }

        private static string AddTToString(Compilation compilation, Dictionary<string, SynthesizedMethod> synth, ITypeSymbol src)
        {
            var name = MethodName("FmtToStr", src);
            if (!synth.ContainsKey(name))
            {
                synth[name] = src.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char
                    // bool and char are culture-invariant by nature; their public ToString()
                    // takes no arguments. The 2-arg ToString(string, IFormatProvider) is only
                    // an explicit IFormattable implementation and is NOT publicly callable.
                    ? new SynthesizedMethod(name, $"    private static string {name}({Fq(src)} v) => v.ToString();\n")
                    // A date or a time has the ISO 8601 round-trip format "o", because the standard format, which null asks for,
                    // leaves something out: the fraction of a second and the kind (DateTime), the fraction (DateTimeOffset), the
                    // seconds (TimeOnly). For a DateOnly it leaves nothing out, but writes the month first.
                    : InTheInvariantCulture(compilation, name, src, IsDateOrTime(src) ? "\"o\"" : "null");
            }

            return name;
        }

        /// <summary>
        ///     The method <paramref name="name" /> that writes a value with <paramref name="format" />, a literal or <c>null</c>, and
        ///     the invariant culture, so that the text does not depend on where it is written ('.' as decimal separator). As the
        ///     value of a type parameter, a struct is asked through the interface without being boxed.
        /// </summary>
        private static SynthesizedMethod InTheInvariantCulture(Compilation compilation, string name, ITypeSymbol src, string format)
        {
            var call = $".ToString({format}, global::System.Globalization.CultureInfo.InvariantCulture)";
            return new SynthesizedMethod(name,
                TypeInterfaces.CanBeCalledByName(compilation, src, $"default({Fq(src)}){call}", compilation.GetSpecialType(SpecialType.System_String))
                    ? $"    private static string {name}({Fq(src)} v) => v{call};\n"
                    : $"    private static string {name}({Fq(src)} v)\n    {{\n        return __Format(v);\n" +
                      $"        static string __Format<TValue>(TValue value) where TValue : global::System.IFormattable => value{call};\n    }}\n");
        }

        /// <summary>True for a struct of <c>System</c> that holds a point in time, a date or a time of day.</summary>
        private static bool IsDateOrTime(ITypeSymbol t)
        {
            return t is { TypeKind: TypeKind.Struct, Name: "DateTime" or "DateTimeOffset" or "DateOnly" or "TimeOnly" } &&
                   KnownNames.IsNamespace(t.ContainingNamespace, "System");
        }

        /// <summary>Returns true when <paramref name="t" /> is System.DateTimeOffset.</summary>
        private static bool IsDateTimeOffset(ITypeSymbol t)
        {
            return KnownNames.IsNamespace(t.ContainingNamespace, "System") && t.Name == "DateTimeOffset" && t.TypeKind == TypeKind.Struct;
        }

        /// <summary>
        ///     True when a value of <paramref name="src" /> can be formatted with an explicit .NET format string —
        ///     i.e. it implements <see cref="IFormattable" />. <c>bool</c>/<c>char</c> are excluded: they are
        ///     string-convertible but take no format. A <c>bool</c> is no <see cref="IFormattable" />; a <c>char</c> is one,
        ///     and takes no notice of the format. Drives <c>[MapProperty(StringFormat=)]</c> validity (DWARF073).
        /// </summary>
        public static bool SupportsStringFormat(ITypeSymbol src)
        {
            return src.SpecialType != SpecialType.System_Char && TypeInterfaces.ImplementsIFormattable(src);
        }

        /// <summary>
        ///     Synthesizes a <c>src → string</c> converter that applies an explicit format:
        ///     <c>v.ToString("format", InvariantCulture)</c>. One method per (source type, format) pair. Backs
        ///     <c>[MapProperty(StringFormat="…")]</c>. The provider is always InvariantCulture, by design — the
        ///     formatted output must not shift with the ambient culture.
        /// </summary>
        public static string AddFormattedToString(
            Compilation compilation,
            Dictionary<string, SynthesizedMethod> synth,
            ITypeSymbol src,
            string format)
        {
            // Format is part of the identity so two different formats on the same type get distinct methods.
            var name = GeneratedNames.Base +
                       "FmtStrF_" +
                       Sanitize(src) +
                       "_" +
                       StableHash.Fnv1a("FmtStrF|" + Fq(src) + "|" + format);
            if (!synth.ContainsKey(name))
            {
                synth[name] = InTheInvariantCulture(compilation, name, src, SymbolDisplay.FormatLiteral(format, true));
            }

            return name;
        }

        private static string Fq(ITypeSymbol t)
        {
            return TypeNames.Identity(t);
        }

        private static string MethodName(string prefix, ITypeSymbol t)
        {
            return GeneratedNames.Base + prefix + "_" + Sanitize(t) + "_" + StableHash.Fnv1a(prefix + "|" + Fq(t));
        }

        private static string Sanitize(ITypeSymbol t)
        {
            var s = Fq(t);
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
                sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
            return sb.ToString();
        }
    }
}
