using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace FlashShield.Plugin;

// Keep cosmetics outside the EFT pool. Only the render pass borrows arm transforms.
internal sealed partial class ShieldVisuals : IDisposable
{
    private const string Section = "G52 外观";
    private readonly ManualLogSource log;
    private readonly string bundlePath;
    private readonly ConfigEntry<bool> enabled, remote, diagnostics;
    private readonly Mount first, third, back, firstPalm, thirdPalm;
    private readonly ConfigEntry<float> tilt, clearance, reach, duration, exitDuration, easeStrength;
    private readonly ConfigEntry<bool> leftArm, fingers, edgeAssist;
    private readonly ConfigEntry<float> inertia, drawTime, stowTime, leanGain;
    private readonly Mount leftGrip, rightHip;
    private readonly Dictionary<Player, Rig> rigs = new();
    private readonly List<Player> expired = new();
    private readonly List<Renderer> masked = new();
    private readonly List<Renderer> meshes = new();
    private readonly HashSet<string> notices = new();
    private GameWorld? world;
    private readonly Dictionary<string,GlassMarks> marks = new();

    internal void MarkGlass(Transform shield,Item item,float x,float y)
    {
        var id=item.Id.ToString();
        if (!marks.TryGetValue(id,out var pane)) marks.Add(id,pane=new GlassMarks(shield));
        pane.Hit(id,new Vector2(x,y));
    }

    internal void ClearMarks()
    {
        foreach (var pane in marks.Values) pane.Dispose();
        marks.Clear();
    }
    private AssetBundle? bundle;
    private GameObject? prefab;
    private bool disposed;
    private float retryAfter;
    private MeshFilter? frameMesh;
    private MeshRenderer? frameRenderer;
    private readonly ConfigEntry<bool> isolate;
    private int frame;

