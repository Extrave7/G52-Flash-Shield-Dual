using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace FlashShield.Plugin;

// ConfigurationManager reads public fields from tags with this exact class name.
// Localize the menu while keeping the RC5 ConfigDefinition and file migration intact.
internal sealed class ConfigurationManagerAttributes
{
    public string Category, DispName;
    public bool? ShowRangeAsPercent = false;

    internal ConfigurationManagerAttributes(string category, string name)
    {
        Category = category;
        DispName = name;
    }
}

internal static class SettingsLanguage
{
    internal enum Language { English, Chinese }
    private static Language current;

    internal static void Initialize(ConfigFile file)
    {
        current = file.Bind("00 - Language", "Language", Language.English,
            "G52 F12 menu language. Restart the game to apply. / G52 设置语言，修改后重启游戏生效。").Value;
    }

    internal static ConfigEntry<T> BindSetting<T>(this ConfigFile file, string section, string name, T value, string help) =>
        file.BindSetting(section, name, value, new ConfigDescription(help));

    internal static ConfigEntry<T> BindSetting<T>(this ConfigFile file, string section, string name, T value, ConfigDescription description) =>
        file.Bind(section, name, value, Localize(section, name, description));

    internal static ConfigDescription Localize(string section, string name, ConfigDescription original)
    {
        if (current != Language.English || !English.TryGetValue(name, out var entry)) return original;
        int split = section.IndexOf(" - ", StringComparison.Ordinal);
        string group = split < 0 ? section : section.Substring(split + 3);
        if (!English.TryGetValue(group, out var heading)) return original;
        string help = entry.Help;
        if (heading.Help.Length > 0 && name.StartsWith("位置 ", StringComparison.Ordinal)) help += " " + heading.Help;
        var tags = new List<object>(original.Tags) { new ConfigurationManagerAttributes(heading.Title, entry.Title) };
        return new ConfigDescription(help, original.AcceptableValues, tags.ToArray());
    }

