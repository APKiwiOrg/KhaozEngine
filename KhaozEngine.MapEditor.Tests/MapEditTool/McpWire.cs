using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
    static readonly ConditionalWeakTable<McpClient, string> Stalled = new();

    /// <summary>Whether a request of this client ran into its timeout.</summary>
    internal static bool HasStalled(McpClient client) => Stalled.TryGetValue(client, out _);

    internal static Task<McpAdapterTests.McpHarness> StartAsync(Action<IMcpServerBuilder>? configure = null) =>
        Run("server start", token => McpAdapterTests.McpHarness.StartAsync(token, configure));

    internal static Task<McpAdapterTests.McpHarness> StartAsync(string nativePolicyPath) => Run("server start", token => McpAdapterTests.McpHarness.StartAsync(token, nativePolicyPath));

    internal static Task<CallToolResult> CallAsync(this McpClient client, string name, IReadOnlyDictionary<string, object?> arguments) =>
        Run(name, async token => await client.CallToolAsync(name, arguments, cancellationToken: token), client);

    internal static Task<IList<McpClientTool>> ListAsync(this McpClient client) =>
        Run("tools/list", async token => await client.ListToolsAsync(cancellationToken: token), client);

    static async Task<T> Run<T>(string name, Func<CancellationToken, Task<T>> request, McpClient? client = null)
    {
        using var timeout = new CancellationTokenSource(CallTimeout);
        try
        {
            return await request(timeout.Token);
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested)
        {
            if (client is not null) Stalled.AddOrUpdate(client, name);
            throw new TimeoutException($"MCP request '{name}' did not finish within {CallTimeout.TotalSeconds:0} s.", error);
        }
    }
}
