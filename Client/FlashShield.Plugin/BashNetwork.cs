using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace FlashShield.Plugin;

// Clients send one swing, never a list of victims. The host resolves colliders and cover.
// Only the machine owning a health controller applies the result.
internal class BashPacket : INetSerializable
{
    internal int Source, Victim, Sequence;
    internal bool Result;
    internal Vector3 Offset;
    internal Quaternion Rotation;
    internal float Duration;

    public virtual void Serialize(NetDataWriter writer)
    {
        writer.Put(Source);
        writer.Put(Victim);
        writer.Put(Sequence);
        writer.Put(Result);
        writer.Put(Offset.x); writer.Put(Offset.y); writer.Put(Offset.z);
        writer.Put(Rotation.x); writer.Put(Rotation.y); writer.Put(Rotation.z); writer.Put(Rotation.w);
        writer.Put(Duration);
    }
    public virtual void Deserialize(NetDataReader reader)
    {
        Source=reader.GetInt();
        Victim=reader.GetInt();
        Sequence=reader.GetInt();
        Result=reader.GetBool();
        Offset=new Vector3(reader.GetFloat(),reader.GetFloat(),reader.GetFloat());
        Rotation=new Quaternion(reader.GetFloat(),reader.GetFloat(),reader.GetFloat(),reader.GetFloat());
        Duration=reader.GetFloat();
    }
}

// Separate Fika message id, same pose encoding. A flash broadcast has no victim list.
internal sealed class FlashPacket : BashPacket { }

internal sealed class ShieldEvent : BashPacket
{
    internal string ItemId=string.Empty;
    internal bool Back, Glass, Swing, Contact;

    public override void Serialize(NetDataWriter writer)
    {
        base.Serialize(writer);
        writer.Put(ItemId);
        writer.Put(Back);
        writer.Put(Glass);
        writer.Put(Swing);
        writer.Put(Contact);
    }

    public override void Deserialize(NetDataReader reader)
    {
        base.Deserialize(reader);
        ItemId=reader.GetString();
        Back=reader.GetBool();
        Glass=reader.GetBool();
        Swing=reader.GetBool();
        Contact=reader.GetBool();
    }
}

internal static class BashNetwork
{
    private static IFikaNetworkManager? manager;
    private static readonly ConcurrentQueue<(IFikaNetworkManager Manager,BashPacket Packet,NetPeer Peer)> inbox=new();
    private static readonly Dictionary<int,(int Sequence,float Time)> swings=new();
    private static readonly Dictionary<int,(int Sequence,float Time)> flashes=new();
    private static int nextFlash, nextEvent;
    private static readonly Dictionary<int,int> events=new();

    internal static void SendEvent(Player target,string id,Vector3 point,bool back,bool glass,bool swing,bool contact=false)
    {
        if (target is not FikaPlayer victim || manager==null ||
            Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer is not FikaPlayer sender) return;
        var packet=new ShieldEvent { Source=sender.NetId, Victim=victim.NetId, Sequence=++nextEvent,
            Offset=point, Rotation=Quaternion.identity, ItemId=id, Back=back, Glass=glass, Swing=swing, Contact=contact };
        if (manager is FikaServer host)
        {
            packet.Result=true;
            host.SendData(ref packet,DeliveryMethod.ReliableOrdered,false);
        }
        else if (manager is FikaClient client) client.SendData(ref packet,DeliveryMethod.ReliableOrdered,false);
    }

    private static readonly Dictionary<int,int> received=new();
    private static int nextSequence;
    private static int confirmed;

