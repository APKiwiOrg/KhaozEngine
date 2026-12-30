using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Microsoft.Extensions.DependencyInjection;

namespace KhaozEngine.Tests.MapEditTool;

/// <summary>Gives each MCP request its own timeout, which only names a request that hangs.</summary>
internal static class McpWire
{
    internal static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(60);

    internal static Task<McpAdapterTests.McpHarness> StartAsync(Action<IMcpServerBuilder>? configure = null) =>
        Run("server start", token => McpAdapterTests.McpHarness.StartAsync(token, configure));

    internal static Task<McpAdapterTests.McpHarness> StartAsync(string nativePolicyPath) => Run("server start", token => McpAdapterTests.McpHarness.StartAsync(token, nativePolicyPath));

    internal static Task<CallToolResult> CallAsync(this McpClient client, string name, IReadOnlyDictionary<string, object?> arguments) =>
        Run(name, async token => await client.CallToolAsync(name, arguments, cancellationToken: token));

    internal static Task<IList<McpClientTool>> ListAsync(this McpClient client) =>
        Run("tools/list", async token => await client.ListToolsAsync(cancellationToken: token));

    static async Task<T> Run<T>(string name, Func<CancellationToken, Task<T>> request)
    {
        using var timeout = new CancellationTokenSource(CallTimeout);
        try
        {
            return await request(timeout.Token);
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"MCP request '{name}' did not finish within {CallTimeout.TotalSeconds:0} s.", error);
        }
    }
}
