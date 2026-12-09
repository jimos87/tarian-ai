using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Library.Units;
using GameBuffer = Keen.VRage.Library.Memory.Buffer;

namespace SE2TARIAN.Game;

internal readonly record struct ResourceReading(
    double? BatteryStoredMWh,
    double? BatteryCapacityMWh,
    double? BatteryChargeMW,
    double? BatteryDischargeMW,
    double? HydrogenFraction,
    double? OxygenFraction,
    bool Partial,
    double? HydrogenLitres = null,
    double? HydrogenCapacityLitres = null,
    int HydrogenTankCount = 0, double? OxygenLitres = null, double? OxygenCapacityLitres = null);

internal static class ResourceTelemetry
{
    // IDs from the shipped Electricity, Hydrogen and Oxygen resource definitions.
    private static readonly Guid Electricity = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    internal static readonly Guid Hydrogen = new("a0e12811-7f81-4735-aef4-b74ef0c2d395");
    private static readonly Guid Oxygen = new("d129d38e-116d-4424-a1a8-bbb298ac9dba");

    internal static bool Matches(ResourceContainerComponent store, StorageExperiment kind)
    {
        var resource = store.ResourceType;
        return kind switch
        {
            StorageExperiment.Battery => resource.Guid == Electricity && resource.StorageUnits == Unit.KilowattHours,
            StorageExperiment.Hydrogen => resource.Guid == Hydrogen && resource.StorageUnits == Unit.Liters,
            StorageExperiment.Oxygen => resource.Guid == Oxygen && resource.StorageUnits == Unit.Liters,
            _ => false
        };
    }

    internal static double GeneratedElectricityKw(CubeBlockComponent block) => ElectricityOutput(block).DeliveredKw;

    internal static (double DeliveredKw, double AvailableKw, double RatedKw) ElectricityOutput(CubeBlockComponent block)
    {
        using var resources = GameBuffer.Inline16<ResourceNodeData>("Tarian station generation");
        double delivered = 0, available = 0, rated = 0;
        foreach (var component in block.Entity.Components)
        {
            if (component is not IResourceNode node || component is ResourceContainerComponent) continue;
            resources.Clear();
            node.GetResources(resources);
            foreach (var reading in resources)
                if (!reading.IsConsumer && reading.Resource?.Guid == Electricity &&
                    reading.Resource.FlowRateUnits == Unit.Kilowatts)
                {
                    delivered += Math.Max(0, (double)reading.Current);
                    available += Math.Max(0, (double)reading.CurrentMax);
                    rated += Math.Max(0, (double)reading.TheoreticalMax);
                }
        }
        return (delivered, available, rated);
    }

    private struct Totals
    {
        public double Amount;
        public double Capacity;

        public double? Fraction => Capacity > 0 ? Amount / Capacity : null;

        public void Add(double amount, double capacity)
        {
            Amount += Math.Clamp(amount, 0, capacity);
            Capacity += capacity;
        }
    }

    // Call on the authoritative grid's scene thread after simulation has ticked.
    public static ResourceReading Capture(CubeGridComponent grid)
    {
        const int blockLimit = 4096;
        var started = Stopwatch.GetTimestamp();
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        Totals battery = default, hydrogen = default, oxygen = default;
        double chargeKilowatts = 0, dischargeKilowatts = 0;
        int hydrogenTanks = 0;
        int index = 0;
        for (; index < blocks.Length && index < blockLimit; index++)
        {
            if (index > 0 && index % 64 == 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 2)
                break;

            var block = blocks[index];
            if (block is null)
                continue;

            foreach (var component in block.Entity.Components)
            {
                if (component is not ResourceContainerComponent store)
                    continue;

                var resource = store.ResourceType;
                if (resource.Guid == Electricity && resource.StorageUnits == Unit.KilowattHours &&
                    resource.FlowRateUnits == Unit.Kilowatts)
                {
                    double capacity = (double)store.MaxChargeValue;
                    if (capacity > 0)
                    {
                        battery.Add((double)store.CurrentChargeValue, capacity);
                        double flow = (double)store.CurrentChargeFlowRate;
                        chargeKilowatts += Math.Max(0, flow);
                        dischargeKilowatts += Math.Max(0, -flow);
                    }
                }
                else if (resource.StorageUnits == Unit.Liters && resource.Guid == Hydrogen)
                {
                    AddGas(ref hydrogen, store);
                    hydrogenTanks++;
                }
                else if (resource.StorageUnits == Unit.Liters && resource.Guid == Oxygen)
                {
                    AddGas(ref oxygen, store);
                }
            }
        }

        // Partial totals would misrepresent the reserves and could distort endurance.
        if (index < blocks.Length)
            return new ResourceReading(null, null, null, null, null, null, Partial: true);

        // The game accumulates kW-seconds. Its stock kWh formatter divides by 3600.
        const double kilojoulesPerMWh = 3_600_000;
        bool hasBattery = battery.Capacity > 0;
        return new ResourceReading(
            hasBattery ? battery.Amount / kilojoulesPerMWh : null,
            hasBattery ? battery.Capacity / kilojoulesPerMWh : null,
            hasBattery ? chargeKilowatts / 1000 : null,
            hasBattery ? dischargeKilowatts / 1000 : null,
            hydrogen.Fraction,
            oxygen.Fraction,
            Partial: false, hydrogen.Amount, hydrogen.Capacity, hydrogenTanks, oxygen.Amount, oxygen.Capacity);
    }

    private static void AddGas(ref Totals totals, ResourceContainerComponent store)
    {
        double capacity = (double)store.MaxChargeValue;
        if (capacity > 0)
            totals.Add((double)store.CurrentChargeValue, capacity);
    }
}
