// SPDX-License-Identifier: GPL-2.0-only

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using DwarfMapper.Generator.Tests.Contracts;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace DwarfMapper.Generator.Tests
{
    /// <summary>The names of the generated files by themselves (round 37, M-93); <see cref="FilesOfOneNameTests" /> has them in use.</summary>
    public class FileNamesTests
    {
        [Fact]
        public void A_name_that_is_no_other_ones_stays_as_it_is()
        {
            string[] names = ["Demo.One", "Demo.Two", "Other.One"];
            var files = FileNames.Of(names);

            Assert.Equal(names, names.Select(files.For));
            Assert.Equal(0, files.Contended.Count);
        }

        [Fact]
        public void Each_of_the_names_that_differ_by_case_is_marked_whatever_comes_first()
        {
            string[] names = ["Demo.One", "Demo.ONE", "Demo.Two"];
            var files = FileNames.Of(names);
            var given = names.Select(files.For).ToList();

            Assert.Matches("^Demo\\.One-[0-9a-f]{8}$", given[0]);
            Assert.Matches("^Demo\\.ONE-[0-9a-f]{8}$", given[1]);
            Assert.Equal("Demo.Two", given[2]);
            Assert.Equal(3, given.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(files, FileNames.Of(names.Reverse()));
        }

        [Fact]
        public void Of_one_name_that_is_asked_for_twice_there_is_no_file()
        {
            var files = FileNames.Of(["Demo.One", "Demo.One", "Demo.ONE"]);

            Assert.Null(files.For("Demo.One"));
            Assert.StartsWith("Demo.ONE-", files.For("Demo.ONE"), StringComparison.Ordinal);
        }

        [Fact]
        public void No_mapper_gets_the_name_of_a_file_of_the_assembly()
        {
            var names = typeof(FileNames).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral)
                .Select(field => Assert.IsType<string>(field.GetRawConstantValue()))
                .ToList();
            var files = FileNames.Of(names.Concat(["Demo.One"]));

            Assert.Equal(7, names.Count);
            Assert.All(names, name => Assert.StartsWith(name + "-", files.For(name), StringComparison.Ordinal));
            Assert.Equal("Demo.One", files.For("Demo.One"));
        }

        /// <summary>A file whose name is written out where it is added is one that no mapper's name is compared with.</summary>
        [Fact]
        public void Every_file_is_added_by_a_name_that_was_compared_with_the_others()
        {
            var compared = typeof(FileNames).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => "FileNames." + field.Name).Append("name").ToList();
            var added = Directory.EnumerateFiles(RepoPaths.GeneratorSrcDir, "*.cs", SearchOption.AllDirectories)
                .SelectMany(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "AddNormalizedSource" })
                .Select(call => call.ArgumentList.Arguments[0].ToString())
                .ToList();

            Assert.Equal(compared.Order(StringComparer.Ordinal), added.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        }
    }
}
