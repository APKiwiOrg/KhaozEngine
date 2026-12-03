using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    internal sealed class UnmodeledStatementException(int offset) : Exception($"Unmodeled Metal syntax at offset {offset}.");

    readonly HashSet<string> _types = [];
    static readonly Regex Declaration = new(@"\G(?:(?:thread|const|constant)\s+)*(?<type>\w+)\s+(?<name>[A-Za-z_]\w*)\s*");
    static readonly Regex BuiltinType = new(@"^(?:bool|u?(?:char|short|int|long)|half|float|double)(?:[2-4](?:x[2-4])?)?$");
    static readonly Regex Token = new(@"\G(?:[A-Za-z_]\w*|(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?[\w]*|::|->|\+\+|--|&&|\|\||<<|>>|[+*/%&|^!=<>-]=|[^\s])");
    static readonly HashSet<string> ControlWords =
    [
        "if", "else", "for", "while", "do", "switch", "case", "default", "break", "continue", "return",
        "goto", "discard_fragment", "discard", "throw", "try", "catch", "asm", "co_return", "co_yield",
        "co_await", "sizeof", "alignof", "decltype", "noexcept",
    ];

    int ForHeaderEnd(int open)
    {
        int end = MatchingParenthesis(open);
        int first = _source.IndexOf(';', open, end - open);
        int second = first < 0 ? -1 : _source.IndexOf(';', first + 1, end - first - 1);
        if (second < 0) throw new UnmodeledStatementException(open);
        ValidateSimpleStatement(open + 1, first + 1, Exit.Next);
        if (SkipSpace(first + 1) < second) ValidateExpression(first + 1, second);
        if (SkipSpace(second + 1) < end - 1) ValidateExpression(second + 1, end - 1);
        return end;
    }

    int ConditionEnd(int open)
    {
        if (open >= _source.Length || _source[open] != '(') throw new UnmodeledStatementException(open);
        int end = MatchingParenthesis(open);
        ValidateExpression(open + 1, end - 1);
        return end;
    }

    (int End, int Expression, Exit Exit) SimpleStatement(int start)
    {
        Exit exit = WordAt(start, "break") ? Exit.Break : WordAt(start, "continue") ? Exit.Continue
            : WordAt(start, "return") ? Exit.Return : Exit.Next;
        int expression = exit switch
        {
            Exit.Break => start + 5,
            Exit.Continue => start + 8,
            Exit.Return => start + 6,
            _ => start,
        };
        if (exit == Exit.Next)
        {
            var first = Token.Match(_source, start);
            if (!first.Success || ControlWords.Contains(first.Value)) throw new UnmodeledStatementException(start);
        }
        int semicolon = _source.IndexOf(';', expression);
        if (semicolon < 0) throw new UnmodeledStatementException(expression);
        int end = semicolon + 1;
        ValidateSimpleStatement(expression, end, exit);
        return (end, expression, exit);
    }

    void ValidateSimpleStatement(int start, int end, Exit exit)
    {
        if (end <= start || _source[end - 1] != ';') throw new UnmodeledStatementException(start);
        int at = SkipSpace(start);
        if (at == end - 1) return;
        if (exit is Exit.Break or Exit.Continue) throw new UnmodeledStatementException(at);
        if (exit == Exit.Next)
        {
            var declaration = Declaration.Match(_source, at);
            if (declaration.Success && (_types.Contains(declaration.Groups["type"].Value)
                || BuiltinType.IsMatch(declaration.Groups["type"].Value)))
            {
                at += declaration.Length;
                if (at == end - 1) return;
                if (_source[at] == '=') at = SkipSpace(at + 1);
                else if (_source[at] != '{') throw new UnmodeledStatementException(at);
            }
        }
        ValidateExpression(at, end - 1);
    }

    void ValidateExpression(int start, int end)
    {
        var groups = new Stack<(char Close, bool MayBeEmpty, int Questions)>();
        bool needsOperand = true;
        int questions = 0;
        for (int at = SkipSpace(start); at < end;)
        {
            var token = Token.Match(_source, at);
            if (!token.Success || at + token.Length > end) throw new UnmodeledStatementException(at);
            string value = token.Value;
            at = SkipSpace(at + token.Length);
            if (value is "(" or "[" or "{")
            {
                if ((value == "[" && needsOperand) || (value == "{" && !needsOperand))
                    throw new UnmodeledStatementException(token.Index);
                char close = value == "(" ? ')' : value == "[" ? ']' : '}';
                groups.Push((close, at < end && _source[at] == close && (!needsOperand || value == "{"), questions));
                needsOperand = true;
                questions = 0;
            }
            else if (value is ")" or "]" or "}")
            {
                if (!groups.TryPop(out var group) || group.Close != value[0] || questions != 0
                    || (needsOperand && !group.MayBeEmpty)) throw new UnmodeledStatementException(token.Index);
                needsOperand = false;
                questions = group.Questions;
            }
            else if (char.IsLetterOrDigit(value[0]) || value[0] == '_' || (value[0] == '.' && value.Length > 1))
            {
                if (!needsOperand || ControlWords.Contains(value)) throw new UnmodeledStatementException(token.Index);
                needsOperand = false;
            }
            else if (value is "++" or "--") continue;
            else if (needsOperand)
            {
                if (value is not ("!" or "~" or "+" or "-" or "*" or "&")) throw new UnmodeledStatementException(token.Index);
            }
            else
            {
                if (value == "?") questions++;
                else if (value == ":" && questions > 0) questions--;
                else if (value is not ("+" or "-" or "*" or "/" or "%" or "|" or "&" or "^" or "&&" or "||"
                    or "=" or "==" or "!=" or "<" or ">" or "<=" or ">=" or "<<" or ">>" or "+=" or "-=" or "*="
                    or "/=" or "%=" or "&=" or "|=" or "^=" or "," or "." or "->" or "::"))
                    throw new UnmodeledStatementException(token.Index);
                needsOperand = true;
            }
        }
        if (needsOperand || groups.Count != 0 || questions != 0) throw new UnmodeledStatementException(end);
    }
}
