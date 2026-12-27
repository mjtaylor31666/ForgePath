using Dalamud.Configuration;
using System.Numerics;

namespace ForgePath;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public int BlacksmithGearset { get; set; } = 0;
    public bool AutoRetainers { get; set; } = true;
    public bool AutoBuy { get; set; } = true;
    public bool AutoMarket { get; set; } = true;
    public int MarketBudget { get; set; } = 10000;
    public int MarketMaxUnitPrice { get; set; } = 2000;
    public int MarketMaxExtra { get; set; } = 5;
    public bool BatchPurchases { get; set; } = true;
    public bool BatchLevelRanges { get; set; } = true;
    public bool CompareUniversalis { get; set; } = true;
    public bool MountForShops { get; set; } = true;
    public bool FlyForShops { get; set; } = true;
    public int ShopMountDistance { get; set; } = 20;
    public bool AutoTeleportToShops { get; set; } = true;
    public int MaxShopTeleportFee { get; set; } = 1000;
    public bool AutoGather { get; set; } = true;
    public bool BatchGathering { get; set; } = true;
    public bool WaitForMissingMaterials { get; set; } = true;
    public bool SmartQueue { get; set; } = true;
    public int RepairThreshold { get; set; } = 30;
    public bool AllowOtherCrafts { get; set; } = true;
    public int[] OtherGearsets { get; set; } = new int[8];
    public int MaxXpRepeats { get; set; } = 50;
    public int GearsetFor(uint job)
    {
        if (job == 9) return BlacksmithGearset;
        return job is >= 8 and <= 15 && OtherGearsets != null && OtherGearsets.Length == 8
            ? OtherGearsets[(int)(job - 8)] : 0;
    }
    public bool UseLifestream { get; set; } = false;
    public bool RepeatForExperience { get; set; } = false;
    public bool ContinueAt100 { get; set; } = false;
    public bool SkipBlocked { get; set; } = true;
    public int GilBudget { get; set; } = 10000;
    public int MaxUnitPrice { get; set; } = 1000;
    public int MinRecipeLevel { get; set; } = 1;
    public int MaxRecipeLevel { get; set; } = 100;
    public bool ShowLocked { get; set; } = true;
    public uint VendorTerritory { get; set; }
    public float VendorX { get; set; }
    public float VendorY { get; set; }
    public float VendorZ { get; set; }
    public bool HasVendorPosition => VendorTerritory != 0;
    public Vector3 VendorPosition => new(VendorX, VendorY, VendorZ);
}

