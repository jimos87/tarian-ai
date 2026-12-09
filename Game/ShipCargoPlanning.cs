namespace SE2TARIAN.Game;

internal static class ShipCargoPlanning
{
    internal sealed record Cargo(Guid Id, string Name, double Kg, ulong Type, bool Stackable, bool Divisible, bool IsOre = false)
    {
        public override string ToString() => Name;
    }

    internal sealed record Hold(double CapacityKg, int? Slots, ulong Types, Guid[] Whitelist)
    {
        public bool Accepts(Cargo item) =>
            (Types & item.Type) != 0 && (Whitelist.Length == 0 || Array.IndexOf(Whitelist, item.Id) >= 0);
    }

    internal sealed record Container(Guid Id, string Name, double EmptyKg, Hold Hold);
    internal sealed record Load(Cargo Item, double Kg);
    internal sealed record Option(Container Container, double? Count, string Basis)
    {
        public double AddedKg => (Count ?? 0) * Container.EmptyKg;
        public override string ToString() => Count is double count
            ? $"{Container.Name} ({Container.Hold.CapacityKg / 1000:N2} t)  ·  {count:N0} to add"
            : $"{Container.Name}  ·  incompatible";
    }

    private sealed class Bin(Hold hold)
    {
        public double Kg = hold.CapacityKg;
        public double Slots = hold.Slots ?? double.PositiveInfinity;
        public readonly Hold Hold = hold;

        public double Fit(Cargo item)
        {
            if (!Hold.Accepts(item) || Slots < 1 || Kg <= 0)
                return 0;
            double units = Kg / item.Kg;
            if (!item.Stackable)
                units = Math.Min(units, Slots);
            return item.Divisible && item.Stackable ? units : Math.Floor(units + 1e-9);
        }

        public double Take(Cargo item, double wanted)
        {
            double units = Math.Min(wanted, Fit(item));
            if (units <= 0)
                return 0;
            Kg -= units * item.Kg;
            Slots -= item.Stackable ? 1 : units;
            return units;
        }
    }

    internal static bool TryMeasure(Cargo item, double quantity, out double kg)
    {
        kg = quantity * item.Kg;
        return double.IsFinite(kg) && quantity >= 0 &&
            ((item.Divisible && item.Stackable) || quantity == Math.Truncate(quantity));
    }

    internal static Option WorstCase(Container candidate, IReadOnlyList<Hold> existing, Cargo[] items, double kg)
    {
        double count = 0;
        string basis = "";
        foreach (var item in items)
        {
            var bin = new Bin(candidate.Hold);
            if (!candidate.Hold.Accepts(item) || bin.Fit(item) <= 0)
                continue;
            var required = Additional(candidate.Hold, existing, [new(item, kg)]);
            if (required is double boxes && (basis.Length == 0 || boxes > count))
            {
                count = boxes;
                basis = item.Name;
            }
        }
        return new(candidate, basis.Length == 0 ? null : count, basis);
    }

    internal static double? Additional(Hold candidate, IReadOnlyList<Hold> existing, IEnumerable<Load> loads)
    {
        var bins = existing.Select(hold => new Bin(hold)).ToArray();
        double count = 0;
        Bin? open = null;
        foreach (var group in loads.Where(load => load.Kg > 0).GroupBy(load => load.Item.Id)
                     .OrderBy(group => new Bin(candidate).Fit(group.First().Item) > 0))
        {
            var item = group.First().Item;
            double units = group.Sum(load => load.Kg) / item.Kg;
            if (!item.Divisible || !item.Stackable)
                units = Math.Ceiling(units - 1e-9);
            foreach (var bin in bins)
                units -= bin.Take(item, units);
            if (open is not null)
                units -= open.Take(item, units);
            if (units <= 1e-9)
                continue;

            open = new Bin(candidate);
            double fit = open.Fit(item);
            if (fit <= 0)
                return null;
            // Fill whole containers in one step, keeping the last one open for the next cargo type.
            double whole = Math.Max(0, Math.Ceiling(units / fit - 1e-9) - 1);
            count += whole + 1;
            open.Take(item, units - whole * fit);
        }
        return count;
    }
}
