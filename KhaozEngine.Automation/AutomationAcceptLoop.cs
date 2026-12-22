using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Automation
{
    /// <summary>
    /// Runs the listener's accept boundary. Interrupted accepts resume only while running, shutdown is quiet,
    /// and every terminal path signals completion without changing established clients' independent lifetimes.
    /// </summary>
    sealed class AutomationAcceptLoop(
        TcpListener listener, Func<TcpListener, CancellationToken, ValueTask<TcpClient>> accept, CancellationToken stopping,
        Action<TcpClient> startClient, Action<string, Exception?> report)
    {
        readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Completion => _completion.Task;

        internal void Run()
        {
            try
            {
                while (!stopping.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        // On macOS 27.3 TcpListener.Stop can hang while a thread blocks inside AcceptTcpClient.
                        client = accept(listener, stopping).AsTask().GetAwaiter().GetResult();
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.Interrupted)
                    {
                        if (stopping.IsCancellationRequested) return;
                        continue;
                    }
                    startClient(client);
                }
            }
            catch (Exception ex)
            {
                if (!stopping.IsCancellationRequested)
                    report("automation: the accept loop stopped, so the endpoint is gone for the rest of this run", ex);
            }
            finally
            {
                _completion.TrySetResult();
            }
        }
    }
}
