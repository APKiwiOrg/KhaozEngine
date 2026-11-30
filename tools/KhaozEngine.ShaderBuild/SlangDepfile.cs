using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KhaozEngine.ShaderBuild;

internal static class SlangDepfile
{
    // A single-output slangc invocation emits one Make rule with backslash escapes and doubled dollars.
    // https://github.com/shader-slang/slang/blob/v2026.23/source/slang/slang-emit-dependency-file.cpp
    public static IReadOnlyList<string>? Read(string path)
    {
        if (!File.Exists(path))
            return null;
        var text = File.ReadAllText(path);
        if (!text.EndsWith('\n'))
            return null;
        var line = text.AsSpan(0, text.Length - 1).TrimEnd('\r');
        var dependencies = new List<string>();
        var token = new StringBuilder();
        var afterTarget = false;
        for (var i = 0; i < line.Length; i++)
        {
            var character = line[i];
            switch (character)
            {
                case '\\' or '$':
                    if (++i >= line.Length || !IsEscape(character, line[i]))
                        return null;
                    token.Append(line[i]);
                    break;
                case ':' when !afterTarget && token.Length > 0:
                    afterTarget = true;
                    token.Clear();
                    break;
                case ' ' when afterTarget:
                    AddDependency(dependencies, token);
                    break;
                case ' ' or ':' or '\r' or '\n' or '\0':
                    return null;
                default:
                    token.Append(character);
                    break;
            }
        }
        AddDependency(dependencies, token);
        return afterTarget && dependencies.Count != 0 ? dependencies : null;
    }

    private static bool IsEscape(char escape, char next) =>
        escape == '$' ? next == '$' : next is ' ' or ':' or '#' or '[' or ']' or '\\';

    private static void AddDependency(List<string> dependencies, StringBuilder token)
    {
        if (token.Length == 0)
            return;
        dependencies.Add(token.ToString());
        token.Clear();
    }
}
