using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Voxels.Components;

namespace SE2TARIAN.Game;

internal static class ResearchBiome
{
    // These are the actual surface definitions referenced by the installed
    // Verdure maps. The colour key is resolved against the active map.
    private static readonly Guid Temperate = new("a273d3ae-e153-4fb9-8716-a10d85b83245");
    private static readonly Guid Mountain = new("88e8e5d5-bd83-4bb3-bce5-a9adc1f2c4a1");
    private static readonly Guid LegacyTemperate = new("8f8742e6-d925-486d-bb18-0d50485d4345");
    private static readonly Guid LegacyMountain = new("27d4a3cb-43ce-46df-a6c8-e4280d37bf1c");

    // Read on the authoritative scene thread, which owns the tracked planets.
    public static string? At(Session session, Entity entity, bool nearSurface = false)
    {
        var tracker = session.SessionComponents.Components.OfType<PlanetTrackerSessionComponent>().FirstOrDefault();
        var position = entity.Data.GetWorldTransform().Position;
        var nearest = tracker?.TryGetClosestPlanet(position);
        if (nearest is not { } hit || hit.Planet.Component is not { } planet ||
            hit.Distance > planet.MaxAltimeterRadius || !string.Equals(planet.Name, "Verdure", StringComparison.Ordinal))
            return null;

        var map = planet.Entity.Components.OfType<PlanetBiomeMapComponent>().FirstOrDefault()?.Definition.BiomeMap;
        if (map is null || map.SurfaceBiomes.IsDefaultOrEmpty)
            return null;

        var local = planet.WorldToLocalPosition(position);
        if (local.LengthSquared() <= 0)
            return null;
        if (nearSurface && (!planet.QuerySurfacePosition(local, out Keen.VRage.Library.Mathematics.Vector3 surface)
            || (surface - local).LengthSquared() > 10_000))
            return null;

        byte key = planet.QueryBiome(local);
        foreach (var biome in map.SurfaceBiomes)
        {
            if (biome.ColorKey != key)
                continue;
            if (biome.Guid == Temperate || biome.Guid == LegacyTemperate)
                return "temperate";
            if (biome.Guid == Mountain || biome.Guid == LegacyMountain)
                return "mountain";
            return "other";
        }

        return null;
    }
}