    internal ShieldVisuals(ManualLogSource log, ConfigFile config, string pluginDir)
    {
        this.log = log;
        bundlePath = Path.Combine(pluginDir, "g52visuals.bundle");
        animator = new GuardAnimator(pluginDir);
        independent = config.BindSetting(Section, "专武双臂动画", true, "本地第一、第三人称独立双臂动画。专武换弹保持盾面，交互或关闭时回退。默认开启。");
        wall = config.BindSetting(Section, "专武贴墙回收", true, "第一人称探测场景表面并回收盾与副手外观，不增加角色碰撞体。");
        enabled = config.BindSetting(Section, "显示模型", true, "仅替换战局角色的 G52 外观。关闭恢复原模型；重新开启可重试加载。");
        remote = config.BindSetting(Section, "显示其他玩家", true, "显示远端人类玩家手中或背上的 G52。");
        diagnostics = config.BindSetting(Section, "外观日志", false, "记录角色挂接、视角切换和移除；不记录账号信息。");
        isolate = config.BindSetting(Section, "第一人称盾面贴花隔离", true, "仅盾框和灯罩改用独立前向材质；如出现光照或排序异常可关闭。");
        using var poses = PoseConfig.Open(config, log);
        first = new Mount(poses.Shield, "第一人称盾（手臂）", -.007441316f, -.297f, .2758685f);
        third = new Mount(poses.Shield, "第三人称盾（胸部）", .0164554f, -.1087793f, .377324f);
        back = new Mount(poses.Shield, "背盾（胸部）", .02816902f, -.2546244f, -.3193897f, 180f);
        firstPalm = new Mount(poses.Pistol, "第一人称 P12（动画节点）", 0, 0, 1, note: "含瞄准，位移向量最长 0.12 米。");
        thirdPalm = new Mount(poses.Pistol, "第三人称 P12（动画节点）", 0, 0, 0, note: "位移向量最长 0.12 米。");
        leftArm = poses.Shield.Bind(Section, "左臂跟随握把", true, new ConfigDescription("渲染时独立求解左臂。与动作插件冲突时可关闭。"));
        ConfigEntry<float> Motion(string name, float d, float min, float max, string help, PoseConfig.Group? group = null)
        {
            var description = new ConfigDescription(help, new AcceptableValueRange<float>(min, max));
            return group == null ? config.BindSetting(Section, name, d, description) : group.Bind(Section, name, d, description);
        }
        tilt = Motion("斜举角度", 60, 60, 70, "从持盾者视角向右侧旋转，度。", poses.Shield);
        clearance = Motion("斜举上缘间隔", .1300469f, .025f, .15f, "观察窗侧边与原生瞄准线的垂直间距，米。", poses.Shield);
        reach = Motion("斜举前后微调", -.02985915f, -.12f, .12f, "相对副手动画前后微调，米。", poses.Shield);
        duration = Motion("持盾开镜完成秒数", .5f, .2f, 1f, "持盾斜举与本地开镜过渡时长，不受人机功效缩短。");
        exitDuration = Motion("持盾关镜完成秒数", .35f, .2f, 1f, "退出瞄准的过渡时间，秒。");
        easeStrength = Motion("持盾指数缓出强度", 3, 1, 5, "越大越快接近终点；下次切换时生效。");
        leanGain = Motion("探头跟随倍率", 1, 0, 2, "相对于角色探头动画的侧倾倍率。");
        inertia = Motion("转向惯性", 1, 0, 2, "转动身体时短暂反向偏移，0 关闭。");
        drawTime = Motion("翻盾切出秒数", 1f, .4f, 1.6f, "左侧旋入到持握姿态的时间。");
        stowTime = Motion("翻盾收回秒数", 1f, .4f, 1.6f, "切走后仅保留退场外观，不延长判定。");
        leftGrip = new Mount(poses.Shield, "左掌握柄中心", 0, 0, 0, note: "相对握柄，位移向量最长 0.08 米。");
        rightHip = new Mount(poses.Pistol, "第一人称右手腰射", 0, .1664038f, 1, note: "独立动画位移向量最长 0.16 米；开镜时淡出。");
        edgeAssist = poses.Pistol.Bind(Section, "腰射避让盾边", true, new ConfigDescription("先将腰射外观移到盾右边缘，再应用右手微调。关闭可仅使用微调。"));
        fingers = config.BindSetting(Section, "左手手指包握", true, "仅渲染时调整指节；专武双臂动画下同时控制双手包握，交互时恢复原动画。");
        poses.Commit();
        log.LogInfo("G52 visuals: " + bundlePath + "; enabled=" + enabled.Value);
    }

    private sealed class Mount
    {
        private readonly ConfigEntry<float> x, y, z, pitch, yaw, roll;
        internal Mount(PoseConfig.Group config, string title, float px, float py, float pz, float ry = 0f, string note = "")
        {
            ConfigEntry<float> Bind(string key, float value, float limit, string help) => config.Bind(Section + " - " + title, key,
                value, new ConfigDescription(help + "。" + (limit == 1f ? note : ""), new AcceptableValueRange<float>(-limit, limit)));
            x = Bind("位置 X", px, 1f, "向右为正，米");
            y = Bind("位置 Y", py, 1f, "向上为正，米");
            z = Bind("位置 Z", pz, 1f, "向前为正，米");
            pitch = Bind("角度 X", 0, 180, "俯仰，度");
            yaw = Bind("角度 Y", ry, 180, "偏航，度");
            roll = Bind("角度 Z", 0, 180, "翻滚，度");
        }
        internal Vector3 Offset => new(x.Value, y.Value, z.Value);
        internal Quaternion Angles => Quaternion.Euler(pitch.Value, yaw.Value, roll.Value);
        internal void Place(Transform t, Vector3 origin, Quaternion axes) =>
            t.SetPositionAndRotation(origin + axes * Offset, axes * Angles);
    }

    internal GameObject? PreviewModel() => !disposed && Ready() ? prefab : null;

