# Hooligans NPC Bot

Version 1.9.23 is a BepInEx plugin for the Hooligans game. The Windows installer installs BepInEx when needed, places the plugin, and saves the license key; after installation, launch the game normally.

The bot scans NPCs currently registered on the client, chooses a nearby living target matching the selected focus, follows it, and attacks when close enough. Dead NPCs are filtered using their active state, server health, and the game's UI life/health state. When the player's health decreases, the bot prioritizes the nearest other living target matching the current focus; the game data available to the plugin does not identify the exact attacker. While attacking, it uses spell slots `Atak2` (Q), `Atak3` (W), and `Atak4` (E) one at a time, staggered four seconds apart. Each spell is retried every 12 seconds and is only sent when the game reports it as available. A world-stuck escape is only triggered after the character has stopped moving for six seconds while not in attack range of a living target; it pauses if an attackable target is in range. During chase movement, it directly steps up a climbable curb when the step meaningfully shortens the route to its target. After bus destruction, F5 resumes the version 1.9.4 bounded obstacle-aware recovery and then continues its saved-stop search; the additional ten-step lateral sidestep from 1.9.5 is removed. Fallback obstacle checks include a low ray to detect curbs and other short obstacles. Movement uses the game's native click-to-move component when available, with local pathing and direct movement as fallbacks.

## Controls

| Key | Action |
| --- | --- |
| F1 | Toggle the bot on or off. It starts on by default, so pressing F1 once at startup turns it off. |
| F2 | Enable the bot and target Police only. |
| F3 | Enable the bot and target only eligible `HoolJack`, `HoolHalloween2026`, and `ZombiePolice` characters (including class names such as `ZombiePolice1`), one at a time. It pursues the nearest one, then scans for the next after the current target is defeated. |
| F4 | Enable the bot and target the nearest eligible Police, motorcycle/biker, Guard, Punk, Typhon, Security Forces (`BotSpecialForces`, `BotSecurity_02`), or recognized bus, one at a time. The additional roles are matched by their class, object name, or in-game displayed name. Bus targets use the saved 15-minute destruction cooldown; F2 keeps its existing filter. |
| F5 | Enable the bot and target bus vehicles only by bus name or map marker, including Hajduk, Motor, West Ham, Wisła, Crvena, Łódź, AEK, Zagłębie, Pogoń, River, CSKA Sofia, Sporting, Lech, Legia, Istanbulspor, Ferencváros, Olympiacos, Kawasaki, PAOK, Vukovar, Levski, Nacional, Partizan, and Górnik. Bus attack range is measured to the vehicle collider/render bounds instead of its pivot. It can approach and attack from the front, back, either side, or diagonal directions. If attacks fail to cause damage, it tries alternate reachable angles around the bus. If no live bus is loaded, it immediately travels to one saved bus stop at a time and patrols walkable map points to discover more. It keeps the selected bus until it is destroyed, then skips that location for 15 minutes before checking again. Bus-destruction recovery uses the bounded obstacle-aware movement from 1.9.4; no forced ten-step sidestep is used. |
| Left-click | Logs the clicked NPC's class, object name, displayed name, type, health, and focus eligibility to the normal BepInEx log. If it matches the current focus, the bot prioritizes and attacks it; otherwise it logs why it was rejected. |

Changing focus releases the current target and immediately scans for a matching one. Bus coordinates and remaining 15-minute respawn cooldowns are saved between sessions in `BepInEx\config\com.axion.hooligansbot.cfg`, separately for each map. Coordinates are learned from live objects in the client's server-synchronized registry; the map patrol discovers additional buses in other areas. The game does not expose a complete static bus-coordinate list to the plugin. Bus tracking avoids newer string APIs and LINQ predicates for compatibility with the game's Unity/Mono runtime. Routine `[diag]` messages use Debug level and are hidden at the normal log level; status messages and errors remain visible.