    internal static void Register(IFikaNetworkManager network)
    {
        if (ReferenceEquals(manager,network)) return;
        network.RegisterPacket<BashPacket,NetPeer>((packet,peer)=>inbox.Enqueue((network,packet,peer)));
        network.RegisterPacket<ShieldEvent,NetPeer>((packet,peer)=>inbox.Enqueue((network,packet,peer)));
        network.RegisterPacket<FlashPacket,NetPeer>((packet,peer)=>inbox.Enqueue((network,packet,peer)));
        manager=network;
    }
    internal static void Detach(IFikaNetworkManager? destroyed=null)
    {
        if (destroyed!=null && !ReferenceEquals(manager,destroyed)) return;
        if (destroyed==null)
        {
            manager?.UnregisterPacket<BashPacket>();
            manager?.UnregisterPacket<ShieldEvent>();
            manager?.UnregisterPacket<FlashPacket>();
        }
        manager=null;
    }
    internal static void ClearSwings()
    {
        swings.Clear();
        flashes.Clear();
        received.Clear();
        events.Clear();
        confirmed=0;
        while (inbox.TryDequeue(out _)) { }
    }
    internal static bool EmitFlash(Player owner,Vector3 offset,Quaternion rotation)
    {
        if (owner is not FikaPlayer player || manager==null) return false;
        var packet=new FlashPacket { Source=player.NetId,Sequence=++nextFlash,Offset=offset,Rotation=rotation };
        if (manager is FikaClient client)
        {
            client.SendData(ref packet,DeliveryMethod.ReliableOrdered,false);
            return true;
        }
        if (manager is FikaServer host)
        {
            packet.Result=true;
            host.SendData(ref packet,DeliveryMethod.ReliableOrdered,false);
        }
        return false;
    }
    internal static bool Request(Player attacker,Vector3 origin,BashBox box,out int sequence)
    {
        sequence=++nextSequence;
        if (manager is not FikaClient client) return false;
        if (attacker is FikaPlayer p)
        {
            var packet=new BashPacket {Source=p.NetId,Sequence=sequence,Offset=box.Center-origin,Rotation=box.Rotation};
            client.SendData(ref packet,DeliveryMethod.ReliableOrdered,false);
        }
        return true;
    }
    internal static bool Forward(Player attacker,Player victim,Vector3 point,Quaternion rotation,float duration,int sequence)
    {
        if (victim is not ObservedPlayer remote) return false;
        if (manager is FikaServer host && attacker is FikaPlayer p)
        {
            var result=new BashPacket {Source=p.NetId,Victim=remote.NetId,Result=true,Sequence=sequence,
                Offset=point-remote.Transform.position,Rotation=rotation,Duration=duration};
            host.SendData(ref result,DeliveryMethod.ReliableOrdered,false);
        }
        return true;
    }

