using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class IffLcd
{
    internal static readonly InstrumentPanel Alert = new("MILITARY EMERGENCY ALERT", "QRA ACTIVATED",
        "SCRAMBLE ORDER ISSUED", [new("ALL DESIGNATED FLIGHT CREWS", ""), new("REPORT IMMEDIATELY", "")], Tone: "qra");

    internal static InstrumentPanel? Page(string? role, IffView? iff, QraView qra, int? gridId)
    {
        if (role is null) return null;
        if (role == "QRA emergency") return qra.Active ? Alert : null;
        if (role == "DEFCON")
        {
            int level = iff?.Defcon?.Level ?? DefconStatus.Normal.Level;
            return new("DEFCON", level.ToString(), null, [], DefconLevel: level);
        }
        if (role == "IFF diagnostics")
            return new("IFF DIAGNOSTICS", $"DEFCON {iff?.Defcon?.Level ?? 5}", qra.Active ? "QRA ACTIVE" : iff?.Defcon?.Track ?? "STANDBY",
                [new("QRA audio", qra.Audio), new("Emergency lights", qra.Lights.ToString()), new("Emergency displays", qra.Displays.ToString()),
                    new("Known contacts", (iff?.Contacts.Count(c => !c.Simulated && (iff.Settings.ShowStaticGrids || !c.IsStatic)) ?? 0).ToString())],
                Iff: new(IffGraphic.Diagnostics));
        if (role == "Transponder")
        {
            var vessel = gridId is null ? null : iff?.Vessels.FirstOrDefault(v => v.GridId == gridId);
            if (vessel is null) return new("TRANSPONDER", "UNREGISTERED", "Register this grid in the Companion", [],
                Iff: new(IffGraphic.Transponder));
            return new("TRANSPONDER", vessel.TransmittedSquawk ?? "UNAVAILABLE", vessel.Callsign,
                [new("Vessel", vessel.Name), new("Flight", vessel.Flight),
                    new("Classification", vessel.AssignedSquawk is { } code ? IffCatalog.Decode(code) : "Unclassified"),
                    new("Declared", vessel.Declared ?? "—"),
                    new("Emergency", vessel.Emergency is { } emergency ? IffCatalog.Decode(emergency) : "None")],
                Iff: new(IffGraphic.Transponder));
        }

        var contacts = (iff?.Contacts ?? []).Where(c => !c.Simulated && (iff?.Settings.ShowStaticGrids == true || !c.IsStatic));
        var filtered = role switch
        {
            "Civilian ATC" => contacts.Where(c => !c.Military),
            "Military IFF" => contacts.Where(c => c.Military || c.Iff.Equals("Hostile", StringComparison.OrdinalIgnoreCase)),
            "Emergency contacts" => contacts.Where(c => c.Emergency),
            _ => contacts
        };
        var ordered = filtered.OrderBy(c => c.Distance ?? double.MaxValue).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
        bool civilian = role == "Civilian ATC";
        var (offset, count) = civilian ? IffCatalog.CivilianAtcWindow(ordered.Length, Environment.TickCount64) :
            (0, Math.Min(4, ordered.Length));
        var nearby = ordered.AsSpan(offset, count).ToArray();
        string title = role.ToUpperInvariant();
        if (role == "Tactical contacts")
        {
            var markers = ordered.Where(c => c.Relative is not null && c.State.Equals("Active", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Emergency || c.Iff == "Hostile").Take(32)
                .Select(c => new TacticalMarker(c.Relative!.X, c.Relative.Z, Callsign(c), c.Iff, c.Emergency)).ToArray();
            double scale = markers.Length == 0 ? 0 : Math.Max(1, markers.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Z))));
            return new(title, markers.Length == 0 ? "NO CONTACTS" : $"{markers.Length} CONTACTS",
                null, [], Tactical: new(scale, markers));
        }

        var rows = nearby.Select(c => new InstrumentRow(c.State == "Active" ? Callsign(c) : $"{Callsign(c)} · {c.State}",
            c.Emergency ? $"EMERGENCY · {c.Squawk ?? "—"}" : $"{c.Iff} · {c.Squawk ?? "—"}",
            Indicator: c.Emergency ? "Emergency" : c.Iff)).ToList();
        if (civilian && nearby.FirstOrDefault(c => c.Advisory is not null)?.Advisory is { } advisory)
            rows.Insert(0, new(advisory, ""));
        string reading = ordered.Length == 0 ? "NO CONTACTS" : $"{ordered.Length} CONTACTS";
        string? status = civilian && ordered.Length > count ? $"Showing {offset + 1}–{offset + count} of {ordered.Length}" :
            ordered.Length > count ? $"Nearest {count} shown" : null;
        var graphic = role switch
        {
            "Civilian ATC" => IffGraphic.Civilian,
            "Military IFF" => IffGraphic.Military,
            "Emergency contacts" => IffGraphic.Emergency,
            _ => IffGraphic.Traffic
        };
        return new(title, reading, status, [.. rows],
            Iff: new(graphic, Count("Friendly"), Count("Allied"), Count("Neutral"), Count("Unknown"), Count("Hostile")));

        int Count(string state) => ordered.Count(contact => contact.Iff.Equals(state, StringComparison.OrdinalIgnoreCase));
    }

    private static string Callsign(IffContact contact) =>
        string.IsNullOrWhiteSpace(contact.Callsign) ? contact.Name : contact.Callsign;
}
