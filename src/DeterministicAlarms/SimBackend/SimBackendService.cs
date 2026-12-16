namespace OpcPlc.DeterministicAlarms.SimBackend;

using System;
using System.Collections.Generic;
using OpcPlc.DeterministicAlarms.Configuration;
using static OpcPlc.DeterministicAlarms.SimBackend.SimSourceNodeBackend;

public class SimBackendService
{
    private readonly object _lock = new object();
    private readonly TimeService _timeService;
    public Dictionary<string, SimSourceNodeBackend> SourceNodes = new Dictionary<string, SimSourceNodeBackend>();

    public SimBackendService()
        : this(new TimeService())
    {
    }

    public SimBackendService(TimeService timeService)
    {
        _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
    }

    /// <summary>
    /// The simulation clock, shared with the script engine that drives the alarms.
    /// </summary>
    public DateTime UtcNow() => _timeService.UtcNow();

    public SimSourceNodeBackend CreateSourceNodeBackend(string name, List<Alarm> alarms, AlarmChangedEventHandler alarmChangeCallback)
    {
        SimSourceNodeBackend simSourceNodeBackend;

        lock (_lock)
        {
            simSourceNodeBackend = new SimSourceNodeBackend
            {
                Name = name,
                OnAlarmChanged = alarmChangeCallback,
                TimeService = _timeService,
            };

            simSourceNodeBackend.CreateAlarms(alarms);

            SourceNodes[name] = simSourceNodeBackend;
        }

        return simSourceNodeBackend;
    }
}
