We proved why `HooligansBot-Setup.exe` produces zero logs after `Loading [Hooligans NPC Bot 1.9.23]` and `Loading [Skin Preview 1.0.0]`:
- When we copy the UN-OBFUSCATED `bin\Release\net472\HooligansBot.dll` into `BepInEx\plugins`, `Awake()` runs and prints all `[License]` logs.
- When we install via `HooligansBot-Setup.exe` (which packages the ConfuserEx-obfuscated DLLs), `Awake()` NEVER runs at all because ConfuserEx's `rename` protection is renaming `Awake()`, `Update()`, `OnGUI()`, or breaking the `[BepInPlugin]` MonoBehaviour class in the obfuscated DLLs!

Please fix this permanently and verify it with an automated reflection check:

1. Protect Unity Lifecycle & Harmony Methods from ConfuserEx Renaming:
- In `HooligansBot.cs` (both the `BaseUnityPlugin` class and `BotComponent` / any `MonoBehaviour` classes) AND in `SkinPreview.cs`:
  * Change `void Awake()`, `void Start()`, `void Update()`, `void FixedUpdate()`, `void LateUpdate()`, `void OnGUI()`, `void OnDestroy()`, `void OnEnable()`, and `void OnDisable()` to `public` OR decorate every `MonoBehaviour` / `BaseUnityPlugin` class and its Unity methods with:
    `[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]`
  * Also decorate all Harmony patch classes/methods (`Prefix`, `Postfix`, etc.) with `[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]`.
- In the ConfuserEx `.crproj` configuration file(s) (or `build-installer.bat`), configure the `rename` protection with `<argument name="mode" value="letters" />` and `<argument name="renPublic" value="false" />` (or add a rule excluding methods named `Awake`, `Start`, `Update`, `FixedUpdate`, `LateUpdate`, `OnGUI`, `OnDestroy`).

2. Add an Unconditional File + BepInEx Boot Log on Line 1 of `Awake()`:
- At the very top of `Awake()` in both `HooligansBot.cs` and `SkinPreview.cs` (before `#if LICENSE` or `LicenseCheck`), write a synchronous line via `Logger.LogInfo("[Boot] Awake() started")` AND append a timestamped diagnostic line to `BepInEx\PluginBootDebug.log` inside a `try/catch` so we can always see every startup step even if BepInEx logging fails.

3. MANDATORY Verification Before Finishing:
- After running ConfuserEx in `installer\build-installer.bat`, run this PowerShell check against the OBFUSCATED DLLs (`installer\obfuscated\HooligansBot.dll` and `SkinPreview.dll`) using `dnlib` or `System.Reflection` / `ildasm` / string inspection to confirm that the `[BepInPlugin]` type in the obfuscated DLL STILL has a method literally named `Awake`, `Update`, and `OnGUI` (not renamed).
- Rebuild `dist\HooligansBot-Setup.exe` and show me the verification output proving `Awake` is preserved in the obfuscated DLLs.