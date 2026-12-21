namespace OpcPlc.Tests;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Threading.Tasks;

[TestFixture]
public class BoilerComponentTests : SimulatorTestsBase
{
    public BoilerComponentTests() : base(["--b2bt=20", "--b2tt=30", "--b2ts=5"])
    {
    }

    [Test]
    public async Task CustomComponentsExposeChangingValuesAsync()
    {
        const string uri = OpcPlc.Namespaces.OpcPlcBoiler;
        NodeId boilers = NodeId.Create(5u, uri, Session.NamespaceUris);
        NodeId pressure = await FindNodeAsync(boilers, uri, "Boiler &#1", "Pressure").ConfigureAwait(false);
        NodeId maximum = await FindNodeAsync(pressure, uri, "MaxPressure").ConfigureAwait(false);
        NodeId burner = await FindNodeAsync(boilers, uri, "Boiler &#2", "Burner").ConfigureAwait(false);
        NodeId flame = await FindNodeAsync(burner, uri, "FlameDetected").ConfigureAwait(false);
        NodeId output = await FindNodeAsync(burner, uri, "Output").ConfigureAwait(false);

        (await ReadValueAsync<double>(maximum).ConfigureAwait(false)).Should().Be(200_000);
        (await ReadValueAsync<double>(pressure).ConfigureAwait(false)).Should().Be(100_000);
        (await ReadValueAsync<bool>(flame).ConfigureAwait(false)).Should().BeTrue();
        (await ReadValueAsync<double>(output).ConfigureAwait(false)).Should().Be(100);

        FireTimersWithPeriod(TimeSpan.FromSeconds(1), numberOfTimes: 1);
        (await ReadValueAsync<double>(pressure).ConfigureAwait(false)).Should().Be(101_000);
        (await ReadValueAsync<double>(output).ConfigureAwait(false)).Should().Be(50);

        FireTimersWithPeriod(TimeSpan.FromSeconds(1), numberOfTimes: 1);
        (await ReadValueAsync<bool>(flame).ConfigureAwait(false)).Should().BeFalse();
        (await ReadValueAsync<double>(output).ConfigureAwait(false)).Should().Be(0);
    }
}
