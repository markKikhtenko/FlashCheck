using System.IO;
using System.Windows;
using System.Windows.Threading;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.App.Services;

/// <summary>
/// Запуск сеанса диагностики в фоновом потоке. Интерфейс опрашивает снимок RunContext
/// через DispatcherTimer — потоки никогда не пересекаются.
/// </summary>
public sealed class SessionRunner : IDisposable
{
    private readonly DiagnosticEngine _engine = new();
    private readonly DispatcherTimer _timer;
    private readonly SynchronizationContext? _ui;
    private CancellationTokenSource? _cancellation;
    private Thread? _worker;

    public event Action<RunSnapshot>? Snapshot;
    public event Action<SessionResult>? Finished;

    public RunContext? Context { get; private set; }
    public bool IsRunning { get; private set; }

    public SessionRunner()
    {
        _ui = SynchronizationContext.Current;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(160),
        };
        _timer.Tick += (_, _) => Publish();
    }

    public void Start(DiagnosticRequest request)
    {
        if (IsRunning) return;
        var context = new RunContext(request);
        Context = context;
        IsRunning = true;
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;

        _worker = new Thread(() =>
        {
            SessionResult result;
            try
            {
                result = _engine.Run(request, context, token);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Двойная страховка: движок сам преобразует ошибки, но не полагаемся на это.
                result = context.Result;
                result.Termination = Termination.Error;
                result.AbortReason = "внутренняя ошибка: " + e.Message;
                result.FinishedUtc = DateTime.UtcNow;
            }
            IsRunning = false;
            _ui?.Post(_ => { Publish(); _timer.Stop(); Finished?.Invoke(result); }, null);
        })
        { IsBackground = true, Name = "FlashCheck-Diagnostic" };
        _timer.Start();
        _worker.Start();
    }

    /// <summary>Безопасная остановка: движок завершает текущую операцию и фиксирует результат.</summary>
    public void Stop()
    {
        try { _cancellation?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void Publish()
    {
        var context = Context;
        if (context is null) return;
        try
        {
            Snapshot?.Invoke(context.Snapshot());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        try { _cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        try { _cancellation?.Dispose(); } catch (ObjectDisposedException) { }
        _worker?.Join(500);
    }
}
