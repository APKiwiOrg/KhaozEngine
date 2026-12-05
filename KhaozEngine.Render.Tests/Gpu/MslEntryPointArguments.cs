using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>One emitted entry-point argument: which Metal index space it landed in, at what index, and the
    /// name the cross-compiler gave it.</summary>
    /// <param name="Space">The Metal index space, one of <c>buffer</c>, <c>texture</c> or <c>sampler</c>.</param>
    /// <param name="Index">The index the cross-compiler chose within that space.</param>
    /// <param name="Name">The declared argument name, which for an unnamed resource is SPIRV-Cross's
    /// <c>_&lt;id&gt;</c>.</param>
    public readonly record struct EmittedArgument(string Space, int Index, string Name);

    /// <summary>Parses the resource arguments declared on a Metal shader entry point.</summary>
    public static class MslEntryPointArguments
    {
        static readonly Regex ResourceAttribute = new(
            @"\[\s*\[\s*(?<space>buffer|texture|sampler)\s*\(\s*(?<index>[0-9]+)\s*\)\s*\]\s*\]");

        // Counts any attribute group holding a binding, so a form the parser does not read fails the census.
        static readonly Regex AnyResourceBinding = new(
            @"\[\s*\[[^\]]*?\b(?:buffer|texture|sampler)\s*\(\s*[0-9]+\s*\)[^\]]*\]\s*\]");

        internal static EmittedArgument[] ParseBundled(GpuShaderStageCode code, string keyword)
        {
            string signature = $@"(?m)^\s*(?:\[\[\s*{keyword}\s*\]\]|{keyword})\s+\w+\s+{Regex.Escape(code.EntryPoint)}\s*\(";
            Match entryPoint = Regex.Match(code.Msl, signature);
            Assert.True(entryPoint.Success, $"Missing MSL {keyword} entry point {code.EntryPoint}.");

            var arguments = Parse(code.Msl, entryPoint.Value);
            Assert.Equal(AnyResourceBinding.Matches(code.Msl).Count, arguments.Count);
            return arguments.Select(argument => argument with { Name = Regex.Replace(argument.Name, @"_\d+$", "") })
                .OrderBy(argument => argument.Name, StringComparer.Ordinal).ToArray();
        }

        /// <summary>The entry point's resource arguments, in declaration order.</summary>
        /// <param name="msl">The emitted MSL for one stage.</param>
        /// <param name="entryKeyword">The keyword that opens the entry point: <c>vertex </c>, <c>fragment </c>
        /// or <c>kernel </c>.</param>
        public static List<EmittedArgument> Parse(string msl, string entryKeyword)
        {
            var arguments = new List<EmittedArgument>();
            int start = msl.IndexOf(entryKeyword, StringComparison.Ordinal);
            if (start < 0) return arguments;
            int open = msl.IndexOf('(', start);
            if (open < 0) return arguments;

            int close = -1, depth = 0;
            for (int i = open; i < msl.Length; i++)
            {
                if (msl[i] == '(') depth++;
                else if (msl[i] == ')' && --depth == 0) { close = i; break; }
            }
            if (close < 0) return arguments;

            foreach (string raw in msl.Substring(open + 1, close - open - 1).Split(','))
            {
                string argument = raw.Trim();
                Match attribute = ResourceAttribute.Match(argument);
                if (!attribute.Success || !int.TryParse(attribute.Groups["index"].Value, out int index)) continue;

                // MSL uses both pointer and reference declarators in resource arguments.
                string declaration = argument[..attribute.Index].TrimEnd();
                int split = declaration.LastIndexOfAny(new[] { ' ', '\t', '\r', '\n', '&', '*' });
                arguments.Add(new EmittedArgument(attribute.Groups["space"].Value, index, declaration[(split + 1)..]));
            }
            return arguments;
        }

        /// <summary>The SPIR-V id an argument name carries, for the id-keyed join. SPIRV-Cross names an unnamed
        /// variable <c>_&lt;id&gt;</c>, so an argument named <c>_70</c> is variable 70 IN THAT STAGE'S MODULE.
        /// Returns false for any other name shape, which is what a named resource would produce.</summary>
        public static bool TryReadId(string argumentName, out uint id)
        {
            id = 0;
            if (argumentName.Length < 2 || argumentName[0] != '_') return false;
            return uint.TryParse(argumentName.AsSpan(1), out id);
        }
    }
}
