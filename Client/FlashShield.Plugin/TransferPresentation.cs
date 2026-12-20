using System;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using Route = FlashShield.Plugin.TransferClock.Route;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    // Per-rig state. Only the local, independently animated dedicated rig supplies a controller.
    private sealed partial class TransferPresentation : IDisposable
    {
        private readonly TransferClock clock = new();
        private Controller? owner;
        private object? token, nextMagazine;
        private int markers;
        private bool FirstPerson;
        private int frame = -1;
        private bool hasTrim = true;
        internal bool Active => clock.Active;
        internal float Attached => Active ? 1-detach : 1;

        internal void Step(Controller? source, bool firstPerson)
        {
            if (!ReferenceEquals(source,owner) || !source || source!.Destroyed) Reset();
            if (!source || source!.Destroyed) return;
            FirstPerson = firstPerson;
            if (frame == Time.frameCount) return;
            owner = source;
            frame = Time.frameCount;
            try
            {
                // The operation object can be pooled. The result belongs to this particular
                // transaction; never use the live inventory as the in-flight animation phase.
                object? instance = null;
                Route route = Route.Swap;
                object? next = null;
                bool loadsChamber = false;
                bool pulled=false, stored=false, appeared=false, seated=false;
                // Camera interpolation can query the controller one update before the skin pass.
                bool reloading = source.IsInReloadOperation();
                if (reloading)
                {
                    switch (source.CurrentOperation)
                    {
                        case Controller.ReloadExternalMagOperation swap when swap.ReloadExternalMagResult != null:
                            var data = swap.ReloadExternalMagResult;
                            instance = data;
                            next = data.NextMagazine;
                            // EFT may already have staged a round before the first render pass.
                            loadsChamber = data.PopNewAmmoResult != null;
                            route = data.OldMagazine == null ? Route.Insert :
                                data.RemoveOldMagResult != null || (data.QuickReload && data.MoveOldMagResult == null)
                                ? Route.Drop : Route.Swap;
                            pulled = swap._magPulledOutFromWeapon;
                            stored = swap._magPuttedToRig;
                            appeared = swap._magAppeared;
                            seated = swap._magInsertedToWeapon;
                            break;
                        case Controller.InsertMagOperation add when add._insertMagResult != null:
                            instance = add._insertMagResult;
                            route = Route.Insert;
                            appeared = add._magAppeared;
                            seated = add._magInserted;
                            break;
                        case Controller.PullOutMagOperation take:
                            instance = take;
                            route = Route.Remove;
                            pulled = take._isMagPulledOut;
                            stored = take._isMagPutToRig;
                            break;
                    }
                }
                if (instance == null)
                {
                    Release(source,reloading);
                    return;
                }
                bool starting=!ReferenceEquals(instance,token);
                if (starting)
                {
                    // A second transaction can arrive before recovery finishes. Restart
                    // from the last rendered local pose instead of an artificial idle frame.
                    reconnect = Active && previous.Valid ? previous : default;
                    blendElapsed = 0;
                    token = instance;
                    nextMagazine = next;
                    markers = 0;
                    bool empty = (firstPerson && loadsChamber && (route is Route.Swap or Route.Drop)) ||
                        source.FirearmsAnimator?.GetBoltCatch()==true || source.Weapon?.ChamberAmmoCount==0;
                    float speed = source.GetWeaponReloadAnimationSpeed();
                    clock.Begin(route,empty,speed);
                    if (active?.diagnostics.Value == true)
                        active.log.LogInfo($"G52 transfer: {route}, empty={empty}, fp={firstPerson}, nativeSpeed={speed:F3}");
                }
                if (reconnect.Valid && !starting) blendElapsed+=Mathf.Min(.05f,Time.deltaTime);
                bool finished = clock.ReferenceDone;
                clock.Sample(starting ? 0 : Time.deltaTime,pulled,stored,appeared,seated);
                if (!finished && clock.ReferenceDone && (clock.Path is Route.Swap or Route.Drop)) TraceTiming("visual-end");
                int events = (pulled ? 1 : 0) | (stored ? 2 : 0) | (appeared ? 4 : 0) | (seated ? 8 : 0);
                if ((events & ~markers) != 0)
                {
                    markers |= events;
                    TraceTiming("markers");
                }
            }
            catch (Exception ex)
            {
                Reset();
                active?.Warn("transfer",ex.Message);
            }
        }

        private void TraceTiming(string state)
        {
            if (FirstPerson && active?.diagnostics.Value == true)
                active.log.LogInfo($"G52 reload {state}: t={clock.Seconds:F3} frame={clock.ReferenceFrame:F2} " +
                    $"out={(markers&1)!=0} stow={(markers&2)!=0} fetch={(markers&4)!=0} in={(markers&8)!=0}");
        }

        private void Release(Controller source, bool reloading)
        {
            var magazine = source.Weapon?.GetCurrentMagazine();
            hasTrim = magazine != null;
            bool wasReloading = token != null;
            token = null;
            if (!Active) return;
            if (reloading || source.IsInRemoveOperation() || source.IsInInteraction() || source.IsTriggerPressed ||
                source.CurrentOperation is Controller.FireOperationBase)
            {
                TraceTiming("interrupt");
                clock.Clear();
                nextMagazine = null;
                return;
            }

            // The success callback may retire the operation on the insertion frame.
            // Follow through only for the actual new magazine, never after rollback.
            bool committed = FirstPerson && !clock.Returning && (clock.Path is Route.Swap or Route.Drop) &&
                nextMagazine != null && ReferenceEquals(magazine,nextMagazine) && source.CurrentOperation is Controller.Idling;
            if (committed)
            {
                if (reconnect.Valid) blendElapsed += Mathf.Min(.05f,Time.deltaTime);
                clock.FinishReference(Time.deltaTime);
                if (wasReloading) TraceTiming("native-end");
                if (!Active)
                {
                    TraceTiming("complete");
                    nextMagazine = null;
                }
                return;
            }
            if (!clock.Returning) TraceTiming("release");
            nextMagazine = null;
            clock.End(Time.deltaTime,FirstPerson && (clock.Path is Route.Swap or Route.Drop));
        }

        // The supplied first-person P12 already contains the complete textured trim as
        // a separate node. Borrow it on the private rig, not the game's inventory model.
        // Reuse between old/new appearances while out of frame; never instantiate a second
        // world drop or move a renderer belonging to the original hands controller.
        private Transform? trim;
        private MeshRenderer? surface;
        private Vector3 restPosition;
        private Quaternion restRotation;
        private bool checkedTrim, moved, hidden;
        private void BindTrim(Transform prop)
        {
            if (checkedTrim) return;
            checkedTrim=true;
            var node=prop.Find("Trim");
            if (node)
            {
                var mesh=node!.GetComponent<MeshFilter>()?.sharedMesh;
                var renderer=node.GetComponent<MeshRenderer>();
                if (mesh && mesh!.vertexCount==454 && mesh.subMeshCount==1 && mesh.GetIndexCount(0)==948 && renderer && renderer.enabled)
                {
                    trim=node;
                    surface=renderer;
                    restPosition=node.localPosition;
                    restRotation=node.localRotation;
                    return;
                }
            }
            active?.Warn("transfer-trim","G52 Trim mismatch; retaining static appearance");
        }
        private void RestoreTrim(bool visible)
        {
            if (moved && trim)
            {
                trim!.localPosition=restPosition;
                trim.localRotation=restRotation;
            }
            moved=false;
            if (surface && hidden==visible)
            {
                surface!.enabled=visible;
                hidden=!visible;
            }
        }
        internal void Reset()
        {
            RestoreTrim(true);
            FirstPerson=false;
            frame=-1;
            owner=null;
            token=nextMagazine=null;
            clock.Clear();
            detach=0;
            previous=reconnect=default;
            hasTrim=true;
        }
        public void Dispose()
        {
            Reset();
            trim=null;
            surface=null;
            palm=null;
            Array.Clear(digits,0,digits.Length);
        }
    }
}
