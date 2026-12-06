using FlashCheck.Core.Models;

namespace FlashCheck.Core.Engine;

/// <summary>
/// План прогресса: сопоставляет этапам режима их долю в общем проценте выполнения,
/// чтобы общий прогресс рос монотонно от 0 до 100 %.
/// </summary>
public sealed class ProgressPlan
{
    private readonly (StageKind Stage, double Weight)[] _stages;
    private int _current = -1;

    private ProgressPlan((StageKind Stage, double Weight)[] stages) => _stages = stages;

    public static ProgressPlan Create(DiagnosticMode mode, DiagnosticOptions options) => mode switch
    {
        DiagnosticMode.Quick => new ProgressPlan([
            (StageKind.Preflight, 0.02),
            (StageKind.IdentityCheck, 0.02),
            (StageKind.FileSystemCheck, 0.16),
            (StageKind.Reading, 0.15),
            (StageKind.Writing, 0.40),
            (StageKind.Verifying, 0.15),
            (StageKind.Benchmark, 0.10),
        ]),
        DiagnosticMode.SafeFull => new ProgressPlan([
            (StageKind.Preflight, 0.02),
            (StageKind.IdentityCheck, 0.03),
            (StageKind.Writing, 0.60),
            (StageKind.Verifying, 0.35),
        ]),
        DiagnosticMode.DestructiveFull => new ProgressPlan([
            (StageKind.Preflight, 0.02),
            (StageKind.IdentityCheck, 0.03),
            (StageKind.Writing, 0.50),
            (StageKind.Verifying, 0.40),
            (StageKind.Confirming, 0.05),
        ]),
        DiagnosticMode.Benchmark => new ProgressPlan([
            (StageKind.Preflight, 0.01),
            (StageKind.IdentityCheck, 0.01),
            (StageKind.Writing, options.SeqWriteSeconds + options.StabilitySeconds),
            (StageKind.Benchmark, options.RandomSeconds * 2.0 + options.SeqReadSeconds),
        ]),
        _ => new ProgressPlan([]),
    };

    /// <summary>Входит в этап, если он есть в плане впереди текущего. Этапы вне плана игнорируются.</summary>
    public bool Enter(StageKind stage)
    {
        for (int i = _current + 1; i < _stages.Length; i++)
        {
            if (_stages[i].Stage == stage)
            {
                _current = i;
                return true;
            }
        }
        return false;
    }

    /// <summary>Доля этапа, предшествующая текущему.</summary>
    public double WeightBefore
    {
        get
        {
            double sum = 0;
            for (int i = 0; i < _current; i++) sum += _stages[i].Weight;
            return sum;
        }
    }

    public double CurrentWeight => _current >= 0 && _current < _stages.Length ? _stages[_current].Weight : 0;

    public double LaterWeight
    {
        get
        {
            double sum = 0;
            for (int i = _current + 1; i < _stages.Length; i++) sum += _stages[i].Weight;
            return sum;
        }
    }

    public double TotalWeight
    {
        get
        {
            double sum = 0;
            foreach (var s in _stages) sum += s.Weight;
            return sum;
        }
    }

    public double Overall(double stageFraction) => TotalWeight <= 0 ? 0 : (WeightBefore + CurrentWeight * Math.Clamp(stageFraction, 0, 1)) / TotalWeight;
}
