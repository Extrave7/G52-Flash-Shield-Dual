using System;
using System.Runtime.CompilerServices;
using EFT;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using UnityEngine;

namespace FlashShield.Plugin;

// Keep the optional assembly's types out of Plugin's fields and method signatures.
internal static class FikaBridge
{
    // Keep the packet queue and its Fika-specific static initializer behind the optional boundary.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ClearSwings() => BashNetwork.ClearSwings();

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Process(Plugin plugin, GameWorld world) => BashNetwork.Process(plugin,world);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool EmitFlash(Player owner, Vector3 offset, Quaternion rotation) =>
        BashNetwork.EmitFlash(owner,offset,rotation);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool Request(Player attacker, Vector3 origin, BashBox box, out int sequence) =>
        BashNetwork.Request(attacker,origin,box,out sequence);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool Forward(Player attacker, Player victim, Vector3 point, Quaternion rotation, float duration, int sequence) =>
        BashNetwork.Forward(attacker,victim,point,rotation,duration,sequence);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool AcceptShot(Player target,EFT.Ballistics.DamageInfo hit)
    {
        if (target.IsYourPlayer) return hit.Player.IsAI;
        if (hit.Player.IsAI) return true;
        return hit.Player.iPlayer is Player shooter && shooter.IsYourPlayer &&
            (Fika.Core.FikaPlugin.Instance.Settings.FriendlyFire || !string.Equals(shooter.GroupId,target.GroupId,StringComparison.Ordinal));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Impact(Player target,string id,Vector3 point,bool back,bool glass) =>
        BashNetwork.SendEvent(target,id,point,back,glass,false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Swing(Player target,string id) => BashNetwork.SendEvent(target,id,Vector3.zero,false,false,true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ContactSound(Player target,string id) => BashNetwork.SendEvent(target,id,Vector3.zero,false,false,false,true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool ClientOnly() => Fika.Core.Main.Utils.FikaBackendUtils.IsClient;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool Solo() => Fika.Core.Main.Utils.FikaBackendUtils.IsSinglePlayer;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Action Attach(Action reset)
    {
        void OnEvent(FikaEvent evt)
        {
            if (evt is FikaNetworkManagerCreatedEvent created) BashNetwork.Register(created.Manager);
            if (evt is FikaNetworkManagerDestroyedEvent destroyed) BashNetwork.Detach(destroyed.Manager);
            if (evt is FikaNetworkManagerCreatedEvent or FikaNetworkManagerDestroyedEvent or
                FikaGameCreatedEvent or FikaGameEndedEvent or FikaRaidStartedEvent or GameWorldStartedEvent)
                reset(); // Defer Unity work to LateUpdate, including callbacks on networking threads.
        }
        FikaEventDispatcher.OnFikaEvent += OnEvent;
        return () =>
        {
            FikaEventDispatcher.OnFikaEvent -= OnEvent;
            BashNetwork.Detach();
            ClearSwings();
        };
    }
}