    internal static void Process(Plugin plugin,GameWorld world)
    {
        if (inbox.IsEmpty) return;
        var network=manager;
        if (network?.CoopHandler?.Players is not { } players) return;
        while (inbox.TryDequeue(out var message))
        {
            var packet=message.Packet;
            if (!ReferenceEquals(message.Manager,network) || !players.TryGetValue(packet.Source,out var p) || !p ||
                packet.Sequence<=0 || !(packet.Offset.sqrMagnitude<6.25f) ||
                !(Mathf.Abs(Quaternion.Dot(packet.Rotation,packet.Rotation)-1)<.002f)) continue;
            if (packet is ShieldEvent evt)
            {
                if (p.IsYourPlayer || p.IsAI || !players.TryGetValue(evt.Victim,out var wearer) || !wearer || wearer.IsAI ||
                    wearer.HealthController?.IsAlive!=true || Plugin.Equipped(wearer)?.Id.ToString()!=evt.ItemId ||
                    events.TryGetValue(evt.Source,out var previousEvent) && previousEvent>=evt.Sequence) continue;
                if (evt.Swing && (p!=wearer || p.HandsController?.Item?.Id.ToString()!=evt.ItemId)) continue;
                if (network is FikaServer relay)
                {
                    if (evt.Contact || evt.Result || p is not ObservedPlayer || message.Peer?.Tag is not string sender || sender.Length==0 ||
                        sender!=p.Profile?.Info?.MainProfileNickname) continue;
                    if (!evt.Swing && (wearer==p || !Fika.Core.FikaPlugin.Instance.Settings.FriendlyFire &&
                        string.Equals(p.GroupId,wearer.GroupId,StringComparison.Ordinal))) continue;
                    evt.Result=true;
                    relay.SendData(ref evt,DeliveryMethod.ReliableOrdered,false);
                }
                else if (network is not FikaClient observer || !evt.Result || !ReferenceEquals(observer.ServerConnection,message.Peer)) continue;
                events[evt.Source]=evt.Sequence;
                if (evt.Contact)
                {
                    if (!wearer.IsYourPlayer) plugin.RemoteContact(wearer);
                }
                else if (evt.Swing) plugin.RemoteSwing(wearer);
                else plugin.NetworkImpact(wearer,evt.ItemId,evt.Offset,evt.Back,evt.Glass);
                continue;
            }
            if (network is FikaClient viewer && packet is FlashPacket pulse)
            {
                if (!packet.Result || p.IsYourPlayer || p==world.MainPlayer || !ReferenceEquals(message.Peer,viewer.ServerConnection) ||
                    flashes.TryGetValue(packet.Source,out var prior) && packet.Sequence<=prior.Sequence) continue;
                var anchor=p.PlayerBones.Ribcage?.Original ?? p.PlayerBones.Spine3?.Original;
                if (!anchor) continue;
                flashes[packet.Source]=(packet.Sequence,Time.time);
                var origin=anchor!.position+pulse.Offset;
                plugin.ShowPulse(p,origin,pulse.Rotation);
                plugin.ResolveFlash(world,p,origin,pulse.Rotation,true);
                continue;
            }
            if (network is FikaClient receiver && packet.Result && packet.Source==packet.Victim &&
                p.IsYourPlayer && ReferenceEquals(message.Peer,receiver.ServerConnection) &&
                packet.Sequence==nextSequence && confirmed!=packet.Sequence)
            {
                confirmed=packet.Sequence;
                plugin.PlayBash(true);
                continue;
            }
            var item=Plugin.Equipped(p);
            if (item==null) continue;
            if (network is FikaServer host && !packet.Result && p is ObservedPlayer && !p.IsAI &&
                message.Peer?.Tag is string name && name.Length>0 && name==p.Profile?.Info?.MainProfileNickname)
            {
                if (p.HealthController?.IsAlive!=true || p.MovementContext==null || p.IsInPronePose || Plugin.Stunned(p) ||
                    p.HandsController is not { Destroyed:false } hands) continue;
                if (hands.Item?.Id!=item.Id) continue;
                var chest=p.PlayerBones.Ribcage?.Original ?? p.PlayerBones.Spine3?.Original;
                if (!chest || packet.Offset.sqrMagnitude>1.96f) continue;
                if (packet is FlashPacket request)
                {
                    if (hands.IsAiming) continue;
                    if (flashes.TryGetValue(packet.Source,out var previous) &&
                        (packet.Sequence<=previous.Sequence || Time.time-previous.Time<FlashClock.Cooldown-.15f)) continue;
                    if (Vector3.Dot(request.Rotation*Vector3.forward,p.LookDirection)<-.1f) continue;
                    flashes[packet.Source]=(packet.Sequence,Time.time);
                    var origin=chest!.position+request.Offset;
                    request.Result=true;
                    host.SendData(ref request,DeliveryMethod.ReliableOrdered,false);
                    plugin.ShowPulse(p,origin,request.Rotation);
                    plugin.ResolveFlash(world,p,origin,request.Rotation,false);
                    continue;
                }
                if (Vector3.Dot(packet.Offset,p.LookDirection)<.05f ||
                    Vector3.Dot(packet.Rotation*Vector3.forward,p.LookDirection)<.25f) continue;
                if (swings.TryGetValue(packet.Source,out var last) &&
                    (packet.Sequence<=last.Sequence || Time.time-last.Time<1f)) continue;
                swings[packet.Source]=(packet.Sequence,Time.time);
                var box=new BashBox(chest!.position+packet.Offset,packet.Rotation);
                if (plugin.ResolveContacts(world,p,item,box,chest.position,packet.Sequence))
                {
                    packet.Result=true;
                    packet.Victim=packet.Source;
                    host.SendDataToPeer(ref packet,DeliveryMethod.ReliableOrdered,message.Peer);
                }
            }
            else if (network is FikaClient client && packet.Result && ReferenceEquals(message.Peer,client.ServerConnection) &&
                world.MainPlayer is FikaPlayer local && local.NetId==packet.Victim && p!=local && local.HealthController?.IsAlive==true)
            {
                if (received.TryGetValue(packet.Source,out int last) && packet.Sequence<=last) continue;
                received[packet.Source]=packet.Sequence;
                var point=local.Transform.position+packet.Offset;
                Collider? closest=null;
                float min=float.PositiveInfinity;
                foreach (var part in local.GetComponentsInChildren<BodyPartCollider>())
                {
                    var collider=part.Collider;
                    if (!collider || !collider.enabled) continue;
                    float distance=collider.bounds.SqrDistance(point);
                    if (distance>=min) continue;
                    min=distance;
                    closest=collider;
                }
                if (!closest || !(packet.Duration>=0 && packet.Duration<=4)) continue;
                plugin.Strike(world,p,item,local,closest!,point,packet.Rotation*Vector3.forward,p.Transform.position,packet.Duration);
            }
        }
    }
}
