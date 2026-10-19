Prompt for the AI in Visual Studio - turn HooligansBot into an installable program

Project: HooligansBot.cs + LocalPlanner.cs + LicenseCheck.cs (BepInEx plugin, Unity/Mono, .NET Framework 4.7.2), plus the installer\ folder already in this project (HooligansBot.iss, build-installer.bat, obfuscar.xml, generate-keys.ps1, make-license.ps1, prepare-redist.bat).

GOAL: a single HooligansBot-Setup.exe that an end user double-clicks. It must NOT require them to know what BepInEx is, where the game is installed beyond picking the folder once, or which files go where. It must ask for a license key during install and refuse to finish without one that is valid for their PC. The shipped plugin must be obfuscated and protected against casual copying/reverse engineering.

PART 1 - One-click installer

installer\HooligansBot.iss (Inno Setup) already: asks for the game folder and validates it, installs BepInEx only if missing, installs the plugin DLL. Add to it:
An installer page (using Inno Setup's [Code] InputQueryPage or similar) that asks for the license key and writes it to {app}\BepInEx\config\hooligansbot.key (one line, trimmed).
Validate the key's FORMAT locally in the installer (length/charset only, e.g. 24+ alnum chars) before allowing Next, so typos are caught immediately; real validation (is it a real, unused or already-activated-to-this-PC key) still happens when the plugin itself talks to the license server on first game launch, per the online-activation design from earlier in this project - if that server/activation code is not yet in this project, add a minimal version: LicenseCheck.cs reads hooligansbot.key, sends {key, hwid} to a configurable SERVER_URL over HTTPS, verifies an RSA-signed response with the existing public key from generate-keys.ps1, and disables the plugin (without crashing the game) if activation fails.
A finish-page message telling the user to just launch the game normally - no manual steps.
Uninstaller removes BepInEx (only if this installer put it there), the plugin DLL, and the key/cache files in BepInEx\config.
installer\build-installer.bat already chains: build with LICENSE defined -> obfuscate with Obfuscar (installer\obfuscar.xml) -> run ISCC on HooligansBot.iss -> optional Authenticode signing via SIGN_PFX/SIGN_PASS. Keep that order. Add a final step that verifies dist\HooligansBot-Setup.exe exists and is signed when SIGN_PFX is set, and fails the build loudly if not.

PART 2 - Protecting the shipped program

Keep installer\obfuscar.xml applied to every shipped build; enable string encryption and control-flow obfuscation if the obfuscator in use supports both.
LicenseCheck.cs: add a self-integrity check (hash of the loaded assembly compared to a value baked in at build time) that disables the plugin with a generic message if the DLL was modified after building, without revealing why in the log.
Never let keys\private.xml (the signing key) or any server admin secret end up in the DLL, the installer, or any committed file - add a grep-based sanity check in build-installer.bat that fails the build if the string "private" RSA key material is found in the obfuscated output.
Document in installer\README.md, in plain language, that this raises the effort to copy or modify the plugin but cannot make a distributed .NET binary impossible to read, and that the license server (not the obfuscation) is what actually lets a leaked/expired copy be cut off.

PART 3 - Verify

dotnet build -c Release -p:DefineConstants=LICENSE succeeds.
installer\build-installer.bat produces dist\HooligansBot-Setup.exe.
Installing on a clean VM (no BepInEx, no prior files) and starting the game results in a working, licensed plugin with no manual file copying by the user.