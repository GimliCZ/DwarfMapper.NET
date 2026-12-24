// SPDX-License-Identifier: GPL-2.0-only

using System;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>
    ///     The places of a map where a value may stand. Each is a whole program that maps one value, and whose
    ///     <c>Demo.Probe.Run()</c> tells what came out: the value's text, <c>null</c>, or the name of the exception.
    /// </summary>
    internal static class ValuePlaces
    {
        internal static readonly string[] InAMapper =
        [
            "member", "element", "element of an array", "value of a dictionary", "constructor", "flattened", "nested", "update"
        ];

        internal static readonly string[] InTheRegistry = ["registry", "element in the registry"];

        /// <param name="place">one of the places above.</param>
        /// <param name="from">the type of the value in the source.</param>
        /// <param name="to">the type of the value in the destination.</param>
        /// <param name="value">what the source holds.</param>
        /// <param name="old">what stood in the destination before, where there was something: a map that leaves it alone is told by it.</param>
        /// <param name="declarations">
        ///     the types that <paramref name="from" /> and <paramref name="to" /> name, and what else the program needs. A method of the
        ///     mapper goes into another part of the class <c>M</c>.
        /// </param>
        /// <param name="options">what stands in the parentheses of <c>[DwarfMapper]</c>.</param>
        internal static string Program(string place, string from, string to, string value, string old, string declarations, string options = "")
        {
            var (types, mapper, result, found) = Shape(place, from, to, value, old);
            return $$"""
                #nullable enable
                using System.Collections.Generic;
                using DwarfMapper;
                namespace Demo;
                {{declarations}}
                {{types}}
                {{(mapper.Length == 0 ? "" : $"[DwarfMapper({options})] public partial class M {{ {mapper} }}")}}
                public static class Probe
                {
                    public static string Run()
                    {
                        try
                        {
                            object? value = {{result}}.{{found}};
                            return value?.ToString() ?? "null";
                        }
                        catch (System.Exception e)
                        {
                            return e.GetType().Name;
                        }
                    }
                }
                """;
        }

        /// <summary>The types of the program, the maps of its mapper, the expression that runs the map and the one that finds the value again.</summary>
        private static (string Types, string Mapper, string Result, string Value) Shape(string place, string from, string to, string value, string old)
        {
            const string map = "public partial Dst Map(Src s);";
            const string run = "new M().Map(new Src())";
            var source = $"public class Src {{ public {from} Value {{ get; set; }} = {value}; }} ";
            var target = $"public class Dst {{ public {to} Value {{ get; set; }} = {old}; }} ";
            var lists = $"public class Src {{ public List<{from}> Value {{ get; set; }} = new() {{ {value} }}; }} public class Dst {{ public List<{to}> Value {{ get; set; }} = new(); }} ";
            return place switch
            {
                "member" => (source + target, map, run, "Value"),
                "element" => (lists, map, run, "Value[0]"),
                "element of an array" => ($"public class Src {{ public {from}[] Value {{ get; set; }} = new {from}[] {{ {value} }}; }} public class Dst {{ public {to}[] Value {{ get; set; }} = new {to}[0]; }} ", map, run, "Value[0]"),
                "value of a dictionary" => ($"public class Src {{ public Dictionary<int, {from}> Value {{ get; set; }} = new() {{ [1] = {value} }}; }} public class Dst {{ public Dictionary<int, {to}> Value {{ get; set; }} = new(); }} ", map, run, "Value[1]"),
                "constructor" => (source + $"public record Dst({to} Value); ", map, run, "Value"),
                "flattened" => (source.Replace("Src", "In", StringComparison.Ordinal) + "public class Src { public In In { get; set; } = new(); } " + target, "[MapProperty(\"In.Value\", \"Value\")] " + map, run, "Value"),
                "nested" => (source.Replace("Src", "In", StringComparison.Ordinal) + "public class Src { public In In { get; set; } = new(); } " + target.Replace("Dst", "Out", StringComparison.Ordinal) +
                             "public class Dst { public Out In { get; set; } = new(); } ", map, run, "In.Value"),
                "update" => (source + target, "public partial void Map(Src s, Dst d); public Dst On(Dst d) { Map(new Src(), d); return d; }", "new M().On(new Dst())", "Value"),
                "registry" => ("[MapTo(typeof(Dst))] " + source + target, "", "new Src().ToDst()", "Value"),
                "element in the registry" => ("[MapTo(typeof(Dst))] " + lists, "", "new Src().ToDst()", "Value[0]"),
                _ => throw new ArgumentOutOfRangeException(nameof(place), place, null)
            };
        }
    }
}
