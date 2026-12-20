# G52 Flash Shield Dual

<img src="G52-Flash-Shield-Dual-Cover.png" alt="G52 Flash Shield Dual" width="280">

**SPT 4.1.6 · 0.7.0-rc.6 · Experimental co-op with Fika 2.4.6**

Push through a doorway behind a ballistic shield, fire a dedicated .45 pistol around its edge, or tilt the shield to aim and expose your head. Switch weapons and the stowed shield covers part of your back.

**Flash warning** — The shield can briefly turn the screen white.

## Install the playtest build

1. Open **Releases** and download `FlashShield-G52-Dual-0.7.0-rc.6-SPT4.1.6.zip` under **Assets**. GitHub's automatic source archives lack the audio, Unity bundles and compiled plugins needed to play.
2. Close the game and server. Back up your profiles and use a test profile. For a combined installation, merge `BepInEx` and `SPT_Runtime` into the folder containing `EscapeFromTarkov.exe`.
3. If the server is separate, install `SPT_Runtime/user/mods/FlashShield` in its active `user/mods` folder. Install the same client files on every PC, including the raid host. See the [installation and removal guide](README-G52.txt).
4. Buy the **G52 Flash Shield** from Mechanic LL1 for **1 RUB**. Empty your pistol holster, equip the shield in a primary slot and bring USP .45 magazines and .45 ACP ammo.

## Controls

| Action | How to use it |
| --- | --- |
| Flash | With the shield raised, press its active slot key again, usually **2** or **3**. Finish sprinting, aiming or reloading first. The flash reaches 8 m in a 120° cone and recharges in 7 seconds. |
| Bash | Press **V** at close range. Prone targets get a brief hand lock only. |
| Aim, shoot and reload | Use your usual controls. Crouch for better leg coverage. Sustained impacts can temporarily block sprinting. |
| Settings | Press **F12**, search for **G52** and open **00 - Language**. Restart the game after switching between English and Chinese. |

## Help test Fika

Two-player synchronization needs field testing. Start with the client carrying the shield, then swap roles. Compare damage, glass cracks and impact sounds with the shield raised and stowed. Flash a facing bot and watch it recover. Try a bash and both reloads while the other player watches.

Please open an issue with your versions, map, ping, relevant mods, who held the shield and what each player saw. Include relevant G52 lines from `BepInEx/LogOutput.log` on both PCs after removing personal details and server addresses. Short clips from both perspectives help.

## Build the assemblies

Use the .NET 10 SDK and your own SPT 4.1.6 installation. The client build references EFT, Unity, BepInEx 5 and Fika 2.4.6 assemblies. Fika is required to compile the client and optional for solo play. Run these commands in PowerShell from the repository root, substituting your local game path.

```powershell
$env:G52_EFT_ROOT = 'C:\Games\SPT'
dotnet build Client/FlashShield.Plugin/FlashShield.Plugin.csproj -c Release
dotnet build Server/FlashShield.Server.csproj -c Release
```

For a separate server, pass `-p:SptRoot="C:\Games\Server\SPT_Runtime"` to the server build. Use the matching full release for runtime assets. The offline audio tests use the author's original recording directory layout.

## License

Copyright © 2026 Extrave. The source is available for personal, non-commercial use under the [G52 Personal Use License](LICENSE.md). Please share the official release link with other players.
