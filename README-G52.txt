G52 Flash Shield Dual 0.7.0-rc.6 by Extrave
SPT 4.1.6 | Optional co-op target: Fika 2.4.6 (experimental)

FLASH WARNING
A shield flash can briefly turn the screen white.

INSTALLATION
Close the game and server. Back up profiles and existing FlashShield folders.
Use a test profile for co-op. All players should use the same release.

- Solo or combined game/server install: merge BepInEx and SPT_Runtime from
  the full ZIP into the SPT game directory containing EscapeFromTarkov.exe.
- Separate server: copy FlashShield from SPT_Runtime/user/mods in the ZIP
  into the active server's user/mods folder, next to the other server mods.
  The final path relative to the server is user/mods/FlashShield/FlashShield.Server.dll.
- Every game client, including the raid host: merge BepInEx into the game
  directory. Check for BepInEx/plugins/FlashShield/FlashShield.Plugin.dll,
  both bundles and the Audio folder. Fika is a separate install for co-op.
- Upgrading from a complete RC5 install using the small patch: merge its
  BepInEx folder on every client. Keep your existing audio files and bundles.
- Coming from an old free-sidearm build: remove those shields on the old
  version first, or start a fresh test profile.

Start the server and look for [G52] Ready: dedicated. The client should log
G52 0.7 RC6 audio: indoor=3 outdoor=3 and 75/75 WAV in BepInEx/LogOutput.log.
For co-op also check Fika lifecycle=True on both clients.

EQUIPMENT AND CONTROLS
Buy the G52 Flash Shield from Mechanic LL1 for 1 RUB. Empty the pistol
holster and equip one shield in either primary slot. The dedicated pistol
uses USP .45 magazines and .45 ACP ammo. Use the usual fire and reload keys.

- Flash: raise the shield, then press its active slot key again (usually 2
  or 3). Finish sprinting, aiming or reloading first. The target must face
  the light inside a 120-degree cone within 8 m. Recharge takes 7 seconds.
- Bash: press V at close range. Survivors can be knocked back and lose hand
  control for 1.5 seconds by default. Prone targets get the hand lock only.
- Crouch for better leg coverage. Aiming exposes the head. Repeated impacts
  can prevent sprinting. Switch weapons for partial back protection once
  stowed. Going prone and weapon inspection are restricted while holding it.
- A blinded bot may still fire. Default control lasts 5 seconds for regular
  Scavs and 3 for other AI. Active night vision doubles these times.

CONFIGURATION
Press F12 and search for G52. In G52 Flash Shield Dual, open 00 - Language,
choose English or Chinese and restart the game. Existing settings keep their
original file keys. The item name follows the game's language settings.
The Shield Pose and Pistol Pose menus are for alignment adjustments.
For co-op, start with matching defaults. Keep Show shield model, Show remote
shields, Custom arm animations and both protection settings enabled.
The raid host controls AI flash reactions.

HELP TEST FIKA
Start with the client holding the shield, then repeat with the host.
1. Compare raised and stowed shield hits, damage, glass cracks and sound.
   Check for doubled impacts. Previous cracks may be missing on late join.
2. Flash a facing bot and watch it recover. Compare bash hits and misses.
3. Compare both reloads, aiming, movement and weapon swaps in third person.
4. Try reconnecting or entering another raid. Check for stuck hands, stale
   models, lingering effects or duplicate sounds.

To report a problem, enable Hit logging and Visual logging in F12 on both
PCs, reproduce it and save the relevant G52 lines from BepInEx/LogOutput.log.
Include the versions, map, ping, friendly fire setting, relevant mods, who
held the shield, what each player saw and the time. Redact personal details
and server addresses. Short clips from both views help.

REMOVAL
Remove all G52 items from affected profiles while the mod is installed,
or restore pre-test profile backups. Close the game and server and remove
the FlashShield folders from BepInEx/plugins and the server's user/mods.
