using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using FlashShield.Plugin;

// Exercise the compiled production prefix with controlled completion order, not a second selection implementation.
static class SelectionTests
{
    delegate bool Choose(Player owner, ref Item item, ref Callback<IHandsController> finish);
    internal static void Run()
    {
        var choose = typeof(ShieldSelection).GetMethod("Choose", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Choose>();
        UnityEngine.Time.unscaledTimeAsDouble = 10;
        var p = new Player();
        var shield = p.Primary = new Item("shield", true);
        var pistol = new Weapon("sidearm");
        int checks = 0;
        void Check(bool ok) { if (!ok) throw new Exception("Selection failure at " + checks); ++checks; }
        bool? complete = null;
        Item target = null!;
        Callback<IHandsController> cb = null!;
        bool Select(Item item)
        {
            complete = null;
            target = item;
            cb = r => complete = r.Complete;
            return choose(p,ref target,ref cb);
        }
        var dedicated = new Item("dedicated",true);
        p.Stunned=true;
        Check(!Select(shield) && complete==false);
        Check(!Select(pistol) && complete==false);
        p.Stunned=false;
        p.IsInPronePose = true;
        Check(!Select(shield) && complete == false && p.HandsController == null);
        Check(!Select(dedicated) && complete == false && !ShieldSelection.BlockProne(p));
        Check(Select(pistol) && target == pistol && complete == null);
        p.IsAI = true;
        Check(Select(shield) && target == shield && complete == null);
        p.IsAI = false;
        p.IsYourPlayer = false;
        Check(Select(dedicated) && complete == null);
        p.IsYourPlayer = true;
        p.IsInPronePose = false;
        p.Primary = dedicated;
        Check(!ShieldSelection.BlockProne(p)); // Stowed, not selected.
        Check(Select(dedicated));
        p.ProcessStatus = Player.EProcessStatus.Scheduled;
        Check(ShieldSelection.BlockProne(p));
        cb(new(null!, "rejected"));
        Check(complete == false && !ShieldSelection.BlockProne(p));
        p.ProcessStatus = Player.EProcessStatus.None;
        p.HandsController = new Player.AbstractHandsController(dedicated);
        Check(ShieldSelection.BlockProne(p));
        p.IsInPronePose = true;
        Check(!ShieldSelection.BlockProne(p)); // Allow standing even after a forced transition.
        p.IsInPronePose = false;
        p.IsYourPlayer = false;
        Check(!ShieldSelection.BlockProne(p));
        p.HandsController = null;
        Console.WriteLine($"Passed: {checks} dedicated selection checks.");
    }
}
namespace EFT.InventoryLogic { class Weapon(string id) : Item(id,false) {} }
namespace EFT
{
    interface IHandsController {}
    interface IEmptyHandsController : IHandsController {}
    class HideoutPlayer : Player {}
    class Player
    {
        public static implicit operator bool(Player? value) => value != null;
        internal bool IsYourPlayer = true, IsAI = false, isActiveAndEnabled = true, IsAlive = true, InAction = false;
        internal enum EProcessStatus { None, Scheduled }
        internal EProcessStatus ProcessStatus;
        internal Player MovementContext => this;
        internal bool IsInPronePose;
        internal bool Stunned;
        internal Item? Primary;
        internal Player HealthController => this;
        internal Player InventoryController => this;
        internal Player Inventory => this;
        internal Player Equipment => this;
        internal Player LeftHandController => this;
        internal Slot Holster = new("Holster",new InventoryEquipment());
        internal Slot GetSlot(EquipmentSlot slot) => Holster;
        internal bool IsItemCanBeEquipped(Item item) => item == Holster.ContainedItem;
        internal class AbstractHandsController(Item? item) : IHandsController { internal Item? Item => item; internal bool Destroyed => false; }
        class Empty() : AbstractHandsController(null), IEmptyHandsController {}
        internal AbstractHandsController? HandsController;
        internal void TryProceed() => throw new NotImplementedException();
        internal static void Call(Result<IHandsController> r, Callback<IHandsController> cb) => cb(r);
        internal void SetEmptyHands(Callback<IHandsController> cb) { HandsController = new Empty(); cb(new(HandsController,null)); }
    }
}
namespace Comfort.Common
{
    delegate void Callback<T>(Result<T> result);
    record Result<T>(T Value, string? Error) { internal bool Complete => Error == null; }
}
namespace UnityEngine { static class Time { internal static double unscaledTimeAsDouble; } }
namespace UnityEngine.SceneManagement { static class SceneManager { internal static Scene GetActiveScene() => new(); internal class Scene { internal int handle => 0; } } }
namespace BepInEx.Logging { class ManualLogSource { internal void LogInfo(string s) {} internal void LogWarning(string s) => throw new Exception(s); } }
namespace HarmonyLib
{
    class Harmony { internal void Patch(object target,HarmonyMethod prefix) => throw new NotImplementedException(); }
    class HarmonyMethod { internal HarmonyMethod(Type t,string name) {} }
    static class AccessTools { internal static object DeclaredMethod(Type t,string name,Type[] args) => throw new NotImplementedException(); }
}
