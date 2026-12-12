using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Commerce;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;

namespace HideoutExtensions.Server;

/// <summary>
/// Taking a cost out of the stash. The client says, for each stack it hands over, how many come from it. The game only
/// listens to that for money: any other stack goes whole. Its building materials don't stack, so it never shows, but with a
/// mod that stacks them a cost of 3 bolts took a stack of 25. Here every stack gives what was asked of it.
/// </summary>
public static class Stacks
{
    /// <summary>How much of this stack was handed over: what the client asked for, never more than it holds (all of it if it didn't say).</summary>
    public static double Handed(Item item, HideoutItem handed)
    {
        double stack = item.Upd?.StackObjectsCount ?? 1;
        return handed.Count is double asked && asked > 0 ? Math.Min(asked, stack) : stack;
    }

    /// <summary>Takes what was handed over from the stack: the whole item if that's all of it, else that many (and tells the client).</summary>
    public static void Take(InventoryHelper inventory, PmcData pmc, Item item, HideoutItem handed, MongoId sessionId, ItemEventRouterResponse output)
    {
        double stack = item.Upd?.StackObjectsCount ?? 1;
        double take = Handed(item, handed);
        if (take >= stack) inventory.RemoveItem(pmc, item.Id, sessionId, output);
        else inventory.RemoveItemByCount(pmc, item.Id, (int)take, sessionId, output);
    }
}

/// <summary>
/// Building or upgrading any area (the game's, or another mod's such as Hideout Last Stand's): a stack that's not money,
/// with more in it than was handed over, gives only that many here and is taken out of the request, so the game (which
/// would take it whole) doesn't see it. Everything else is left to the game as before.
/// </summary>
[Injectable]
public sealed class AreaBuildStacksPatch : AbstractPatch
{
    private static InventoryHelper? inventory;
    private static PaymentHelper? payments;

    public AreaBuildStacksPatch(InventoryHelper inventoryHelper, PaymentHelper paymentHelper) { inventory = inventoryHelper; payments = paymentHelper; }

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(HideoutController), nameof(HideoutController.StartUpgrade));

    [PatchPrefix]
    public static void Prefix(PmcData pmcData, HideoutUpgradeRequestData request, MongoId sessionID, ItemEventRouterResponse output)
    {
        if (inventory == null || payments == null || request.Items == null || pmcData.Inventory?.Items == null) return;
        request.Items.RemoveAll(handed =>
        {
            Item? item = pmcData.Inventory.Items.FirstOrDefault(i => i.Id == handed.Id);
            if (item == null || payments.IsMoneyTpl(item.Template)) return false;
            if (Stacks.Handed(item, handed) >= (item.Upd?.StackObjectsCount ?? 1)) return false;
            Stacks.Take(inventory, pmcData, item, handed, sessionID, output);
            return true;
        });
    }
}
