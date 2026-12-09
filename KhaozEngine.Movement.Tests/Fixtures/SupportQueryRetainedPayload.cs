using System;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

internal sealed class SupportQueryRetainedPayload : IDisposable
{
    const int Keys = 3;
    const int Bytes = 192;
    bool _released;

    internal SupportQueryRetainedPayload() =>
        SupportQueryDiagnostics.ProofReuseRetention(Keys, Bytes, Keys, Bytes);

    public void Dispose()
    {
        if (_released) return;
        _released = true;
        SupportQueryDiagnostics.ProofReuseRetention(-Keys, -Bytes, 0, 0);
    }
}
