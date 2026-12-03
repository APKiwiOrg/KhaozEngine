using System;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Showcase;

internal sealed class ShowcasePhysicsBackend
{
    internal static ShowcasePhysicsBackend Default { get; } = new(useJolt: false);

    private readonly bool _useJolt;

    private ShowcasePhysicsBackend(bool useJolt) => _useJolt = useJolt;

    internal static ShowcasePhysicsBackend Parse(string[] args)
    {
        int option = Array.IndexOf(args, "--physics");
        if (option < 0)
            return Default;

        if (option == args.Length - 1 || Array.IndexOf(args, "--physics", option + 1) >= 0)
            throw new ArgumentException("Specify --physics bepu or --physics jolt once.", nameof(args));

        return args[option + 1] switch
        {
            "bepu" => Default,
            "jolt" => new ShowcasePhysicsBackend(useJolt: true),
            _ => throw new ArgumentException("The --physics value must be bepu or jolt.", nameof(args)),
        };
    }

    internal IPhysicsWorld CreateWorld()
        => _useJolt ? JoltPhysicsWorld.Create(JoltWorldOptions.Default) : new BepuPhysicsWorld();
}
