namespace SE2TARIAN;

internal static class CommodityPricing
{
    internal enum Kind { Ore, Ingot, Component }

    internal readonly record struct Quote(decimal Retail, decimal Buyback, decimal? OreCreditsPerTonne);

    // Stage 100 trader prices from the installed vanilla trading station inventories.
    private static readonly Dictionary<Guid, decimal> KeenPrices = new()
    {
        [new("b9597c67-6f50-46c4-97ae-82d545c1e94e")] = 1495406m, // ComponentAdvancedCompressor
        [new("c736b732-4ef4-4728-be76-5cfbc6d6c01d")] = 27984m, // ComponentChemicalSynthesizer
        [new("8d847ff1-7dae-473e-8234-83170492af3f")] = 9801m, // ComponentChromeCoating
        [new("4e01c4bc-9cfa-4dec-a76a-209ed6aa10f4")] = 3822m, // ComponentCombustionChamber
        [new("119b310d-0bc2-4139-87f3-62fc012423b5")] = 5292m, // ComponentCompressor
        [new("824e331b-a798-479e-9276-5d35dc02df35")] = 155m, // ComponentConstructionComponent
        [new("3df97616-e714-4ddc-baa6-d8fa2df800ce")] = 155m, // ComponentElectronicParts
        [new("677cc316-b5d8-4967-ad1e-712cf56295a6")] = 60000m, // ComponentEnrichedUranium
        [new("f882a509-434f-4d05-ad2d-41491f6591b5")] = 620m, // ComponentGlass
        [new("d92a5083-ff39-4fd9-a876-fef754d08c13")] = 495m, // ComponentGoldThread
        [new("9acbe3d1-5f4f-498c-a9d2-b6dad770eae1")] = 1966470m, // ComponentGravityCore
        [new("616013e6-bbe2-44df-b762-9bcb79771238")] = 7800m, // ComponentHardDrive
        [new("471510bf-8796-4252-b2c4-536782f91fd6")] = 10560m, // ComponentHeavyDutyPlate
        [new("47c67c0d-e811-4cd5-836f-d038bbd6335a")] = 866580m, // ComponentIonAccelerator
        [new("1a7feb54-b4e3-4f5e-b850-2639f33ce251")] = 4040m, // ComponentIonChamber
        [new("6349a444-c59e-4478-9f0c-bac84690feb8")] = 99990m, // ComponentLaser
        [new("942cffbd-9836-44a1-84e9-b10953ada571")] = 10890m, // ComponentLeadBar
        [new("69839789-a548-4173-818b-521894e74091")] = 6000m, // ComponentMagnesiumBar
        [new("1441250f-0df3-43ff-9224-dd3a935866a0")] = 3429m, // ComponentMagnesiumPowder
        [new("bfe7e4fb-0d2e-4ab7-9eab-da62414828ca")] = 124432m, // ComponentMainframe
        [new("17344722-ff9a-4db4-a8ad-31d341992d26")] = 1395m, // ComponentMetalGrid
        [new("828c2c1e-25e0-44c7-870a-a20810725726")] = 6400m, // ComponentMotherboard
        [new("13fe6b89-4d27-4291-88c0-d0ba06065fa0")] = 775m, // ComponentMotor
        [new("bbf8a94d-da71-407f-9910-335a3591cad5")] = 2400m, // ComponentPermanentMagnet
        [new("a97511dc-b3a9-4761-8249-7a48ab329e53")] = 12000m, // ComponentPlatinumElectrode
        [new("3f66c1a3-6272-405a-b6f5-0799ed572f7e")] = 9996m, // ComponentPressurePipe
        [new("f40fb282-ca03-49ae-a0e6-cb8e4b3b26b5")] = 36000m, // ComponentRadiationShielding
        [new("8d182ce6-7806-49bd-ac72-827bb697d24a")] = 4998m, // ComponentRadioCommModule
        [new("34ccd0d7-e9be-4154-ac93-5c6a0fa63733")] = 95000m, // ComponentReactorCore
        [new("4fce2b3e-0b52-4dc1-84bb-5d82c0796078")] = 15000m, // ComponentSilverRod
        [new("aeeaef61-786a-43ed-9fbb-f44d5def6627")] = 2667m, // ComponentStainlessSteel
        [new("292eba9e-e5f8-4951-8038-e476a677b584")] = 1085m, // ComponentSteelPlate
        [new("b4216d5c-5c05-4788-a737-e6cd42c9f635")] = 155m, // ComponentSteelTube
        [new("396fb13b-d437-41dc-92ad-2578656e1f6b")] = 24000m, // ComponentSuperconductor
        [new("e1e751c2-d6a3-468e-9402-a84052050105")] = 1215434m, // ComponentTitaniumBlades
        [new("25708e8a-c097-434c-96c2-56641fb0c3d1")] = 18000m, // ComponentTitaniumSheet
        [new("cc7e3d12-b44e-43f8-8c21-ab30e45728c2")] = 310m, // ComponentTurbineBlades
        [new("62bca1f8-0804-4b60-bc36-86b7ee574162")] = 1199880m, // ComponentUltraResistantPlate
        [new("e1f56096-b043-4f8e-aca0-40423c54b603")] = 620m, // ComponentWire
        [new("272aa03a-6b76-486d-8f8b-ee106f7fbc67")] = 589m, // OreChromium
        [new("9e3bf455-0032-4d7c-8999-2a0022f86970")] = 85m, // OreCobalt
        [new("b51dc4d7-aaeb-4116-9f82-d54a33fe4b0a")] = 27m, // OreCopper
        [new("4cd573d9-f760-47f8-bdfd-0c998136f301")] = 90m, // OreGold
        [new("6ae64849-8c10-4341-88da-dbe385cbb3bb")] = 10m, // OreIce
        [new("cb651320-76fb-413d-bdde-c46f35b7180d")] = 27m, // OreIron
        [new("8b0ac095-9deb-4014-a27c-7148878b7451")] = 85m, // OreLead
        [new("34bac8be-d1d4-437d-a2f9-a60b61624e8a")] = 187m, // OreMagnesium
        [new("71914bb7-1ead-4653-99b2-698afc3b5abe")] = 27m, // OreNickel
        [new("187b275c-aa7e-46b6-af52-7401ff2b06d0")] = 1000m, // OrePlatinum
        [new("b07f5e41-7d0b-4f74-ac7e-24fd4d39fb1e")] = 27m, // OreSilicon
        [new("c584e5cf-7640-47a1-851f-8b72cdfdb5f3")] = 250m, // OreSilver
        [new("2c9196be-ffb9-4f95-ae8a-4482791a97c6")] = 250m, // OreTitanium
        [new("8b4d767c-5970-4fda-9a5d-e7c78a8c1898")] = 250m, // OreUranium
    };

