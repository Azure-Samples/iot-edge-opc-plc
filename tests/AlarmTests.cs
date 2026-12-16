namespace OpcPlc.Tests;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

[TestFixture]
public class AlarmTests : SubscriptionTestsBase
{
    private NodeId _eventType;

    public AlarmTests() : base(["--alm"])
    {
    }

    [SetUp]
    public async Task CreateMonitoredItem()
    {
        _eventType = ToNodeId(ObjectTypes.TripAlarmType);

        var areaNode = await FindNodeAsync(Server, OpcPlc.Namespaces.OpcPlcAlarmsInstance, "Green", "East", "Blue").ConfigureAwait(false);
        var southMotor = await FindNodeAsync(areaNode, OpcPlc.Namespaces.OpcPlcAlarmsInstance, "SouthMotor").ConfigureAwait(false);

        SetUpMonitoredItem(areaNode, NodeClass.Object, Attributes.EventNotifier);

        // add condition fields to retrieve selected event.
        var filter = (EventFilter)MonitoredItem.Filter;
        var whereClause = filter.WhereClause;
        var element1 = whereClause.Push(FilterOperator.OfType, _eventType);
        var element2 = whereClause.Push(FilterOperator.InList,
            Variant.FromStructure(new SimpleAttributeOperand {
                AttributeId = Attributes.Value,
                TypeDefinitionId = ObjectTypeIds.BaseEventType,
                BrowsePath = [new QualifiedName(BrowseNames.SourceNode)],
            }),
            Variant.FromStructure(new LiteralOperand {
                Value = new Variant(southMotor)
            }));

        whereClause.Push(FilterOperator.And, Variant.FromStructure(element1), Variant.FromStructure(element2));

        await AddMonitoredItemAsync().ConfigureAwait(false);
    }

    [Test]
    public void AlarmEventSubscribed_FiresNotification()
    {
        // SouthMotor TripAlarm events come only from the real-time alarm simulation, which changes
        // its state every 10 s (the deterministic heartbeat uses the source's first alarm, not the TripAlarm).
        // Wait for several cycles to tolerate publishing delay and timer jitter on slow CI agents.
        var events = ReceiveAtLeastEventsAsDictionary(1, TimeSpan.FromSeconds(30));
        foreach (var value in events)
        {
            value.Should().Contain(new Dictionary<string, object> {
                ["/EventType"] = _eventType,
                ["/SourceName"] = "SouthMotor",
            });
        }
    }
}