The plugin verifies the license key in `BepInEx\config\hooligansbot.key` against the HooligansBot license service before creating the bot. It checks the license every 30 minutes while the game is running. When the service is unavailable, it can use a DPAPI-protected, server-signed activation response for up to 72 hours from issuance. Use the installed **HooligansBot License Activator** shortcut to change the key, then restart the game.

## Requirements

- Windows and the Hooligans game.
- BepInEx installed in the game directory, including its `BepInEx\core` files and `BepInEx\plugins` folder.
- The .NET SDK and .NET Framework 4.7.2 targeting support.
- The game files referenced by the project, including `hgg_Data\Managed\Assembly-CSharp.dll`.

The project currently expects the game at:

```text
C:\Program Files (x86)\Hooligansgame
```

If the game is installed elsewhere, update `GameDir` in `HooligansBot.csproj` and `GAME` in `build.bat` to the actual game path.

## Install for players

Run `dist\HooligansBot-Setup.exe` and enter the license key. The installer finds the Hooligans game folder from the game's own Windows uninstall entry (or its default `Program Files` location) and skips the folder page when it finds it; if the game cannot be found, it asks you to select the folder. BepInEx is installed or repaired automatically when its bootstrap files are missing. The setup installs both HooligansBot and SkinPreview in `BepInEx\plugins`; each plugin verifies the license before activating. Both assemblies are obfuscated, with SkinPreview's BepInEx attribute, Unity callbacks, and Harmony target metadata preserved. The installer validates the key's format locally; the plugin performs actual online activation when the game starts. No manual BepInEx or plugin file copying is needed. The installer also creates a Start Menu shortcut for changing the key later.

## Build and install from source

1. Close the game so its loaded plugin DLL can be replaced.
2. To build and copy only the plugin DLL into an existing game installation, open PowerShell in the project folder and run:

   ```powershell
   Set-Location -LiteralPath 'C:\Users\endri\Desktop\New folder (6)\Ats-test'
   .\build.bat
   ```

3. The script runs `dotnet build -c Release`, then copies `HooligansBot.dll` into:

   ```text
   C:\Program Files (x86)\Hooligansgame\BepInEx\plugins
   ```

4. Press a key when the script pauses, then launch the game.

If Windows denies the copy into `Program Files`, run the terminal with permission to write there. To build the installer, install Inno Setup 6 and run `installer\build-installer.bat`. If Inno Setup is installed in a custom location, set `INNO_SETUP_DIR` to the folder containing `ISCC.exe`. The build prepares the pinned Windows x86 BepInEx release and ConfuserEx, builds both plugins in Release mode with licensing enabled, obfuscates both assemblies, and writes `dist\HooligansBot-Setup.exe`. To build HooligansBot without installing, run `dotnet build -c Release -p:DefineConstants=LICENSE`; the DLL will be created at `bin\Release\net472\HooligansBot.dll`.

## Verify the plugin loaded

After launching the game, check `BepInEx\LogOutput.log` in the game directory for:

```text
Hooligans NPC Bot 1.9.23 loaded.
```

The log also reports the active focus, selected target, scan results, movement mode, and attacks. For example, `FOLLOWING 'BotBiker_02'` confirms motorcycle focus found a target; `eligible=0` means no loaded NPC passed the current focus and target checks in that scan.

## Project files

- `HooligansBot.cs` — BepInEx plugin, target scanning, focus controls, movement, and attacks.
- `..\skinpreview\SkinPreview.cs` — separate skin-preview UI and Harmony patches, installed by the setup.
- `LocalPlanner.cs` — local route-planning fallback for movement around obstacles.
- `HooligansBot.csproj` — .NET Framework target and references to BepInEx, Unity, and game assemblies.
- `LicenseCheck.cs` — online activation/check, signed response validation, and offline grace cache.
- `..\skinpreview\SkinPreview.csproj` and `..\skinpreview\SkinPreview.cs` — license-gated skin preview plugin and Harmony patches; the installer links in the shared `LicenseCheck.cs`.
- `installer\` — Inno Setup definition, key activator, and installer build/packaging scripts.
- `build.bat` — Release build and copy to the game's BepInEx plugin directory.