    private bool Ready()
    {
        if (prefab && frameMesh && frameMesh!.sharedMesh && frameRenderer && frameRenderer!.sharedMaterial && frameRenderer.sharedMaterial.shader) return true;
        if (Time.unscaledTime < retryAfter) return false;
        retryAfter = Time.unscaledTime + 2f;
        try
        {
            if (!File.Exists(bundlePath)) throw new FileNotFoundException(bundlePath);
            if (!bundle) bundle = AssetBundle.LoadFromFile(bundlePath);
            if (!bundle) throw new InvalidDataException("AssetBundle.LoadFromFile failed");
            var asset = Array.Find(bundle!.GetAllAssetNames(), n => string.Equals(Path.GetFileName(n), "G52Rig.prefab", StringComparison.OrdinalIgnoreCase));
            var model = asset == null ? null : bundle.LoadAsset<GameObject>(asset);
            if (!model || !model!.transform.Find("Shield") || !model.transform.Find("P12"))
                throw new InvalidDataException("G52Rig.prefab must have Shield and P12 children");
            // Validate BEFORE instantiation: no scripts, colliders, audio, cameras, lights or physics callbacks.
            foreach (var c in model.GetComponentsInChildren<Component>(true))
                if (c is not (Transform or MeshRenderer or MeshFilter or LODGroup))
                    throw new InvalidDataException("Unexpected rig component: " + c);
            foreach (var child in new[] { "Shield", "P12" })
            {
                var list = model.transform.Find(child).GetComponentsInChildren<MeshRenderer>(true);
                if (!Array.Exists(list, r => r && r.enabled && r.GetComponent<MeshFilter>()?.sharedMesh && r.sharedMaterial && r.sharedMaterial.shader && r.sharedMaterial.shader.isSupported))
                    throw new InvalidDataException(child + ": no usable mesh/material");
            }
            frameRenderer = Array.Find(model.transform.Find("Shield").GetComponentsInChildren<MeshRenderer>(true), r => r.name == "Frame");
            frameMesh = frameRenderer?.GetComponent<MeshFilter>();
            if (!frameMesh || !frameMesh!.sharedMesh || !frameRenderer!.sharedMaterial || !frameRenderer.sharedMaterial.shader)
                throw new InvalidDataException("G52 shield frame unavailable");
            model.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            prefab = model;
            retryAfter = 0;
            log.LogInfo("G52 visuals loaded: " + asset);
            return true;
        }
        catch (Exception ex)
        {
            log.LogWarning("G52 visuals unavailable; keeping original appearance. " + ex.Message);
            // Other previews may still reference valid assets from this bundle.
            if (bundle) bundle!.Unload(false);
            bundle = null;
            prefab = null;
            return false;
        }
    }

    internal void LateUpdate(Player? local = null)
    {
        if (disposed) return;
        try
        {
            skinPose.Restore();
            renderPose.Restore();
            // Restore first, before evaluating any current ownership: pooled props may already have changed hands.
            Restore(0);
            var current = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (!current) current = null;
            if (!ReferenceEquals(current, world))
            {
                ClearMarks();
                Clear();
                world = current;
            }
            if (!enabled.Value)
            {
                Clear();
                retryAfter = 0;
                return;
            }
            ++frame;
            var main = current?.MainPlayer;
            // The hideout may use a standalone player before or instead of world registration. Do not pick a UI preview.
            if (!main && local && (local is HideoutPlayer || local!.IsYourPlayer)) main = local;
            if (main) Visit(main!);
            // Fika ObservedPlayer derives from FikaPlayer -> LocalPlayer -> Player, just like local views.
            var players = current?.AllAlivePlayersList;
            if (players != null)
                for (int i = 0; i < players.Count; i++)
                    if (players[i] != main) Visit(players[i]);
            expired.Clear();
            foreach (var pair in rigs)
                if (pair.Value.Frame != frame) expired.Add(pair.Key);
            foreach (var player in expired)
            {
                rigs[player].Remove();
                rigs.Remove(player);
                if (diagnostics.Value) log.LogInfo("G52 rig removed");
            }
            expired.Clear();
        }
        catch (Exception ex)
        {
            Clear();
            Warn("world", ex.Message);
        }
    }

