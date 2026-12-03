using System.Linq;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class TemporalMetalReadFlow
{
    (int Next, Path[] Paths) WalkSwitch(int start, Scope? slow)
    {
        int condition = SkipSpace(start + "switch".Length);
        int body = SkipSpace(ConditionEnd(condition));
        var block = _scopes.Find(scope => scope.Start == body) ?? throw new UnmodeledStatementException(body);
        Path[] paths = [];
        bool hasDefault = false;
        for (int at = SkipSpace(body + 1); at < block.End;)
        {
            if (WordAt(at, "case") || WordAt(at, "default"))
            {
                bool fallback = WordAt(at, "default");
                int value = SkipSpace(at + (fallback ? 7 : 4));
                int colon = fallback ? value : CaseColon(value, block.End);
                if (colon >= block.End || _source[colon] != ':' || (fallback && hasDefault))
                    throw new UnmodeledStatementException(value);
                hasDefault |= fallback;
                paths = paths.Append(default).Distinct().ToArray();
                at = SkipSpace(colon + 1);
            }
            else
            {
                var (next, statement) = WalkStatement(at, slow);
                if (next <= at || next > block.End) throw new UnmodeledStatementException(at);
                paths = Compose(paths, statement);
                at = SkipSpace(next);
            }
        }

        if (!hasDefault) paths = [.. paths, default];
        var exits = paths.Select(path => path.Exit == Exit.Break ? new Path(path.Reads) : path).ToArray();
        var selector = ExpressionReads(condition, body).Select(count => new Path(count)).ToArray();
        return (block.End + 1, Compose(selector, exits));
    }

    int CaseColon(int value, int limit)
    {
        int questions = 0;
        for (int at = value; at < limit; at++)
        {
            char ch = _source[at];
            if (ch is '(' or '[') at = GroupEnd(at, limit) - 1;
            else if (ch == '?') questions++;
            else if (ch == ':')
            {
                if (at + 1 < limit && _source[at + 1] == ':') at++;
                else if (questions > 0) questions--;
                else
                {
                    ValidateExpression(value, at);
                    return at;
                }
            }
            else if (ch is ';' or '{' or '}') break;
        }
        throw new UnmodeledStatementException(value);
    }
}
