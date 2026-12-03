namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>Supplies the raw removal HRESULT and propagates reason-query faults to the device-loss latch.</summary>
    internal interface ID3D11RemovedReason
    {
        int GetDeviceRemovedReason();
    }
}
