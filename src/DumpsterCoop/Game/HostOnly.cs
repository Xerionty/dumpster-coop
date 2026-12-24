using System.Collections.Generic;
using System.Reflection;
using DDS.FleaMarket;
using DDS.Jobs;
using DDS.Phone;
using DDS.SaveSystem;
using DDS.Story;
using HarmonyLib;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Systems that are not shared yet: the parcel locker, used cars,
    /// jobs of the notice board, the player's own shop, and the ship to the city.
    /// What a guest starts there would exist on the guest's PC only and be lost, so a guest gets a message instead.
    /// </summary>
    internal static class HostOnly
    {
        internal const string Text = "Co-op: only the host can do this for now.";
        internal static int Refused { get; private set; }

        /// <summary>
        /// Leave out what only the host may run. The auction, the stall and what belongs to them are sent after
        /// joining (Auction, Stall, Objects).
        /// </summary>
        internal static void Strip(SaveData d)
        {
            d.playerStall = new PlayerStallSave { rentedDay = -1, closedDay = -1, permitDay = -1 };
            d.storageAuction = new StorageAuctionSave { day = -1, unlocked = false };
            // A guest who got an active job or the open shop would run it too, and the reward would be paid twice.
            // Jobs of the job office are sent after joining (OfficeJobs).
            d.job = new JobSave();
            d.jobBoard.activeJobId = "";
            d.kargoIsi = d.hirdavatIsi = d.tatilNakliye = "";
            d.shop.open = false;
            d.pocket.drops.Clear();
        }

        private static bool Stop()
        {
            if (!WorldSync.IsGuest || WorldSync.Applying) return true;
            Refused++;
            WorldSync.Toast(Text);
            return false;
        }

        [HarmonyPatch]
        private static class Quiet
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                // Before anything is paid or handed over.
                foreach (string m in new[] { nameof(KargoOtomati.EkranaGir), nameof(KargoOtomati.EldenYerlestir), nameof(KargoOtomati.GozAyir), nameof(KargoOtomati.GozIptal) })
                    yield return AccessTools.Method(typeof(KargoOtomati), m);
                yield return AccessTools.Method(typeof(UsedCarMarket), nameof(UsedCarMarket.CancelSale));
                yield return AccessTools.Method(typeof(UsedCarMarket), nameof(UsedCarMarket.RejectOffer));
                yield return AccessTools.Method(typeof(JobBoardManager), nameof(JobBoardManager.Accept));
                yield return AccessTools.Method(typeof(JobManager), nameof(JobManager.AcceptJob));
                yield return AccessTools.Method(typeof(ShopManager), nameof(ShopManager.ToggleOpen));
                yield return AccessTools.Method(typeof(ShopShelf), nameof(ShopShelf.Interact));
                yield return AccessTools.Method(typeof(ShopRegister), nameof(ShopRegister.Interact));
            }
            private static bool Prefix() => Stop();
        }

        [HarmonyPatch]
        private static class WithMessage
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(UsedCarMarket), nameof(UsedCarMarket.TryBuy));
                yield return AccessTools.Method(typeof(UsedCarMarket), nameof(UsedCarMarket.ListForSale));
                yield return AccessTools.Method(typeof(UsedCarMarket), nameof(UsedCarMarket.AcceptOffer));
            }
            private static bool Prefix(ref string msg)
            {
                if (!WorldSync.IsGuest || WorldSync.Applying) return true;
                Refused++;
                msg = Text; // The game's own screen shows this.
                return false;
            }
        }

        [HarmonyPatch(typeof(CargoCaptain), nameof(CargoCaptain.TryCallShip))]
        private static class ShipPatch
        {
            private static bool Prefix(ref string error)
            {
                if (!WorldSync.IsGuest || WorldSync.Applying) return true;
                Refused++;
                error = Text;
                return false;
            }
        }
    }
}
