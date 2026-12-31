using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace KhaozEngine.MapEdit.Tools;

/// <summary>The single composition path shared by the real stdio host and the in-process integration test, so
/// both wire up the same services and the same tool set. <see cref="AddMapEditServices"/> registers the stateful
/// singletons the tool classes are constructed against, and <see cref="WithMapEditTools"/> registers the tool
/// classes themselves. Keeping the tool list in one place means the host and the tests can never drift apart on
/// which verbs the server exposes.</summary>
public static class McpBootstrap
{
    /// <summary>Registers the session and the query, water, mutation, and render services as singletons. The tool classes
    /// take these through their constructors, so the MCP server resolves one shared session for the whole
    /// process.</summary>
    public static IServiceCollection AddMapEditServices(this IServiceCollection services)
    {
        services.AddSingleton(provider => new MapEditSession { NativeRenderHost = provider.GetService<IMapNativeRenderHost>() });
        services.AddSingleton<QueryService>();
        services.AddSingleton<WaterService>();
        services.AddSingleton<MutationService>();
        services.AddSingleton<RenderService>();
        services.AddSingleton<PrefabService>();
        return services;
    }

    /// <summary>The MCP defaults plus MapDoc's closed vector converter, so a native support answer's normal crosses the
    /// wire as x, y and z rather than an empty object. No other query result carries a vector.</summary>
    internal static JsonSerializerOptions QueryToolOptions { get; } = CreateQueryToolOptions();

    static JsonSerializerOptions CreateQueryToolOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        options.Converters.Add(new MapNativeVector3Converter());
        return options;
    }

    /// <summary>Registers the document, query, mutation, and render tool classes on the MCP server builder, so both
    /// the host and the tests pick up the same verb set from this one call.</summary>
    public static IMcpServerBuilder WithMapEditTools(this IMcpServerBuilder builder)
    {
        builder.WithTools<DocumentTools>();
        builder.WithTools<QueryTools>(QueryToolOptions);
        builder.WithTools<MutationTools>();
        builder.WithTools<RenderTools>();
        builder.WithTools<PrefabTools>(MapPrefabJson.ToolOptions);
        builder.WithTools<InteriorTools>(MapPrefabJson.ToolOptions);
        builder.WithTools<MarkerTools>(MapPrefabJson.ToolOptions);
        builder.WithTools<FoliageTools>(FoliageWire.ToolOptions);
        return builder;
    }
}
