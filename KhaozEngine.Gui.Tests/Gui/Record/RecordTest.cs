using System;
using System.Globalization;

namespace KhaozEngine.Tests.Gui;

/// <summary>A test of the record. It runs in the same language on every computer.</summary>
public abstract class RecordTest : IDisposable
{
    private readonly CultureInfo _numbers = CultureInfo.CurrentCulture, _texts = CultureInfo.CurrentUICulture;

    protected RecordTest() => CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _numbers;
        CultureInfo.CurrentUICulture = _texts;
        GC.SuppressFinalize(this);
    }
}
