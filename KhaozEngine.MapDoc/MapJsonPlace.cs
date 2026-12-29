using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KhaozEngine.MapDoc;

/// <summary>Where a check stands in a JSON text. The texts of the place are made for a refusal only.</summary>
internal sealed class MapJsonPlace
{
    readonly List<(string? Name, int Index)> _steps = [];

    /// <summary>The place in the JSON reader's segment format.</summary>
    internal string FieldPath
    {
        get
        {
            string path = "$";
            foreach (var (name, index) in _steps)
                path = name is null ? path + Item(index) : MapDocumentJsonPath.AppendProperty(path, name);
            return path;
        }
    }

    /// <summary>The place as the prose of a refusal shows it, behind the name of the source.</summary>
    internal string Prose
    {
        get
        {
            var text = new StringBuilder();
            foreach (var (name, index) in _steps) text.Append(name is null ? Item(index) : "." + name);
            return text.ToString();
        }
    }

    internal void Enter(string name) => _steps.Add((name, 0));
    internal void Enter(int index) => _steps.Add((null, index));
    internal void Leave() => _steps.RemoveAt(_steps.Count - 1);

    static string Item(int index) => string.Create(CultureInfo.InvariantCulture, $"[{index}]");
}
