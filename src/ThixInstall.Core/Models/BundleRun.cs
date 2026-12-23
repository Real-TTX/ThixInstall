using ThixInstall.Shared;

namespace ThixInstall.Core.Models;

/// <summary>
/// The run of a bundle: its steps as they are now, and the open ones in the order they run. The window reads it, only
/// BundleService changes it (a step can be asked for again while the others run).
/// </summary>
public sealed class BundleRun
{
    private readonly object _gate = new();
    private readonly IReadOnlyList<JobRecord> _plan;
    private readonly JobRecord[] _steps;
    private readonly List<int> _open;

    internal BundleRun(BundleTicket ticket, BundleDto bundle, IReadOnlyList<JobRecord> plan)
    {
        Ticket = ticket;
        Bundle = bundle;
        _plan = plan;
        _steps = plan.ToArray();
        _open = Enumerable.Range(0, plan.Count).ToList();
    }

    public BundleTicket Ticket { get; }

    public BundleDto Bundle { get; }

    public IReadOnlyList<JobRecord> Steps
    {
        get
        {
            lock (_gate)
            {
                return _steps.ToArray();
            }
        }
    }

    /// <summary>A step still has to run (also one that was asked for again).</summary>
    public bool HasOpenSteps
    {
        get
        {
            lock (_gate)
            {
                return _open.Count > 0;
            }
        }
    }

    /// <summary>ThixInstall itself was installed and connected (the last step of a bundle "with ThixInstall").</summary>
    public bool IsAgentInstalled => Steps is [.., { State: ActionState.Succeeded } last] && IsAgentStep(last);

    internal static bool IsAgentStep(JobRecord step) => step.Package is null && step.Script is null;

    /// <summary>The next open step; it leaves the queue.</summary>
    internal int? TakeNext()
    {
        lock (_gate)
        {
            if (_open.Count == 0)
            {
                return null;
            }

            var index = _open[0];
            _open.RemoveAt(0);
            return index;
        }
    }

    internal void Set(int index, JobRecord step)
    {
        lock (_gate)
        {
            _steps[index] = step;
        }
    }

    /// <summary>A failed step as it was planned, behind the open ones; ThixInstall itself stays the last one. Null = it did not fail.</summary>
    internal JobRecord? Reopen(int index)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _steps.Length || _steps[index].State != ActionState.Failed)
            {
                return null;
            }

            _steps[index] = _plan[index];
            var agent = _open.FindIndex(open => IsAgentStep(_plan[open]));
            _open.Insert(agent >= 0 ? agent : _open.Count, index);
            return _steps[index];
        }
    }
}
