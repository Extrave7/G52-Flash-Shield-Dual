using System;
using BepInEx.Configuration;
using EFT;
using EFT.Ballistics;
using EFT.CameraControl;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private readonly ImpactState impacts = new();
    private ConfigEntry<float> impactVolume = null!, worldVolume = null!, impactShake = null!;
    private ConfigEntry<bool> impactShade = null!, previewImpact = null!;
    private Player? impactOwner;
    private double impactEnd;
    private bool feedbackReady;
    private Texture2D? vignette;
    private Camera? borrowedCamera;
    private Quaternion beforeCamera, afterCamera;
    private Quaternion visualRotation, localTurn = Quaternion.identity;
    private Vector3 localPush;
    private bool displaced;

    // Empty IDs cannot use the gameplay cache. Coalesce only identical local events in one frame;
    // do not hide distinct simultaneous impacts, change wear or alter the original damage path.
    private readonly ImpactDuplicates<Vector3> anonymous = new();

    private void InstallFeedback()
    {
        const string section = "G52 盾牌反馈";
        previewImpact = Config.BindSetting(section, "受击试听一次", false, "试听一次盾面冲击与低频，在日志中记录音源回读。无需进入战局。");
        previewImpact.Value=false;
        impactVolume = Config.BindSetting(section, "冲击音量", .8f, new ConfigDescription("本地冲击和低频音量，独立于移动音效。", new AcceptableValueRange<float>(0, 1)));
        worldVolume=Config.BindSetting(section,"受击外放音量",.42f,new ConfigDescription("盾面空间声，第一人称和自由视角共用。",new AcceptableValueRange<float>(0,1)));
        impactShake = Config.BindSetting(section, "镜头震动", 1f, new ConfigDescription("仅渲染时轻微晃动；0 关闭。", new AcceptableValueRange<float>(0, 1)));
        impactShade = Config.BindSetting(section, "压制暗角", true, "连续命中超过 10 次后短暂收窄视野，不改变角色健康。 ");
        feedbackReady = true;
        LoadImpacts();
    }

    private void PresentImpact(Player p, bool tracked, double now, float x, float y, bool onBack, Vector3 point)
    {
        if (!feedbackReady || !isActiveAndEnabled) return;
        if (!ReferenceEquals(p, impactOwner))
        {
            if (!ReferenceEquals(impactOwner, null)) ClearFeedback(false);
            impactOwner = p;
            Camera.onPreCull += ImpactPreCull;
            Camera.onPostRender += ImpactPostRender;
        }
        float horizontal = x / .345f, vertical = (y - .135f) / .48f;
        if (onBack)
        {
            // Facing the other way: mirror the stereo pan. Do not shake the newly held item.
            impactEnd = Math.Max(impactEnd, now + ImpactState.Recovery);
            PlayImpact(now,-horizontal,false,point,p.PointOfView==EPointOfView.FirstPerson);
            return;
        }
        double pressure = impacts.Hit(now, horizontal, vertical);
        impactEnd = now + ImpactState.Recovery;
        if (impactLog.Value) Logger.LogInfo($"G52 impact: pressure={pressure:F2} suppressed={impacts.Suppressed(now)} tracked={tracked}");
        PlayImpact(now,horizontal,false,point,p.PointOfView==EPointOfView.FirstPerson);
        if (impacts.SprintLocked(now) && p.IsSprintEnabled) p.EnableSprint(false);
    }

    // Applied once to the freshly computed pose, after contact resolution and before the hand IK.
    internal static void ApplyImpact(Player player, ref Vector3 position, ref Quaternion rotation)
    {
        var self = instance;
        if (self == null || !ReferenceEquals(player, self.impactOwner)) return;
        var e = self.impacts.Sample(Time.unscaledTimeAsDouble);
        self.displaced = e.push != 0 || e.x != 0 || e.y != 0;
        if (!self.displaced) return;
        self.localPush = new Vector3(.003f * e.x, .002f * e.y, -.017f * e.push);
        self.localTurn = Quaternion.Euler(-1.35f * e.y - .38f * e.push, 1.65f * e.x, -.86f * e.x);
        position += rotation * self.localPush;
        rotation *= self.localTurn;
        self.visualRotation = rotation;
    }

    private void RemoveImpactPose(Player player, Transform shield, ref Vector3 point, ref Vector3 direction)
    {
        // Transform from the displayed local frame back to the unshaken frame. The rig uses unit scale.
        if (!displaced || !ReferenceEquals(impactOwner, player) || shield.rotation != visualRotation) return;
        point = localPush + localTurn * point;
        direction = localTurn * direction;
    }

    private void ImpactPreCull(Camera camera)
    {
        if (!impactOwner || !isActiveAndEnabled || impactShake.Value <= 0 || camera.cameraType != CameraType.Game ||
            camera != CameraManager.Instance?.Camera || borrowedCamera) return;
        var e = impacts.Sample(Time.unscaledTimeAsDouble);
        if (e.shake == 0 && e.push == 0) return;
        var t = camera.transform;
        beforeCamera = t.localRotation;
        var delta = new Vector3(-.26f * e.shake, .14f * e.x, .16f * e.shake - .16f * e.x) * impactShake.Value;
        afterCamera = beforeCamera * Quaternion.Euler(delta);
        borrowedCamera = camera;
        t.localRotation = afterCamera;
    }

    private void ImpactPostRender(Camera camera)
    {
        if (camera == borrowedCamera) RestoreImpactCamera();
    }

    private void RestoreImpactCamera()
    {
        var camera = borrowedCamera;
        borrowedCamera = null;
        if (camera && camera!.transform.localRotation == afterCamera) camera.transform.localRotation = beforeCamera;
    }

    private static Texture2D MakeVignette()
    {
        const int n = 128;
        var pixels = new Color32[n * n];
        for (int y = 0; y < n; ++y)
        for (int x = 0; x < n; ++x)
        {
            float u = 2f * x / (n - 1) - 1, v = 2f * y / (n - 1) - 1;
            float opacity = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.16f, 1.25f, u * u + v * v));
            pixels[y * n + x] = new Color32(7, 11, 16, (byte)(255 * opacity));
        }
        var t = new Texture2D(n, n, TextureFormat.RGBA32, false)
        { name = "G52.Pressure", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        t.SetPixels32(pixels);
        t.Apply(false, true);
        return t;
    }

    private static bool SprintLocked(Player p) => instance!=null && p && ReferenceEquals(instance.impactOwner,p) &&
        instance.impacts.SprintLocked(Time.unscaledTimeAsDouble);

    private void OnGUI()
    {
        DrawShieldGlare();
        if (!impactOwner || !impactShade.Value || Event.current.type != EventType.Repaint) return;
        double now = Time.unscaledTimeAsDouble;
        float shade = impacts.Shade(now);
        if (shade <= 0) return;
        if (!vignette) vignette = MakeVignette();
        var previousColor = GUI.color;
        int depth = GUI.depth;
        try
        {
            GUI.depth = -5;
            GUI.color = new Color(1, 1, 1, shade * (.56f + .045f * (float)Math.Sin(now * 10)));
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), vignette!);
        }
        finally { GUI.color = previousColor; GUI.depth = depth; }
    }

    private void Update()
    {
        if (feedbackReady)
        {
            try { UpdateImpactAudio(); }
            catch (Exception ex) { WarnOnce(ex); }
        }
        if (ReferenceEquals(impactOwner, null)) return;
        RestoreImpactCamera(); // also covers a missed post-render on an interrupted frame
        if (!impactOwner || !impactOwner!.isActiveAndEnabled || impactOwner.HealthController?.IsAlive != true) ForgetImpacts();
        else if (Time.unscaledTimeAsDouble>=impactEnd) ClearFeedback(false,false);
        else if (SprintLocked(impactOwner) && impactOwner.IsSprintEnabled) impactOwner.EnableSprint(false);
    }

    private void OnDisable()
    {
        ReleaseActions();
        ResetBash();
        StopMovementAudio(); // Cancel outstanding DSP starts when the plugin is disabled.
        ForgetImpacts();
    }

    private void ClearFeedback(bool dispose,bool releaseAudio=true)
    {
        Camera.onPreCull -= ImpactPreCull;
        Camera.onPostRender -= ImpactPostRender;
        RestoreImpactCamera();
        impactOwner = null;
        displaced = false;
        impacts.Clear();
        anonymous.Clear();
        if (releaseAudio) ReleaseImpactAudio(dispose);
        if (vignette) Destroy(vignette);
        vignette = null;
        if (dispose) feedbackReady = false;
    }
}