    private static readonly Dictionary<string,(string Title,string Help)> English = new(StringComparer.Ordinal)
    {
        ["G52 移动音效"] = ("Movement audio", ""),
        ["持盾摇晃声"] = ("Shield rattle", "Play the rattle over native footsteps while holding the G52."),
        ["远端玩家"] = ("Remote player audio", "Play positional movement sounds for other human players."),
        ["音量"] = ("Volume", "Volume of movement sounds on this client."),
        ["脚步后摇晃声延迟（毫秒）"] = ("Rattle delay (ms)", "Delay each native footstep independently for local and remote players. Set to 0 for immediate playback. Stowing cancels pending sounds."),
        ["本地增益"] = ("Local gain", "Boost your own movement and preview audio. 1 uses the original level. High values can clip."),
        ["音效诊断"] = ("Audio diagnostics", "Log local playback conditions, footsteps and scheduled sounds every three seconds."),
        ["试听一次"] = ("Preview rattle", "Play one local sample at the current volume and gain. This switch resets automatically."),
        ["G52 盾牌反馈"] = ("Impact feedback", ""),
        ["受击试听一次"] = ("Preview impact", "Play one impact with bass and log the audio output. Works outside a raid."),
        ["冲击音量"] = ("Local impact volume", "Adjust the hit and low-end rumble heard by the shield bearer."),
        ["受击外放音量"] = ("Spatial impact volume", "Volume of positional shield impacts in first person and free camera."),
        ["镜头震动"] = ("Camera shake", "Adjust camera shake on impact. Set to 0 to disable it."),
        ["压制暗角"] = ("Suppression vignette", "Darken the edges of the screen briefly after more than ten hits in quick succession."),
        ["G52 单人联调"] = ("Protection and diagnostics", ""),
        ["手持盾面判定"] = ("Held shield protection", "Check shots against the raised shield in solo and Fika raids."),
        ["背负盾面判定"] = ("Back protection", "Check torso and arm hits against the shield once it is fully stowed."),
        ["命中日志"] = ("Hit logging", "Log shield hits, viewport damage, flash exposure and AI reactions to BepInEx/LogOutput.log."),
        ["G52 盾击"] = ("Shield bash", ""),
        ["击倒控制秒数"] = ("Hand lock (s)", "Time that a bash prevents players and bots from using their hands. Prone targets receive only the hand lock."),
        ["G52 AI 致盲"] = ("AI flash reactions", ""),
        ["Scav 秒数"] = ("Scav duration (s)", "How long a successful shield flash disorients a regular Scav."),
        ["其他 AI 秒数"] = ("Other AI duration (s)", "Flash duration for PMCs, bosses, followers and other bots."),
        ["夜视仪倍率"] = ("NVG multiplier", "Multiply the duration for any bot using night vision at the instant of the flash."),
        ["PMC 放弃操作概率"] = ("PMC freeze chance (%)", "Chance that a blinded PMC stands still and stops firing. Otherwise the PMC sweeps and fires in bursts."),
        ["Scav 惯性移动权重"] = ("Scav weight - Keep moving", "Keep walking in the original direction. The four weights are relative. All zero selects this reaction."),
        ["Scav 惯性射击权重"] = ("Scav weight - Move and fire", "Keep moving and continue the initial turn while firing. Use a higher relative weight for more frequent selection."),
        ["Scav 恐慌扫射权重"] = ("Scav weight - Panic fire", "Sweep left and right while firing in place. Set this weight above zero and the other three to zero to force it."),
        ["Scav 转身逃跑权重"] = ("Scav weight - Flee", "Turn around and run straight ahead. The four weights are relative."),
        ["G52 外观"] = ("Visuals", ""),
        ["专武双臂动画"] = ("Custom arm animations", "Animate both arms in first and third person. The shield stays up during reloads. Interactions use native animations."),
        ["专武贴墙回收"] = ("Wall clearance", "Pull the shield and pistol closer in first person near walls."),
        ["显示模型"] = ("Show shield model", "Use the G52 model in raids. Keep this enabled for hit detection. Toggle it to retry loading."),
        ["显示其他玩家"] = ("Show remote shields", "Show other players' held and stowed shields. Keep this enabled for Fika hit detection."),
        ["外观日志"] = ("Visual logging", "Log model attachment, camera changes and model removal."),
        ["第一人称盾面贴花隔离"] = ("Separate decal material", "Use a separate material for the frame and lamp covers in first person. Disable if lighting or draw order looks wrong."),
        ["左臂跟随握把"] = ("Left arm follows grip", "Align the left arm with the shield grip. Disable if another animation mod interferes."),
        ["斜举角度"] = ("ADS tilt (degrees)", "Clockwise shield rotation from the bearer's perspective when aiming."),
        ["斜举上缘间隔"] = ("ADS clearance (m)", "Vertical gap between the viewport edge and the sight line."),
        ["斜举前后微调"] = ("ADS depth offset (m)", "Move the tilted shield forward or backward relative to the pistol animation."),
        ["持盾开镜完成秒数"] = ("Aim in (s)", "Time to tilt the shield and aim down sights, independent of ergonomics."),
        ["持盾关镜完成秒数"] = ("Aim out (s)", "Time to return from aiming down sights."),
        ["持盾指数缓出强度"] = ("ADS easing", "Higher values approach the final pose faster. Applies on the next transition."),
        ["探头跟随倍率"] = ("Lean multiplier", "Scale the shield tilt relative to the player's lean animation."),
        ["转向惯性"] = ("Turning inertia", "Briefly offset the shield against the direction of a turn. Set to 0 to disable."),
        ["翻盾切出秒数"] = ("Draw time (s)", "Time for the shield to swing in from the left."),
        ["翻盾收回秒数"] = ("Stow time (s)", "Duration of the stow animation. Front protection ends when you switch away."),
        ["腰射避让盾边"] = ("Clear shield edge at hip", "Move the pistol to the right edge before applying hip-fire offsets. Disable to use offsets alone."),
        ["左手手指包握"] = ("Grip animation", "Adjust finger placement while holding the shield. Custom arm animations affect both hands. Interactions use the original pose."),
        ["第一人称盾（手臂）"] = ("First-person shield (arm)", ""),
        ["第三人称盾（胸部）"] = ("Third-person shield (chest)", ""),
        ["背盾（胸部）"] = ("Stowed shield (chest)", ""),
        ["第一人称 P12（动画节点）"] = ("First-person P12 (animation)", "Includes ADS. Maximum offset length is 0.12 m."),
        ["第三人称 P12（动画节点）"] = ("Third-person P12 (animation)", "Maximum offset length is 0.12 m."),
        ["左掌握柄中心"] = ("Left hand (grip)", "Relative to the grip. Maximum offset length is 0.08 m."),
        ["第一人称右手腰射"] = ("First-person right hand (hip fire)", "Maximum offset length is 0.16 m with custom animations. Fades out when aiming."),
        ["位置 X"] = ("Position X (m)", "Positive moves right."),
        ["位置 Y"] = ("Position Y (m)", "Positive moves up."),
        ["位置 Z"] = ("Position Z (m)", "Positive moves forward."),
        ["角度 X"] = ("Rotation X (degrees)", "Pitch."),
        ["角度 Y"] = ("Rotation Y (degrees)", "Yaw."),
        ["角度 Z"] = ("Rotation Z (degrees)", "Roll."),
    };
}
