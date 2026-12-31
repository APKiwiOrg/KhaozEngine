using System;

namespace KhaozEngine.Render2D.Internal;

internal interface IFrameTheme : IDisposable
{
    void Prepare(int width, int height, double milliseconds, float defaultScale, float points, float design);
}
