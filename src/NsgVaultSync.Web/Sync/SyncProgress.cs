using NsgVaultSync.Web.Data;

namespace NsgVaultSync.Web.Sync;

public enum StepState
{
    Pending,
    Running,
    Done,
    Skipped,
    Warning,
    Failed,
}

/// <summary>One step of a run as the page shows it.</summary>
public sealed class StepProgress(string key, string label)
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public StepState State { get; set; }
    public string? Detail { get; set; }
}

/// <summary>Where a run is, for the page that polls it. Only numbers and words: never a secret, never content of a vault.</summary>
public sealed class SyncProgress
{
    private readonly Lock _gate = new();

    public SyncProgress(int runId)
    {
        RunId = runId;
        Steps =
        [
            new("source", "Bei Bitwarden anmelden"),
            new("fetch", "Tresor entsperren und abrufen"),
            new("archive", "Sicherung ablegen"),
            new("copy", "Arbeitskopie im Speicher anlegen"),
            new("reserve", "Bei der Reserve anmelden"),
            new("check", "Prüfen"),
            new("clear", "Reserve leeren"),
            new("import", "In die Reserve übernehmen"),
            new("verify", "Ergebnis vergleichen"),
            new("cleanup", "Aufräumen"),
        ];
    }

    public int RunId { get; }
    public IReadOnlyList<StepProgress> Steps { get; }
    public bool Finished { get; private set; }
    public SyncOutcome Outcome { get; private set; } = SyncOutcome.Running;
    public string? Message { get; private set; }
    public IReadOnlyList<string> Questions { get; private set; } = [];

    /// <summary>The run came to the step that clears the reserve.</summary>
    public bool ReserveTouched
    {
        get
        {
            lock (_gate) return Steps.First(s => s.Key == "clear").State is not (StepState.Pending or StepState.Skipped);
        }
    }

    public void Start(string key, string? detail = null) => Set(key, StepState.Running, detail);

    public void Done(string key, string? detail = null) => Set(key, StepState.Done, detail);

    public void Set(string key, StepState state, string? detail = null)
    {
        lock (_gate)
        {
            var step = Steps.First(s => s.Key == key);
            step.State = state;
            if (detail is not null) step.Detail = detail;
        }
    }

    /// <summary>The step that runs now becomes failed; the ones after it are skipped.</summary>
    public void Fail(string message) => Finish(SyncOutcome.Failed, message, []);

    public void Finish(SyncOutcome outcome, string message, IReadOnlyList<string> questions)
    {
        lock (_gate)
        {
            foreach (var step in Steps.Where(s => s.Key != "cleanup"))
            {
                if (step.State == StepState.Running) step.State = outcome is SyncOutcome.Failed ? StepState.Failed : outcome is SyncOutcome.Stopped ? StepState.Warning : StepState.Done;
                else if (step.State == StepState.Pending) step.State = StepState.Skipped;
            }

            Outcome = outcome;
            Message = message;
            Questions = questions;
            Finished = true;
        }
    }

    public object Snapshot()
    {
        lock (_gate)
        {
            return new
            {
                runId = RunId,
                finished = Finished,
                outcome = Outcome.ToString(),
                message = Message,
                questions = Questions,
                steps = Steps.Select(s => new { key = s.Key, label = s.Label, state = s.State.ToString(), detail = s.Detail }).ToList(),
            };
        }
    }
}