    private void Visit(Player player)
    {
        int start = masked.Count;
        try
        {
            if (!player || !player.isActiveAndEnabled || player.HealthController?.IsAlive == false) return;
            bool local = player.IsYourPlayer || player is HideoutPlayer;
            if (!local && (!remote.Value || player.IsAI)) return;
            var hands = player.HandsController;
            var equipped = Plugin.Equipped(player);
            bool held = (hands && !hands.Destroyed && Plugin.IsDedicated(hands.Item));
            bool fp = local && player.PointOfView == EPointOfView.FirstPerson;
            if (!held && rigs.TryGetValue(player, out var outgoing) && outgoing.View == (fp ? View.First : View.Third) &&
                outgoing.Root && ReferenceEquals(outgoing.Item, equipped) && Stow(player, outgoing)) return;
            if (!held && equipped == null) return;
            var body = player.PlayerBody;
            var bones = player.PlayerBones;
            if (!bones || !Ready()) return;
            var slot = body && Plugin.IsG52(equipped) ? body.GetSlotViewByItem(equipped) : null;
            // Slot models load asynchronously. Never hide a model while the slot still belongs to another item.
            var slotModel = slot != null && slot._item == equipped && slot.LoadingJob?.IsCompleted != false ? slot.Model : null;
            Transform? source;
            if (held)
            {
                var controller = hands.ControllerGameObject;
                var links = hands.HandsHierarchy;
                source = links && links.Transforms != null ? links.GetTransformOutOfRangeSafe(ECharacterWeaponBones.Weapon_root) : null;
                if (!source && controller) source = controller.GetComponent<WeaponPrefab>()?._localWeaponRoot;
                if (!controller || !source || source == controller.transform || !source!.IsChildOf(controller.transform))
                {
                    Warn("root", "No isolated G52 prop root yet; leaving original visible.");
                    return;
                }
            }
            else source = slotModel ? slotModel!.transform : null;
            int layer;
            if (!held)
            {
                // The first-person slot can be culled or unloaded. Keep a single non-rendering
                // back pose on the very same skeleton and pack frame as the world model.
                layer = source ? Mask(source!) : -1;
                if (layer < 0 && local) layer = bones.gameObject.layer;
            }
            else
            {
                if (!source || !source!.gameObject.activeInHierarchy) return;
                layer = Mask(source);
            }
            if (layer < 0)
            {
                Restore(start);
                if (diagnostics.Value) Warn("inactive", "No active G52 prop renderer; waiting for a visible model.");
                return;
            }
            // A hideout holster may include a UI-only renderer before the player meshes.
            if (fp && player is HideoutPlayer && layer == LayerMask.NameToLayer("Weapon Preview"))
            {
                int visible = LayerMask.NameToLayer("Player");
                layer = visible >= 0 ? visible : 0;
            }
            if (held && slotModel && slotModel!.activeInHierarchy) Mask(slotModel.transform);
            if (!rigs.TryGetValue(player, out var rig) || !rig.Healthy)
            {
                if (rig != null) { rig.Remove(); Warn("rebuild", "Lost visual instance; rebuilding."); }
                rig = new Rig(prefab!);
                rigs[player] = rig;
                if (!rig.Shot.Shell.Ready) Warn("shell-map", "G52 visual mesh mismatch; using static fallback.");
            }
            var view = !held ? View.Back : fp ? View.First : View.Third;
            if (view != rig.View || !ReferenceEquals(rig.Item, held ? hands.Item : equipped))
            {
                // Camera changes are not draws. Do not replay a one-second entry on returning from freecam.
                bool heldAcrossViews = held && rig.View is View.First or View.Third && ReferenceEquals(rig.Item,hands.Item);
                if (!heldAcrossViews) rig.Motion = new MotionState();
                else
                {
                    rig.Motion.HasEye = false;
                    rig.Motion.Binding.Invalidate();
                }
            }
            rig.Motion.Exiting = false;
            if (!Position(rig, player, bones, view, held && hands.IsAiming))
            {
                Restore(start);
                if (diagnostics.Value) Warn("anchor", "Waiting for animated prop/body anchor.");
                return;
            }
            if (diagnostics.Value && (rig.View != view || rig.Layer != layer))
                log.LogInfo($"G52 {player.GetType().Name}: {view}, layer={layer}, masked={masked.Count - start}");
            if (rig.Item!=null && !ReferenceEquals(rig.Item, equipped) && marks.TryGetValue(rig.Item.Id.ToString(),out var oldPane)) oldPane.Hide();
            rig.Item = held ? hands.Item : equipped;
            rig.Show(view, layer, frame, isolate.Value, fp && !held);
            if (rig.Item!=null && marks.TryGetValue(rig.Item.Id.ToString(),out var glassMarks))
            {
                try { glassMarks.Show(rig.Shield,rig.Item.Id.ToString(),layer,fp && !held); }
                catch (Exception ex) { Warn("glass",ex.Message); }
            }
            rig.Mount.Shadow(player, rig.Shield, view == View.First && !rig.Motion.Exiting, layer);
        }
        catch (Exception ex)
        {
            Restore(start);
            Warn("player", ex.ToString());
        }
    }

