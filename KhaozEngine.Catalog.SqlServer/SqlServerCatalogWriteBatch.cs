using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace KhaozEngine.Catalog.SqlServer;

internal sealed partial class SqlServerCatalogWriteBatch : IAsyncDisposable
{
    const int ParameterLimit = 2000;
    readonly SqlCommand _command;
    readonly StringBuilder _sql = new();
    readonly int _sharedParameterCount;
    readonly Action? _verify;

    internal SqlServerCatalogWriteBatch(
        SqlServerCatalogScope scope, SqlParameter[]? sharedParameters = null, Action? verify = null)
    {
        _command = new SqlCommand(string.Empty, scope.Connection, scope.Transaction);
        if (sharedParameters is not null)
        {
            _command.Parameters.AddRange(sharedParameters);
            _sharedParameterCount = sharedParameters.Length;
        }

        _verify = verify;
    }

    internal async Task AddAsync(SqlCommand statement, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_command.Parameters.Count + statement.Parameters.Count > ParameterLimit)
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        var names = new Dictionary<string, string>(statement.Parameters.Count, StringComparer.Ordinal);
        foreach (SqlParameter original in statement.Parameters)
        {
            var parameter = (SqlParameter)((ICloneable)original).Clone();
            parameter.ParameterName = "@catalog_p" + _command.Parameters.Count.ToString(CultureInfo.InvariantCulture);
            names.Add(original.ParameterName, parameter.ParameterName);
            _command.Parameters.Add(parameter);
        }

        _sql.AppendLine(ParameterOrString().Replace(
            statement.CommandText, match => names.GetValueOrDefault(match.Value, match.Value)));
    }

    internal async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_sql.Length == 0)
        {
            return;
        }

        // A statement error must stop the remaining writes, even when SQL Server can continue the batch.
        _command.CommandText = "BEGIN TRY\n" + _sql + "END TRY\nBEGIN CATCH\n    THROW;\nEND CATCH;";
        await _command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _verify?.Invoke();

        for (int i = _command.Parameters.Count - 1; i >= _sharedParameterCount; i--)
        {
            _command.Parameters.RemoveAt(i);
        }

        _sql.Clear();
    }

    public ValueTask DisposeAsync() => _command.DisposeAsync();

    [GeneratedRegex(@"'(?:[^']|'')*'|@@?\w+", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterOrString();
}
