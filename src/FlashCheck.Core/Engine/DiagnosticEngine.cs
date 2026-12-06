using FlashCheck.Core.Health;
using FlashCheck.Core.Models;
using FlashCheck.Core.Safety;

namespace FlashCheck.Core.Engine;

/// <summary>
/// Диагностическое ядро. Полностью отделено от интерфейса: на входе — запрос с доступом
/// к устройству (Windows-слой или эмулятор), на выходе — SessionResult; ход выполнения
/// публикуется через потокобезопасный RunContext.
/// </summary>
public sealed class DiagnosticEngine
{
    public SessionResult Run(DiagnosticRequest request, RunContext ctx, CancellationToken ct)
    {
        var result = ctx.Result;
        try
        {
            ctx.Stage(StageKind.Preflight, "Проверка правил безопасности");
            var safety = SafetyRules.Evaluate(request.Device, request.Mode);
            if (!safety.Allowed)
            {
                result.Termination = Termination.Blocked;
                result.AbortReason = "операция запрещена: " + string.Join("; ", safety.Reasons);
                foreach (var reason in safety.Reasons) ctx.Log(LogLevel.Error, reason);
                return result;
            }
            foreach (var warning in safety.Warnings) ctx.Log(LogLevel.Warning, warning);

            ctx.Stage(StageKind.IdentityCheck, "Повторная проверка идентичности устройства");
            if (!request.Access.VerifyIdentityUnchanged(request.Device))
            {
                result.Termination = Termination.Blocked;
                result.AbortReason = "устройство изменилось между выбором и запуском: чтобы исключить запись не на тот накопитель, операция заблокирована";
                ctx.Log(LogLevel.Error, result.AbortReason);
                return result;
            }
            result.IdentityReVerified = true;
            ctx.Log(LogLevel.Info, $"устройство подтверждено: {request.Device.DisplayName}; заявленная ёмкость {Formatting.Bytes(request.Device.ReportedCapacityBytes)}");

            switch (request.Mode)
            {
                case DiagnosticMode.Quick:
                    new Strategies.QuickStrategy().Run(request, ctx, ct);
                    break;
                case DiagnosticMode.SafeFull:
                    new Strategies.SafeFullStrategy().Run(request, ctx, ct);
                    break;
                case DiagnosticMode.DestructiveFull:
                    new Strategies.DestructiveFullStrategy().Run(request, ctx, ct);
                    break;
                case DiagnosticMode.Benchmark:
                    new Strategies.BenchmarkStrategy().Run(request, ctx, ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(request), "неизвестный режим диагностики");
            }
        }
        catch (DeviceGoneException e)
        {
            result.Termination = Termination.DeviceRemoved;
            result.AbortReason = e.Message;
            ctx.Log(LogLevel.Error, e.Message);
        }
        catch (OperationCanceledException)
        {
            result.Termination = Termination.Cancelled;
            result.AbortReason = "проверка остановлена пользователем";
            ctx.Log(LogLevel.Warning, result.AbortReason);
        }
        catch (SafetyViolationException e)
        {
            result.Termination = Termination.Blocked;
            result.AbortReason = "операция запрещена: " + e.Message;
            ctx.Log(LogLevel.Error, result.AbortReason);
        }
        catch (Exception e)
        {
            result.Termination = Termination.Error;
            result.AbortReason = $"внутренняя ошибка: {e.GetType().Name}: {e.Message}";
            ctx.Log(LogLevel.Error, result.AbortReason);
        }
        finally
        {
            ctx.Stage(StageKind.Cleanup, "Очистка временных файлов");
            try
            {
                request.Access.CleanupTestFiles();
            }
            catch (Exception e)
            {
                ctx.Log(LogLevel.Warning, "не удалось удалить временные тестовые файлы: " + e.Message);
            }

            result.FinishedUtc = DateTime.UtcNow;
            HealthAssessor.Apply(result, request.Options);
            ctx.MarkFinished(VerdictNames.Short(result.Verdict));
            ctx.Log(result.Verdict switch
            {
                VerdictStatus.Pass => LogLevel.Info,
                VerdictStatus.Warning => LogLevel.Warning,
                _ => LogLevel.Error,
            }, $"итог: {result.VerdictSummary} {string.Join(" ", result.VerdictReasons)}");
        }
        return result;
    }
}

/// <summary>Названия вердиктов и режимов (русский — основной язык интерфейса).</summary>
public static class VerdictNames
{
    public static string Short(VerdictStatus verdict) => verdict switch
    {
        VerdictStatus.Pass => "PASS",
        VerdictStatus.Warning => "WARNING",
        VerdictStatus.Fail => "FAIL",
        VerdictStatus.Fake => "FAKE",
        _ => "INCONCLUSIVE",
    };

    public static string Title(VerdictStatus verdict) => verdict switch
    {
        VerdictStatus.Pass => "PASS — исправен",
        VerdictStatus.Warning => "WARNING — ограниченно пригоден",
        VerdictStatus.Fail => "FAIL — неисправен",
        VerdictStatus.Fake => "FAKE — подозрение на поддельную ёмкость",
        _ => "INCONCLUSIVE — недостаточно данных",
    };

    public static string TitleEnglish(VerdictStatus verdict) => verdict switch
    {
        VerdictStatus.Pass => "PASS — healthy",
        VerdictStatus.Warning => "WARNING — limited usability",
        VerdictStatus.Fail => "FAIL — faulty",
        VerdictStatus.Fake => "FAKE — suspected fake capacity",
        _ => "INCONCLUSIVE — not enough data",
    };

    public static string Mode(DiagnosticMode mode) => mode switch
    {
        DiagnosticMode.Quick => "Быстрая диагностика",
        DiagnosticMode.SafeFull => "Полная безопасная диагностика",
        DiagnosticMode.DestructiveFull => "Полная с уничтожением данных",
        _ => "Тест производительности",
    };

    public static string ModeEnglish(DiagnosticMode mode) => mode switch
    {
        DiagnosticMode.Quick => "Quick diagnostics",
        DiagnosticMode.SafeFull => "Full safe diagnostics",
        DiagnosticMode.DestructiveFull => "Full (erases all data)",
        _ => "Performance benchmark",
    };
}