    private bool Position(Rig rig, Player player, PlayerBones bones, View view, bool aiming)
    {
        var chest = bones.Ribcage?.Original;
        if (!chest) chest = bones.Spine3?.Original;
        if (chest == null) return false;
        bool fp = view == View.First;
        if (view == View.Back)
        {
            rig.Mount.Back(player, chest, rig.Shield, back.Offset, back.Angles);
            return true;
        }
        return HandPose(rig, player, bones, chest, fp, aiming);
    }

    // Only the specific item's mesh subtree is visited. Never toggle GameObject activity or Renderer.enabled on EFT assets.
    private int Mask(Transform root)
    {
        meshes.Clear();
        root.GetComponentsInChildren(true, meshes);
        int layer = -1;
        foreach (var renderer in meshes)
        {
            if (!renderer || renderer is not (MeshRenderer or SkinnedMeshRenderer) || renderer.forceRenderingOff) continue;
            if (layer < 0 && renderer.enabled && renderer.gameObject.activeInHierarchy) layer = renderer.gameObject.layer;
            masked.Add(renderer);
            renderer.forceRenderingOff = true;
        }
        meshes.Clear();
        return layer;
    }

    private void Restore(int start)
    {
        for (int i = masked.Count - 1; i >= start; --i)
            if (masked[i]) masked[i].forceRenderingOff = false;
        masked.RemoveRange(start, masked.Count - start);
    }

    private enum View { None, First, Third, Back }

    private sealed class Rig
    {
        internal readonly WorldMount Mount = new();
        internal readonly GameObject Root;
        internal readonly Transform Shield, Pistol;
        private readonly Transform[] nodes;
        private readonly Renderer[] renderers;
        private readonly MeshFilter frameMesh;
        internal MeshFilter Panel => frameMesh;
        private readonly Renderer frameSurface;
        private readonly List<(Renderer node, Material normal, Material forward)> surfaces = new();
        private bool isolated, scanned, hidden;
        internal int ForwardCount => isolated ? surfaces.Count : 0;
        internal bool Healthy => Root && Shield && Pistol && frameMesh && frameMesh.sharedMesh && frameSurface &&
            frameSurface.sharedMaterial && frameSurface.sharedMaterial.shader;
        internal int Frame, Layer = -1;
        internal View View;
        internal Item? Item;
        internal readonly ShotPresentation Shot = new();
        internal readonly TransferPresentation Transfer = new();
        internal MotionState Motion = new();

