using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    ReadCount[] ExpressionReads(int start, int end)
    {
        if (start >= end) return [default];
        var groups = new List<(int Open, int End)>();
        var operators = new List<(int At, string Token)>();
        for (int i = start; i < end; i++)
        {
            char ch = _source[i];
            if (ch is '(' or '[' or '{')
            {
                int next = GroupEnd(i, end);
                groups.Add((i, next));
                i = next - 1;
            }
            else if (ch is ',' or '?') operators.Add((i, ch.ToString()));
            else if (ch == ':' && (i == start || _source[i - 1] != ':') && (i + 1 == end || _source[i + 1] != ':'))
                operators.Add((i, ":"));
            else if ((ch is '&' or '|') && i + 1 < end && _source[i + 1] == ch)
                operators.Add((i++, new string(ch, 2)));
        }

        int ternaries = 0;
        foreach (var op in operators)
        {
            if (op.Token == "?") ternaries++;
            else if (op.Token == ":" && ternaries > 0) ternaries--;
            else if (op.Token == "," && ternaries == 0)
                return Add(ExpressionReads(start, op.At), ExpressionReads(op.At + 1, end));
        }

        int test = operators.FindIndex(op => op.Token == "?");
        if (test >= 0)
        {
            int question = operators[test].At;
            int nested = 0;
            foreach (var (at, token) in operators.Skip(test + 1))
            {
                if (token == "?") nested++;
                else if (token == ":" && nested-- == 0)
                {
                    var truth = ConstantTruth(start, question);
                    ReadCount[] yes = truth != false ? ExpressionReads(question + 1, at) : [];
                    ReadCount[] no = truth != true ? ExpressionReads(at + 1, end) : [];
                    return Add(ExpressionReads(start, question), yes.Concat(no).Distinct().ToArray());
                }
            }
        }

        foreach (string token in new[] { "||", "&&" })
        {
            var split = operators.FirstOrDefault(op => op.Token == token);
            if (split.Token == null) continue;
            bool? truth = ConstantTruth(start, split.At);
            bool shortCircuit = token == "||";
            ReadCount[] left = ExpressionReads(start, split.At);
            if (truth == shortCircuit) return left;
            ReadCount[] right = ExpressionReads(split.At + 2, end);
            return Add(left, truth.HasValue ? right : [default, .. right]);
        }

        ReadCount[] reads = [default];
        foreach (var (open, close) in groups)
        {
            reads = Add(reads, ExpressionReads(open + 1, close - 1));
            if (_source[open] == '(' && open > start) reads = Add(reads, InvocationReads(start, open));
        }
        return reads;
    }

    int GroupEnd(int open, int limit)
    {
        char start = _source[open];
        if (start == '(') return Math.Min(MatchingParenthesis(open), limit);
        if (start == '{') return Math.Min((_scopes.Find(scope => scope.Start == open)?.End ?? limit - 1) + 1, limit);
        int depth = 1;
        for (int at = open + 1; at < limit; at++)
        {
            if (_source[at] == '[') depth++;
            if (_source[at] == ']' && --depth == 0) return at + 1;
        }
        return limit;
    }

    ReadCount[] InvocationReads(int lowerBound, int open)
    {
        int end = open;
        while (end > lowerBound && char.IsWhiteSpace(_source[end - 1])) end--;
        int start = end;
        while (start > lowerBound && (char.IsLetterOrDigit(_source[start - 1]) || _source[start - 1] == '_')) start--;
        if (start == end) return [default];

        string name = _source[start..end];
        int receiver = start;
        while (receiver > 0 && char.IsWhiteSpace(_source[receiver - 1])) receiver--;
        if (receiver > 0 && _source[receiver - 1] == '.')
            return name switch
            {
                "read" => [new(1, 0, 0, false)],
                "gather" => [new(0, 1, 0, false)],
                "sample" or "gather_compare" or "sample_compare" => [new(0, 0, 1, false)],
                "get_width" or "get_height" => [default],
                _ => throw new UnmodeledStatementException(start),
            };
        if (_helpers.TryGetValue(name, out var helper)) return Footprints(helper);
        if (BuiltinType.IsMatch(name) || _types.Contains(name) || name is "abs" or "all" or "any" or "ceil"
            or "clamp" or "component" or "dot" or "floor" or "fma" or "fmod" or "length" or "level" or "max"
            or "min" or "mix" or "round" or "sign" or "sin" or "sqrt" or "step" or "trunc") return [default];
        throw new UnmodeledStatementException(start);
    }
}
