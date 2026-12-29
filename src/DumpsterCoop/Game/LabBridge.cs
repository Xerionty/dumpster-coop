using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BepInEx;
using DDS.SaveSystem;
using DDS.UI;
using DumpsterCoop.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Test control through files, only in lab copies (a "coop-lab.flag" file next to the exe).
    /// Put "name.cmd" in coop-bridge/in; the answer appears as coop-bridge/out/name.txt.
    /// </summary>
    internal sealed class LabBridge
    {
        private readonly Driver driver;
        private readonly string input, output;
        private float nextPoll, nextStatus;
        private int frames;
        private float fps, fpsFrom;
        private readonly bool sound = File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.sound"));

        internal static LabBridge TryCreate(Driver d)
        {
            if (!File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.flag"))) return null;
            Plugin.Out.LogWarning("lab copy: file bridge is on");
            Plugin.Out.LogInfo("saves go to " + Application.persistentDataPath);
            Application.runInBackground = true;
            return new LabBridge(d);
        }

        /// <summary>
        /// Lab copies leave Steam alone, so that tests do not count as playtime. A "coop-lab.steam" file next to the
        /// exe turns it on for the lobby test; Steam then shows its test app, Spacewar.
        /// </summary>
        [HarmonyLib.HarmonyPatch(typeof(DDS.Platform.SteamBoot), "Awake")]
        private static class NoSteam
        {
            private static bool Prepare() => File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.flag")) && !File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.steam"));
            private static bool Prefix() => false;
        }

        private LabBridge(Driver d)
        {
            driver = d;
            string root = Path.Combine(Paths.GameRootPath, "coop-bridge");
            input = Directory.CreateDirectory(Path.Combine(root, "in")).FullName;
            output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            foreach (string f in Directory.GetFiles(input)) File.Delete(f); // Never run commands left from an earlier start.
        }

        internal void Tick()
        {
            frames++;
            if (!sound) AudioListener.volume = 0f; // Tests run unattended; keep the PC silent.
            Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0;
            float now = Time.unscaledTime;
            if (now - fpsFrom >= 1f) { fps = frames / (now - fpsFrom); frames = 0; fpsFrom = now; }
            if (now >= nextStatus) { nextStatus = now + 1f; Write("status", Status()); }
            if (now < nextPoll) return;
            nextPoll = now + 0.2f;
            foreach (string f in Directory.GetFiles(input, "*.cmd").OrderBy(x => x, StringComparer.Ordinal))
            {
                string answer;
                try
                {
                    string line = File.ReadAllText(f).Trim();
                    File.Delete(f);
                    Plugin.Out.LogInfo("lab> " + line);
                    answer = "ok\n" + Run(line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                }
                catch (IOException) { continue; } // Still being written.
                catch (Exception e) { answer = "error\n" + e; }
                Write(Path.GetFileNameWithoutExtension(f), answer);
            }
        }

        private void Write(string name, string text)
        {
            try { File.WriteAllText(Path.Combine(output, name + ".txt"), text); } catch (IOException) { }
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
        private static string N(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);

        private string Run(string[] a)
        {
            switch (a.Length == 0 ? "" : a[0])
            {
                case "status": return Status();
                case "update": { var u = Updates.Instance; if (u == null) return "off"; if (a.Length > 1) u.Click(); return u.State + " " + u.Newest + " " + u.Why; }
                case "new": GameSession.StartNewGame(); return "";
                case "load": GameSession.LoadFromSlot(int.Parse(a[1])); return "";
                case "loadworld": {
                    // loadworld file: a copy of a save, next to the lab copy, into the third slot of this lab copy.
                    string to = SaveManager.SlotPath(2); Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Copy(Path.Combine(output, "..", Path.GetFileName(a[1])), to, true); GameSession.LoadFromSlot(2); return "";
                }
                case "writesave": File.WriteAllText(Path.Combine(output, "..", Path.GetFileName(a[1])), JsonUtility.ToJson(SaveOrchestrator.Capture(), true)); return "";
                case "menu": GameSession.QuitToMenu(); return "";
                case "save": SaveOrchestrator.AutoSave("lab"); return "slot " + SaveManager.ActiveSlot;
                case "host": driver.Begin(true, Slow(TcpTransport.Host(int.Parse(a[1]))), a[2]); return "";
                case "join": driver.Begin(false, Slow(TcpTransport.Join(int.Parse(a[1]))), a[2]); return "";
                case "pipe": {
                    // pipe on | pipe forget KB (like 1.3.0, with so much taken by a bigger world) | pipe off, for the next session | pipe: what went through
                    if (a.Length > 1) { pipe = a[1]; load = a.Length > 2 ? F(a[2]) * 1024 : 0; return ""; }
                    return narrow == null ? "off" : "refused " + narrow.Refused + " waiting " + narrow.Waiting + " total " + narrow.Total / 1024 + " KB biggest " + narrow.Biggest / 1024 + " KB kind " + narrow.BiggestKind + " photos " + driver.Sync?.Market.PhotosWaiting;
                }
                case "bigsend": {
                    // bigsend KB: one message of that size, to see what happens if it does not fit at once.
                    var fill = new byte[int.Parse(a[1]) * 1024]; driver.Session.SendGame((byte)Kind.Clock, w => { w.Write(TimeOfDay.Instance.Day); w.Write(TimeOfDay.Instance.CurrentHour); w.Write(fill); }); return "";
                }
                case "photo": {
                    // photo ad KB: makes the picture of this ad exactly that big
                    var ad = JsonUtility.FromJson<DDS.SaveSystem.MarketListingSave>(driver.Sync.Market.Dump().Split('\n').First(x => x.Contains(a[1])).Split(new[] { " item " }, StringSplitOptions.None)[0]);
                    using (var f = new FileStream(Path.Combine(DDS.Phone.PhotoLibrary.Dir, ad.photoFile), FileMode.Open)) { long was = f.Length; f.SetLength(int.Parse(a[2]) * 1024); return ad.photoFile + " " + was; }
                }
                case "lag": lag[0] = F(a[1]); lag[1] = F(a[2]); lag[2] = F(a[3]); SetLag(); return "delay " + N(lag[0]) + " ms, jitter " + N(lag[1]) + " ms, loss " + N(lag[2]) + ", lost so far " + (slow == null ? 0 : slow.Dropped);
                case "mem": {
                    // mem | mem full (cleans up first, to tell garbage from what is kept) | mem types
                    if (a.Length > 1 && a[1] == "full") { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
                    if (a.Length > 1 && a[1] == "unload") { Resources.UnloadUnusedAssets(); return ""; }
                    string M(long b) => (b / 1048576).ToString();
                    string t = "used " + M(UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong()) + " heap " + M(UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong()) + " native " + M(UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong()) + " reserved " + M(UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong()) + " gcs " + GC.CollectionCount(0);
                    if (a.Length > 1 && a[1] == "types") t += "\n" + string.Join("\n", Resources.FindObjectsOfTypeAll<UnityEngine.Object>().GroupBy(x => x.GetType().Name).OrderByDescending(g => g.Count()).Take(40).Select(g => g.Key + " " + g.Count()));
                    return t;
                }
                case "sections": return driver.Sync.Sections.Dump();
                case "sectionsent": return driver.Sync.Sections.Sent.ToString();
                case "heights": return driver.Avatars.DumpHeights();
                case "held": return driver.Avatars.DumpHeld();
                case "pocket": {
                    if (a[1] == "add") { SnackProduct s = SnackCatalog.All[int.Parse(a[2])]; Pocket.TryAdd(s.id, s.name, SnackCatalog.IconKey(s), s.hunger, true); }
                    if (a[1] == "drop") { var i = Pocket.FromSave(Pocket.CaptureSave().items.First(x => !x.empty)); Pocket.ApplySave(new PocketSave { drops = PocketDrop.CaptureAll() }); PocketDrop.DropInFront(i); }
                    if (a[1] == "host") return driver.Sync.Objects.DumpPockets();
                    PocketSave p = Pocket.CaptureSave();
                    return "items " + p.items.Concat(p.bag).Where(x => !x.empty).Sum(x => x.count) + " on the ground " + p.drops.Sum(x => x.item.count);
                }
                case "savehas": { SaveData d = SaveOrchestrator.Capture(); return "drops " + d.pocket.drops.Count + " totes " + (d.toteJson.Split(new[] { "\"rot\"" }, StringSplitOptions.None).Length - 1); }
                case "buy": return Buy(a[1]);
                case "quest": GorevKayit.Ekle(a[1], int.Parse(a[2])); return GorevKayit.Al(a[1]).ToString();
                case "photogone": File.Delete(Path.Combine(DDS.Phone.PhotoLibrary.Dir, Path.GetFileName(a[1]))); return "";
                case "notice": return Notice.Text;
                case "fail": WorldSync.FailForTest = a.Length > 1 ? a[1] : ""; return "";
                case "leave": driver.LeaveByChoice(); return "";
                case "tp": GameWorld.Player.Teleport(new Vector3(F(a[1]), F(a[2]), F(a[3])), F(a[4]), F(a[5])); return "";
                case "walk": GameWorld.Player.ExternalMove(new Vector3(F(a[1]), 0f, F(a[2]))); return "";
                case "money": PlayerEconomy.Instance.AddMoney(int.Parse(a[1])); return PlayerEconomy.Instance.Money.ToString();
                case "timescale": Time.timeScale = F(a[1]); return "";
                case "rest": if (a[1] == "bed") SleepScreen.Sleep(7.5f); if (a[1] == "agree") driver.Sync.Rest.Agree(); if (a[1] == "tire") DDS.Progression.PlayerNeeds.AddFatigue(F(a[2])); return driver.Sync.Rest.Dump();
                case "where": { Vector3 p = driver.Sync.Objects.Find(a[1]).transform.position; return p.x.ToString("0.0000", CultureInfo.InvariantCulture) + " " + p.y.ToString("0.0000", CultureInfo.InvariantCulture) + " " + p.z.ToString("0.0000", CultureInfo.InvariantCulture); }
                case "seats": return driver.Sync.Seats.Dump();
                case "crew": driver.Sync.Seats.Pretend(a[1], int.Parse(a[2])); return "";
                case "town": return Town.Dump();
                case "lang": if (a.Length > 1) Loc.SetLanguage(a[1]); return Loc.Language;
                case "words": { string t = a[1] == "f" ? Loc.F("BÖLÜM {0}", 7) + "  (3 / 5)" : Loc.T(string.Join(" ", a.Skip(2)).Trim()); return t + "\n" + Words.Pack(t).Replace('\u0001', '<').Replace('\u0002', '>').Replace('\u0003', '|'); }
                case "bump": return driver.Sync.Town.Bump(F(a[1]));
                case "cam": {
                    // cam <vehicle> right up forward: a camera next to a vehicle that looks at it. "cam off" ends it.
                    if (labCamera != null) UnityEngine.Object.Destroy(labCamera);
                    if (a[1] == "off") return "";
                    Transform b = a[1] == "friend" ? driver.Avatars.AnyBody() : driver.Sync.Vehicles.Find(a[1]).BodyTransform;
                    labCamera = new GameObject("LabCamera"); var c = labCamera.AddComponent<Camera>(); c.depth = 100f; c.fieldOfView = 40f; c.nearClipPlane = 0.05f;
                    labCamera.transform.SetParent(b, false); labCamera.transform.position = b.position + b.right * F(a[2]) + b.up * F(a[3]) + b.forward * F(a[4]); labCamera.transform.LookAt(b.position + b.up * 1.1f, b.up);
                    return "";
                }
                case "shot":
                    ScreenCapture.CaptureScreenshot(Path.Combine(output, Path.GetFileName(a[1]) + ".png"));
                    return "";
                case "capture": new GameWorld().Capture(); return GameWorld.LastCaptureMs.ToString("0") + " ms " + GameWorld.LastCaptureChars + " chars";
                case "ids": return Ids();
                case "objects": return driver.Sync.Objects.Dump();
                case "cars": return driver.Sync.Vehicles.Dump();
                case "spend": return PlayerEconomy.Instance.TrySpend(int.Parse(a[1])) + " " + PlayerEconomy.Instance.Money;
                case "card": CreditCard.Instance.Deposit(int.Parse(a[1])); return CreditCard.Instance.Balance.ToString();
                case "log": BankLedger.Log("Lab", int.Parse(a[1]), false); return BankLedger.All.Count.ToString();
                case "clock": TimeOfDay.Instance.AdvanceHours(F(a[1])); return "";
                case "item": { var g = GarbageItem.SpawnForRestore(string.Join(" ", a.Skip(1)), Ahead(), Quaternion.identity, 2, 7); if (g != null) g.despawnSeconds = 0f; return g == null ? "no template" : g.name; }
                case "names": { ProductLibrary.FindTemplate("x"); var map = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(ProductLibrary), "map").GetValue(null); return string.Join("\n", map.Keys.Cast<string>().OrderBy(x => x, StringComparer.Ordinal).Take(80)); }
                case "lift": { var c = driver.Sync.Objects.Find(a[1]); c.transform.position += Vector3.up * F(a[2]); driver.Sync.Objects.KeepMoved(); return c.name; }
                case "nudge": { var c = driver.Sync.Objects.Find(a[1]); c.transform.position += new Vector3(F(a[2]), 0f, 0f); return c.name; }
                case "totestock": ToteSystem.AddStock(int.Parse(a[1])); return ToteSystem.Stock.ToString();
                case "bagstock": HarmonyLib.Traverse.Create(BagSystem.Instance).Field("stock").SetValue(int.Parse(a[1])); return BagSystem.Instance.Stock.ToString();
                case "bag": { var b = BagSystem.Instance.SpawnBagForRestore(int.Parse(a[1]), Ahead(), Quaternion.identity); b.TryAdd("Lab", 5); b.TryAdd("Lab two", 6); return b.name; }
                case "take": return Nearest<IInteractable>(a[1]);
                case "drop": BagSystem.Instance.RequestDrop(); HeavyCarrySystem.Instance.RequestDrop(); return "";
                case "hands": return "bag " + (BagSystem.Instance.Current == null ? "none" : BagSystem.Instance.Current.Count + " items") + ", heavy " + (HeavyCarrySystem.Instance.HeldItem == null ? "none" : HeavyCarrySystem.Instance.HeldItem.name);
                case "can": {
                    var c = driver.Sync == null ? UnityEngine.Object.FindObjectsByType<GarbageCan>(FindObjectsSortMode.None).First(x => SaveableIdentity.IdFor(x) == a[2]) : driver.Sync.Cans.Find(a[2]);
                    if (a[1] == "open") { PileDigCan p = c.GetComponentInChildren<PileDigCan>() ?? c.GetComponentInParent<PileDigCan>(); if (p != null) PileDigScreen.Open(p); else RummageScreen.Open(c); return p == null ? "rummage" : "pile"; }
                    var pile = c.CapturePile();
                    return "depth " + c.Depth + " cooldown " + N(c.CooldownRemaining) + " pieces " + (pile == null ? -1 : pile.pieces.Count) + " digging " + PileDigScreen.IsOpen + " rummaging " + RummageScreen.IsOpen;
                }
                case "closedig": HarmonyLib.Traverse.Create(UnityEngine.Object.FindFirstObjectByType<PileDigScreen>()).Field("closeRequested").SetValue(true); return "";
                case "home": { var m = UnityEngine.Object.FindObjectsByType<MotelRoom>(FindObjectsInactive.Include, FindObjectsSortMode.None).OrderBy(x => x.RoomNumber).First(); bool ok = m.TryRent((RentPlan)int.Parse(a[1]), out string why); return ok + " " + why; }
                case "motel": return string.Join(", ", UnityEngine.Object.FindObjectsByType<MotelRoom>(FindObjectsInactive.Include, FindObjectsSortMode.None).OrderBy(x => x.RoomNumber).Select(x => x.RoomNumber + (x.IsRented ? " rented" : " free")));
                case "tote": {
                    if (a[1] == "new") {
                        ProductLibrary.FindTemplate("x");
                        var map = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(ProductLibrary), "map").GetValue(null);
                        ToteSystem.Park(); ToteSystem.EnsureOpen();
                        foreach (string n in map.Keys.Cast<string>().OrderBy(x => x, StringComparer.Ordinal).Take(3))
                            ToteSystem.Add(ProductLibrary.FindTemplate(n).gameObject, n, 21, default, new List<ToteData>());
                        ToteHold.Instance.HoldCurrent();
                    }
                    if (a[1] == "drop") ToteHold.Instance.DropInFront();
                    ToteData t = ToteSystem.Current;
                    return "holding " + ToteHold.IsHolding + " items " + (t == null ? -1 : t.items.Count) + " value " + (t == null ? 0 : t.Total);
                }
                case "sort": {
                    var scr = UnityEngine.Object.FindFirstObjectByType<KapDuzenleEkrani>(); var t = HarmonyLib.Traverse.Create(scr);
                    object A() => t.Field("secili").GetValue(); object B() => t.Field("karsi").GetValue();
                    int Count(object k) => k == null ? -1 : (int)HarmonyLib.AccessTools.Method(typeof(KapDuzenleEkrani), "Adet").Invoke(null, new[] { k });
                    void All(object x, object y) => HarmonyLib.AccessTools.Method(typeof(KapDuzenleEkrani), "TopluTasi").Invoke(scr, new[] { x, y, (object)-1 });
                    if (a[1] == "open") t.Method("Ac").GetValue();
                    if (a[1] == "out") All(A(), B());
                    if (a[1] == "in") All(B(), A());
                    if (a[1] == "next") t.Method("SagDegistir", 1).GetValue();
                    if (a[1] == "new") t.Method("BosKutuAc").GetValue();
                    if (a[1] == "newbag") t.Method("BosPosetAc").GetValue();
                    if (a[1] == "close") t.Method("Kapat").GetValue();
                    return "open " + KapDuzenleEkrani.IsOpen + " hand " + Count(A()) + " other " + Count(B()) + " of " + t.Field("kaplar").GetValue<System.Collections.IList>().Count + " stock " + ToteSystem.Stock + " says " + t.Field("uyariMetni").GetValue() + "\n" + driver.Sync.Sorting.Dump();
                }
                case "street": {
                    // street on|off: the setting since game 1.3.1 | street KEY: how long this bag lies in the street | street age KEY hours
                    if (a[1] == "on" || a[1] == "off") { OynanisAyar.PosetTopla = a[1] == "on"; return ""; }
                    var bag = (GarbageBag)driver.Sync.Objects.Find(a[a.Length > 3 ? 2 : 1]);
                    if (bag == null) return "gone";
                    if (a.Length > 3) bag.SokakSaat = Mathf.Max(0.01f, TamirAtolyesi.Simdi - F(a[3]));
                    return N(bag.SokakSaat) + " in the street " + SokakPosetTemizligi.Sokakta(bag) + " now " + N(TamirAtolyesi.Simdi);
                }
                case "paper": { var h = (HeavyItem)driver.Sync.Objects.Find(a[1]); if (a.Length > 2) h.EkspertizBelgesi = a[2] == "1"; return h.Belgeli + " ad " + (h.IlanId ?? ""); }
                case "putaway": if (BagSystem.EldeBos) BagSystem.Instance.CantayaKoy(); else if (ToteHold.EldeBos) ToteHold.Instance.CantayaKoy(); else return "nothing empty in hand"; return "bags " + BagSystem.Instance.Stock + " totes " + ToteSystem.Stock;
                case "stocks": return "bags " + BagSystem.Instance.Stock + " totes " + ToteSystem.Stock;
                case "clothes": return driver.Avatars.DumpClothes();
                case "snow": { TimeOfDay d = TimeOfDay.Instance; string days = ""; for (int i = 0; i < 12; i++) days += HavaDurumu.KarGunu(d.Day + i) ? "1" : "0"; return "lies " + N(HavaDurumu.KarBirikim) + " now " + HavaDurumu.Simdi + " days " + days; }
                case "gift": {
                    // Puts a present in the dumpster this player is digging in, and opens it.
                    var scr = UnityEngine.Object.FindFirstObjectByType<PileDigScreen>(); var stage = HarmonyLib.Traverse.Create(scr).Field("stage").GetValue<PileDigStage>();
                    if (a[1] == "put") {
                        GarbageItem g = YeniGanimetSet.Find("Açılmamış Hediye").item;
                        PileDigStage.Piece p = stage.SpawnFree(g.gameObject, (stage.InteriorMin + stage.InteriorMax) * 0.5f, new Vector2(0.01f, 10f), g); p.exposure = 1f;
                        scr.StartCoroutine((System.Collections.IEnumerator)HarmonyLib.AccessTools.Method(typeof(PileDigScreen), "HediyeAc").Invoke(scr, new object[] { p }));
                    }
                    return "digging " + PileDigScreen.IsOpen + " busy " + (HarmonyLib.Traverse.Create(scr).Field("insp").GetValue() != null);
                }
                case "scale": {
                    var w = UnityEngine.Object.FindFirstObjectByType<WeighStation>(FindObjectsInactive.Include);
                    if (a[1] == "in") w.WeighIn(F(a[2]));
                    if (a[1] == "out") w.WeighOut(F(a[2]));
                    if (a[1] == "collect") w.Collect();
                    if (a[1] == "handin") {
                        // The same call the physics engine makes when a bag falls into the zone.
                        var zone = UnityEngine.Object.FindFirstObjectByType<ScrapDropZone>(FindObjectsInactive.Include);
                        var b = driver.Sync.Objects.Find(a[2]);
                        HarmonyLib.AccessTools.Method(typeof(ScrapDropZone), "OnTriggerEnter").Invoke(zone, new object[] { b.GetComponentInChildren<Collider>() });
                    }
                    return w.State + " gross " + N(w.Gross) + " load " + N(w.DroppedKg) + " pays " + w.Payable;
                }
                case "truck": {
                    var v = UnityEngine.Object.FindObjectsByType<DDS.Vehicles.VehicleEnterExit>(FindObjectsSortMode.None).Where(x => x.GetComponentInChildren<VehicleCargoBed>() != null || x.GetComponentInParent<VehicleCargoBed>() != null || Vehicles.BodyOf(x) != null && Vehicles.BodyOf(x).GetComponentInChildren<VehicleCargoBed>() != null)
                        .OrderBy(x => SaveableIdentity.IdFor(x), StringComparer.Ordinal).FirstOrDefault();
                    return v == null ? "none, beds: " + UnityEngine.Object.FindObjectsByType<VehicleCargoBed>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length : SaveableIdentity.IdFor(v);
                }
                case "toscale": {
                    var z = UnityEngine.Object.FindFirstObjectByType<WeighBridgeZone>(FindObjectsInactive.Include);
                    var box = z.GetComponent<BoxCollider>();
                    var rb = Vehicles.BodyOf(DDS.Vehicles.VehicleEnterExit.Active);
                    Vector3 at = z.transform.TransformPoint(box.center); at.y = box.bounds.min.y + F(a[1]);
                    rb.position = at; rb.rotation = z.transform.rotation; rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
                    rb.transform.SetPositionAndRotation(at, z.transform.rotation);
                    return at.ToString("F2");
                }
                case "bridge": {
                    var z = UnityEngine.Object.FindFirstObjectByType<WeighBridgeZone>(FindObjectsInactive.Include);
                    return "present " + z.TruckPresent + " stopped " + z.TruckStopped + " on " + z.FullyOnPlatform + " weighing " + z.IsWeighing + " kg " + N(z.LiveKg);
                }
                case "hostonly": {
                    // What a guest may not do yet.
                    int before = HostOnly.Refused, tried = 0;
                    string absent = "", why = "";
                    void Also<T>(Action<T> act) where T : UnityEngine.Object
                    {
                        T x = UnityEngine.Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);
                        if (x == null) absent += " " + typeof(T).Name; else { tried++; act(x); }
                    }
                    Also<UsedCarMarket>(x => x.TryBuy(null, out why));
                    Also<KargoOtomati>(x => x.EkranaGir());
                    Also<DDS.Jobs.JobBoardManager>(x => x.Accept("x"));
                    Also<JobManager>(x => x.AcceptJob());
                    Also<ShopManager>(x => x.ToggleOpen());
                    Also<ShopShelf>(x => x.Interact());
                    Also<DDS.Story.CargoCaptain>(x => x.TryCallShip(out _));
                    return "refused " + (HostOnly.Refused - before) + " of " + tried + " text " + why + (absent == "" ? "" : " (not in this world:" + absent + ")");
                }
                case "lobby": driver.Steam.Host(4); return "";
                case "lobbyinfo": return "lobby " + driver.Steam.HasLobby + " message " + driver.Steam.Message;
                case "menuwindow": driver.Menu.Show(a[1] == "on"); return "";
                case "tool": if (a[1] == "crowbar") Crowbar.ApplySave(true); else Sneakers.ApplySave(true); return "";
                case "tools": return "crowbar " + Crowbar.CaptureOwned() + " sneakers " + Sneakers.CaptureOwned() + " home " + UnityEngine.Object.FindObjectsByType<MotelRoom>(FindObjectsInactive.Include, FindObjectsSortMode.None).Any(x => x.IsRented) + " rep " + DDS.Progression.Reputation.Points;
                case "rep": DDS.Progression.Reputation.ApplySave(int.Parse(a[1])); return "";
                case "drive": { var v = UnityEngine.Object.FindObjectsByType<DDS.Vehicles.VehicleEnterExit>(FindObjectsSortMode.None).First(x => SaveableIdentity.IdFor(x).Contains(a[1])); v.Enter(); return v.IsOccupied.ToString(); }
                case "ride": return "riding " + (Riding.Car == null ? "nothing" : SaveableIdentity.IdFor(Riding.Car)) + " body " + GameWorld.Player.gameObject.activeSelf + " camera " + (Camera.main == null ? "none" : N(Vector3.Distance(Camera.main.transform.position, Riding.Car == null ? GameWorld.Player.transform.position : Riding.Car.BodyTransform.position)));
                case "unride": return Riding.TryLeave() ? "True" : Riding.Refusal;
                case "conditions": return driver.Sync.Vehicles.DumpConditions();
                case "addfuel": return N(driver.Sync.Vehicles.Find(a[1]).Fuel.AddLiters(F(a[2])));
                case "wear": {
                    // Paint, refuel, damage and new tyres, the way the shops leave a vehicle behind.
                    var v = driver.Sync.Vehicles.Find(a[1]);
                    v.GetComponent<PaintableVehicle>()?.ApplyHex(a[2]);
                    v.Fuel?.ApplyLiters(F(a[3]));
                    v.Damage?.SetDamage(F(a[4]));
                    AracLastik.Al(v)?.Degistir(int.Parse(a[5]));
                    return v.GetComponent<PaintableVehicle>() == null ? "no paint" : "ok";
                }
                case "market": return Market(a);
                case "auction": return Auctions(a);
                case "stall": return Stalls(a);
                case "shop": return Shop(a);
                case "neighbour": return Neighbour(a);
                case "counter": return Counter(a);
                case "stream": {
                    var m = DDS.Streaming.StreamManager.Ensure(); string why = ""; var t = HarmonyLib.Traverse.Create(m);
                    switch (a[1])
                    {
                        case "account": return m.TryCreateAccount(a[2], out why) + " " + why;
                        case "start": return m.StartStream(out why) + " " + why;
                        case "stop": m.StopStream("lab"); return "";
                        case "donate": t.Method("Donate", "lab", int.Parse(a[2]), "hi").GetValue(); return m.Balance.ToString();
                        case "cash": return m.TryWithdraw(out why) + " " + why;
                        case "live": return m.IsLive + " viewers " + m.ViewerCount + " hype " + N(m.Hype01) + " battery " + N(m.Battery01) + " request " + m.RequestProgress;
                        case "event": if (a[2] == "sold") DDS.Streaming.StreamEvents.ReportMarketSold(5); else DDS.Streaming.StreamEvents.ReportRummage(int.Parse(a[3]), "Lab"); return "";
                        case "hype": t.Field("hype").SetValue(F(a[2])); return "";
                        case "closesummary": { var ui = DDS.Streaming.StreamOverlayUI.Get(); if (ui != null) HarmonyLib.Traverse.Create(ui).Method("CloseSummary").GetValue(); return ""; }
                    }
                    return driver.Sync.Channel.Dump();
                }
                case "door": {
                    // door keys | open | use key... | at key... | angle key... | locked key... | rent. A key contains spaces.
                    var doors = driver.Sync.Doors; string key = string.Join(" ", a.Skip(2)); Component d = a.Length > 2 ? doors.Find(key) : null;
                    switch (a[1])
                    {
                        case "keys": return "double " + doors.Doubles + "\n" + doors.Keys();
                        case "use": if (d is DepoKepenk roll) roll.Toggle(); else ((IInteractable)d).Interact(); return "";
                        case "at": { Vector3 p = d.transform.position; return N(p.x) + " " + N(p.y) + " " + N(p.z); }
                        case "locked": return (d is HouseDoor h ? h.LockedForPlayer : d is MotelDoor m ? m.LockedForPlayer : d is SurguKapi s && s.kilitli).ToString();
                        case "shape": {
                            // Really moved, not only "open" in a field.
                            if (d is DepoKepenk) return HarmonyLib.Traverse.Create(d).Field("acik").GetValue().ToString();
                            if (d is SurguKapi) return N(HarmonyLib.Traverse.Create(d).Field("t").GetValue<float>());
                            return N(HarmonyLib.Traverse.Create(d).Field("currentAngle").GetValue<float>());
                        }
                        case "auto": return Convert.ToString(HarmonyLib.Traverse.Create(d).Field(d is SurguKapi ? "otoKapanma" : "autoCloseDelay").GetValue(), CultureInfo.InvariantCulture);
                        case "cargates": {
                            // The two kinds that open for cars only: place and open or not.
                            var x = UnityEngine.Object.FindFirstObjectByType<AracOtomatikKapi>(); var y = UnityEngine.Object.FindFirstObjectByType<OtoKepenk>();
                            Vector3 p = x.merkez, q = y.esik + y.disari.normalized * 6f;
                            return N(p.x) + " " + N(p.y) + " " + N(p.z) + " " + x.GetComponent<SurguKapi>().Acik + " " + N(q.x) + " " + N(q.y) + " " + N(q.z) + " " + HarmonyLib.Traverse.Create(y).Field("hedefAcik").GetValue();
                        }
                        case "gate": {
                            var g = UnityEngine.Object.FindFirstObjectByType<SurguluKapi>(); if (g == null) return "none";
                            Vector3 p = HarmonyLib.Traverse.Create(g).Field("alanMerkez").GetValue<Vector3>(); return N(p.x) + " " + N(p.y) + " " + N(p.z) + " " + g.IsOpen;
                        }
                        case "buy": { bool ok = OyuncuDeposu.Instance.SatinAl(out string why); return ok + " " + why; }
                        case "depot": { var o = OyuncuDeposu.Instance; return "owned " + o.Owned + " bought " + o.SatinAlindi + " until " + o.KiraBitisGun; }
                        case "rent": { bool ok = OyuncuDeposu.Instance.KiraOde(out string why); return ok + " " + why; }
                    }
                    return doors.Dump();
                }
                case "usable": // Every kind of thing in this world that the E key works on, with how many. "+" also counts switched off ones.
                    return string.Join("\n", UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(x => x is IInteractable)
                        .GroupBy(x => x.GetType().Name).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count(x => x.isActiveAndEnabled) + " + " + g.Count(x => !x.isActiveAndEnabled)));
                case "read": {
                    // A static field or property of the game: read Type member
                    var t = HarmonyLib.AccessTools.TypeByName(a[1]); var p = HarmonyLib.AccessTools.Property(t, a[2]);
                    return Convert.ToString(p != null ? p.GetValue(null) : HarmonyLib.AccessTools.Field(t, a[2]).GetValue(null), CultureInfo.InvariantCulture);
                }
                case "present": {
                    // How many of these components are in the world, switched off ones too.
                    var all = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                    return string.Join("\n", a.Skip(1).Select(n => n + " " + all.Count(x => x.GetType().Name == n) + " active " + all.Count(x => x.GetType().Name == n && x.isActiveAndEnabled)));
                }
                case "job": {
                    // job info | start n | use n i | finish n | board | parcel i (put it at its address)
                    int n = a.Length == 3 || a.Length == 4 ? int.Parse(a[2]) : 0;
                    var jobs = driver.Sync.OfficeJobs;
                    if (a[1] == "start") return (n == 0 ? KargoIsi.Instance.Basla() : n == 1 ? HirdavatIsi.Instance.Basla() : TatilNakliyesi.Instance.Basla()) ?? "started";
                    if (a[1] == "finish") return (n == 0 ? KargoIsi.Instance.Bitir() : n == 1 ? HirdavatIsi.Instance.Bitir() : TatilNakliyesi.Instance.Bitir()).ToString();
                    if (a[1] == "use") jobs.Use(n, int.Parse(a[3]));
                    if (a[1] == "newday") foreach (string k in new[] { "isGun_kargo", "isGun_hirdavat", "isGun_tatil" }) GorevKayit.Yaz(k, 0);
                    if (a[1] == "address")
                    {
                        object load = ((System.Collections.IList)HarmonyLib.AccessTools.Field(typeof(KargoIsi), "paketler").GetValue(KargoIsi.Instance))[n];
                        Vector3 p = KargoIsi.Instance.adresler[HarmonyLib.Traverse.Create(load).Field("adres").GetValue<int>()].nokta;
                        return N(p.x) + " " + N(p.y) + " " + N(p.z);
                    }
                    if (a[1] == "goto") { Vector3 p = jobs.Thing(0, n).transform.position; GameWorld.Player.Teleport(p + new Vector3(0f, 0.2f, -1.2f), 0f); return ""; }
                    if (a[1] == "hold") { var h = jobs.Thing(0, n).GetComponent<HeavyItem>(); return HeavyCarrySystem.Instance.PickUp(h).ToString(); }
                    if (a[1] == "onto")
                    {
                        // Put the parcel on the load floor of the job's truck, the way the game does when it settles.
                        var h = HeavyCarrySystem.Instance.TakeHeld(); if (h == null) return "nothing held";
                        var truck = HarmonyLib.Traverse.Create(KargoIsi.Instance).Field("arac").GetValue<GameObject>();
                        var bed = truck.GetComponentInChildren<VehicleCargoBed>(); var box = bed.GetComponent<BoxCollider>();
                        bed.AnchorForRestore(h.transform, box.center + new Vector3(0f, -box.size.y * 0.5f + 0.05f, 0f), Quaternion.identity);
                        Physics.SyncTransforms();
                        return truck.name;
                    }
                    if (a[1] == "harbour") { Vector3 p = TatilNakliyesi.Instance.limanNokta; return N(p.x + 5f) + " " + N(p.y + 1f) + " " + N(p.z); }
                    if (a[1] == "all") return string.Join("\n", UnityEngine.Object.FindObjectsByType<KargoPaketi>(FindObjectsInactive.Include, FindObjectsSortMode.None).Select(x => x.name + " no " + x.no + " active " + x.gameObject.activeInHierarchy + " parent " + (x.transform.parent == null ? "-" : x.transform.parent.name) + " " + x.transform.position.ToString("F1") + " mine " + (KargoIsi.Instance != null && Enumerable.Range(0, ((System.Collections.IList)HarmonyLib.AccessTools.Field(typeof(KargoIsi), "paketler").GetValue(KargoIsi.Instance)).Count).Any(i => jobs.Thing(0, i) == x))));
                    if (a[1] == "loaded") return (jobs.Thing(0, n) != null && jobs.Thing(0, n).GetComponentInParent<VehicleCargoBed>() != null).ToString();
                    if (a[1] == "put") { var h = HeavyCarrySystem.Instance.TakeHeld(); if (h == null) return "nothing held"; var at = new Vector3(F(a[2]), F(a[3]) + 0.4f, F(a[4])); h.transform.position = at; if (h.Body != null) { h.Body.isKinematic = false; h.Body.position = at; h.Body.linearVelocity = Vector3.zero; } return "put"; }
                    if (a[1] == "board")
                    {
                        var m = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                        return "boards " + m.Count(x => x.GetType().Name == "JobBoard" && x.gameObject.activeInHierarchy) + " modules " + string.Join(" ", m.Where(x => x is DDS.Jobs.IJobModule).Select(x => ((DDS.Jobs.IJobModule)x).JobId + (x.isActiveAndEnabled ? "" : "(off)")));
                    }
                    return jobs.Dump();
                }
                case "qcard": {
                    if (a[1] == "show") DDS.Progression.QuestHud.Get().ShowQuest("LAB", "Test quest", new[] { "one", "two" });
                    if (a[1] == "real") { DDS.Progression.QuestHud.Get().ShowQuest(Loc.F("BÖLÜM {0}", 2), "Kantarın Yolu".L(), new[] { "Tezgah artık senin işin. Pazar Salı ve Cuma günleri kurulur.".L(), Loc.F("Büfeden atıştırmalık al  {0}/{1}", 1, 2), "Kantar artık düzenli kazanç kapın.".L() + "  ($40 / $300)" }); DDS.Progression.QuestHud.Get().SetStepText(1, Loc.F("Büfeden atıştırmalık al  {0}/{1}", 2, 2)); }
                    if (a[1] == "done") DDS.Progression.QuestHud.Get().SetStepDone(1, true);
                    if (a[1] == "text") DDS.Progression.QuestHud.Get().SetStepText(0, "one (1 / 2)");
                    if (a[1] == "clear") DDS.Progression.QuestHud.Get().Clear();
                    return QuestCard.Shown;
                }
                case "exit": DDS.Vehicles.VehicleEnterExit.Active.Exit(); return "";
                case "driveto": { var rb = Vehicles.BodyOf(DDS.Vehicles.VehicleEnterExit.Active); var p = new Vector3(F(a[1]), F(a[2]), F(a[3])); rb.position = p; rb.transform.position = p; rb.linearVelocity = Vector3.zero; return ""; }
                case "push": { var v = DDS.Vehicles.VehicleEnterExit.Active; var rb = v.GetComponentInParent<Rigidbody>() ?? v.GetComponentInChildren<Rigidbody>(); rb.position += new Vector3(F(a[1]), F(a[2]), F(a[3])); return rb.position.ToString(); }
                case "quit": Application.Quit(); return "";
                default: throw new ArgumentException("unknown command");
            }
        }

        private static readonly float[] lag = new float[3];
        private static string pipe = "off";
        private static float load;
        private static NarrowTransport narrow;
        private static LaggyTransport slow;
        private static ITransport Slow(ITransport t)
        {
            narrow = pipe == "off" ? null : new NarrowTransport(t, () => Time.realtimeSinceStartupAsDouble) { Forget = pipe == "forget", Load = load };
            return Lag(narrow ?? t);
        }
        private static ITransport Lag(ITransport t) { slow = new LaggyTransport(t, () => Time.realtimeSinceStartupAsDouble); SetLag(); return slow; }
        private static void SetLag() { if (slow != null) { slow.Delay = lag[0]; slow.Jitter = lag[1]; slow.Loss = lag[2]; } }

        private string Stalls(string[] a)
        {
            var s = DDS.FleaMarket.PlayerMarketStall.Instance; var st = driver.Sync.Stall;
            var man = UnityEngine.Object.FindFirstObjectByType<DDS.FleaMarket.MarketCustomerManager>(FindObjectsInactive.Include);
            DDS.FleaMarket.MarketCustomer Who() => a.Length > 2 ? st.Find(int.Parse(a[2])) : man.Customers.FirstOrDefault(x => x != null && (x.State == DDS.FleaMarket.MarketCustomer.TalkState.Awaiting || x.State == DDS.FleaMarket.MarketCustomer.TalkState.Talking));
            Component Thing() => driver.Sync.Objects.Find(a[2]);
            switch (a[1])
            {
                case "open": DDS.FleaMarket.PlayerMarketStall.HikayeIzni = () => true; s.Ac(); return ""; // As if today is market day.
                case "rent": { bool ok = s.TryRent(out string why); return ok + " " + why; }
                case "close": s.CloseEarly(); return "";
                case "reopen": return s.Reopen().ToString();
                case "at": { Vector3 p = a.Length > 2 ? s.FrontPoint : s.StallCenter; return N(p.x) + " " + N(p.y + 0.3f) + " " + N(p.z); }
                case "put": { var c = Thing(); Vector3 p = s.StallCenter + new Vector3(F(a[3]), 0.4f, F(a[4])); var rb = c.GetComponent<Rigidbody>(); c.transform.position = p; if (rb != null) { rb.position = p; if (!rb.isKinematic) rb.linearVelocity = Vector3.zero; } return N(p.x) + " " + N(p.z); }
                case "lay": { var c = Thing(); if (c == null) return "gone"; if (c is GarbageBag b) s.Ser(b); else s.Ser(((WorldTote)c).data, c.gameObject); return ""; }
                case "take": { var c = Thing(); if (c == null) return "gone"; c.GetComponent<DDS.FleaMarket.TezgahSergi>().GeriAl(); return ""; }
                case "tags": return string.Join("\n", UnityEngine.Object.FindObjectsByType<HeavyItem>(FindObjectsSortMode.None).Where(x => s.IsListed(x)).Select(x => { DDS.FleaMarket.PlayerMarketStall.TryGetListedPrice(x, out int price); return driver.Sync.Objects.KeyOf(x) + " " + x.DisplayName + " $" + price; }).OrderBy(x => x, StringComparer.Ordinal));
                case "saved": { SaveData d = SaveOrchestrator.Capture(); return d.playerStall.sergi.Count + " rented " + d.playerStall.rentedDay; }
                case "spawn": HarmonyLib.AccessTools.Method(man.GetType(), "SpawnCustomer").Invoke(man, new object[] { true }); return man.Customers.Count.ToString();
                case "stop": HarmonyLib.AccessTools.Field(man.GetType(), "nextSpawn").SetValue(man, a[2] == "on" ? 1e9f : 0f); return "";
                case "places": return st.DumpPlaces();
                case "talk": { var c = Who(); if (c == null) return "nobody"; c.Interact(); return c.CustomerName; }
                case "talking": return DDS.FleaMarket.NegotiationUI.IsOpen + " " + (DDS.FleaMarket.NegotiationUI.Customer == null ? "-" : DDS.FleaMarket.NegotiationUI.Customer.CustomerName + " " + DDS.FleaMarket.NegotiationUI.Customer.State);
                case "accept": case "ask": case "decline": case "counter": {
                    // The buttons of the haggle screen.
                    var ui = UnityEngine.Object.FindFirstObjectByType<DDS.FleaMarket.NegotiationUI>(FindObjectsInactive.Include); var t = HarmonyLib.Traverse.Create(ui);
                    if (a[1] == "counter") t.Field("counterValue").SetValue(int.Parse(a[2]));
                    t.Method(a[1] == "accept" ? "OnAccept" : a[1] == "ask" ? "OnAsk" : a[1] == "decline" ? "OnDecline" : "OnSend").GetValue(); return "";
                }
                case "walkaway": { var ui = UnityEngine.Object.FindFirstObjectByType<DDS.FleaMarket.NegotiationUI>(FindObjectsInactive.Include); HarmonyLib.Traverse.Create(ui).Method("Close", true).GetValue(); return ""; }
                case "summary": { var ui = UnityEngine.Object.FindFirstObjectByType<DDS.FleaMarket.StallSummaryUI>(FindObjectsInactive.Include); if (ui == null) return "none"; var o = HarmonyLib.Traverse.Create(ui).Field("overlay").GetValue<GameObject>(); bool on = o != null && o.activeSelf; if (a.Length > 2 && on) HarmonyLib.Traverse.Create(ui).Method("Close").GetValue(); return on.ToString(); }
            }
            return st.Dump();
        }

        private static Vector3 By<T>(float away) where T : Component { Transform t = UnityEngine.Object.FindFirstObjectByType<T>().transform; return t.position + t.forward * away + Vector3.up * 0.4f; }

        private string Counter(string[] a)
        {
            Type screen = null; if (a.Length > 2) screen = HarmonyLib.AccessTools.TypeByName(a[2]);
            object Ui() => UnityEngine.Object.FindFirstObjectByType(screen, FindObjectsInactive.Include);
            var shop = UnityEngine.Object.FindFirstObjectByType<TamirAtolyesi>();
            DepoYerlesim depot = DepoYerlesim.Instance;
            switch (a[1])
            {
                case "holding": return driver.Sync.Counters.Dump();
                case "at": { var c = (Component)Ui(); Vector3 p = c.transform.position + c.transform.forward * 1.5f; return N(p.x) + " " + N(p.y + 0.3f) + " " + N(p.z); }
                case "use": ((IInteractable)Ui()).Interact(); return "";
                case "isopen": return HarmonyLib.Traverse.Create(screen).Property("IsOpen").GetValue().ToString();
                case "close": HarmonyLib.Traverse.Create(Ui()).Method("Kapat").GetValue(); return "";
                case "list": { var l = HarmonyLib.Traverse.Create(Ui()).Field("kalemler").GetValue<List<ElektronikAlimNoktasi.Kalem>>(); return string.Join("\n", l.Select(x => x.ad + " " + x.teklif + " " + x.secili)); }
                case "sell": HarmonyLib.Traverse.Create(Ui()).Method("SeciliSat").GetValue(); return HarmonyLib.Traverse.Create(Ui()).Field("odenen").GetValue().ToString();
                case "kinds": return string.Join(" ", depot.turler.Select(x => x.id)) + " places " + string.Join(" ", depot.yuvalar.Select(x => x.tur));
                case "furniture": return GorevKayit.Al(depot.anahtar) + "\n" + string.Join("\n", HarmonyLib.Traverse.Create(depot).Field("_kurulu").GetValue<GameObject[]>().Select((x, i) => i + " " + (x == null ? "-" : x.name)));
                case "bodies": return string.Join(" ", HarmonyLib.Traverse.Create(depot).Field("_kurulu").GetValue<GameObject[]>().Select(x => x == null ? 0 : x.GetInstanceID())); // Changes when the game builds it again.
                case "furnish": GorevKayit.BitYaz(depot.anahtar, int.Parse(a[2])); HarmonyLib.Traverse.Create(depot).Method("Koy", int.Parse(a[2])).GetValue(); return "";
                case "depot": { Vector3 p = depot.transform.TransformPoint(depot.yuvalar[0].yerel); return N(p.x) + " " + N(p.y + 0.3f) + " " + N(p.z); }
                case "part": { var k = PcParcaKatalog.Get().parcalar[int.Parse(a[2])]; PcDurum.Tak(k, 90, 80); return k.ad; }
                case "parts": return string.Join(" ", Enumerable.Range(0, PcDurum.TurSayisi).Select(i => GorevKayit.Al("pc_" + i) + ":" + GorevKayit.Al("pcs_" + i)));
                case "carsale": {
                    // The electronics store of 1.3.0 also buys from a car that stands in front of the window.
                    var e = UnityEngine.Object.FindFirstObjectByType<ElektronikAlimNoktasi>();
                    if (a[2] == "at") return N(e.isaretMerkezi.x) + " " + N(e.isaretMerkezi.y) + " " + N(e.isaretMerkezi.z);
                    if (a[2] == "sell") e.AractanSat();
                    if (a[2] == "goods") {
                        ProductLibrary.FindTemplate("x"); var m = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(ProductLibrary), "map").GetValue(null);
                        var l = m.Keys.Cast<string>().OrderBy(x => x, StringComparer.Ordinal).Where(ElektronikAlimNoktasi.ElektronikMi).Take(3).ToList();
                        var b = BagSystem.Instance.SpawnBagForRestore(1, new Vector3(F(a[3]), F(a[4]), F(a[5])), Quaternion.identity); int v = 40; foreach (string n in l) b.TryAdd(n, v += 10);
                        return string.Join(",", l);
                    }
                    return "place " + ElektronikAlimEkrani.AracMerkezi.HasValue;
                }
                case "goods": {
                    // A bag with three things that the pawn shop buys, all with another value.
                    ProductLibrary.FindTemplate("x"); var map = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(ProductLibrary), "map").GetValue(null);
                    var names = map.Keys.Cast<string>().OrderBy(x => x, StringComparer.Ordinal).Where(x => !(bool)HarmonyLib.AccessTools.Method(typeof(PawnAlimNoktasi), "GeriDonusumMu").Invoke(null, new object[] { x })).Skip(int.Parse(a[2])).Take(3).ToList();
                    var b = BagSystem.Instance.SpawnBagForRestore(1, Ahead(), Quaternion.identity); int v = 20 + int.Parse(a[2]);
                    foreach (string n in names) b.TryAdd(n, v += 7);
                    return string.Join(",", names);
                }
                case "broken": {
                    // Something damaged on the drop off spot of the repair shop.
                    for (int i = 0; i < 80; i++)
                    {
                        HeavyItem h = null; try { h = Auction.Create(Auction.LootKey + i, shop.birakmaMerkez + Vector3.up * 0.8f, Quaternion.identity); } catch (Exception) { }
                        if (h == null) continue;
                        if (h.Durumlu && h.GetComponent<CardboardBox>() == null) { h.SaglamlikAyarla(40); return i + " " + h.DisplayName + " costs " + TamirAtolyesi.Hesapla(h).ucret; }
                        UnityEngine.Object.DestroyImmediate(h.gameObject);
                    }
                    return "none";
                }
                case "safe": {
                    var h = Auction.Create(Auction.LootKey + "2007", By<CilingirMasasi>(1.6f), Quaternion.identity); return h == null || h.GetComponent<KilitliKasa>() == null ? "none" : "made " + h.KilitBitis;
                }
                case "antique": {
                    foreach (var c in Resources.FindObjectsOfTypeAll<CollectionItem>().OrderBy(x => x.name, StringComparer.Ordinal))
                    {
                        string n = RuntimeHeavyItem.Anahtar(c.name); if (n.StartsWith("Auction", StringComparison.Ordinal)) continue; HeavyItem t = RuntimeHeavyItem.FindTemplate(n);
                        if (t == null || t.GetComponent<CollectionItem>() == null) continue;
                        GameObject go = UnityEngine.Object.Instantiate(t.gameObject, By<EkspertizMasasi>(1.6f), Quaternion.identity); go.SetActive(true); RuntimeHeavyItem.Mark(go, n);
                        return "made " + n;
                    }
                    return "none of " + Resources.FindObjectsOfTypeAll<CollectionItem>().Length;
                }
                case "pick": return UnityEngine.Object.FindFirstObjectByType<CilingirMasasi>().Baslat((HeavyItem)driver.Sync.Objects.Find(a[2])) ?? "started";
                case "appraise": return UnityEngine.Object.FindFirstObjectByType<EkspertizMasasi>().Baslat((HeavyItem)driver.Sync.Objects.Find(a[2])) ?? "started";
                case "table": { var h = (HeavyItem)driver.Sync.Objects.Find(a[2]); return N(h.KilitBitis) + " " + N(h.EkspertizBitis) + " locked " + (h.Collection != null && h.Collection.AppraisalLocked) + " in it " + h.KasaIci; }
                case "stand": { Vector3 p = By<BirlestirmeTezgahi>(1.7f); return N(p.x) + " " + N(p.y) + " " + N(p.z); }
                case "setbag": {
                    // A bag in front of the workbench with everything for a console set.
                    var set = Tarifler.Setler[0]; ProductLibrary.FindTemplate("x");
                    var map = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(ProductLibrary), "map").GetValue(null);
                    var names = map.Keys.Cast<string>().OrderBy(x => x, StringComparer.Ordinal).Where(x => Tarifler.Uyar(set, 2, x)).Take(2).ToList(); names.Add(set.tam[0]); names.Add(set.tam[1]);
                    var b = BagSystem.Instance.SpawnBagForRestore(1, By<BirlestirmeTezgahi>(1.4f), Quaternion.identity); int v = 30;
                    foreach (string n in names) b.TryAdd(n, v += 5);
                    return names.Count + " " + string.Join(",", names);
                }
                case "bench": {
                    // At the open workbench: chooses the four parts of the set.
                    var t = HarmonyLib.Traverse.Create(Ui()); t.Field("tarif").SetValue(Tarifler.Setler[0].id); t.Method("Oku").GetValue();
                    for (int i = 0; i < 4; i++) t.Method("SetTak", i).GetValue();
                    return t.Property("SetSayi").GetValue().ToString();
                }
                case "make": { var t = HarmonyLib.Traverse.Create(Ui()); t.Method("SetBirlestir").GetValue(); return t.Property("SetSayi").GetValue().ToString(); }
                case "crates": return UnityEngine.Object.FindObjectsByType<UrunKolisi>(FindObjectsSortMode.None).Length.ToString();
                case "shopat": return N(shop.birakmaMerkez.x + 2f) + " " + N(shop.birakmaMerkez.y + 0.5f) + " " + N(shop.birakmaMerkez.z + 2f);
                case "repair": { var h = (HeavyItem)driver.Sync.Objects.Find(a[2]); return shop.TamireVer(h) ?? "taken in until " + N(h.TamirBitis); }
                case "health": { var h = (HeavyItem)driver.Sync.Objects.Find(a[2]); return h == null ? "gone" : h.Saglamlik + " busy " + h.Tamirde; }
            }
            throw new ArgumentException("unknown");
        }

        private static GameObject labCamera;
        private static List<MobilyaAlimNoktasi.Kalem> offers;

        private static string Shop(string[] a)
        {
            string why;
            var yard = UnityEngine.Object.FindFirstObjectByType<MobilyaAlimNoktasi>(FindObjectsInactive.Include);
            switch (a[1])
            {
                case "snacks": {
                    // shop snacks count: a basket with that many of the cheapest thing.
                    var p = SnackCatalog.All.OrderBy(x => x.price).First();
                    int before = Pocket.All().Sum(x => x.count);
                    bool ok = UnityEngine.Object.FindFirstObjectByType<GasStationSnackClerk>().TryBuyCart(new List<KeyValuePair<SnackProduct, int>> { new KeyValuePair<SnackProduct, int>(p, int.Parse(a[2])) }, out why);
                    return ok + " " + p.price + " " + (Pocket.All().Sum(x => x.count) - before) + " " + why;
                }
                case "medicine": { var p = MedicineCatalog.Shop.OrderBy(x => x.price).First(); int before = Pocket.All().Sum(x => x.count); bool ok = UnityEngine.Object.FindFirstObjectByType<PharmacyClerk>().TryBuy(p, out why); return ok + " " + p.price + " " + (Pocket.All().Sum(x => x.count) - before) + " " + why; }
                case "coffee": return DDS.Progression.Kahve.Ic(25f) + " " + DDS.Progression.Kahve.BugunIcilen;
                case "meal": if (a.Length > 2) GorevKayit.Yaz("evYemekGun", TimeOfDay.Instance.Day + 1); return GorevKayit.Al("evYemekGun").ToString();
                case "at": { Vector3 p = yard.alanKok.TransformPoint(yard.alan.center); return N(p.x) + " " + N(p.y) + " " + N(p.z); }
                case "goods": {
                    // Two pieces of furniture in the yard of the furniture shop.
                    var keys = UnityEngine.Object.FindFirstObjectByType<MobilyaciClerk>(FindObjectsInactive.Include).urunler.Where(x => x != null && x.prefab != null && PileDigLoot.HeavyCategory(x.prefab.name) == "MOB\u0130LYA").Select(x => x.prefab.name).Distinct().Take(2).ToList();
                    foreach (string k in keys)
                    {
                        HeavyItem t = RuntimeHeavyItem.FindTemplate(k);
                        GameObject go = UnityEngine.Object.Instantiate(t.gameObject, yard.alanKok.TransformPoint(yard.alan.center) + Vector3.right * (keys.IndexOf(k) * 1.5f - 0.7f), Quaternion.identity);
                        go.SetActive(true);
                        RuntimeHeavyItem.Mark(go, k);
                    }
                    return keys.Count.ToString();
                }
                case "spend": return PlayerEconomy.Instance.TrySpend(int.Parse(a[2])).ToString();
                case "look": offers = yard.Topla(); return string.Join("\n", offers.Select(x => x.ad + " " + x.teklif));
                case "sell": HarmonyLib.Traverse.Create(UnityEngine.Object.FindFirstObjectByType<MobilyaEkrani>(FindObjectsInactive.Include)).Method("Hepsi").GetValue(); return "";
            }
            throw new ArgumentException("unknown");
        }

        private string Neighbour(string[] a)
        {
            var ad = a.Length > 2 ? NpcPazar.Bul(a[2]) : null;
            PazarSatici Who() => Neighbours.Sellers().FirstOrDefault(x => x.Ilan.id == a[2]);
            switch (a[1])
            {
                case "offer": return NpcPazar.Teklif(ad, int.Parse(a[3])).ToString();
                case "accept": return NpcPazar.KabulEt(ad).ToString();
                case "cancel": NpcPazar.Vazgec(ad); return ad.durum.ToString();
                case "at": { var p = Who(); return p == null ? "nobody" : N(p.transform.position.x) + " " + N(p.transform.position.y + 0.2f) + " " + N(p.transform.position.z); }
                case "talk": Who().Interact(); return NpcDialogBubble.IsPlaying.ToString();
                case "pay": HarmonyLib.AccessTools.Method(typeof(PazarSatici), "Teslim").Invoke(Who(), null); return Who().Bitti.ToString();
            }
            return driver.Sync.Neighbours.Dump();
        }

        private string Auctions(string[] a)
        {
            var m = DDS.Phone.StorageAuction.Instance;
            var t = HarmonyLib.Traverse.Create(m);
            var loot = t.Field("loot").GetValue<List<HeavyItem>>();
            switch (a[1])
            {
                case "unlock": m.Unlock(); return "";
                case "again": t.Method("NewListing", TimeOfDay.Instance.Day).GetValue(); return "";
                case "scan": { int d = t.Field("activeDepotIdx").GetValue<int>(); var qr = UnityEngine.Object.FindObjectsByType<DDS.Phone.AuctionQrCode>(FindObjectsInactive.Include, FindObjectsSortMode.None).First(x => x.DepotIndex == d); return m.HandleQrScan(qr) + " " + m.PlayerRegistered; }
                case "bid": m.PlayerBidRaise(int.Parse(a[2])); return "";
                case "auto": m.SetAutoBid(int.Parse(a[2])); return "";
                case "bots": {
                    // What the other bidders may spend; 0 lets the players win.
                    var bots = t.Field("bots").GetValue<System.Collections.IList>(); var f = HarmonyLib.AccessTools.Field(bots.Count == 0 ? typeof(object) : bots[0].GetType(), "budget");
                    for (int i = 0; i < bots.Count; i++) { object b = bots[i]; f.SetValue(b, int.Parse(a[2])); bots[i] = b; }
                    return bots.Count.ToString();
                }
                case "door": m.ActiveDoor.Interact(); return m.ActiveDoor.IsOpen + " locked " + m.ActiveDoor.IsLocked;
                case "at": { Vector3 p = m.ActiveLootArea.transform.TransformPoint(m.ActiveLootArea.center), d = m.ActiveDoor.transform.position; Vector3 o = d - p; o.y = 0f; o = a.Length > 2 ? d + o.normalized * F(a[2]) : p; return N(o.x) + " " + N(d.y + 0.2f) + " " + N(o.z); }
                case "photos": { var x = m.Fotolar; return (x == null ? 0 : x.Length) + " door " + (m.KapiFoto != null); }
                case "loot": return "items " + loot.Count(x => x != null) + " stored " + t.Field("storedLoot").GetValue<List<HeavyItem>>().Count(x => x != null) + " in the room " + loot.Count(x => x != null && m.InDepotRoom(x.transform.position)) + " kinds " + string.Join(",", loot.Where(x => x != null).Select(x => Auction.KeyOf(x)).OrderBy(x => x, StringComparer.Ordinal));
                case "saved": { SaveData d = SaveOrchestrator.Capture(); return "loot " + d.storageAuction.lootItems.Count + " stored " + d.storageAuction.storedItems.Count + " state " + d.storageAuction.state; }
                case "box": { var h = loot.Where(x => x != null && x.GetComponent<CardboardBox>() != null).OrderBy(x => driver.Sync.Objects.KeyOf(x), StringComparer.Ordinal).Skip(a.Length > 2 ? int.Parse(a[2]) : 0).FirstOrDefault(); if (h == null) return "none"; string k = driver.Sync.Objects.KeyOf(h); if (a.Length > 3) return k; HarmonyLib.AccessTools.Method(typeof(CardboardBox), "Open").Invoke(h.GetComponent<CardboardBox>(), null); return k; }
                case "thing": { var h = loot.Where(x => x != null && x.GetComponent<CardboardBox>() == null).OrderBy(x => driver.Sync.Objects.KeyOf(x), StringComparer.Ordinal).FirstOrDefault(); return h == null ? "none" : driver.Sync.Objects.KeyOf(h); }
                case "safe": {
                    // A chest from a unit, already opened by the locksmith.
                    var h = Auction.Create(Auction.LootKey + "2007", Ahead(), Quaternion.identity); var k = h == null ? null : h.GetComponent<KilitliKasa>();
                    if (k == null) return "none"; k.Ac(); return h.name + " " + k.Acik + " " + k.Dolu;
                }
                case "look": { var k = driver.Sync.Objects.Find(a[2]).GetComponent<KilitliKasa>(); k.IcineBak(); return PileDigScreen.IsOpen.ToString(); }
                case "looking": return PileDigScreen.IsOpen.ToString();
                case "hold": return HeavyCarrySystem.Instance.PickUp((HeavyItem)driver.Sync.Objects.Find(a[2])).ToString();
                case "clear": {
                    // Carry everything of mine out of the room.
                    Vector3 c = m.ActiveLootArea.transform.TransformPoint(m.ActiveLootArea.center), dir = m.ActiveDoor.transform.position - c; dir.y = 0f; int n = 0;
                    foreach (HeavyItem h in loot) if (h != null && m.InDepotRoom(h.transform.position)) { Vector3 p = m.ActiveDoor.transform.position + dir.normalized * (6f + n / 6 * 1.2f) + Vector3.Cross(Vector3.up, dir.normalized) * (n % 6 - 3) * 1.2f + Vector3.up * 0.8f; n++; h.transform.position = p; if (h.Body != null) { h.Body.position = p; if (!h.Body.isKinematic) h.Body.linearVelocity = Vector3.zero; } }
                    return n.ToString();
                }
            }
            return driver.Sync.Auction.Dump();
        }

        private string Market(string[] a)
        {
            var m = DDS.Phone.MarketplaceManager.Instance;
            var l = a.Length < 3 ? null : m.Listings.FirstOrDefault(x => x.id == a[2]);
            switch (a[1])
            {
                case "unlock": m.Unlock(); return "";
                case "counting": return (HarmonyLib.Traverse.Create(GorevYoneticisi.Instance).Property("Guncel").GetValue() != null).ToString();
                case "ad": {
                    // The game's own way from a photo of a heavy item: market ad key price
                    var h = (HeavyItem)driver.Sync.Objects.Find(a[2]);
                    var t = new Texture2D(640, 360, TextureFormat.RGB24, false);
                    var rnd = new System.Random(1); var raw = new byte[640 * 360 * 3]; rnd.NextBytes(raw); t.LoadRawTextureData(raw); t.Apply(); // Noise: the largest file a photo can be.
                    var made = m.CreateListing(DDS.Phone.PhotoLibrary.Add((byte[])HarmonyLib.AccessTools.Method("UnityEngine.ImageConversion:EncodeToPNG").Invoke(null, new object[] { t }), h.DisplayName, 0.8f), h, int.Parse(a[3]));
                    return made == null ? "refused" : made.id;
                }
                case "small": { var made = DDS.Phone.PazarKucuk.IlanVer(ToteSystem.Current.items.First(x => !DDS.Phone.PazarKucuk.Kilitli(x)), int.Parse(a[2])); return made == null ? "refused" : made.id; }
                case "offer": l.offerActive = true; l.offerAmount = int.Parse(a[3]); l.offerExpiresAbsHour = DDS.Phone.MarketplaceManager.AbsHour + 12; m.Degisti(); return "";
                case "accept": m.AcceptOffer(l); return l.state.ToString();
                case "reject": m.RejectOffer(l); return l.state.ToString();
                case "cancel": m.Cancel(l); return l.state.ToString();
                case "pack": return DDS.Phone.PazarKucuk.Paketle(l).ToString();
                case "lost": return m.EsyaKayip(l).ToString();
                case "photo": { string f = Path.Combine(DDS.Phone.PhotoLibrary.Dir, l.photoFile); if (!File.Exists(f)) return "none"; using (var h = SHA256.Create()) return new FileInfo(f).Length + " " + BitConverter.ToString(h.ComputeHash(File.ReadAllBytes(f)), 0, 6) + " " + (DDS.Phone.PhotoLibrary.LoadSprite(new DDS.Phone.PhotoLibrary.Photo { file = l.photoFile }) != null); }
                case "zone": {
                    // Put a thing on the post office's loading spot.
                    var c = driver.Sync.Objects.Find(a[2]); var box = ShippingDropZone.Instance.GetComponent<BoxCollider>();
                    Vector3 at = box.bounds.center; if (Physics.Raycast(at, Vector3.down, out RaycastHit hit, 10f, -1, QueryTriggerInteraction.Ignore)) at = hit.point + Vector3.up * 0.3f;
                    var rb = c.GetComponent<Rigidbody>(); c.transform.position = at; if (rb != null) { rb.position = at; if (!rb.isKinematic) rb.linearVelocity = Vector3.zero; }
                    return N(at.x) + " " + N(at.y) + " " + N(at.z);
                }
                case "zoneat": { var b = ShippingDropZone.Instance.GetComponent<BoxCollider>().bounds; return N(b.center.x) + " " + N(b.center.y) + " " + N(b.center.z) + " size " + b.size; }
                case "post": {
                    // Talk to the clerk and press the button.
                    PostOfficeUI.Show();
                    var ui = UnityEngine.Object.FindFirstObjectByType<PostOfficeUI>(FindObjectsInactive.Include);
                    int before = m.Listings.Count(x => x.state == DDS.Phone.MarketplaceManager.State.Kargoda);
                    HarmonyLib.AccessTools.Method(typeof(PostOfficeUI), "DoSend").Invoke(ui, null);
                    int sent = m.Listings.Count(x => x.state == DDS.Phone.MarketplaceManager.State.Kargoda) - before;
                    if (PostOfficeUI.IsOpen) HarmonyLib.AccessTools.Method(typeof(PostOfficeUI), "Close").Invoke(ui, null);
                    return "sent " + sent;
                }
            }
            return driver.Sync.Market.Dump();
        }

        /// <summary>Real purchases through the shops' own code.</summary>
        private static string Buy(string what)
        {
            string why = "";
            if (what.StartsWith("car:"))
            {
                var car = DDS.Phone.VehicleGallery.Instance.Catalog.First(x => x.id == what.Substring(4));
                car.minLevel = 1; // The tests have no time to become famous.
                return DDS.Phone.VehicleGallery.Instance.TryBuy(car, out why) + " " + car.title + " " + why;
            }
            switch (what)
            {
                case "furniture": {
                    var c = UnityEngine.Object.FindFirstObjectByType<MobilyaciClerk>(FindObjectsInactive.Include);
                    var u = c.urunler.Where(x => x != null && x.prefab != null).OrderBy(x => x.fiyat).First();
                    return c.SatinAl(u, out why) + " " + u.prefab.name + " " + why;
                }
                case "truck": {
                    var g = DDS.Phone.VehicleGallery.Instance;
                    var v = g.Catalog.Where(x => !x.IsWorldVehicle && !x.hidden && x.prefab != null && !g.IsOwned(x.id) && x.prefab.GetComponentInChildren<VehicleCargoBed>(true) != null && x.prefab.GetComponentInChildren<DDS.Vehicles.VehicleEnterExit>(true) != null).OrderBy(x => x.price).FirstOrDefault();
                    if (v != null) v.minLevel = 1;
                    return v == null ? "none" : g.TryBuy(v, out why) + " " + v.id + " " + v.price + " " + why;
                }
                case "vehicle": {
                    var g = DDS.Phone.VehicleGallery.Instance;
                    var v = g.Catalog.Where(x => !x.IsWorldVehicle && !x.hidden && x.prefab != null && !g.IsOwned(x.id)).OrderBy(x => x.price).First();
                    return g.TryBuy(v, out why) + " " + v.id + " " + v.price + " " + why;
                }
                case "list": return string.Join(" ", DDS.Phone.VehicleGallery.Instance.Catalog.Where(x => !x.IsWorldVehicle && !x.hidden && x.prefab != null).Select(x => x.id));
                case "mic": return DDS.Streaming.StreamManager.Ensure().TryBuyGear(DDS.Streaming.StreamManager.Gear.Mic, out why) + " " + why;
                case "camera": return DDS.Streaming.StreamManager.Ensure().TryBuyGear(DDS.Streaming.StreamManager.Gear.Camera, out why) + " " + why;
                case "rental": { var k = UnityEngine.Object.FindObjectsByType<KiralikArac>(FindObjectsInactive.Include, FindObjectsSortMode.None).OrderBy(x => SaveableIdentity.IdFor(x), StringComparer.Ordinal).First(); return k.Kirala(1, out why) + " " + why; }
                case "lamp": HeadLamp.ApplySave(true, true); return "True";
                case "gloves": DDS.Progression.WorkGloves.ApplySave(3, 5); return "True";
                case "course": { var k = Okul.Kurslar.FirstOrDefault(x => Okul.Engel(x) == null); if (k == null) return "skip " + string.Join(" / ", Okul.Kurslar.Select(x => Okul.Engel(x))); why = Okul.Yazil(k); return (why == null) + " " + k.id + " " + why; }
                default: throw new ArgumentException("unknown purchase");
            }
        }

        private static Vector3 Ahead() => GameWorld.Player.transform.position + GameWorld.Player.transform.forward * 1.5f + Vector3.up * 0.5f;

        /// <summary>Uses the nearest object of a type the way the E key does.</summary>
        private static string Nearest<T>(string type) where T : class
        {
            Vector3 at = GameWorld.Player.transform.position;
            MonoBehaviour m = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None).Where(x => x is T && x.GetType().Name == type)
                .OrderBy(x => Vector3.Distance(x.transform.position, at)).FirstOrDefault();
            if (m == null) return "none";
            string s = m.name + " at " + N(Vector3.Distance(m.transform.position, at)) + " m";
            ((IInteractable)m).Interact();
            return s;
        }

        /// <summary>Ids of shared objects. Two copies in the same world must give the same list.</summary>
        private static string Ids()
        {
            var b = new StringBuilder();
            Add<GarbageCan>(b);
            Add<HeavyItem>(b);
            Add<DDS.Vehicles.VehicleEnterExit>(b);
            return b.ToString();
        }

        private static void Add<T>(StringBuilder b) where T : Component
        {
            List<string> ids = UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Select(x => SaveableIdentity.IdFor(x)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            using (var h = SHA256.Create())
                b.AppendLine("# " + typeof(T).Name + " count=" + ids.Count + " unique=" + ids.Distinct().Count() + " hash=" +
                    BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", ids))), 0, 8));
            foreach (string id in ids) b.AppendLine(id);
        }

        private string Status()
        {
            var b = new StringBuilder();
            void Put(string k, object v) => b.Append(k).Append('=').AppendLine(Convert.ToString(v, CultureInfo.InvariantCulture));
            Put("utc", DateTime.UtcNow.ToString("HH:mm:ss"));
            Put("scene", SceneManager.GetActiveScene().name);
            Put("loading", LoadingScreen.IsActive);
            Put("fps", N(fps));
            Put("timescale", N(Time.timeScale));
            Put("memory", GC.GetTotalMemory(false) / 1048576 + " " + System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576);
            Put("saves", Application.persistentDataPath);
            Put("steam", DDS.Platform.SteamBoot.Ready);
            Put("guestWorld", GuestWorld.Active);
            Put("blockedSaves", GuestWorld.BlockedSaves);
            Put("avatars", driver.Avatars.Count);
            if (GameWorld.TryPose(out var p))
            {
                Put("pos", N(p.X) + " " + N(p.Y) + " " + N(p.Z) + " yaw " + N(p.Yaw));
                Put("canCapture", new GameWorld().CanCapture);
                Put("locks", DDS.FirstPerson.FirstPersonController.LockCount + " " + DDS.FirstPerson.FirstPersonController.MoveLockCount);
                Put("cans", UnityEngine.Object.FindObjectsByType<GarbageCan>(FindObjectsSortMode.None).Length);
            }
            if (PlayerEconomy.Instance != null) Put("money", PlayerEconomy.Instance.Money);
            if (CreditCard.Instance != null) Put("card", CreditCard.Instance.Balance);
            if (driver.Sync != null) Put("objects", driver.Sync.Objects.Count);
            Put("applying", WorldSync.Applying);
            if (TimeOfDay.Instance != null) Put("clock", TimeOfDay.Instance.Day + " " + N(TimeOfDay.Instance.CurrentHour));
            var s = driver.Session;
            Put("session", s == null ? "none" : (s.IsHost ? "host " : "guest ") + s.Phase + " id " + s.LocalId + " " + s.EndReason);
            if (s != null)
                foreach (Remote r in s.Remotes.Values)
                    Put("remote" + r.Id, r.Name + " " + N(r.Pose.X) + " " + N(r.Pose.Y) + " " + N(r.Pose.Z) + " seq " + r.Pose.Seq);
            return b.ToString();
        }
    }
}
