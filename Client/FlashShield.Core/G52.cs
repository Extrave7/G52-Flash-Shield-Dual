using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FlashShield
{
    public enum Carry { None, Guard, Aim, Back }
    public enum Region { Unknown, Head, Chest, Stomach, Arm, Leg }
    public enum Gait { Still, Sneak, Walk, Run, Sprint }

    public static class G52
    {
        public const string TemplateId = "67520000a052000000000001";
        public const string ChineseName = "G52闪光盾牌";
        public const string ChineseDescription = "配有专属手枪的半身闪光盾牌。站立时下肢外露，蹲下可缩小暴露面积。瞄准时头部露出，持盾移动会发出随步伐变化的摇晃声。";

        // The adapter must supply a pose-specific shield intersection before the body hit.
        // Crouching changes the rendered pose, never the region whitelist or shield size.
        public static bool Covers(Carry carry, Region region, bool shieldFirst)
        {
            if (!shieldFirst || !(carry == Carry.Guard || carry == Carry.Aim || carry == Carry.Back))
                return false;
            if (region == Region.Head) return carry == Carry.Guard;
            return region == Region.Chest || region == Region.Stomach || region == Region.Arm;
        }
    }

    public sealed class MovementBank
    {
        private static readonly Regex FilePattern = new Regex(
            @"^CSM_F_Nav_(Walk_Shield|Sneak_Shield_Beefy|Run_Shield_Beefy|Sprint_Shield_Beefy)_\d+(?:_[0-9A-F]{8})?\.wav$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly Dictionary<Gait, string[]> groups;
        public MovementBank(IEnumerable<string> filenames)
        {
            groups = filenames.Select(path => Path.GetFileName(path)).Where(name => FilePattern.IsMatch(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.Ordinal)
                .GroupBy(name => (Gait)Enum.Parse(typeof(Gait), name.Split('_')[3], true))
                .ToDictionary(g => g.Key, g => g.ToArray());
        }
        public IReadOnlyList<string> Clips(Gait gait) => groups.TryGetValue(gait, out var clips) ? clips : Array.Empty<string>();
        public static float Gain(Gait gait) => gait switch
        {
            Gait.Sneak => 0.30f, Gait.Walk => 0.48f, Gait.Run => 0.60f, Gait.Sprint => 0.72f, _ => 0f
        };
    }

    // One instance per actor per raid, shared by that actor's first/third-person views.
    public sealed class Rattle
    {
        private readonly MovementBank bank;
        private readonly Random random;
        private long lastStep = -1;
        private double lastTime = double.NegativeInfinity;
        private string? previous;
        public Rattle(MovementBank bank, int seed) { this.bank = bank; random = new Random(seed); }

        // Use the effective gait (Still at rest), not a movement key. IDs increase per actor.
        public string? OnFootfall(Carry carry, Gait gait, long id, double timeSeconds)
        {
            if (id <= lastStep || double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds)) return null;
            lastStep = id;
            if (carry != Carry.Guard && carry != Carry.Aim) return null;
            var clips = bank.Clips(gait);
            if (clips.Count == 0 || timeSeconds - lastTime < 0.14) return null;
            int index = random.Next(clips.Count);
            if (clips.Count > 1 && clips[index] == previous)
                index = (index + random.Next(1, clips.Count)) % clips.Count;
            lastTime = timeSeconds;
            return previous = clips[index];
        }
    }
}