    internal static decimal KeenUnitPrice(Guid item) => KeenPrices.GetValueOrDefault(item);
    internal const decimal KeenStationPayoutFactor = 0.50m;
    internal static decimal? KeenStationPayout(decimal? listedValue) => listedValue * KeenStationPayoutFactor;

    internal static decimal? KeenValue(Guid item, decimal units) =>
        KeenPrices.TryGetValue(item, out decimal price) ? price * units : null;

    internal static Quote? Market(Guid item, Kind kind, decimal kgPerUnit, int defcon, decimal? stockUnits = null)
    {
        decimal keen = KeenUnitPrice(item);
        if (keen <= 0 && kind != Kind.Ingot) return null;

        if ((kind == Kind.Ore || keen <= 0) && kgPerUnit <= 0) return null;
        decimal fill = stockUnits is decimal units
            ? Math.Clamp(kgPerUnit > 0 ? units * kgPerUnit / ColonyTrade.MaxStockKg : units / ColonyTrade.QuantityLimit, 0, 1)
            : 0.5m;
        decimal buyback = keen * (0.70m - 0.15m * fill);
        decimal retail = keen * (0.95m - 0.10m * fill);
        if (keen <= 0)
        {
            retail = kgPerUnit * 0.135m * (1.10m - 0.20m * fill);
            buyback = kgPerUnit * 0.081m * (1.15m - 0.30m * fill);
        }

        if (defcon <= 2) return new(0, 0, kind == Kind.Ore ? 0 : null);
        buyback = decimal.Round(buyback * (defcon == 3 ? 0.95m : 1m), 4);
        retail = decimal.Round(retail, 4);
        if (retail <= 0 || buyback <= 0) return null;
        return new(retail, buyback, kind == Kind.Ore ? buyback * 1000m / kgPerUnit : null);
    }
}