        internal Rig(GameObject prefab)
        {
            Root = Object.Instantiate(prefab);
            try
            {
                Root.SetActive(false);
                Root.name = "FlashShield.G52.Visual";
                Object.DontDestroyOnLoad(Root); // disposed explicitly on world or owner changes
                Root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                Root.transform.localScale = Vector3.one;
                Shield = Root.transform.Find("Shield");
                Pistol = Root.transform.Find("P12");
                Shield.localPosition = Pistol.localPosition = Vector3.zero;
                Shield.localRotation = Pistol.localRotation = Quaternion.identity;
                Shield.gameObject.SetActive(true);
                Shot.Shell.Create(Pistol);
                nodes = Root.GetComponentsInChildren<Transform>(true);
                renderers = Root.GetComponentsInChildren<Renderer>(true);
                frameSurface = Array.Find(renderers, r => r.name == "Frame");
                frameMesh = frameSurface.GetComponent<MeshFilter>();
            }
            catch { Remove(); throw; }
        }

        internal void Show(View view, int layer, int frame, bool isolate, bool hide)
        {
            if (view == View.Back) Transfer.Reset();
            if (view == View.Back) Shot.Unbind();
            bool useForward = isolate && view == View.First;
            if (useForward && !scanned)
            {
                scanned = true;
                foreach (var r in renderers)
                {
                    if (!r.transform.IsChildOf(Shield)) continue;
                    var source = r.sharedMaterial;
                    if (!source || source.renderQueue > 2500 || source.FindPass("FORWARD") < 0 || !source.HasProperty("_ZWrite") || source.GetFloat("_ZWrite") < .5f) continue;
                    var copy = new Material(source) { name = source.name + ".G52Forward", renderQueue = 2501 };
                    surfaces.Add((r, source, copy));
                }
            }
            if (isolated != useForward)
            {
                foreach (var surface in surfaces) surface.node.sharedMaterial = useForward ? surface.forward : surface.normal;
                isolated = useForward;
            }
            if (!Shield.gameObject.activeSelf) Shield.gameObject.SetActive(true);
            frameSurface.enabled = true;
            frameSurface.forceRenderingOff = hide;
            if (Layer != layer)
                foreach (var node in nodes) node.gameObject.layer = layer;
            bool pistol = view != View.Back && (view==View.Third && !Motion.Animated || Motion.Curve.Draw > .70f || Transfer.Active);
            if (Pistol.gameObject.activeSelf != pistol) Pistol.gameObject.SetActive(pistol);
            if (hidden != hide)
            {
                hidden = hide;
                foreach (var r in renderers) if (r) r.forceRenderingOff = hidden;
            }
            if (View != view)
            {
                foreach (var r in renderers)
                {
                    r.shadowCastingMode = view == View.First ? ShadowCastingMode.Off : ShadowCastingMode.On;
                    r.allowOcclusionWhenDynamic = view != View.First;
                }
            }
            if (!Root.activeSelf) Root.SetActive(true);
            View = view;
            Layer = layer;
            Frame = frame;
        }

        internal void Remove()
        {
            Shot.Unbind();
            Transfer.Dispose();
            Shot.Shell.Dispose();
            Mount.Dispose();
            foreach (var surface in surfaces) if (surface.forward) Object.Destroy(surface.forward);
            surfaces.Clear();
            if (!Root) return;
            Root.SetActive(false);
            Object.Destroy(Root);
        }
    }

    internal Transform? ActiveShield(Player player, Item item, bool onBack)
    {
        if (!enabled.Value || !rigs.TryGetValue(player, out var rig) || rig.Frame != frame ||
            rig.Motion.Exiting || !ReferenceEquals(rig.Item, item) || (onBack ? rig.View != View.Back : rig.View is not (View.First or View.Third)) ||
            !rig.Root || !rig.Root.activeInHierarchy) return null;
        return rig.Shield;
    }

    private void Warn(string key, string reason)
    {
        if (notices.Add(key)) log.LogWarning("G52 visuals: " + reason);
    }

    private void Clear()
    {
        Restore(0);
        foreach (var rig in rigs.Values) rig.Remove();
        rigs.Clear();
        expired.Clear();
        meshes.Clear();
    }

    private void ReleaseBundle()
    {
        prefab = null;
        if (bundle) bundle!.Unload(true);
        bundle = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Detach();
        ClearMarks();
        try { Clear(); }
        finally { ReleaseBundle(); }
    }
}
