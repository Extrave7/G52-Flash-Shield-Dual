using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace FlashShield.Plugin;

// SPT ConfigurationManager enumerates BaseUnityPlugin.Config, not arbitrary ConfigFiles.
// These data-only hosts expose the actual entries used by the rigs. No mirror or F12 patch.
[BepInPlugin(PoseConfig.ShieldId, "G52 Flash Shield - Shield Pose", Plugin.Version)]
public sealed class ShieldPoseSettings : BaseUnityPlugin { }

[BepInPlugin(PoseConfig.PistolId, "G52 Flash Shield - Pistol Pose", Plugin.Version)]
public sealed class PistolPoseSettings : BaseUnityPlugin { }

internal sealed class PoseConfig : IDisposable
{
    internal const string ShieldId = "FlashShield.Shield", PistolId = "FlashShield.Pistol";
    private const string BackupSuffix = ".pre-0.4.0.bak";
    private readonly ConfigFile main;
    private readonly bool autoSave;
    private readonly Action<string> warn;
    internal readonly Group Shield, Pistol;

    internal static void BackupLegacy(string path)
    {
        if (!File.Exists(path) || File.Exists(path + BackupSuffix)) return;
        foreach (var key in Keys(path))
        {
            if (!key.Section.StartsWith("G52 外观 - ", StringComparison.Ordinal) &&
                !(key.Section == "G52 外观" && key.Key is "左臂跟随握把" or "斜举角度" or "斜举上缘间隔" or "斜举前后微调" or "腰射避让盾边")) continue;
            File.Copy(path, path + BackupSuffix, false);
            return;
        }
    }

    // TryGetEntry only sees bound keys. Distinguish an explicit default in an existing
    // sidecar from a missing key without depending on BepInEx's private OrphanedEntries.
    private static HashSet<ConfigDefinition> Keys(string path)
    {
        var keys = new HashSet<ConfigDefinition>();
        if (!File.Exists(path)) return keys;
        string section = "";
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int equals = line.IndexOf('=');
            if (line[0] == '[' && line[^1] == ']') section = line.Substring(1, line.Length - 2);
            else if (equals > 0)
                keys.Add(new ConfigDefinition(section, line.Substring(0, equals).Trim()));
        }
        return keys;
    }

    internal static PoseConfig Open(ConfigFile main, ManualLogSource log)
    {
        ConfigFile Host(string id)
        {
            if (Chainloader.PluginInfos.TryGetValue(id, out var info) && info.Instance != null)
                return info.Instance.Config;
            log.LogWarning("G52 missing F12 host; using file only: " + id);
            return new ConfigFile(Path.Combine(Path.GetDirectoryName(main.ConfigFilePath)!, id + ".cfg"), false);
        }
        return new PoseConfig(main, Host(ShieldId), Host(PistolId), message => log.LogWarning(message));
    }

    internal PoseConfig(ConfigFile main, ConfigFile shield, ConfigFile pistol, Action<string> warn)
    {
        this.main = main;
        this.warn = warn;
        var legacy = Keys(main.ConfigFilePath);
        Shield = new Group(shield, main, legacy);
        Pistol = new Group(pistol, main, legacy);
        autoSave = main.SaveOnConfigSet;
        main.SaveOnConfigSet = shield.SaveOnConfigSet = pistol.SaveOnConfigSet = false;
    }

    internal sealed class Group
    {
        internal readonly ConfigFile File;
        internal readonly bool AutoSave;
        private readonly ConfigFile main;
        private readonly HashSet<ConfigDefinition> existing, legacy;
        internal readonly List<ConfigDefinition> Migrated = new();

        internal Group(ConfigFile file, ConfigFile main, HashSet<ConfigDefinition> legacy)
        {
            File = file;
            AutoSave = file.SaveOnConfigSet;
            this.main = main;
            this.legacy = legacy;
            existing = Keys(file.ConfigFilePath);
        }

        internal ConfigEntry<T> Bind<T>(string section, string name, T value, ConfigDescription description)
        {
            var key = new ConfigDefinition(section, name);
            description = SettingsLanguage.Localize(section, name, description);
            var live = File.Bind(key, value, description);
            if (legacy.Contains(key))
            {
                // Bind consumes BepInEx's orphan, but only retire it after both files save.
                var previous = main.Bind(key, value, description);
                if (!existing.Contains(key)) live.Value = previous.Value;
                Migrated.Add(key);
            }
            return live;
        }
    }

    internal void Commit()
    {
        try
        {
            Shield.File.Save();
            Pistol.File.Save();
            if (File.Exists(main.ConfigFilePath + BackupSuffix))
            {
                foreach (var key in Shield.Migrated) main.Remove(key);
                foreach (var key in Pistol.Migrated) main.Remove(key);
            }
            main.Save();
        }
        catch (Exception ex) { warn("G52 pose config save failed; check file permissions: " + ex.Message); }
    }

    public void Dispose()
    {
        main.SaveOnConfigSet = autoSave;
        Shield.File.SaveOnConfigSet = Shield.AutoSave;
        Pistol.File.SaveOnConfigSet = Pistol.AutoSave;
    }
}
