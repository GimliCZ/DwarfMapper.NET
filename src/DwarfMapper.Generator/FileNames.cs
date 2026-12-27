// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using DwarfMapper.Generator.Collections;
using DwarfMapper.Generator.Core;

namespace DwarfMapper.Generator
{
    /// <summary>
    ///     What the files are called that a generator writes one of for each mapper. Roslyn compares the names without regard to case,
    ///     and ends a generator that adds a second one: the maps of the whole project are gone, with a warning (CS8785). So the names
    ///     that are asked for are looked at together, before the first file is added.
    /// </summary>
    /// <param name="Contended">
    ///     Every name that is another one's as well but for the case of its letters, or a file's that is written once for the assembly,
    ///     as often as it is asked for. There is none in nearly every project, which keeps the files of all others cached.
    /// </param>
    internal sealed record FileNames(EquatableArray<string> Contended)
    {
        public const string Extensions = "DwarfMapper.Extensions";
        public const string ServiceCollectionExtensions = "DwarfMapper.ServiceCollectionExtensions";
        public const string AmbientRegistration = "DwarfMapper.AmbientRegistration";
        public const string AmbientRequires = "DwarfMapper.AmbientRequires";
        public const string Interceptors = "DwarfMapper.Interceptors";
        public const string Validate = "DwarfMapper.Validate";
        public const string ValidateDi = "DwarfMapper.ValidateDi";

        /// <summary>The files that are written once for the assembly. A mapper in a namespace <c>DwarfMapper</c> may have the name of one.</summary>
        private static readonly string[] OfTheAssembly =
        [
            Extensions, ServiceCollectionExtensions, AmbientRegistration, AmbientRequires, Interceptors, Validate, ValidateDi
        ];

        public static FileNames Of(IEnumerable<string> asked)
        {
            return new FileNames(EquatableArray.From(asked
                .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Where(same => same.Count() > 1 || OfTheAssembly.Contains(same.Key, StringComparer.OrdinalIgnoreCase))
                .SelectMany(same => same)
                .OrderBy(name => name, StringComparer.Ordinal)));
        }

        /// <summary>
        ///     The name of the file for <paramref name="name" />: itself, or itself with a mark where it is contended, on each of the names
        ///     alike, so that none depends on which is read first. No name of a type has a <c>-</c>, so the mark makes no new clash.
        ///     <see langword="null" /> where two types have the very same name, <c>file</c>-local ones or an error of the source: the
        ///     generated code could name neither of them.
        /// </summary>
        public string? For(string name)
        {
            return Contended.Count(contended => contended == name) switch
            {
                0 => name,
                1 => name + "-" + StableHash.Fnv1a(name),
                _ => null
            };
        }
    }
}
