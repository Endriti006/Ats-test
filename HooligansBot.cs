// HooligansBot.cs — diagnostic build 1.9.23 (F3 removes ChlopaczekZombie)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.AI;

namespace HooligansBot
{
    [BepInPlugin("com.axion.hooligansbot", "Hooligans NPC Bot", "1.9.23")]
    [Obfuscation(Exclude = true)]
    public class Plugin : BaseUnityPlugin
    {
        private const string PluginVersion = "1.9.23";
        internal static ManualLogSource Log;
        internal static ConfigFile Settings;
        internal static ConfigEntry<string> KnownBusLocationsConfig;
        [Obfuscation(Exclude = true)]
        private void Awake()
        {
            Logger.LogInfo("[Boot] Awake() started");
            LicenseCheck.WriteBootDiagnostic("HooligansBot", "Awake() started");
            Log = Logger;
            bool licensed = false;
            try
            {
                licensed = LicenseCheck.VerifyOrExit(Logger, PluginVersion);
                LicenseCheck.PumpMainThreadLogs();
            }
            catch (Exception exception)
            {
                Logger.LogError("[License] Startup failed: " + exception);
                LicenseCheck.WriteBootDiagnostic("HooligansBot", "Startup failed: " + exception);
            }
            if (!licensed)
            {
                enabled = false;
                return;
            }

            Settings = Config;
            KnownBusLocationsConfig = Config.Bind(
                "BusTracking",
                "KnownLocations",
                string.Empty,
                "Plugin-managed bus locations and respawn cooldowns; do not edit manually.");
            Log.LogInfo("Hooligans NPC Bot " + PluginVersion + " loaded.");
            BotComponent.WriteStatusLog("BOT ON by default; F1 toggles it.");
            var go = new GameObject("HooligansBot");
            DontDestroyOnLoad(go);
            go.AddComponent<BotComponent>();
        }

        [Obfuscation(Exclude = true)]
        private void OnDestroy()
        {
            LicenseCheck.StopMonitoring();
        }
    }

    [Obfuscation(Exclude = true)]
    public class BotComponent : MonoBehaviour
    {
        private enum TargetFocusMode
        {
            PoliceOnly,
            ZombieOnly,
            PoliceAndMotorcycle,
            BusOnly
        }

        private sealed class KnownBusLocation
        {
            public string MapName;
            public string Identity;
            public string DisplayName;
            public Vector3 Position;
            public int LastObservedWID;
            public int LastDestroyedWID = int.MinValue;
            public float CooldownUntil;
            public float NextCoordinateVisitAt;
            public float CoordinateVisitStartedAt;
            public float CoordinateVisitDeadlineAt;
        }

        private static readonly FieldInfo ServerObjectsField =
            typeof(Spawner).GetField("WObyWID", BindingFlags.Instance | BindingFlags.NonPublic);

        private const float SpellAttackInterval = 12f;
        private const float SpellAttackStaggerInterval = 4f;
        private const float PathRefreshInterval = 0.5f;
        private const float RetargetInterval = 0.5f;
        private const float SearchWanderDelay = 10f;
        private const float SearchWanderRadius = 18f;
        private const float SearchRecenterInterval = 30f;
        private const float BusMapSearchLaneSpacing = 24f;
        private const float BusMapSearchWaypointTolerance = 3f;
        private const float BusMapSearchWaypointTimeout = 18f;
        private const int MaxBusMapSearchWaypoints = 2500;
        private const float BusRespawnCooldownSeconds = 15f * 60f;
        private const float BusCoordinateArrivalDistance = 4f;
        private const float BusCoordinateRetryDelay = 60f;
        private const float BusAttackNoDamageRepositionDelay = 3.2f;
        private const float BusAttackRepositionTimeout = 4f;
        private const float BusAttackRepositionArrivalDistance = 0.3f;
        private const float BusAttackRepositionRetryDelay = 0.75f;
        private const float BusAttackApproachClearance = 0.55f;
        private const float BusApproachRefreshInterval = 0.5f;
        private const int MaxBusDestroyedRecoveryAttempts = 6;
        private const float SearchGroundTolerance = 1.25f;
        private const float CloserPoliceMargin = 0.1f;
        private const float NativeMoveCommandThreshold = 0.4f;
        private const float StuckTimeout = 3f;
        private const float ExtendedStuckTimeout = 10f;
        private const float RecoveryDistance = 3.5f;
        private const float StuckRecoveryRetryInterval = 1f;
        private static readonly TimeSpan PoliceTestDuration = TimeSpan.FromHours(1);
        private static readonly int[] SearchTurnAngles =
            { 0, 30, -30, 60, -60, 90, -90, 120, -120, 150, -150, 180 };
        private static readonly int[] BusAttackPositionAngles =
            { 0, 45, 90, 135, 180, 225, 270, 315 };
        private static readonly string[] BusIdentifiers =
        {
            "Hajduk", "Motor", "West Ham", "Wisla", "Crvena", "Lodz", "AEK",
            "Zaglebie", "Pogon", "River", "CSKA Sofia", "Sporting", "Lech",
            "Legia", "Istanbulspor", "Ferencvaros", "Olympiacos", "Kawasaki",
            "PAOK", "Vukovar", "Levski", "Nacional", "Partizan", "Gornik"
        };
        private Vector3[] busMapSearchWaypoints;
        private Bounds busMapSearchBounds;
        private int busMapSearchWaypointIndex;
        private float busMapSearchWaypointStarted;
        private float nextBusMapSearchPathUpdate;
        private float nextBusMapSearchDiag;
        private bool busMapSearchUnavailableLogged;
        private readonly List<KnownBusLocation> knownBusLocations = new List<KnownBusLocation>();
        private float nextBusCoordinateRosterDiag;
        private string currentBusMapName;
        private bool busLocationsConfigLoaded;
        private string activeBusSearchDestination;
        private string activeBusStopIdentity;
        private bool busSearchStartedStatusLogged;
        private int busAttackPositioningTargetWID = int.MinValue;
        private float busAttackNoDamageSince;
        private float busAttackRepositionDeadline;
        private float nextBusAttackRepositionAttempt;
        private int busAttackRepositionAttempt;
        private bool busAttackRepositionActive;
        private Vector3 busAttackRepositionDestination;
        private int busApproachTargetWID = int.MinValue;
        private Vector3 busApproachPosition;
        private Vector3 busApproachTargetPosition;
        private float nextBusApproachUpdate;
        private bool busApproachPositionValid;
        private woInfo busAttackGeometryTarget;
        private Collider[] busAttackGeometryColliders = new Collider[0];
        private Renderer[] busAttackGeometryRenderers = new Renderer[0];
        private bool busDestroyedRecoveryPending;
        private Vector3 busDestroyedRecoveryDirection;
        private Vector3 busDestroyedRecoveryStartPosition;
        private int busDestroyedRecoveryAttempts;
        private float nextBusDestroyedRecoveryAttempt;
        // F5 / bus-only escape state (1.9.7)
        private Collider[] busDestroyedRecoveryColliders = new Collider[0];
        private float busDestroyedRecoveryDeadline;
        private bool busEscapeDestinationValid;
        private Vector3 busEscapeDestination;
        private Vector3 busEscapeDirection;
        private readonly List<Vector3> busEscapeFailedDirections = new List<Vector3>();
        private const float BusEscapeClearDistance = 1.5f;
        private const float BusEscapeMinDisplacement = 3.0f;
        private const float BusEscapeTimeoutSeconds = 6f;
        private bool searchMovementProgressInitialized;
        private Vector3 lastSearchMovementPosition;
        private float lastSearchMovementProgressTime;

        public float attackRange      = 2.0f;
        public float moveSpeed        = 10.0f;
        public float attackCooldown   = 0.8f;
        public float moveSendInterval = 0.1f;
        public short attackButton     = 1;

        private UltraConnection uc;
        private Spawner spawner;
        private woInfo me;
        private woInfo target;
        private woInfo movementPlayer;
        private NavMeshAgent navigationAgent;
        private NavMeshAgent nativeNavAgent;
        private ARPGPlayerNavMove nativeNavMove;
        private ARPGPlayerMove playerMove;
        private ARPGPlayerMove speedAdjustedPlayerMove;
        private int originalPlayerMoveSpeed;
        private bool originalPlayerMoveSpeedCaptured;
        private woInfo trackedTarget;
        private bool trackedTargetUiHealthInitialized;
        private float nextMoveSend;
        private float nextAttack;
        private float nextScan;
        private float noTargetSince = -1f;
        private float nextSearchDiag;
        private float nextSearchRecenter;
        private Vector3 searchDirection;
        private Vector3 searchOrigin;
        private bool searchOriginInitialized;
        private bool targetScanFailed;
        private float nextRetargetScan;
        private float nextDiag;
        private float nextPlayerStateDiag;
        private float nextTargetDiag;
        private float nextMoveDiag;
        private float nextQAttack;
        private float nextWAttack;
        private float nextEAttack;
        private float nextPathUpdate;
        private Vector3[] fallbackPathCorners;
        private int fallbackPathCornerIndex;
        private int fallbackPathTargetWid = -1;
        private Vector3 nativeMoveDestination;
        private bool nativeMoveDestinationValid;
        private Vector3 lastNativeMoveCommand;
        private int nativeMoveCommandTargetWid = int.MinValue;
        private bool nativeMoveCommandValid;
        private float nextObstacleDiag;
        private float nextFocusRosterDiag;
        private float nextStuckRecovery;
        private float lastMovementProgressTime;
        private Vector3 lastMovementProgressPosition;
        private int progressTargetWID = int.MinValue;
        private float lastObservedTargetServerHealth;
        private float lastObservedTargetUiHealth;
        private int lastObservedPlayerHealth;
        private int playerHealthSnapshotWID = int.MinValue;
        private bool targetHealthSnapshotInitialized;
        private bool playerHealthSnapshotInitialized;
        private bool playerUnavailableWarningLogged;
        private bool extendedRecoveryAttempted;
        private Vector3 stuckRecoveryDirection;
        private int stuckRecoveryDirectionIndex;
        private float stuckRecoveryRemaining;
        private bool stuckRecoveryIgnoresLivingNpcs;
        private bool stuckRecoveryIgnoresTarget;
        private int stuckRecoveryNoDirectionChecks;
        private bool spellAttackTimerStarted;
        private bool navMeshUnavailableLogged;
        private bool serverRegistrySourceLogged;
        private bool botEnabled = true;
        private bool movementDisabled = false;
        private TargetFocusMode focusMode = TargetFocusMode.PoliceOnly;
        private int policeKillCount;
        private bool policeTestSummaryLogged;
        private readonly Stopwatch policeTestTimer = new Stopwatch();
        private readonly List<Behaviour> disabledMovementComponents = new List<Behaviour>();
        private readonly HashSet<int> ignoredTargetWids = new HashSet<int>();
        private readonly HashSet<string> discoveredClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly RaycastHit[] obstacleHits = new RaycastHit[32];
        private readonly RaycastHit[] searchGroundHits = new RaycastHit[64];
        private readonly RaycastHit[] targetClickHits = new RaycastHit[32];

        // --- local route planner (1.6.0): finds a way AROUND walls/fences instead of pushing into them ---
        private const float LearnedBlockSeconds = 25f;
        private readonly LocalPlanner planner = new LocalPlanner();
        private readonly List<LocalPlanner.P2> planPath = new List<LocalPlanner.P2>();
        private readonly Collider[] overlapBuffer = new Collider[64];
        private LocalPlanner.ProbeFn probeDelegate;
        private bool usingLocalPlan;
        private float bestPlanRemaining = float.MaxValue;
        private float lastPlanRemaining = float.MaxValue;
        private float planProbeY;
        private float nextPlanDiag;
        private float nextLearnedObstacleTime;

        // --- step / uneven ground handling (1.7.3) ---
        private const float MaxStepUp = 1.0f;      // highest curb/step the bot may climb (m)
        private const float MaxStepDown = 1.5f;    // furthest drop it will follow the ground down (m)
        private const float MinStepRise = 0.05f;   // below this the ground counts as level
        private readonly RaycastHit[] groundHits = new RaycastHit[32];
        private float nextStepAssist;
        private float stepAssistSampleTime = -1f;
        private Vector3 stepAssistSamplePos;
        private bool stepAssistSlow;
        private float nextStepAssistLog;

        [Obfuscation(Exclude = true)]
        private void Awake()
        {
            policeTestTimer.Start();
            WriteStatusLog("POLICE KILL TEST STARTED; duration=60 minutes; counter resets when the game restarts");
        }

        [Obfuscation(Exclude = true)]
        void Update()
        {
            LicenseCheck.PumpMainThreadLogs();
            if (!LicenseCheck.IsLicensed)
            {
                LicenseCheck.StopMonitoring();
                botEnabled = false;
                StopNavigation();
                RestoreGameMovement();
                movementDisabled = false;
                target = null;
                trackedTarget = null;
                trackedTargetUiHealthInitialized = false;
                ResetNativeMoveCommand();
                enabled = false;
                return;
            }

            if (Input.GetKeyDown(KeyCode.F1))
            {
                botEnabled = !botEnabled;
                string previousTarget = DescribeTarget(target);
                if (!botEnabled)
                {
                    StopNavigation();
                    RestoreGameMovement();
                    movementDisabled = false;
                    target = null;
                    ResetNativeMoveCommand();
                    trackedTarget = null;
                    trackedTargetUiHealthInitialized = false;
                    spellAttackTimerStarted = false;
                    playerHealthSnapshotInitialized = false;
                    ResetStuckProgressTracking();
                    noTargetSince = -1f;
                    searchDirection = Vector3.zero;
                    searchOriginInitialized = false;
                }
                else
                {
                    nextScan = Time.time;
                    noTargetSince = -1f;
                    searchDirection = Vector3.zero;
                    searchOriginInitialized = false;
                }
                WriteStatusLog("BOT " + (botEnabled ? "ON" : "OFF") +
                    "; focus=" + GetFocusModeName() + "; previousTarget=" + previousTarget);
            }
            if (Input.GetKeyDown(KeyCode.F2))
            {
                SetFocusMode(TargetFocusMode.PoliceOnly);
            }
            if (Input.GetKeyDown(KeyCode.F3))
            {
                SetFocusMode(TargetFocusMode.ZombieOnly);
            }
            if (Input.GetKeyDown(KeyCode.F4))
            {
                SetFocusMode(TargetFocusMode.PoliceAndMotorcycle);
            }
            if (Input.GetKeyDown(KeyCode.F5))
            {
                SetFocusMode(TargetFocusMode.BusOnly);
            }
            if (!policeTestSummaryLogged && policeTestTimer.Elapsed >= PoliceTestDuration)
            {
                policeTestSummaryLogged = true;
                WriteStatusLog("1-HOUR POLICE TEST COMPLETE; kills=" + policeKillCount);
            }
            if (!botEnabled) return;

            if (Time.time >= nextDiag)
            {
                nextDiag = Time.time + 2f;
                Plugin.Log.LogDebug("[diag] uc=" + (uc != null) + " spawner=" + (spawner != null) + " me=" + (me != null));
            }

            if (uc == null) uc = UltraConnection.getInstance();
            if (spawner == null) spawner = Spawner.getInstance();
            if (uc == null || spawner == null)
            {
                StopNavigation();
                RestoreGameMovement();
                movementDisabled = false;
                target = null;
                trackedTarget = null;
                trackedTargetUiHealthInitialized = false;
                playerHealthSnapshotInitialized = false;
                ResetStuckProgressTracking();
                noTargetSince = -1f;
                searchDirection = Vector3.zero;
                searchOriginInitialized = false;
                return;
            }

            me = Spawner.getMe();
            if (Time.time >= nextPlayerStateDiag)
            {
                nextPlayerStateDiag = Time.time + 2f;
                Plugin.Log.LogDebug("[diag] player status found=" + (me != null) +
                    " HP=" + (me != null ? me.ZdrowieP.ToString() : "n/a") +
                    " WID=" + (me != null ? me.WID.ToString() : "n/a") +
                    " active=" + (me != null ? me.gameObject.activeInHierarchy.ToString() : "n/a") +
                    " pos=" + (me != null
                        ? "(" + me.transform.position.x.ToString("F2") + "," +
                            me.transform.position.y.ToString("F2") + "," +
                            me.transform.position.z.ToString("F2") + ")"
                        : "n/a") +
                    " focus=" + GetFocusModeName() +
                    " target=" + (target != null ? target.WID.ToString() : "none"));
            }
            if (me == null || me.ZdrowieP <= 0)
            {
                if (!playerUnavailableWarningLogged)
                {
                    Plugin.Log.LogDebug("[diag] skipping target scan: player is missing or has no health");
                    playerUnavailableWarningLogged = true;
                }
                StopNavigation();
                RestoreGameMovement();
                movementDisabled = false;
                target = null;
                trackedTarget = null;
                trackedTargetUiHealthInitialized = false;
                playerHealthSnapshotInitialized = false;
                ResetStuckProgressTracking();
                noTargetSince = -1f;
                searchDirection = Vector3.zero;
                searchOriginInitialized = false;
                return;
            }

            playerUnavailableWarningLogged = false;

            ProcessAntiAfkHeartbeat();
            if (ProcessGlobalStuckWatchdog()) return;

            if (ObservePlayerDamage())
                RetaliateAgainstNearestFocusedTarget();

            if (movementPlayer != me || navigationAgent == null)
            {
                movementPlayer = me;
                nativeNavMove = FindPlayerNavMove(me.gameObject);
                nativeNavAgent = nativeNavMove != null
                    ? nativeNavMove.GetComponent<NavMeshAgent>()
                    : null;
                navigationAgent = nativeNavAgent;
                if (navigationAgent == null)
                    navigationAgent = me.GetComponent<NavMeshAgent>();
                if (navigationAgent == null)
                    navigationAgent = me.GetComponentInChildren<NavMeshAgent>();
                playerMove = FindPlayerMove(me.gameObject);
                if (nativeNavMove != null && nativeNavMove.isActiveAndEnabled)
                {
                    KeepAtLeastNativeMoveSpeed(
                        nativeNavMove.GetType().Name,
                        nativeNavMove.moveSpeed);
                }
            }

            bool useNavMesh = navigationAgent != null && navigationAgent.enabled && navigationAgent.isOnNavMesh;
            bool useNativeClickMovement = useNavMesh &&
                nativeNavMove != null &&
                nativeNavMove.isActiveAndEnabled &&
                nativeNavAgent != null &&
                ReferenceEquals(navigationAgent, nativeNavAgent);
            if (!useNavMesh && !navMeshUnavailableLogged)
            {
                string reason = navigationAgent == null
                    ? "player has no NavMeshAgent on its root or child hierarchy"
                    : "player NavMeshAgent is disabled or not on a baked NavMesh";
                Plugin.Log.LogDebug("[diag] " + reason + "; using direct-movement fallback");
                navMeshUnavailableLogged = true;
            }
            else if (useNavMesh)
            {
                navMeshUnavailableLogged = false;
            }

            if (target != null && IsTrackedTargetDeadOrInactive(target))
            {
                if (IsBus(target))
                {
                    ReleaseDestroyedBusTarget(
                        "bus destroyed or inactive; skipping its 15-minute respawn cooldown");
                }
                else
                {
                    RecordPoliceKill(target);
                    Plugin.Log.LogDebug("[diag] target defeated or inactive WID=" + target.WID +
                        " Klasa=" + target.Klasa + " HP=" + target.ZdrowieP +
                        " UIhp=" + GetUiHealth(target) + " focus=" + GetFocusModeName() +
                        "; releasing target and rescanning");
                    ReleaseTarget("target defeated or inactive", true);
                }
            }

            if (target != null)
            {
                if (trackedTarget != target)
                {
                    trackedTarget = target;
                    trackedTargetUiHealthInitialized = target.UI != null && target.UI.isLife;
                }
                if (target.UI != null && target.UI.isLife)
                {
                    trackedTargetUiHealthInitialized = true;
                }
            }

            if (focusMode == TargetFocusMode.BusOnly &&
                !busDestroyedRecoveryPending &&
                ProcessBusStuckNpcAttack())
            {
                return;
            }

            if (!busDestroyedRecoveryPending)
                SelectClickedTarget();

            if (target == null && !busDestroyedRecoveryPending && Time.time >= nextScan)
            {
                Plugin.Log.LogDebug("[diag] starting target scan focus=" + GetFocusModeName() +
                    " ignoredTargets=" + ignoredTargetWids.Count);
                nextScan = Time.time + 0.5f;
                try
                {
                    target = FindNearestFocusedTarget();
                    targetScanFailed = false;
                }
                catch (Exception ex)
                {
                    nextScan = Time.time + 2f;
                    Plugin.Log.LogError("[diag] target scan failed: " + ex);
                    target = null;
                    targetScanFailed = true;
                }
                if (target != null)
                {
                    trackedTarget = target;
                    trackedTargetUiHealthInitialized = target.UI != null && target.UI.isLife;
                    lastMovementProgressPosition = me.transform.position;
                    lastMovementProgressTime = Time.time;
                    ResetStuckProgressTracking();
                    float d = HorizontalDistance(me.transform.position, target.transform.position);
                    WriteStatusLog("FOLLOWING " + DescribeTarget(target) +
                        " UID=" + target.UID + " Type=" + target.Type + " HP=" + target.ZdrowieP +
                        " dist=" + d.ToString("F2"));
                    Plugin.Log.LogDebug("[diag] selected WID=" + target.WID + " UID=" + target.UID + " Type=" + target.Type + " Klasa=" + target.Klasa + " nick=" + (target.UI != null ? target.UI.nick : "<none>") + " HP=" + target.ZdrowieP + " dist=" + d.ToString("F2") + " object=" + target.name);
                }
                else
                {
                    Plugin.Log.LogDebug("[diag] no NPC found for focus=" + GetFocusModeName() +
                        "; scan summary above shows why candidates were filtered");
                }
            }

            if (target != null)
            {
                noTargetSince = -1f;
                searchDirection = Vector3.zero;
                searchOriginInitialized = false;
                activeBusSearchDestination = null;
                activeBusStopIdentity = null;
                if (IsBus(target))
                {
                    EnsureBusAttackPositioningState();
                }
                else
                {
                    ResetBusAttackPositioningState();
                }
                searchMovementProgressInitialized = false;
                foreach (KnownBusLocation location in knownBusLocations)
                {
                    location.CoordinateVisitStartedAt = 0f;
                    location.CoordinateVisitDeadlineAt = 0f;
                }
            }

            if (target == null)
            {
                if (ProcessBusDestroyedRecovery())
                    return;

                RestorePlayerMoveSpeed();
                if (targetScanFailed)
                {
                    noTargetSince = -1f;
                    searchDirection = Vector3.zero;
                    searchOriginInitialized = false;
                    if (movementDisabled)
                    {
                        RestoreGameMovement();
                        movementDisabled = false;
                    }
                    return;
                }

                if (noTargetSince < 0f)
                {
                    noTargetSince = Time.time;
                    searchOrigin = me.transform.position;
                    searchOriginInitialized = true;
                    nextSearchRecenter = Time.time + SearchRecenterInterval;
                }
                if (focusMode == TargetFocusMode.BusOnly ||
                    Time.time - noTargetSince >= SearchWanderDelay)
                {
                    if (focusMode == TargetFocusMode.BusOnly)
                        SearchForBusesAcrossMap(useNavMesh, useNativeClickMovement);
                    else
                        SearchWanderForTarget();
                }
                else if (movementDisabled)
                {
                    RestoreGameMovement();
                    movementDisabled = false;
                }
                return;
            }

            if (!movementDisabled)
            {
                DisableGameMovement(me.gameObject);
                movementDisabled = true;
                var disabledNames = new List<string>();
                foreach (Behaviour component in disabledMovementComponents)
                {
                    if (component != null) disabledNames.Add(component.GetType().Name);
                }
                Plugin.Log.LogDebug("[diag] game movement scripts disabled=[" +
                    string.Join(", ", disabledNames.ToArray()) + "]");
            }

            ApplyPlayerMoveSpeed();
            bool isBusTarget = IsBus(target);
            float dist = GetTargetAttackDistance(target, me.transform.position);
            Vector3 combatMoveDestination = target.transform.position;
            if (isBusTarget && dist > attackRange)
                combatMoveDestination = GetBusCombatApproachPosition(useNavMesh);

            if (Vector3.Distance(lastMovementProgressPosition, me.transform.position) >= 0.25f)
            {
                Vector3 progressDirection = combatMoveDestination - lastMovementProgressPosition;
                progressDirection.y = 0f;
                Vector3 displacement = me.transform.position - lastMovementProgressPosition;
                displacement.y = 0f;
                if (progressDirection.sqrMagnitude > 0.001f &&
                    Vector3.Dot(displacement, progressDirection.normalized) >= 0.25f)
                {
                    lastMovementProgressPosition = me.transform.position;
                    lastMovementProgressTime = Time.time;
                    extendedRecoveryAttempted = false;
                    Plugin.Log.LogDebug("[diag] forward movement progress WID=" + target.WID +
                        " towardTarget=" + Vector3.Dot(displacement, progressDirection.normalized).ToString("F2"));
                }
            }

            if (usingLocalPlan && lastPlanRemaining < bestPlanRemaining - 0.4f)
            {
                // walking a detour around a wall: the route got shorter, so this IS progress
                bestPlanRemaining = lastPlanRemaining;
                lastMovementProgressPosition = me.transform.position;
                lastMovementProgressTime = Time.time;
                extendedRecoveryAttempted = false;
            }

            if (ObserveTargetDamageProgress())
            {
                lastMovementProgressPosition = me.transform.position;
                lastMovementProgressTime = Time.time;
                extendedRecoveryAttempted = false;
                if (IsBus(target))
                {
                    busAttackNoDamageSince = Time.time;
                    busAttackRepositionActive = false;
                    busAttackRepositionAttempt = 0;
                    nextBusAttackRepositionAttempt = Time.time + BusAttackNoDamageRepositionDelay;
                }
            }

            float noProgressDuration = Time.time - lastMovementProgressTime;
            float recoveryTimeout = StuckTimeout;
            bool extendedRecoveryDue = noProgressDuration >= ExtendedStuckTimeout &&
                !extendedRecoveryAttempted;
            if (stuckRecoveryRemaining <= 0f &&
                noProgressDuration >= recoveryTimeout &&
                (Time.time >= nextStuckRecovery || extendedRecoveryDue))
            {
                bool useExtendedRecovery = isBusTarget ||
                    noProgressDuration >= ExtendedStuckTimeout;
                if (noProgressDuration >= ExtendedStuckTimeout)
                    extendedRecoveryAttempted = true;
                Vector3 chaseDirection = combatMoveDestination - me.transform.position;
                chaseDirection.y = 0f;
                bool ignoreTargetCollider = !isBusTarget;
                if (isBusTarget)
                {
                    Bounds busBounds;
                    Vector3 busCenter = TryGetBusBodyBounds(target, out busBounds)
                        ? busBounds.center
                        : target.transform.position;
                    chaseDirection = me.transform.position - busCenter;
                    chaseDirection.y = 0f;
                    if (chaseDirection.sqrMagnitude <= 0.001f)
                    {
                        chaseDirection = -target.transform.forward;
                        chaseDirection.y = 0f;
                    }
                }
                BeginStuckRecovery(chaseDirection, useExtendedRecovery, ignoreTargetCollider);
            }

            if (stuckRecoveryRemaining > 0f)
            {
                if (Time.time >= nextMoveSend)
                {
                    PerformStuckRecoveryStep();
                    nextMoveSend = Time.time + moveSendInterval;
                }
                return;
            }

            if (focusMode != TargetFocusMode.BusOnly &&
                Time.time >= nextRetargetScan)
            {
                nextRetargetScan = Time.time + RetargetInterval;
                woInfo nearestFocusTarget = null;
                try
                {
                    nearestFocusTarget = FindNearestFocusedTarget();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError("[diag] server target rescan failed: " + ex);
                }
                if (nearestFocusTarget != null && nearestFocusTarget != target)
                {
                    float nearestDistance = HorizontalDistance(me.transform.position, nearestFocusTarget.transform.position);
                    if (nearestDistance + CloserPoliceMargin < dist)
                    {
                        Plugin.Log.LogDebug("[diag] switching to nearer focus target oldWID=" + target.WID +
                            " oldDist=" + dist.ToString("F2") + " newWID=" + nearestFocusTarget.WID +
                            " newDist=" + nearestDistance.ToString("F2"));
                        SetTarget(nearestFocusTarget);
                        dist = nearestDistance;
                    }
                }
            }

            if (Time.time >= nextTargetDiag)
            {
                nextTargetDiag = Time.time + 2f;
                WriteStatusLog("BOT ON; FOLLOWING " + DescribeTarget(target) +
                    " dist=" + dist.ToString("F2") + " HP=" + target.ZdrowieP);
                Plugin.Log.LogDebug("[diag] target state WID=" + target.WID +
                    " HP=" + target.ZdrowieP +
                    " UIhp=" + GetUiHealth(target) +
                    " UIalive=" + (target.UI != null ? target.UI.isLife.ToString() : "n/a") +
                    " pooled=" + target.isPooled +
                    " horizontalDist=" + dist.ToString("F2") +
                    " targetPos=(" + target.transform.position.x.ToString("F2") + "," +
                        target.transform.position.y.ToString("F2") + "," + target.transform.position.z.ToString("F2") + ")" +
                    " mode=" + (useNativeClickMovement
                        ? "game-native-click-navmesh"
                        : (useNavMesh ? "NavMesh" : (playerMove != null && playerMove.enabled ? "native" : "fallback"))) +
                    " pos=(" + me.transform.position.x.ToString("F2") + "," +
                        me.transform.position.y.ToString("F2") + "," + me.transform.position.z.ToString("F2") + ")" +
                    " agent=" + (navigationAgent == null ? "none" :
                        "enabled:" + navigationAgent.enabled +
                        ",onNavMesh:" + navigationAgent.isOnNavMesh +
                        ",stopped:" + navigationAgent.isStopped +
                        ",pending:" + navigationAgent.pathPending +
                        ",hasPath:" + navigationAgent.hasPath +
                        ",path:" + navigationAgent.pathStatus) +
                    " playerMove=" + (playerMove == null
                        ? "none"
                        : (playerMove.enabled ? "enabled" : "disabled") +
                            ",object=" + playerMove.gameObject.name +
                            ",onPlayerRoot=" + (playerMove.gameObject == me.gameObject)) +
                    " retargetPolicy=nearest-focus-target-with-margin-" + CloserPoliceMargin.ToString("F2") +
                    " noForwardProgressSeconds=" + Mathf.Max(0f, Time.time - lastMovementProgressTime).ToString("F1") +
                    " stuckRecoveryRemaining=" + stuckRecoveryRemaining.ToString("F2") +
                    " movementDisabled=" + movementDisabled);
            }
            Vector3 dir = combatMoveDestination - me.transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f &&
                (!useNativeClickMovement || (isBusTarget && dist <= attackRange)))
                me.transform.rotation = Quaternion.LookRotation(dir);

            if (dist > attackRange) UpdateStepAssist(dir);

            if (dist <= attackRange)
            {
                bool repositioningBus =
                    isBusTarget &&
                    UpdateBusAttackPositioning(useNavMesh, useNativeClickMovement);

                if (!repositioningBus)
                {
                    if (useNavMesh) navigationAgent.isStopped = true;
                    if (useNativeClickMovement)
                        nativeNavMove.MoveToPosition(nativeNavMove.transform.position);
                }
                if (Time.time >= nextAttack)
                {
                    if (IsTrackedTargetDeadOrInactive(target))
                    {
                        if (IsBus(target))
                        {
                            ReleaseDestroyedBusTarget(
                                "bus destroyed or inactive; skipping its 15-minute respawn cooldown");
                        }
                        else
                        {
                            RecordPoliceKill(target);
                            Plugin.Log.LogDebug("[diag] attack skipped because target is dead or inactive WID=" +
                                target.WID + " HP=" + target.ZdrowieP +
                                " UIhp=" + (target.UI != null ? target.UI.getZdrowie().ToString("F0") : "n/a"));
                            ReleaseTarget("target dead or inactive before attack", true);
                            RestoreGameMovement();
                            movementDisabled = false;
                        }
                        return;
                    }

                    nextAttack = Time.time + attackCooldown;
                    uc.SendAtack((short)target.WID, attackButton);
                    if (!spellAttackTimerStarted)
                    {
                        spellAttackTimerStarted = true;
                        nextQAttack = Time.time + SpellAttackInterval;
                        nextWAttack = nextQAttack + SpellAttackStaggerInterval;
                        nextEAttack = nextWAttack + SpellAttackStaggerInterval;
                    }
                    else if (Time.time >= nextQAttack)
                    {
                        nextQAttack = Time.time + SpellAttackInterval;
                        TryUseSpell(2);
                    }
                    else if (Time.time >= nextWAttack)
                    {
                        nextWAttack = Time.time + SpellAttackInterval;
                        TryUseSpell(3);
                    }
                    else if (Time.time >= nextEAttack)
                    {
                        nextEAttack = Time.time + SpellAttackInterval;
                        TryUseSpell(4);
                    }
                    Plugin.Log.LogDebug("[diag] attack sent WID=" + target.WID +
                        " HP=" + target.ZdrowieP + "; retaining target until dead or inactive");
                }
            }
            else
            {
                if (useNavMesh)
                {
                    navigationAgent.speed = moveSpeed;
                    navigationAgent.stoppingDistance = isBusTarget
                        ? BusAttackRepositionArrivalDistance
                        : attackRange * 0.75f;
                    navigationAgent.updateRotation = !useNativeClickMovement;
                    navigationAgent.isStopped = false;

                    if (Time.time >= nextPathUpdate)
                    {
                        nextPathUpdate = Time.time + PathRefreshInterval;
                        Vector3 moveWaypoint = focusMode == TargetFocusMode.BusOnly
                            ? GetBusObstacleAwareDestination(combatMoveDestination)
                            : combatMoveDestination;
                        if (useNativeClickMovement)
                        {
                            nativeNavMove.MoveToPosition(moveWaypoint);
                            Plugin.Log.LogDebug("[diag] game-native click movement requested WID=" +
                                target.WID + " moveSpeed=" + moveSpeed.ToString("F1") +
                                " acceleration=" + nativeNavMove.acceleration);
                        }
                        else
                        {
                            bool destinationAccepted = navigationAgent.SetDestination(moveWaypoint);
                            Plugin.Log.LogDebug("[diag] path request WID=" + target.WID +
                                " accepted=" + destinationAccepted +
                                " pending=" + navigationAgent.pathPending);
                        }
                    }

                    if (!navigationAgent.pathPending &&
                        (!navigationAgent.hasPath || navigationAgent.pathStatus != NavMeshPathStatus.PathComplete))
                    {
                        string pathStatus = navigationAgent.hasPath ? navigationAgent.pathStatus.ToString() : "no path";
                        Plugin.Log.LogDebug("[diag] NavMesh path unavailable (" + pathStatus +
                            "); keeping target WID=" + target.WID);
                    }

                    if (Time.time >= nextMoveSend)
                    {
                        nextMoveSend = Time.time + moveSendInterval;
                        Vector3 currentPos = me.transform.position;
                        uc.SendMove(currentPos.x, currentPos.y, currentPos.z);
                        if (Time.time >= nextMoveDiag)
                        {
                            nextMoveDiag = Time.time + 1f;
                            float remaining = navigationAgent.hasPath ? navigationAgent.remainingDistance : -1f;
                            Plugin.Log.LogDebug("[diag] nav move WID=" + target.WID + " dist=" + dist.ToString("F2") + " remaining=" + remaining.ToString("F2") + " path=" + (navigationAgent.hasPath ? navigationAgent.pathStatus.ToString() : "none") + " pos=(" + currentPos.x.ToString("F1") + "," + currentPos.z.ToString("F1") + ")");
                        }
                    }
                }
                else if (playerMove != null && playerMove.enabled && playerMove.gameObject.activeInHierarchy)
                {
                    if (fallbackPathTargetWid != target.WID)
                    {
                        fallbackPathTargetWid = target.WID;
                        fallbackPathCorners = null;
                        nativeMoveDestinationValid = false;
                        ResetNativeMoveCommand();
                        nextPathUpdate = 0f;
                    }

                    if (Time.time >= nextPathUpdate &&
                        TryStepUpTowardTarget(me.transform.position, combatMoveDestination))
                    {
                        // handled: climbed the curb directly instead of routing to a ramp
                    }
                    else if (Time.time >= nextPathUpdate)
                    {
                        usingLocalPlan = false;
                        bool usingNavMeshPath = TryBuildFallbackPath(
                            me.transform.position,
                            combatMoveDestination,
                            out Vector3[] corners);
                        if (!usingNavMeshPath &&
                            TryPlanDetour(me.transform.position, combatMoveDestination, out Vector3[] planCorners))
                        {
                            usingLocalPlan = true;
                            fallbackPathCorners = planCorners;
                            fallbackPathCornerIndex = Mathf.Min(1, planCorners.Length - 1);
                            while (fallbackPathCornerIndex < planCorners.Length - 1 &&
                                HorizontalDistance(me.transform.position, planCorners[fallbackPathCornerIndex]) < 0.8f)
                            {
                                fallbackPathCornerIndex++;
                            }
                            nativeMoveDestination = planCorners[fallbackPathCornerIndex];
                        }
                        else if (usingNavMeshPath)
                        {
                            fallbackPathCorners = corners;
                            fallbackPathCornerIndex = Mathf.Min(1, corners.Length - 1);
                            while (fallbackPathCornerIndex < fallbackPathCorners.Length - 1 &&
                                HorizontalDistance(me.transform.position, fallbackPathCorners[fallbackPathCornerIndex]) < 0.8f)
                            {
                                fallbackPathCornerIndex++;
                            }
                            nativeMoveDestination = fallbackPathCorners[fallbackPathCornerIndex];
                        }
                        else if (TryBuildNativeAvoidanceWaypoint(
                            me.transform.position,
                            combatMoveDestination,
                            out nativeMoveDestination,
                            out Collider blockingCollider,
                            out bool ignoringLivingNpcs))
                        {
                            fallbackPathCorners = null;
                            if (Vector3.Distance(nativeMoveDestination, combatMoveDestination) > 1f &&
                                Time.time >= nextObstacleDiag)
                            {
                                nextObstacleDiag = Time.time + 2f;
                                Plugin.Log.LogDebug("[diag] native controller detour WID=" + target.WID +
                                    " waypoint=(" + nativeMoveDestination.x.ToString("F1") + "," +
                                    nativeMoveDestination.z.ToString("F1") + ")" +
                                    " blockedBy='" + (blockingCollider != null ? blockingCollider.name : "<NPC crowd>") +
                                    "' ignoringLivingNpcs=" + ignoringLivingNpcs);
                            }
                        }
                        else
                        {
                            fallbackPathCorners = null;
                            nativeMoveDestination = me.transform.position;
                            nativeMoveDestinationValid = false;
                            ResetNativeMoveCommand();
                            nextPathUpdate = Time.time + moveSendInterval;
                            if (Time.time >= nextObstacleDiag)
                            {
                                nextObstacleDiag = Time.time + 2f;
                                Plugin.Log.LogDebug("[diag] native route blocked in every tested direction WID=" +
                                    target.WID + "; waiting for stuck recovery");
                            }
                        }

                        if (HorizontalDistance(me.transform.position, nativeMoveDestination) > 0.6f)
                        {
                            nativeMoveDestinationValid = true;
                            float travelTime = HorizontalDistance(me.transform.position, nativeMoveDestination) /
                                Mathf.Max(1, playerMove.moveSpeed);
                            nextPathUpdate = Time.time +
                                Mathf.Clamp(travelTime * 0.5f, 0.05f, PathRefreshInterval);
                        }
                        else
                        {
                            nativeMoveDestinationValid = false;
                            ResetNativeMoveCommand();
                            nextPathUpdate = Time.time + moveSendInterval;
                        }
                    }
                    if (Time.time >= nextMoveSend)
                    {
                        nextMoveSend = Time.time + moveSendInterval;
                        if (nativeMoveDestinationValid &&
                            HorizontalDistance(me.transform.position, nativeMoveDestination) > playerMove.distanceError)
                        {
                            IssueNativeMoveCommand(nativeMoveDestination);
                        }
                        Vector3 currentPos = me.transform.position;
                        uc.SendMove(currentPos.x, currentPos.y, currentPos.z);
                    }
                    if (Time.time >= nextMoveDiag)
                    {
                        nextMoveDiag = Time.time + 1f;
                        Plugin.Log.LogDebug("[diag] native move state WID=" + target.WID + " dist=" + dist.ToString("F2") + " pos=(" + me.transform.position.x.ToString("F1") + "," + me.transform.position.z.ToString("F1") + ")");
                    }
                }
                else if (Time.time >= nextMoveSend)
                {
                    if (fallbackPathTargetWid != target.WID)
                    {
                        fallbackPathTargetWid = target.WID;
                        fallbackPathCorners = null;
                        nextPathUpdate = 0f;
                    }

                    if (Time.time >= nextPathUpdate &&
                        TryStepUpTowardTarget(me.transform.position, combatMoveDestination))
                    {
                        // handled: climbed the curb directly instead of routing to a ramp
                    }
                    else if (Time.time >= nextPathUpdate)
                    {
                        nextPathUpdate = Time.time + PathRefreshInterval;
                        usingLocalPlan = false;
                        if (TryBuildFallbackPath(me.transform.position, combatMoveDestination, out Vector3[] corners))
                        {
                            fallbackPathCorners = corners;
                            fallbackPathCornerIndex = Mathf.Min(1, corners.Length - 1);
                        }
                        else if (TryPlanDetour(me.transform.position, combatMoveDestination, out Vector3[] planCorners))
                        {
                            usingLocalPlan = true;
                            fallbackPathCorners = planCorners;
                            fallbackPathCornerIndex = Mathf.Min(1, planCorners.Length - 1);
                        }
                        else
                        {
                            fallbackPathCorners = null;
                            Plugin.Log.LogDebug("[diag] no complete NavMesh route to target WID=" + target.WID);
                        }
                    }

                    Vector3 oldPos = me.transform.position;
                    Vector3 moveDirection = dir.normalized;
                    float routeDistance = dist;
                    if (fallbackPathCorners != null && fallbackPathCorners.Length > 0)
                    {
                        while (fallbackPathCornerIndex < fallbackPathCorners.Length - 1 &&
                            HorizontalDistance(oldPos, fallbackPathCorners[fallbackPathCornerIndex]) < 0.6f)
                        {
                            fallbackPathCornerIndex++;
                        }

                        Vector3 waypoint = fallbackPathCorners[fallbackPathCornerIndex];
                        routeDistance = HorizontalDistance(oldPos, waypoint);
                        moveDirection = waypoint - oldPos;
                        moveDirection.y = 0f;
                        if (moveDirection.sqrMagnitude > 0.001f) moveDirection.Normalize();
                    }

                    Vector3 wantedDirection = moveDirection;
                    moveDirection = AvoidFallbackObstacles(oldPos, moveDirection, routeDistance, out float safeMoveDistance);
                    Vector3 actualPos = oldPos;
                    bool sentMove = false;
                    if (moveDirection.sqrMagnitude > 0.001f)
                    {
                        float stepDistance = Mathf.Min(moveSpeed * moveSendInterval, safeMoveDistance);
                        if (fallbackPathCorners != null)
                            stepDistance = Mathf.Min(stepDistance, routeDistance);
                        Vector3 newPos = oldPos + moveDirection * stepDistance;
                        newPos.y = GroundYAt(newPos, oldPos.y);
                        me.transform.position = newPos;
                        uc.SendMove(newPos.x, newPos.y, newPos.z);
                        actualPos = me.transform.position;
                        sentMove = true;
                    }
                    if (Time.time >= nextMoveDiag)
                    {
                        nextMoveDiag = Time.time + 1f;
                        Plugin.Log.LogDebug("[diag] fallback step WID=" + target.WID +
                            " dist=" + dist.ToString("F2") +
                            " waypoint=" + (fallbackPathCorners != null
                                ? fallbackPathCornerIndex + "/" + (fallbackPathCorners.Length - 1)
                                : "direct") +
                            " wanted=(" + wantedDirection.x.ToString("F2") + "," + wantedDirection.z.ToString("F2") + ")" +
                            " chosen=(" + moveDirection.x.ToString("F2") + "," + moveDirection.z.ToString("F2") + ")" +
                            " from=(" + oldPos.x.ToString("F2") + "," + oldPos.y.ToString("F2") + "," + oldPos.z.ToString("F2") + ")" +
                            " to=(" + actualPos.x.ToString("F2") + "," + actualPos.y.ToString("F2") + "," + actualPos.z.ToString("F2") + ")" +
                            " delta=" + Vector3.Distance(oldPos, actualPos).ToString("F3") +
                            " sent=" + sentMove +
                            " speed=" + moveSpeed.ToString("F2") +
                            " movementDisabled=" + movementDisabled);
                    }
                    nextMoveSend = Time.time + moveSendInterval;
                }
            }
        }

        private bool TryBuildNativeAvoidanceWaypoint(
            Vector3 position,
            Vector3 targetPosition,
            out Vector3 waypoint,
            out Collider blockingCollider,
            out bool ignoringLivingNpcs)
        {
            waypoint = targetPosition;
            blockingCollider = null;
            ignoringLivingNpcs = false;

            Vector3 towardTarget = targetPosition - position;
            towardTarget.y = 0f;
            float targetDistance = towardTarget.magnitude;
            if (targetDistance <= 0.001f) return true;
            towardTarget /= targetDistance;

            float probeDistance = Mathf.Min(3f, targetDistance);
            Vector3 origin = position + Vector3.up * 0.6f;
            if (!TryGetFallbackObstacle(origin, towardTarget, probeDistance, out RaycastHit directHit))
                return true;
            blockingCollider = directHit.collider;

            const float minimumStep = 0.75f;
            Vector3 bestDirection = Vector3.zero;
            float bestStep = 0f;
            float bestScore = float.MinValue;

            for (int pass = 0; pass < 2 && bestDirection.sqrMagnitude <= 0.001f; pass++)
            {
                bool ignoreLivingNpcs = pass == 1;
                for (int angle = -150; angle <= 180; angle += 30)
                {
                    if (angle == 0) continue;

                    Vector3 candidate = Quaternion.AngleAxis(angle, Vector3.up) * towardTarget;
                    bool blocked = TryGetFallbackObstacle(
                        origin,
                        candidate,
                        probeDistance,
                        ignoreLivingNpcs,
                        out RaycastHit hit);
                    float clearance = blocked ? hit.distance : probeDistance;
                    float candidateStep = Mathf.Min(probeDistance, clearance - 0.3f);
                    if (candidateStep < minimumStep) continue;

                    float score = Vector3.Dot(candidate, towardTarget) * 2f +
                        candidateStep / probeDistance;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestDirection = candidate;
                        bestStep = candidateStep;
                        ignoringLivingNpcs = ignoreLivingNpcs;
                    }
                }
            }

            if (bestDirection.sqrMagnitude <= 0.001f) return false;

            waypoint = position + bestDirection * bestStep;
            waypoint.y = position.y;
            return true;
        }

        private Vector3 PickSearchDirection()
        {
            float angle = UnityEngine.Random.Range(0f, 360f) * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        }

        private void SearchWanderForTarget()
        {
            if (!movementDisabled)
            {
                DisableGameMovement(me.gameObject);
                movementDisabled = true;
            }

            if (!searchOriginInitialized)
            {
                searchOrigin = me.transform.position;
                searchOriginInitialized = true;
                nextSearchRecenter = Time.time + SearchRecenterInterval;
            }
            else if (Time.time >= nextSearchRecenter)
            {
                searchOrigin = me.transform.position;
                nextSearchRecenter = Time.time + SearchRecenterInterval;
                Plugin.Log.LogDebug("[diag] search area recentered pos=(" +
                    searchOrigin.x.ToString("F1") + "," + searchOrigin.z.ToString("F1") +
                    ") after " + SearchRecenterInterval.ToString("F0") + "s");
            }

            if (searchDirection.sqrMagnitude <= 0.001f)
            {
                searchDirection = PickSearchDirection();
                nextMoveSend = Time.time;
                Plugin.Log.LogDebug("[diag] no target for focus=" + GetFocusModeName() +
                    " found for " + SearchWanderDelay.ToString("F0") +
                    "s; starting search wander direction=(" + searchDirection.x.ToString("F2") +
                    "," + searchDirection.z.ToString("F2") + ")");
            }

            if (Time.time >= nextMoveSend)
            {
                if (ProcessSearchMovementRecovery(
                    searchOrigin + searchDirection * SearchWanderRadius))
                {
                    return;
                }

                Vector3 oldPosition = me.transform.position;
                float stepDistance = Mathf.Min(moveSpeed * moveSendInterval, 0.5f);
                Vector3 desiredDirection = searchDirection;
                Vector3 towardSearchOrigin = searchOrigin - oldPosition;
                towardSearchOrigin.y = 0f;
                float distanceFromSearchOrigin = towardSearchOrigin.magnitude;
                if (distanceFromSearchOrigin + stepDistance > SearchWanderRadius &&
                    distanceFromSearchOrigin > 0.1f)
                {
                    desiredDirection = towardSearchOrigin / distanceFromSearchOrigin;
                    Plugin.Log.LogDebug("[diag] search wander reached local radius; turning inward");
                }

                Vector3 chosenDirection = Vector3.zero;
                Vector3 chosenPosition = oldPosition;
                string firstRejectedReason = null;
                Vector3 origin = oldPosition + Vector3.up * 0.6f;
                for (int turnIndex = 0; turnIndex < SearchTurnAngles.Length; turnIndex++)
                {
                    Vector3 candidateDirection =
                        Quaternion.AngleAxis(SearchTurnAngles[turnIndex], Vector3.up) * desiredDirection;
                    if (TryGetFallbackObstacle(
                        origin, candidateDirection, stepDistance + 0.2f, out _))
                    {
                        if (firstRejectedReason == null) firstRejectedReason = "collider";
                        continue;
                    }

                    Vector3 candidatePosition = oldPosition + candidateDirection * stepDistance;
                    candidatePosition.y = GroundYAt(candidatePosition, oldPosition.y);
                    if (HorizontalDistance(searchOrigin, candidatePosition) > SearchWanderRadius)
                    {
                        if (firstRejectedReason == null) firstRejectedReason = "search-radius";
                        continue;
                    }

                    if (!IsSearchPositionWalkable(oldPosition, candidatePosition, out string rejectionReason))
                    {
                        if (firstRejectedReason == null) firstRejectedReason = rejectionReason;
                        continue;
                    }

                    chosenDirection = candidateDirection;
                    chosenPosition = candidatePosition;
                    break;
                }

                if (chosenDirection.sqrMagnitude > 0.001f)
                {
                    searchDirection = chosenDirection;
                    me.transform.position = chosenPosition;
                    uc.SendMove(chosenPosition.x, chosenPosition.y, chosenPosition.z);
                }
                else
                {
                    searchDirection = Quaternion.AngleAxis(45f, Vector3.up) * desiredDirection;
                    Plugin.Log.LogDebug("[diag] search wander paused: all candidate steps were unsafe reason=" +
                        (firstRejectedReason ?? "unknown") +
                        "; choosing another direction=(" +
                        searchDirection.x.ToString("F2") + "," +
                        searchDirection.z.ToString("F2") + ")");
                }

                nextMoveSend = Time.time + moveSendInterval;
            }

            if (Time.time >= nextSearchDiag)
            {
                nextSearchDiag = Time.time + 2f;
                Plugin.Log.LogDebug("[diag] search wander active noTargetSeconds=" +
                    (Time.time - noTargetSince).ToString("F1") +
                    " direction=(" + searchDirection.x.ToString("F2") + "," +
                    searchDirection.z.ToString("F2") + ")" +
                    " pos=(" + me.transform.position.x.ToString("F1") + "," +
                    me.transform.position.z.ToString("F1") + ")" +
                    " localRadius=" + HorizontalDistance(searchOrigin, me.transform.position).ToString("F1") +
                    "/" + SearchWanderRadius.ToString("F0"));
            }
        }

        private bool ProcessSearchMovementRecovery(Vector3 destination)
        {
            if (target != null) return false;

            Vector3 position = me.transform.position;
            if (stuckRecoveryRemaining > 0f)
            {
                StopNavigation();
                if (Time.time >= nextMoveSend)
                {
                    PerformStuckRecoveryStep();
                    nextMoveSend = Time.time + moveSendInterval;
                }
                return true;
            }

            if (!searchMovementProgressInitialized)
            {
                searchMovementProgressInitialized = true;
                lastSearchMovementPosition = position;
                lastSearchMovementProgressTime = Time.time;
                return false;
            }

            if (HorizontalDistance(position, lastSearchMovementPosition) >= 0.25f)
            {
                lastSearchMovementPosition = position;
                lastSearchMovementProgressTime = Time.time;
                return false;
            }

            Vector3 direction = destination - position;
            direction.y = 0f;
            if (direction.sqrMagnitude <= 1f ||
                Time.time - lastSearchMovementProgressTime < StuckTimeout ||
                Time.time < nextStuckRecovery)
            {
                return false;
            }

            Vector3 startPosition = position;
            lastSearchMovementPosition = position;
            lastSearchMovementProgressTime = Time.time;
            BeginStuckRecovery(direction, true, false);
            if (HorizontalDistance(startPosition, me.transform.position) >= 0.25f)
                return true;
            if (stuckRecoveryRemaining <= 0f) return false;

            StopNavigation();
            WriteStatusLog("STUCK RECOVERY searching for a clear escape direction");
            if (Time.time >= nextMoveSend)
            {
                PerformStuckRecoveryStep();
                nextMoveSend = Time.time + moveSendInterval;
            }
            return true;
        }

        private void SearchForBusesAcrossMap(bool useNavMesh, bool useNativeClickMovement)
        {
            RefreshBusLocationMap();

            if (!busSearchStartedStatusLogged)
            {
                busSearchStartedStatusLogged = true;
                int savedStopCount = CountKnownBusLocationsForCurrentMap();
                WriteStatusLog("BUS SEARCH started; savedStops=" + savedStopCount +
                    "; movement=" + (useNativeClickMovement
                        ? "game-native"
                        : (useNavMesh ? "NavMesh" : "direct fallback")));
            }

            if (!movementDisabled)
            {
                DisableGameMovement(me.gameObject);
                movementDisabled = true;
            }

            if (TryVisitKnownBusCoordinate(useNavMesh, useNativeClickMovement))
                return;

            if (!EnsureBusMapSearchRoute())
            {
                SearchWanderForTarget();
                return;
            }

            if (busMapSearchWaypoints == null || busMapSearchWaypoints.Length == 0)
                return;

            if (busMapSearchWaypointIndex >= busMapSearchWaypoints.Length)
                busMapSearchWaypointIndex = 0;

            Vector3 destination = busMapSearchWaypoints[busMapSearchWaypointIndex];
            float distance = HorizontalDistance(me.transform.position, destination);
            if (distance <= BusMapSearchWaypointTolerance)
            {
                AdvanceBusMapSearchWaypoint("reached");
                return;
            }

            if (Time.time - busMapSearchWaypointStarted >= BusMapSearchWaypointTimeout)
            {
                AdvanceBusMapSearchWaypoint("waypoint timeout");
                return;
            }

            string sweepDestination = "sweep:" + busMapSearchWaypointIndex;
            if (!string.Equals(
                activeBusSearchDestination,
                sweepDestination,
                StringComparison.OrdinalIgnoreCase))
            {
                activeBusSearchDestination = sweepDestination;
                WriteStatusLog("BUS SEARCH traveling to map sweep point " +
                    (busMapSearchWaypointIndex + 1) + "/" +
                    busMapSearchWaypoints.Length + " at (" +
                    destination.x.ToString("F1") + "," +
                    destination.z.ToString("F1") + ")");
            }

            MoveTowardBusMapDestination(
                destination,
                useNavMesh,
                useNativeClickMovement,
                "map sweep waypoint=" + busMapSearchWaypointIndex);

            if (Time.time >= nextBusMapSearchDiag)
            {
                nextBusMapSearchDiag = Time.time + 5f;
                Plugin.Log.LogDebug("[diag] bus map sweep waypoint=" +
                    (busMapSearchWaypointIndex + 1) + "/" + busMapSearchWaypoints.Length +
                    " distance=" + distance.ToString("F1") +
                    " destination=(" + destination.x.ToString("F1") + "," +
                    destination.z.ToString("F1") + ") mapSize=(" +
                    busMapSearchBounds.size.x.ToString("F1") + "," +
                    busMapSearchBounds.size.z.ToString("F1") + ")");
            }
        }

        private bool TryVisitKnownBusCoordinate(bool useNavMesh, bool useNativeClickMovement)
        {
            float now = Time.realtimeSinceStartup;
            KnownBusLocation location = null;
            if (!string.IsNullOrEmpty(activeBusStopIdentity))
            {
                location = FindKnownBusLocation(currentBusMapName, activeBusStopIdentity);
                if (location != null &&
                    (IsBusCooldownActive(location) || now < location.NextCoordinateVisitAt))
                {
                    location = null;
                    activeBusStopIdentity = null;
                }
            }

            if (location == null)
                location = FindNearestAvailableBusLocation();
            if (location == null) return false;

            if (!string.Equals(
                activeBusStopIdentity,
                location.Identity,
                StringComparison.OrdinalIgnoreCase))
            {
                activeBusStopIdentity = location.Identity;
                location.CoordinateVisitStartedAt = now;
                float distanceToStop = HorizontalDistance(me.transform.position, location.Position);
                location.CoordinateVisitDeadlineAt =
                    now + GetBusCoordinateTravelTimeout(distanceToStop);
                Plugin.Log.LogDebug("[diag] pinned saved bus stop name='" +
                    location.DisplayName + "' distance=" + distanceToStop.ToString("F1") +
                    " timeout=" + (location.CoordinateVisitDeadlineAt - now).ToString("F0") + "s");
            }

            float distance = HorizontalDistance(me.transform.position, location.Position);
            bool reached = distance <= BusCoordinateArrivalDistance;
            bool timedOut = now >= location.CoordinateVisitDeadlineAt;
            if (reached || timedOut)
            {
                location.CoordinateVisitStartedAt = 0f;
                location.CoordinateVisitDeadlineAt = 0f;
                location.NextCoordinateVisitAt = now + BusCoordinateRetryDelay;
                activeBusStopIdentity = null;
                activeBusSearchDestination = null;
                if (reached)
                {
                    WriteStatusLog("BUS SEARCH reached saved stop '" + location.DisplayName +
                        "' at (" + location.Position.x.ToString("F1") + "," +
                        location.Position.z.ToString("F1") + "); checking for bus");
                    Plugin.Log.LogDebug("[diag] checked known bus coordinate name='" +
                        location.DisplayName + "' pos=(" +
                        location.Position.x.ToString("F1") + "," +
                        location.Position.z.ToString("F1") +
                        "); retrying after " + BusCoordinateRetryDelay.ToString("F0") + "s if still unloaded");
                }
                else
                {
                    WriteStatusLog("BUS SEARCH could not reach saved stop '" +
                        location.DisplayName + "'; trying another bus stop");
                    Plugin.Log.LogDebug("[diag] skipping unreachable known bus coordinate name='" +
                        location.DisplayName + "' distance=" + distance.ToString("F1") +
                        " pos=(" + location.Position.x.ToString("F1") + "," +
                        location.Position.z.ToString("F1") + ")");
                }
                return true;
            }

            if (!string.Equals(
                activeBusSearchDestination,
                location.Identity,
                StringComparison.OrdinalIgnoreCase))
            {
                activeBusSearchDestination = location.Identity;
                WriteStatusLog("BUS SEARCH traveling to saved stop '" +
                    location.DisplayName + "' at (" +
                    location.Position.x.ToString("F1") + "," +
                    location.Position.z.ToString("F1") + "); distance=" +
                    distance.ToString("F1"));
            }

            MoveTowardBusMapDestination(
                location.Position,
                useNavMesh,
                useNativeClickMovement,
                "known bus coordinate '" + location.DisplayName + "'");

            if (Time.time >= nextBusMapSearchDiag)
            {
                nextBusMapSearchDiag = Time.time + 5f;
                Plugin.Log.LogDebug("[diag] traveling to known bus coordinate name='" +
                    location.DisplayName + "' distance=" + distance.ToString("F1") +
                    " pos=(" + location.Position.x.ToString("F1") + "," +
                    location.Position.z.ToString("F1") + ")");
            }
            return true;
        }

        private float GetBusCoordinateTravelTimeout(float distance)
        {
            float expectedSpeed = Mathf.Max(1f, moveSpeed);
            return Mathf.Clamp(distance / expectedSpeed * 3f + 30f, 45f, 300f);
        }

        private KnownBusLocation FindNearestAvailableBusLocation()
        {
            float now = Time.realtimeSinceStartup;
            KnownBusLocation nearest = null;
            float nearestDistance = float.MaxValue;
            foreach (KnownBusLocation location in knownBusLocations)
            {
                if (!string.Equals(
                        location.MapName,
                        currentBusMapName,
                        StringComparison.OrdinalIgnoreCase) ||
                    IsBusCooldownActive(location) ||
                    now < location.NextCoordinateVisitAt)
                {
                    continue;
                }

                float distance = HorizontalDistance(me.transform.position, location.Position);
                if (distance < nearestDistance)
                {
                    nearest = location;
                    nearestDistance = distance;
                }
            }
            return nearest;
        }

        private int CountKnownBusLocationsForCurrentMap()
        {
            int count = 0;
            foreach (KnownBusLocation location in knownBusLocations)
            {
                if (string.Equals(
                    location.MapName,
                    currentBusMapName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            return count;
        }

        private void MoveTowardBusMapDestination(
            Vector3 destination,
            bool useNavMesh,
            bool useNativeClickMovement,
            string destinationDescription)
        {
            if (ProcessSearchMovementRecovery(destination)) return;

            if (useNavMesh)
            {
                navigationAgent.speed = moveSpeed;
                navigationAgent.isStopped = false;
                navigationAgent.updateRotation = !useNativeClickMovement;
                if (Time.time >= nextBusMapSearchPathUpdate)
                {
                    nextBusMapSearchPathUpdate = Time.time + PathRefreshInterval;
                    Vector3 busMoveWaypoint = GetBusObstacleAwareDestination(destination);
                    if (useNativeClickMovement)
                    {
                        nativeNavMove.MoveToPosition(busMoveWaypoint);
                    }
                    else if (!navigationAgent.SetDestination(busMoveWaypoint))
                    {
                        Plugin.Log.LogDebug("[diag] bus search path request rejected destination=" +
                            destinationDescription + " position=(" +
                            destination.x.ToString("F1") + "," + destination.z.ToString("F1") + ")");
                    }
                }

                if (Time.time >= nextMoveSend)
                {
                    nextMoveSend = Time.time + moveSendInterval;
                    Vector3 currentPosition = me.transform.position;
                    uc.SendMove(currentPosition.x, currentPosition.y, currentPosition.z);
                }
            }
            else if (Time.time >= nextMoveSend)
            {
                MoveOneBusSearchStep(destination);
                nextMoveSend = Time.time + moveSendInterval;
            }
        }

        private void EnsureBusAttackPositioningState()
        {
            if (target == null || busAttackPositioningTargetWID == target.WID)
                return;

            busAttackPositioningTargetWID = target.WID;
            busAttackNoDamageSince = Time.time;
            nextBusAttackRepositionAttempt = Time.time + BusAttackNoDamageRepositionDelay;
            busAttackRepositionAttempt = 0;
            busAttackRepositionActive = false;
            Plugin.Log.LogDebug("[diag] initialized bus attack positioning WID=" + target.WID);
        }

        private void ResetBusAttackPositioningState()
        {
            busAttackPositioningTargetWID = int.MinValue;
            busAttackRepositionActive = false;
            busAttackRepositionAttempt = 0;
        }

        private bool UpdateBusAttackPositioning(bool useNavMesh, bool useNativeClickMovement)
        {
            EnsureBusAttackPositioningState();
            if (busAttackRepositionActive)
            {
                float remainingDistance =
                    HorizontalDistance(me.transform.position, busAttackRepositionDestination);
                if (remainingDistance <= BusAttackRepositionArrivalDistance)
                {
                    busAttackRepositionActive = false;
                    busAttackNoDamageSince = Time.time;
                    nextBusAttackRepositionAttempt = Time.time + BusAttackNoDamageRepositionDelay;
                    if (useNavMesh)
                        navigationAgent.isStopped = true;
                    Plugin.Log.LogInfo("[status] BUS ATTACK reposition complete; retrying attack WID=" +
                        target.WID);
                    return false;
                }

                if (Time.time >= busAttackRepositionDeadline)
                {
                    busAttackRepositionActive = false;
                    busAttackNoDamageSince = Time.time;
                    nextBusAttackRepositionAttempt = Time.time + BusAttackRepositionRetryDelay;
                    if (useNavMesh)
                        navigationAgent.isStopped = true;
                    Plugin.Log.LogWarning("[status] BUS ATTACK reposition timed out; retrying from current position WID=" +
                        target.WID);
                    return false;
                }

                if (useNavMesh)
                    navigationAgent.stoppingDistance = BusAttackRepositionArrivalDistance * 0.5f;
                MoveTowardBusMapDestination(
                    busAttackRepositionDestination,
                    useNavMesh,
                    useNativeClickMovement,
                    "bus attack reposition WID=" + target.WID);
                return true;
            }

            if (Time.time - busAttackNoDamageSince < BusAttackNoDamageRepositionDelay ||
                Time.time < nextBusAttackRepositionAttempt)
            {
                return false;
            }

            if (!TryChooseBusAttackRepositionDestination(
                useNavMesh,
                out busAttackRepositionDestination))
            {
                busAttackNoDamageSince = Time.time;
                nextBusAttackRepositionAttempt = Time.time + BusAttackRepositionRetryDelay;
                Plugin.Log.LogWarning("[status] BUS ATTACK cannot find a safe nearby position; retrying WID=" +
                    target.WID);
                return false;
            }

            busAttackRepositionActive = true;
            busAttackRepositionDeadline = Time.time + BusAttackRepositionTimeout;
            nextBusMapSearchPathUpdate = Time.time;
            if (useNavMesh)
            {
                navigationAgent.stoppingDistance = BusAttackRepositionArrivalDistance * 0.5f;
                navigationAgent.isStopped = false;
            }

            Plugin.Log.LogInfo("[status] BUS ATTACK repositioning WID=" + target.WID +
                " to=(" + busAttackRepositionDestination.x.ToString("F1") + "," +
                busAttackRepositionDestination.z.ToString("F1") +
                ") attempt=" + (busAttackRepositionAttempt + 1));
            MoveTowardBusMapDestination(
                busAttackRepositionDestination,
                useNavMesh,
                useNativeClickMovement,
                "bus attack reposition WID=" + target.WID);
            return true;
        }

        private bool TryChooseBusAttackRepositionDestination(
            bool useNavMesh,
            out Vector3 destination)
        {
            destination = me.transform.position;
            int selectedDirection;
            if (!TryChooseBusAttackPosition(
                useNavMesh,
                busAttackRepositionAttempt % BusAttackPositionAngles.Length,
                false,
                out destination,
                out selectedDirection))
            {
                busAttackRepositionAttempt =
                    (busAttackRepositionAttempt + 1) % BusAttackPositionAngles.Length;
                return false;
            }

            busAttackRepositionAttempt =
                (selectedDirection + 1) % BusAttackPositionAngles.Length;
            return true;
        }

        private Vector3 GetBusCombatApproachPosition(bool useNavMesh)
        {
            if (target == null || !IsBus(target))
                return target != null ? target.transform.position : Vector3.zero;

            Vector3 currentTargetPosition = target.transform.position;
            if (busApproachPositionValid &&
                busApproachTargetWID == target.WID &&
                HorizontalDistance(busApproachTargetPosition, currentTargetPosition) < 0.5f &&
                Time.time < nextBusApproachUpdate)
            {
                return busApproachPosition;
            }

            busApproachPositionValid = false;
            int selectedDirection;
            if (TryChooseBusAttackPosition(
                useNavMesh,
                0,
                true,
                out Vector3 approachPosition,
                out selectedDirection))
            {
                busApproachTargetWID = target.WID;
                busApproachTargetPosition = currentTargetPosition;
                busApproachPosition = approachPosition;
                nextBusApproachUpdate = Time.time + BusApproachRefreshInterval;
                busApproachPositionValid = true;
                return approachPosition;
            }

            nextBusApproachUpdate = Time.time + BusApproachRefreshInterval;
            return currentTargetPosition;
        }

        private bool TryChooseBusAttackPosition(
            bool useNavMesh,
            int preferredDirection,
            bool chooseNearest,
            out Vector3 destination,
            out int selectedDirection)
        {
            destination = me.transform.position;
            selectedDirection = preferredDirection;
            if (target == null || me == null) return false;

            Bounds bodyBounds;
            bool hasBodyBounds = TryGetBusBodyBounds(target, out bodyBounds);
            Vector3 center = hasBodyBounds ? bodyBounds.center : target.transform.position;
            Vector3 referenceDirection = target.transform.forward;
            referenceDirection.y = 0f;
            if (referenceDirection.sqrMagnitude <= 0.001f)
                referenceDirection = Vector3.forward;
            referenceDirection.Normalize();

            float bestPathLength = float.MaxValue;
            bool found = false;

            Vector3 sampledStart = me.transform.position;
            if (useNavMesh)
            {
                if (!NavMesh.SamplePosition(
                    me.transform.position,
                    out NavMeshHit startHit,
                    2f,
                    NavMesh.AllAreas))
                {
                    return false;
                }
                sampledStart = startHit.position;
            }

            for (int directionOffset = 0;
                directionOffset < BusAttackPositionAngles.Length;
                directionOffset++)
            {
                int directionIndex = chooseNearest
                    ? directionOffset
                    : (preferredDirection + directionOffset) % BusAttackPositionAngles.Length;
                Vector3 radialDirection =
                    Quaternion.AngleAxis(BusAttackPositionAngles[directionIndex], Vector3.up) *
                    referenceDirection;
                float radialDistance = hasBodyBounds
                    ? Mathf.Abs(radialDirection.x) * bodyBounds.extents.x +
                        Mathf.Abs(radialDirection.z) * bodyBounds.extents.z
                    : Mathf.Min(0.9f, attackRange * 0.35f);
                Vector3 candidate = center +
                    radialDirection * (radialDistance + BusAttackApproachClearance);
                candidate.y = me.transform.position.y;
                if (!IsInsideBusMapBounds(candidate))
                    continue;

                if (useNavMesh)
                {
                    if (!NavMesh.SamplePosition(
                        candidate,
                        out NavMeshHit candidateHit,
                        1.5f,
                        NavMesh.AllAreas))
                    {
                        continue;
                    }

                    float fromBus = HorizontalDistance(candidateHit.position, center);
                    if (fromBus > attackRange + 0.75f ||
                        HorizontalDistance(candidateHit.position, me.transform.position) < 0.45f)
                    {
                        continue;
                    }

                    var path = new NavMeshPath();
                    if (!NavMesh.CalculatePath(
                            sampledStart,
                            candidateHit.position,
                            NavMesh.AllAreas,
                            path) ||
                        path.status != NavMeshPathStatus.PathComplete ||
                        path.corners == null ||
                        path.corners.Length == 0)
                    {
                        continue;
                    }

                    float pathLength = 0f;
                    for (int corner = 1; corner < path.corners.Length; corner++)
                    {
                        pathLength += Vector3.Distance(path.corners[corner - 1], path.corners[corner]);
                    }
                    if (pathLength >= bestPathLength)
                    {
                        if (!chooseNearest) continue;
                    }

                    if (!found || pathLength < bestPathLength)
                    {
                        bestPathLength = pathLength;
                        destination = candidateHit.position;
                        selectedDirection = directionIndex;
                        found = true;
                    }
                    if (found && !chooseNearest)
                        return true;
                }
                else
                {
                    if (!TryGetWalkableGroundY(candidate.x, candidate.z, me.transform.position.y, out float groundY))
                        continue;
                    candidate.y = groundY;
                    if (!HasHeadroom(candidate.x, candidate.z, groundY) ||
                        HorizontalDistance(candidate, center) > attackRange + 0.75f ||
                        HorizontalDistance(candidate, me.transform.position) < 0.45f)
                    {
                        continue;
                    }

                    float pathLength = HorizontalDistance(candidate, me.transform.position);
                    if (pathLength >= bestPathLength)
                    {
                        if (!chooseNearest) continue;
                    }

                    if (!found || pathLength < bestPathLength)
                    {
                        bestPathLength = pathLength;
                        destination = candidate;
                        selectedDirection = directionIndex;
                        found = true;
                    }
                    if (found && !chooseNearest)
                        return true;
                }
            }

            return found;
        }

        private float GetTargetAttackDistance(woInfo candidate, Vector3 playerPosition)
        {
            if (!IsBus(candidate))
                return HorizontalDistance(playerPosition, candidate.transform.position);

            EnsureBusAttackGeometryCache(candidate);
            float nearestSurfaceDistance = float.MaxValue;
            for (int i = 0; i < busAttackGeometryColliders.Length; i++)
            {
                Collider collider = busAttackGeometryColliders[i];
                if (collider == null ||
                    !collider.enabled ||
                    collider.isTrigger ||
                    !collider.gameObject.activeInHierarchy)
                {
                    continue;
                }

                Vector3 closestPoint = collider.bounds.ClosestPoint(playerPosition);
                float surfaceDistance = HorizontalDistance(playerPosition, closestPoint);
                if (surfaceDistance < nearestSurfaceDistance)
                    nearestSurfaceDistance = surfaceDistance;
            }

            if (nearestSurfaceDistance < float.MaxValue)
                return nearestSurfaceDistance;

            for (int i = 0; i < busAttackGeometryRenderers.Length; i++)
            {
                Renderer renderer = busAttackGeometryRenderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                Vector3 closestPoint = renderer.bounds.ClosestPoint(playerPosition);
                float surfaceDistance = HorizontalDistance(playerPosition, closestPoint);
                if (surfaceDistance < nearestSurfaceDistance)
                    nearestSurfaceDistance = surfaceDistance;
            }

            return nearestSurfaceDistance < float.MaxValue
                ? nearestSurfaceDistance
                : HorizontalDistance(playerPosition, candidate.transform.position);
        }

        private void EnsureBusAttackGeometryCache(woInfo bus)
        {
            if (ReferenceEquals(busAttackGeometryTarget, bus) &&
                busAttackGeometryColliders != null &&
                busAttackGeometryRenderers != null)
            {
                return;
            }

            busAttackGeometryTarget = bus;
            busAttackGeometryColliders = bus != null
                ? bus.GetComponentsInChildren<Collider>()
                : new Collider[0];
            busAttackGeometryRenderers = bus != null
                ? bus.GetComponentsInChildren<Renderer>()
                : new Renderer[0];
        }

        private bool TryGetBusBodyBounds(woInfo bus, out Bounds bodyBounds)
        {
            bodyBounds = new Bounds();
            if (bus == null) return false;

            EnsureBusAttackGeometryCache(bus);
            bool found = false;
            for (int i = 0; i < busAttackGeometryColliders.Length; i++)
            {
                Collider collider = busAttackGeometryColliders[i];
                if (collider == null ||
                    !collider.enabled ||
                    collider.isTrigger ||
                    !collider.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (!found)
                {
                    bodyBounds = collider.bounds;
                    found = true;
                }
                else
                {
                    bodyBounds.Encapsulate(collider.bounds);
                }
            }
            if (found) return true;
            if (found) return true;

            for (int i = 0; i < busAttackGeometryRenderers.Length; i++)
            {
                Renderer renderer = busAttackGeometryRenderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                if (!found)
                {
                    bodyBounds = renderer.bounds;
                    found = true;
                }
                else
                {
                    bodyBounds.Encapsulate(renderer.bounds);
                }
            }

            return found;
        }

        private bool EnsureBusMapSearchRoute()
        {
            if (busMapSearchWaypoints != null) return busMapSearchWaypoints.Length > 0;

            NJG.NJGMapBase map = NJG.NJGMapBase.instance;
            if (map == null)
            {
                LogBusMapSearchUnavailable("game map is not initialized");
                return false;
            }

            Bounds bounds = map.bounds;
            if (float.IsNaN(bounds.size.x) || float.IsNaN(bounds.size.z) ||
                float.IsInfinity(bounds.size.x) || float.IsInfinity(bounds.size.z) ||
                bounds.size.x <= 1f || bounds.size.z <= 1f)
            {
                LogBusMapSearchUnavailable("game map bounds are invalid");
                return false;
            }

            float spacing = BusMapSearchLaneSpacing;
            float area = bounds.size.x * bounds.size.z;
            if (area / (spacing * spacing) > MaxBusMapSearchWaypoints)
                spacing = Mathf.Sqrt(area / MaxBusMapSearchWaypoints);

            int columns = Mathf.Max(1, Mathf.CeilToInt(bounds.size.x / spacing));
            int rows = Mathf.Max(1, Mathf.CeilToInt(bounds.size.z / spacing));
            while ((long)columns * rows > MaxBusMapSearchWaypoints)
            {
                spacing *= 1.1f;
                columns = Mathf.Max(1, Mathf.CeilToInt(bounds.size.x / spacing));
                rows = Mathf.Max(1, Mathf.CeilToInt(bounds.size.z / spacing));
            }

            var waypoints = new List<Vector3>();
            for (int row = 0; row < rows; row++)
            {
                float z = bounds.min.z + Mathf.Min(bounds.size.z, (row + 0.5f) * spacing);
                for (int columnStep = 0; columnStep < columns; columnStep++)
                {
                    int column = row % 2 == 0
                        ? columnStep
                        : columns - columnStep - 1;
                    float x = bounds.min.x + Mathf.Min(bounds.size.x, (column + 0.5f) * spacing);
                    if (!TrySampleBusMapWaypoint(x, z, spacing, bounds, out Vector3 waypoint))
                        continue;

                    if (waypoints.Count > 0 &&
                        HorizontalDistance(waypoints[waypoints.Count - 1], waypoint) < 5f)
                    {
                        continue;
                    }
                    waypoints.Add(waypoint);
                }
            }

            if (waypoints.Count == 0)
            {
                LogBusMapSearchUnavailable("map bounds contain no sampled walkable waypoints");
                return false;
            }

            busMapSearchBounds = bounds;
            busMapSearchWaypoints = waypoints.ToArray();
            busMapSearchWaypointIndex = 0;
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < busMapSearchWaypoints.Length; i++)
            {
                float waypointDistance = HorizontalDistance(me.transform.position, busMapSearchWaypoints[i]);
                if (waypointDistance < nearestDistance)
                {
                    nearestDistance = waypointDistance;
                    busMapSearchWaypointIndex = i;
                }
            }

            busMapSearchWaypointStarted = Time.time;
            nextBusMapSearchPathUpdate = Time.time;
            busMapSearchUnavailableLogged = false;
            Plugin.Log.LogDebug("[diag] bus map sweep initialized world='" + map.worldName +
                "' waypoints=" + busMapSearchWaypoints.Length +
                " spacing=" + spacing.ToString("F1") +
                " boundsMin=(" + bounds.min.x.ToString("F1") + "," + bounds.min.z.ToString("F1") +
                ") boundsMax=(" + bounds.max.x.ToString("F1") + "," + bounds.max.z.ToString("F1") + ")");
            return true;
        }

        private bool TrySampleBusMapWaypoint(
            float x,
            float z,
            float spacing,
            Bounds bounds,
            out Vector3 waypoint)
        {
            waypoint = new Vector3(x, bounds.center.y, z);
            float sampleRadius = Mathf.Max(2f, spacing * 0.4f);
            if (NavMesh.SamplePosition(waypoint, out NavMeshHit navMeshHit, sampleRadius, NavMesh.AllAreas) &&
                HorizontalDistance(waypoint, navMeshHit.position) <= sampleRadius)
            {
                waypoint = navMeshHit.position;
                return true;
            }

            if (!TryGetWalkableGroundY(x, z, bounds.center.y, out float groundY))
            {
                return false;
            }

            waypoint.y = groundY;
            return HasHeadroom(x, z, groundY);
        }

        private void MoveOneBusSearchStep(Vector3 destination)
        {
            Vector3 oldPosition = me.transform.position;
            Vector3 wantedDirection = destination - oldPosition;
            wantedDirection.y = 0f;
            if (wantedDirection.sqrMagnitude <= 0.001f) return;
            wantedDirection.Normalize();

            float stepDistance = Mathf.Min(moveSpeed * moveSendInterval, 1f);
            Vector3 chosenDirection = Vector3.zero;
            Vector3 chosenPosition = oldPosition;
            for (int turnIndex = 0; turnIndex < SearchTurnAngles.Length; turnIndex++)
            {
                Vector3 candidateDirection =
                    Quaternion.AngleAxis(SearchTurnAngles[turnIndex], Vector3.up) * wantedDirection;
                if (TryGetFallbackObstacle(
                    oldPosition + Vector3.up * 0.6f,
                    candidateDirection,
                    stepDistance + 0.2f,
                    out _))
                {
                    continue;
                }

                Vector3 candidatePosition = oldPosition + candidateDirection * stepDistance;
                candidatePosition.y = GroundYAt(candidatePosition, oldPosition.y);
                if (!IsInsideBusMapBounds(candidatePosition) ||
                    !IsSearchPositionWalkable(oldPosition, candidatePosition, out _))
                {
                    continue;
                }

                chosenDirection = candidateDirection;
                chosenPosition = candidatePosition;
                break;
            }

            if (chosenDirection.sqrMagnitude <= 0.001f) return;

            me.transform.position = chosenPosition;
            uc.SendMove(chosenPosition.x, chosenPosition.y, chosenPosition.z);
        }

        private bool IsInsideBusMapBounds(Vector3 position)
        {
            if (busMapSearchBounds.size.x <= 2f || busMapSearchBounds.size.z <= 2f)
                return true;

            const float mapEdgeMargin = 1f;
            return position.x >= busMapSearchBounds.min.x + mapEdgeMargin &&
                position.x <= busMapSearchBounds.max.x - mapEdgeMargin &&
                position.z >= busMapSearchBounds.min.z + mapEdgeMargin &&
                position.z <= busMapSearchBounds.max.z - mapEdgeMargin;
        }

        private void AdvanceBusMapSearchWaypoint(string reason)
        {
            int previousIndex = busMapSearchWaypointIndex;
            Vector3 previous = busMapSearchWaypoints[previousIndex];
            busMapSearchWaypointIndex = (busMapSearchWaypointIndex + 1) % busMapSearchWaypoints.Length;
            busMapSearchWaypointStarted = Time.time;
            nextBusMapSearchPathUpdate = Time.time;
            ResetNativeMoveCommand();
            if (reason != "reached")
            {
                Plugin.Log.LogDebug("[diag] skipping bus map sweep waypoint=" +
                    (previousIndex + 1) + " because " + reason +
                    " at (" + previous.x.ToString("F1") + "," + previous.z.ToString("F1") + ")");
            }
            else if (busMapSearchWaypointIndex == 0)
            {
                Plugin.Log.LogDebug("[diag] completed one bus map sweep; starting next sweep");
            }
        }

        private void LogBusMapSearchUnavailable(string reason)
        {
            if (busMapSearchUnavailableLogged) return;
            busMapSearchUnavailableLogged = true;
            Plugin.Log.LogDebug("[diag] bus map sweep unavailable: " + reason +
                "; using local search wander");
        }

        private bool IsSearchPositionWalkable(Vector3 currentPosition, Vector3 candidatePosition, out string reason)
        {
            reason = null;
            NavMeshHit currentNavMesh;
            bool currentOnNavMesh =
                NavMesh.SamplePosition(currentPosition, out currentNavMesh, 0.75f, NavMesh.AllAreas) &&
                HorizontalDistance(currentPosition, currentNavMesh.position) <= 0.75f &&
                Mathf.Abs(currentPosition.y - currentNavMesh.position.y) <= SearchGroundTolerance;

            NavMeshHit candidateNavMesh;
            bool candidateOnNavMesh =
                NavMesh.SamplePosition(candidatePosition, out candidateNavMesh, 0.75f, NavMesh.AllAreas) &&
                HorizontalDistance(candidatePosition, candidateNavMesh.position) <= 0.75f &&
                Mathf.Abs(candidatePosition.y - candidateNavMesh.position.y) <= SearchGroundTolerance;

            if (currentOnNavMesh)
            {
                if (!candidateOnNavMesh)
                {
                    reason = "outside-NavMesh";
                    return false;
                }
                if (NavMesh.Raycast(
                    currentNavMesh.position,
                    candidateNavMesh.position,
                    out NavMeshHit edgeHit,
                    NavMesh.AllAreas))
                {
                    reason = "NavMesh-edge";
                    return false;
                }
                return true;
            }

            if (candidateOnNavMesh || HasWalkableGround(candidatePosition))
                return true;

            reason = "no-ground-or-NavMesh";
            return false;
        }

        private bool HasWalkableGround(Vector3 position)
        {
            Vector3 rayOrigin = position + Vector3.up * 2f;
            int hitCount = Physics.RaycastNonAlloc(
                rayOrigin,
                Vector3.down,
                searchGroundHits,
                5f,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = searchGroundHits[i];
                if (hit.collider == null) continue;

                Transform hitTransform = hit.collider.transform;
                if (me != null && (hitTransform == me.transform ||
                    hitTransform.IsChildOf(me.transform) ||
                    me.transform.IsChildOf(hitTransform)))
                {
                    continue;
                }
                if (hitTransform.GetComponentInParent<woInfo>() != null) continue;
                if (Mathf.Abs(hit.point.y - position.y) > SearchGroundTolerance) continue;
                return true;
            }

            return false;
        }

        private Vector3 AvoidFallbackObstacles(
            Vector3 position,
            Vector3 desiredDirection,
            float routeDistance,
            out float safeMoveDistance)
        {
            safeMoveDistance = 0f;
            desiredDirection.y = 0f;
            if (desiredDirection.sqrMagnitude <= 0.001f) return Vector3.zero;
            desiredDirection.Normalize();

            Vector3 origin = position + Vector3.up * 0.6f;
            float requestedStep = Mathf.Max(0.05f, moveSpeed * moveSendInterval);
            float probeDistance = Mathf.Max(1.25f, requestedStep + 0.5f);
            float sightDistance = Mathf.Min(probeDistance, Mathf.Max(requestedStep + 0.1f, routeDistance));
            Vector3 bestClearDirection = Vector3.zero;
            float bestClearScore = float.MinValue;
            Vector3 bestPartialDirection = Vector3.zero;
            float bestClearance = 0f;
            float bestPartialScore = float.MinValue;
            float bestPartialMoveDistance = 0f;
            RaycastHit blockingHit = default(RaycastHit);

            if (TryGetFallbackObstacle(origin, desiredDirection, sightDistance, out RaycastHit directHit))
                RememberPlannerObstacle(directHit, desiredDirection);

            for (int angle = -165; angle <= 180; angle += 15)
            {
                Vector3 candidate = Quaternion.AngleAxis(angle, Vector3.up) * desiredDirection;
                candidate.y = 0f;
                candidate.Normalize();

                bool blocked = TryGetFallbackObstacle(origin, candidate, sightDistance, out RaycastHit hit);
                float clearance = blocked ? hit.distance : sightDistance;
                float score = Vector3.Dot(candidate, desiredDirection) - Mathf.Abs(angle) * 0.0005f;

                if (!blocked || clearance >= requestedStep + 0.15f)
                {
                    if (score > bestClearScore)
                    {
                        bestClearScore = score;
                        bestClearDirection = candidate;
                    }
                }
                else if (clearance > bestClearance ||
                    (Mathf.Abs(clearance - bestClearance) < 0.01f && score > bestPartialScore))
                {
                    bestClearance = clearance;
                    bestPartialScore = score;
                    bestPartialDirection = candidate;
                    bestPartialMoveDistance = Mathf.Max(0f, clearance - 0.1f);
                    blockingHit = hit;
                }
            }

            if (bestClearDirection.sqrMagnitude > 0.001f)
            {
                safeMoveDistance = requestedStep;
                if (Vector3.Dot(bestClearDirection, desiredDirection) < 0.97f &&
                    Time.time >= nextObstacleDiag)
                {
                    nextObstacleDiag = Time.time + 2f;
                    Plugin.Log.LogDebug("[diag] steering around collider WID=" +
                        (target != null ? target.WID : -1) +
                        " direction=(" + bestClearDirection.x.ToString("F2") + "," +
                        bestClearDirection.z.ToString("F2") + ") desired=(" +
                        desiredDirection.x.ToString("F2") + "," + desiredDirection.z.ToString("F2") + ")");
                }
                return bestClearDirection;
            }

            if (bestPartialDirection.sqrMagnitude > 0.001f && bestPartialMoveDistance > 0.05f)
            {
                safeMoveDistance = Mathf.Min(requestedStep, bestPartialMoveDistance);
                if (Time.time >= nextObstacleDiag)
                {
                    nextObstacleDiag = Time.time + 2f;
                    Plugin.Log.LogDebug("[diag] narrow-space movement WID=" +
                        (target != null ? target.WID : -1) +
                        " collider='" + (blockingHit.collider != null ? blockingHit.collider.name : "<unknown>") +
                        "' clearance=" + bestClearance.ToString("F2") +
                        " step=" + safeMoveDistance.ToString("F2"));
                }
                return bestPartialDirection;
            }

            if (Time.time >= nextObstacleDiag)
            {
                nextObstacleDiag = Time.time + 2f;
                Plugin.Log.LogDebug("[diag] all steering directions blocked WID=" +
                    (target != null ? target.WID : -1) +
                    " position=(" + position.x.ToString("F2") + "," + position.z.ToString("F2") + ")");
            }
            return Vector3.zero;
        }


        // ------------------------------------------------------------------------------------
        // Step / uneven-ground helpers (1.7.3)
        // ------------------------------------------------------------------------------------

        private bool IsCharacterCollider(Collider col)
        {
            if (col == null) return true;
            Transform t = col.transform;
            if (me != null && (t == me.transform || t.IsChildOf(me.transform) || me.transform.IsChildOf(t)))
                return true;
            if (target != null && (t == target.transform || t.IsChildOf(target.transform) || target.transform.IsChildOf(t)))
                return true;
            return t.GetComponentInParent<woInfo>() != null;
        }

        // Highest walkable surface at (x,z) between refY - MaxStepDown and refY + MaxStepUp.
        // Small offsets around a ground sample point (1.9.11). A single raycast can land on a tactile-paving
        // bump, a curb's decorative groove, a drain grate, etc. and report a noisy height that is a few
        // centimetres off the real walking surface - enough to flip a step detection pass/fail from one
        // tick to the next. Sampling a tiny cluster and taking the median keeps the reading stable.
        private static readonly Vector2[] GroundSampleOffsets =
        {
            new Vector2(0f, 0f), new Vector2(0.08f, 0f), new Vector2(-0.08f, 0f),
            new Vector2(0f, 0.08f), new Vector2(0f, -0.08f)
        };
        private readonly float[] groundSampleHeights = new float[GroundSampleOffsets.Length];

        private bool TryRaycastGroundY(float x, float z, float refY, out float groundY)
        {
            groundY = refY;
            float startHeight = refY + MaxStepUp + 0.2f;
            int count = Physics.RaycastNonAlloc(
                new Vector3(x, startHeight, z),
                Vector3.down,
                groundHits,
                MaxStepUp + 0.2f + MaxStepDown,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            bool found = false;
            float best = float.MinValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit h = groundHits[i];
                if (h.collider == null || IsCharacterCollider(h.collider)) continue;
                if (h.normal.y < 0.5f) continue;                 // vertical faces are not floors
                if (h.point.y > best) { best = h.point.y; found = true; }
            }
            if (found) groundY = best;
            return found;
        }

        private bool TryGetWalkableGroundY(float x, float z, float refY, out float groundY)
        {
            groundY = refY;
            int validCount = 0;
            for (int i = 0; i < GroundSampleOffsets.Length; i++)
            {
                float sampleY;
                if (TryRaycastGroundY(x + GroundSampleOffsets[i].x, z + GroundSampleOffsets[i].y, refY, out sampleY))
                    groundSampleHeights[validCount++] = sampleY;
            }
            if (validCount == 0) return false;

            // Median of the valid samples (simple since the array is at most 5 long).
            Array.Sort(groundSampleHeights, 0, validCount);
            groundY = groundSampleHeights[validCount / 2];
            return true;
        }

        // Y to use when the bot is placed at p: follow the ground within the step limits.
        private float GroundYAt(Vector3 p, float fallbackY)
        {
            float gy;
            if (TryGetWalkableGroundY(p.x, p.z, fallbackY, out gy) && gy <= fallbackY + MaxStepUp + 0.01f)
                return gy;
            return fallbackY;
        }

        // True when a character standing on 'top' at (x,z) has room for its body.
        private bool HasHeadroom(float x, float z, float top)
        {
            return !OverlapBlocked(new Vector3(x, top + 0.6f, z), 0.3f) &&
                   !OverlapBlocked(new Vector3(x, top + 1.25f, z), 0.3f);
        }

        // True when the thing hit is only a low step/curb the character can climb (not a wall).
        private bool IsClimbableStepHit(RaycastHit hit, Vector3 direction)
        {
            if (me == null) return false;
            float feetY = me.transform.position.y;
            if (hit.point.y - feetY > MaxStepUp + 0.35f) return false;

            direction.y = 0f;
            if (direction.sqrMagnitude <= 0.001f) return false;
            direction.Normalize();
            Vector3 ahead = hit.point + direction * 0.35f;

            float top;
            if (!TryGetWalkableGroundY(ahead.x, ahead.z, feetY, out top)) return false;
            float rise = top - feetY;
            if (rise > MaxStepUp) return false;
            if (rise < MinStepRise) return false;   // level ground behind it: a thin wall, not a step
            return HasHeadroom(ahead.x, ahead.z, top);
        }

        // Lift the character onto a curb/step directly ahead. Returns true if it moved.
        private bool TryStepUp(Vector3 direction, string reason)
        {
            if (me == null) return false;
            direction.y = 0f;
            if (direction.sqrMagnitude <= 0.001f) return false;
            direction.Normalize();

            Vector3 pos = me.transform.position;
            float[] distances = { 0.45f, 0.75f, 1.05f };
            foreach (float d in distances)
            {
                Vector3 p = pos + direction * d;
                float top;
                if (!TryGetWalkableGroundY(p.x, p.z, pos.y, out top)) continue;
                float rise = top - pos.y;
                if (rise < MinStepRise || rise > MaxStepUp) continue;
                if (!HasHeadroom(p.x, p.z, top)) continue;

                Vector3 newPos = new Vector3(p.x, top, p.z);
                NavMeshAgent agent = nativeNavAgent != null ? nativeNavAgent : navigationAgent;
                bool warped = false;
                if (agent != null && agent.enabled && agent.gameObject == me.gameObject && agent.isOnNavMesh)
                    warped = agent.Warp(newPos);
                if (!warped) me.transform.position = newPos;
                uc.SendMove(newPos.x, newPos.y, newPos.z);

                ResetNativeMoveCommand();
                lastMovementProgressPosition = me.transform.position;
                lastMovementProgressTime = Time.time;
                nextPathUpdate = 0f;
                Plugin.Log.LogDebug("[diag] step-up (" + reason + ") rise=" + rise.ToString("F2") +
                    " from=(" + pos.x.ToString("F2") + "," + pos.y.ToString("F2") + "," + pos.z.ToString("F2") + ")" +
                    " to=(" + newPos.x.ToString("F2") + "," + newPos.y.ToString("F2") + "," + newPos.z.ToString("F2") + ")");
                return true;
            }
            return false;
        }

        // Runs while chasing: if the character barely moves although it is trying to, check for a step ahead.
        private void UpdateStepAssist(Vector3 towardTarget)
        {
            if (me == null || Time.time < nextStepAssist) return;
            nextStepAssist = Time.time + 0.1f;

            Vector3 pos = me.transform.position;
            if (stepAssistSampleTime < 0f || Time.time - stepAssistSampleTime >= 0.4f)
            {
                stepAssistSlow = stepAssistSampleTime >= 0f &&
                    HorizontalDistance(pos, stepAssistSamplePos) < 0.15f;
                stepAssistSamplePos = pos;
                stepAssistSampleTime = Time.time;
            }
            if (!stepAssistSlow) return;

            Vector3 dir = towardTarget;
            if (nativeMoveDestinationValid)
            {
                Vector3 toWaypoint = nativeMoveDestination - pos;
                if (toWaypoint.sqrMagnitude > 0.01f) dir = toWaypoint;
            }
            dir.y = 0f;
            if (dir.sqrMagnitude <= 0.001f) return;

            if (TryStepUp(dir, "no movement"))
            {
                stepAssistSlow = false;
                stepAssistSampleTime = Time.time;
                stepAssistSamplePos = me.transform.position;
            }
            else if (Time.time >= nextStepAssistLog)
            {
                nextStepAssistLog = Time.time + 3f;
                Plugin.Log.LogDebug("[diag] step assist: not moving but no climbable step ahead");
            }
        }


        // ------------------------------------------------------------------------------------
        // Universal "physically stuck against world geometry" watchdog (1.9.10).
        // Runs every frame regardless of focus mode or whether we have a target (chasing,
        // searching, or idle-following). It is a LAST-RESORT backstop behind the existing
        // per-mode recovery (BeginStuckRecovery / TryStepUp / bus escape): if the character's
        // position has not changed by a meaningful amount for GlobalStuckSeconds, something
        // (a wall, a tree, any static collider) is holding it in place, which is also what can
        // get the connection dropped if it goes on long enough. This forces real displacement.
        // ------------------------------------------------------------------------------------
        private bool globalStuckSampleValid;
        private Vector3 globalStuckSamplePosition;
        private float globalStuckSampleTime;
        private bool globalStuckEscapeActive;
        private Vector3 globalStuckEscapeDestination;
        private float globalStuckEscapeDeadline;
        private int globalStuckNoClearDirectionChecks;
        private Vector3 globalStuckFacingDirection;
        private const float GlobalStuckSeconds = 6f;
        private const float GlobalStuckMoveThreshold = 0.35f;
        private const float GlobalStuckEscapeTimeout = 3f;
        private const float GlobalStuckRetryInterval = 1f;
        private const int GlobalStuckFallbackAfterChecks = 3;
        private const float AntiAfkDisplacementThreshold = 0.5f;
        private const float AntiAfkHeartbeatInterval = 25f;
        private bool antiAfkSampleValid;
        private Vector3 antiAfkSamplePosition;
        private float antiAfkLastDisplacementTime;
        private float antiAfkNextHeartbeat;

        private void ProcessAntiAfkHeartbeat()
        {
            if (me == null || uc == null) return;

            Vector3 position = me.transform.position;
            if (!antiAfkSampleValid)
            {
                antiAfkSampleValid = true;
                antiAfkSamplePosition = position;
                antiAfkLastDisplacementTime = Time.time;
                antiAfkNextHeartbeat = Time.time + AntiAfkHeartbeatInterval;
                return;
            }

            Vector3 displacement = position - antiAfkSamplePosition;
            displacement.y = 0f;
            if (displacement.magnitude >= AntiAfkDisplacementThreshold)
            {
                antiAfkSamplePosition = position;
                antiAfkLastDisplacementTime = Time.time;
                antiAfkNextHeartbeat = Time.time + AntiAfkHeartbeatInterval;
                return;
            }

            if (Time.time - antiAfkLastDisplacementTime < AntiAfkHeartbeatInterval ||
                Time.time < antiAfkNextHeartbeat)
                return;

            antiAfkNextHeartbeat = Time.time + AntiAfkHeartbeatInterval;
            me.transform.rotation = Quaternion.AngleAxis(5f, Vector3.up) * me.transform.rotation;

            Vector3 right = Vector3.Cross(Vector3.up, me.transform.forward);
            right.y = 0f;
            if (right.sqrMagnitude > 0.001f) right.Normalize();
            Vector3 origin = position + Vector3.up * 0.6f;
            const float heartbeatStep = 0.55f;
            bool moved = false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                Vector3 direction = Quaternion.AngleAxis(attempt * 45f, Vector3.up) * right;
                if (IsFallbackDirectionBlocked(origin, direction, heartbeatStep + 0.1f, false, true))
                    continue;

                Vector3 destination = position + direction * heartbeatStep;
                destination.y = GroundYAt(destination, position.y);
                me.transform.position = destination;
                Vector3 actualDisplacement = me.transform.position - position;
                actualDisplacement.y = 0f;
                moved = actualDisplacement.magnitude >= AntiAfkDisplacementThreshold;
                if (moved) break;
                me.transform.position = position;
            }

            uc.SendMove(me.transform.position.x, me.transform.position.y, me.transform.position.z);
            if (moved)
            {
                antiAfkSamplePosition = me.transform.position;
                antiAfkLastDisplacementTime = Time.time;
                antiAfkNextHeartbeat = Time.time + AntiAfkHeartbeatInterval;
            }
        }

        // Returns true while it is actively forcing the character away from an obstacle
        // (the caller should skip the rest of this frame's normal movement logic).
        private bool ProcessGlobalStuckWatchdog()
        {
            if (me == null || uc == null) return false;
            Vector3 position = me.transform.position;

            if (target != null &&
                !IsTrackedTargetDeadOrInactive(target) &&
                GetTargetAttackDistance(target, position) <= attackRange)
            {
                if (globalStuckEscapeActive)
                {
                    globalStuckEscapeActive = false;
                    globalStuckSampleValid = false;
                }
                return false;
            }

            if (globalStuckEscapeActive)
            {
                Vector3 toGo = globalStuckEscapeDestination - position;
                toGo.y = 0f;
                if (toGo.magnitude <= 0.2f || Time.time >= globalStuckEscapeDeadline)
                {
                    globalStuckEscapeActive = false;
                    globalStuckSampleValid = false;
                    WriteStatusLog("STUCK (world): escape complete; resuming bot movement");
                    return false;
                }
                if (Time.time >= nextMoveSend)
                {
                    nextMoveSend = Time.time + moveSendInterval;
                    Vector3 oldPosition = position;
                    float step = Mathf.Min(moveSpeed * moveSendInterval, toGo.magnitude);
                    Vector3 newPosition = position + toGo.normalized * step;
                    newPosition.y = GroundYAt(newPosition, position.y);
                    NavMeshAgent agent = nativeNavAgent != null ? nativeNavAgent : navigationAgent;
                    bool warped = false;
                    if (agent != null && agent.enabled && agent.gameObject == me.gameObject && agent.isOnNavMesh)
                        warped = agent.Warp(newPosition);
                    if (!warped) me.transform.position = newPosition;
                    uc.SendMove(newPosition.x, newPosition.y, newPosition.z);
                    if ((me.transform.position - oldPosition).sqrMagnitude < 0.0004f)
                    {
                        // This escape direction is also blocked; stop and let a fresh sample pick a new one.
                        globalStuckEscapeActive = false;
                        globalStuckSampleValid = true;
                        globalStuckSamplePosition = me.transform.position;
                        globalStuckSampleTime = Time.time -
                            (GlobalStuckSeconds - GlobalStuckRetryInterval);
                        globalStuckNoClearDirectionChecks = GlobalStuckFallbackAfterChecks - 1;
                    }
                }
                return true;
            }

            Vector3 delta = position - globalStuckSamplePosition;
            delta.y = 0f;
            if (!globalStuckSampleValid || delta.magnitude >= GlobalStuckMoveThreshold)
            {
                globalStuckSampleValid = true;
                globalStuckSamplePosition = position;
                globalStuckSampleTime = Time.time;
                globalStuckNoClearDirectionChecks = 0;
                globalStuckFacingDirection = me.transform.forward;
                globalStuckFacingDirection.y = 0f;
                if (globalStuckFacingDirection.sqrMagnitude > 0.001f)
                    globalStuckFacingDirection.Normalize();
                return false;
            }

            if (Time.time - globalStuckSampleTime < GlobalStuckSeconds) return false;

            // Reuse the same "measure the longest free run in 24 directions" search the bus
            // escape uses, so any static obstacle (wall, tree, fence, bus) is treated the same way.
            Vector3 origin = position + Vector3.up * 0.6f;
            const float maxRun = 8f;
            float bestRun = 0f;
            Vector3 bestDirection = Vector3.zero;
            for (int i = 0; i < 24; i++)
            {
                Vector3 direction = Quaternion.AngleAxis(i * 15f, Vector3.up) * Vector3.forward;
                direction.y = 0f;
                direction.Normalize();

                float run = 0f;
                for (float t2 = 0.5f; t2 <= maxRun; t2 += 0.5f)
                {
                    Vector3 p = position + direction * t2;
                    if (OverlapBlocked(p + Vector3.up * 0.6f, 0.3f) ||
                        OverlapBlocked(p + Vector3.up * 1.2f, 0.3f))
                    {
                        break;
                    }
                    run = t2;
                }
                RaycastHit obstacleHit;
                if (run > 0f && TryGetFallbackObstacle(origin, direction, run, true, true, out obstacleHit))
                    run = Mathf.Max(0f, obstacleHit.distance - 0.3f);

                if (run > bestRun)
                {
                    bestRun = run;
                    bestDirection = direction;
                }
            }

            Vector3 destination;
            bool forcedFallback = false;
            if (bestDirection.sqrMagnitude <= 0.001f || bestRun < 1.0f)
            {
                globalStuckNoClearDirectionChecks++;
                globalStuckSampleTime = Time.time -
                    (GlobalStuckSeconds - GlobalStuckRetryInterval);
                if (globalStuckNoClearDirectionChecks < GlobalStuckFallbackAfterChecks)
                {
                    WriteStatusLog("STUCK (world): no clear direction; retry " +
                        globalStuckNoClearDirectionChecks + "/" + GlobalStuckFallbackAfterChecks +
                        " partialClearance=" + bestRun.ToString("F1"));
                    return false;
                }

                forcedFallback = true;
                TryFindGlobalStuckFallbackDestination(
                    position, bestDirection, bestRun, out destination, out bestDirection);
                destination.y = GroundYAt(destination, position.y);
                WriteStatusLog("STUCK (world): forcing fallback escape after " +
                    globalStuckNoClearDirectionChecks + " failed direction checks");
            }
            else
            {
                globalStuckNoClearDirectionChecks = 0;
                globalStuckSampleTime = Time.time;
                destination = position + bestDirection * Mathf.Min(bestRun, 4f);
                NavMeshHit navHit;
                if (NavMesh.SamplePosition(destination, out navHit, 1.5f, NavMesh.AllAreas))
                    destination = navHit.position;
                else
                    destination.y = GroundYAt(destination, position.y);
            }

            StopNavigation();
            ResetNativeMoveCommand();
            globalStuckEscapeActive = true;
            globalStuckEscapeDestination = destination;
            globalStuckEscapeDeadline = Time.time + GlobalStuckEscapeTimeout;
            WriteStatusLog("STUCK (world): no movement for " + GlobalStuckSeconds.ToString("F0") +
                "s; " + (forcedFallback ? "fallback" : "clear direction") +
                " escape run=" + bestRun.ToString("F1") + " direction=(" +
                bestDirection.x.ToString("F2") + "," + bestDirection.z.ToString("F2") + ")");
            return true;
        }

        private void TryFindGlobalStuckFallbackDestination(
            Vector3 position,
            Vector3 partialDirection,
            float partialClearance,
            out Vector3 destination,
            out Vector3 direction)
        {
            Vector3 oppositeFacing = -globalStuckFacingDirection;
            oppositeFacing.y = 0f;
            if (oppositeFacing.sqrMagnitude <= 0.001f)
                oppositeFacing = Vector3.back;
            oppositeFacing.Normalize();

            Vector3[] preferredDirections =
            {
                partialDirection,
                oppositeFacing
            };
            Vector3 bestNavPosition = Vector3.zero;
            Vector3 bestNavDirection = Vector3.zero;
            float bestNavDistance = float.MaxValue;
            for (int preferredIndex = 0; preferredIndex < preferredDirections.Length + 24; preferredIndex++)
            {
                Vector3 candidateDirection;
                if (preferredIndex < preferredDirections.Length)
                {
                    candidateDirection = preferredDirections[preferredIndex];
                }
                else
                {
                    candidateDirection = Quaternion.AngleAxis(
                        (preferredIndex - preferredDirections.Length) * 15f,
                        Vector3.up) * oppositeFacing;
                }

                candidateDirection.y = 0f;
                if (candidateDirection.sqrMagnitude <= 0.001f) continue;
                candidateDirection.Normalize();
                for (int distanceIndex = 0; distanceIndex < 3; distanceIndex++)
                {
                    float probeDistance = 4f + distanceIndex * 4f;
                    NavMeshHit navHit;
                    if (!NavMesh.SamplePosition(
                        position + candidateDirection * probeDistance,
                        out navHit,
                        2.5f,
                        NavMesh.AllAreas))
                        continue;

                    Vector3 candidateOffset = navHit.position - position;
                    Vector3 horizontalOffset = candidateOffset;
                    horizontalOffset.y = 0f;
                    float horizontalDistance = horizontalOffset.magnitude;
                    if (horizontalDistance < 1f ||
                        horizontalDistance > 25f ||
                        Mathf.Abs(candidateOffset.y) > 3f ||
                        horizontalDistance >= bestNavDistance)
                        continue;

                    bestNavPosition = navHit.position;
                    bestNavDirection = horizontalOffset.normalized;
                    bestNavDistance = horizontalDistance;
                }
            }

            if (bestNavDistance < float.MaxValue)
            {
                destination = bestNavPosition;
                direction = bestNavDirection;
                return;
            }

            if (partialClearance >= 0.5f && partialDirection.sqrMagnitude > 0.001f)
            {
                direction = partialDirection.normalized;
                destination = position + direction * Mathf.Max(0.5f, Mathf.Min(partialClearance, 2f));
            }
            else
            {
                direction = oppositeFacing;
                destination = position + direction * 2f;
            }
        }

        // ------------------------------------------------------------------------------------
        // Local route planner glue (1.6.0)
        // ------------------------------------------------------------------------------------

        // True when a climbable curb/step sits directly between us and the target (within TryStepUp's
        // reach) and climbing it is a real shortcut: beyond the step, the ground keeps closing the
        // distance to the target rather than leading away from it. Prevents the NavMesh/planner route
        // below from taking a long way round to the nearest ramp when stepping up here is simpler.
        private bool TryStepUpTowardTarget(Vector3 start, Vector3 goal)
        {
            Vector3 toGoal = goal - start;
            toGoal.y = 0f;
            float dist = toGoal.magnitude;
            if (dist < 1.2f || dist > 18f) return false;
            Vector3 direction = toGoal / dist;

            float[] distances = { 0.45f, 0.75f, 1.05f };
            foreach (float d in distances)
            {
                Vector3 p = start + direction * d;
                float top;
                if (!TryGetWalkableGroundY(p.x, p.z, start.y, out top)) continue;
                float rise = top - start.y;
                if (rise < MinStepRise || rise > MaxStepUp) continue;
                if (!HasHeadroom(p.x, p.z, top)) continue;

                // Beyond the step, are we actually closer to the target (not just standing on a curb
                // that runs parallel to it)?
                Vector3 beyond = p + direction * 1.0f;
                beyond.y = top;
                float distBefore = HorizontalDistance(start, goal);
                float distAfter = HorizontalDistance(beyond, goal);
                if (distAfter >= distBefore - 0.3f) continue;

                if (TryStepUp(direction, "direct route toward target"))
                {
                    nextPathUpdate = Time.time + 0.1f;
                    return true;
                }
            }
            return false;
        }

        // True if a character cannot stand at (x,z). Only static world geometry counts:
        // characters/NPCs are ignored here (crowds are handled by the existing recovery code).
        private bool ProbeWorldBlocked(float x, float z, float radius)
        {
            // Measure from the ground at THIS cell, not from the bot's own height. Otherwise a raised
            // sidewalk (or a curb higher than the bot's knees) looks like a solid wall.
            float y = planProbeY;
            float groundY;
            if (TryGetWalkableGroundY(x, z, planProbeY, out groundY)) y = groundY;
            return OverlapBlocked(new Vector3(x, y + 0.6f, z), radius) ||
                   OverlapBlocked(new Vector3(x, y + 1.2f, z), radius);
        }

        private bool OverlapBlocked(Vector3 center, float radius)
        {
            int count = Physics.OverlapSphereNonAlloc(
                center, radius, overlapBuffer, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider col = overlapBuffer[i];
                if (col == null) continue;
                Transform t = col.transform;
                if (me != null && (t == me.transform || t.IsChildOf(me.transform) || me.transform.IsChildOf(t)))
                    continue;
                if (target != null && (t == target.transform || t.IsChildOf(target.transform) || target.transform.IsChildOf(t)))
                    continue;
                woInfo ownerNpc = t.GetComponentInParent<woInfo>();
                if (ownerNpc != null)
                {
                    // F5 only: a bus (alive or wreck) is a solid wall, not a passable "NPC crowd".
                    if (focusMode == TargetFocusMode.BusOnly && IsBus(ownerNpc)) return true;
                    continue;
                }
                return true;
            }
            return false;
        }

        // Returns true (and a list of waypoints) only when walking straight at the target is NOT possible
        // and a real detour exists. When the way is clear it returns false so the normal movement is used.
        private bool TryPlanDetour(Vector3 start, Vector3 goal, out Vector3[] corners)
        {
            corners = null;
            if (probeDelegate == null) probeDelegate = ProbeWorldBlocked;
            planProbeY = start.y;
            float now = Time.time;

            // stop checking a little before the target: the target's own surroundings must not count
            Vector3 toGoal = goal - start;
            toGoal.y = 0f;
            float dist = toGoal.magnitude;
            if (dist <= attackRange)
            {
                lastPlanRemaining = float.MaxValue;
                return false;
            }
            Vector3 lineEnd = start + toGoal / dist * Mathf.Max(0f, dist - attackRange);
            if (planner.LineClear(start.x, start.z, lineEnd.x, lineEnd.z, now, probeDelegate))
            {
                lastPlanRemaining = float.MaxValue;
                if (Time.time >= nextPlanDiag)
                {
                    nextPlanDiag = Time.time + 2f;
                    Plugin.Log.LogDebug("[diag] local planner sees direct path as clear WID=" +
                        (target != null ? target.WID : -1) + " dist=" + dist.ToString("F1"));
                }
                return false;
            }

            if (!planner.Plan(start.x, start.z, goal.x, goal.z, attackRange * 0.8f, now,
                    probeDelegate, planPath, out bool partial, out float length) ||
                planPath.Count < 2)
            {
                lastPlanRemaining = float.MaxValue;
                if (Time.time >= nextPlanDiag)
                {
                    nextPlanDiag = Time.time + 2f;
                    Plugin.Log.LogDebug("[diag] local planner found no usable route WID=" +
                        (target != null ? target.WID : -1) + " dist=" + dist.ToString("F1") +
                        " learnedBlocks=" + planner.LearnedCount);
                }
                return false;
            }

            corners = new Vector3[planPath.Count];
            for (int i = 0; i < planPath.Count; i++)
                corners[i] = new Vector3(planPath[i].X, start.y, planPath[i].Z);

            // a partial route (target unreachable) must not look like "progress" forever
            float remaining = partial ? float.MaxValue : length;
            if (remaining != float.MaxValue && bestPlanRemaining != float.MaxValue &&
                remaining > bestPlanRemaining + 1f)
            {
                bestPlanRemaining = remaining;   // we were re-routed onto a longer way round: new baseline
            }
            lastPlanRemaining = remaining;
            if (Time.time >= nextPlanDiag)
            {
                nextPlanDiag = Time.time + 2f;
                Plugin.Log.LogDebug("[diag] local planner route WID=" + (target != null ? target.WID : -1) +
                    " corners=" + corners.Length + " length=" + length.ToString("F1") +
                    " partial=" + partial + " first=(" + corners[1].x.ToString("F1") + "," + corners[1].z.ToString("F1") + ")" +
                    " learnedBlocks=" + planner.LearnedCount);
            }
            return true;
        }

        private void RememberPlannerObstacle(RaycastHit hit, Vector3 direction)
        {
            if (hit.collider == null || hit.collider.GetComponentInParent<woInfo>() != null ||
                Time.time < nextLearnedObstacleTime)
            {
                return;
            }

            direction.y = 0f;
            if (direction.sqrMagnitude <= 0.001f) return;
            direction.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, direction);
            const float learnedSeconds = 5f;
            float now = Time.time;
            for (int forward = -1; forward <= 1; forward++)
            {
                for (int lateral = -1; lateral <= 1; lateral++)
                {
                    Vector3 blocked = hit.point + direction * (forward * LocalPlanner.Cell) +
                        side * (lateral * LocalPlanner.Cell);
                    planner.MarkBlocked(blocked.x, blocked.z, now, learnedSeconds);
                }
            }

            nextLearnedObstacleTime = now + 1f;
            nextPathUpdate = 0f;
            Plugin.Log.LogDebug("[diag] local planner learned world collider '" + hit.collider.name +
                "' near (" + hit.point.x.ToString("F1") + "," + hit.point.z.ToString("F1") +
                "); replanning");
        }

        // Called when the bot has made no progress for a few seconds: whatever is directly ahead
        // is blocking us even if the physics probes cannot see it, so remember it for a while.
        private void RememberBlockedAhead(Vector3 towardTarget)
        {
            Vector3 ahead = (usingLocalPlan && nativeMoveDestinationValid)
                ? nativeMoveDestination - me.transform.position
                : towardTarget;
            ahead.y = 0f;
            if (ahead.sqrMagnitude <= 0.001f) return;
            ahead.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, ahead);
            Vector3 pos = me.transform.position;
            float now = Time.time;
            for (float row = 0.7f; row <= 1.3f; row += 0.5f)
                for (int k = -1; k <= 1; k++)
                {
                    Vector3 p = pos + ahead * row + side * (k * 0.5f);
                    planner.MarkBlocked(p.x, p.z, now, LearnedBlockSeconds);
                }
            nextPathUpdate = 0f;
            Plugin.Log.LogDebug("[diag] remembered blocked spot ahead of (" + pos.x.ToString("F1") + "," +
                pos.z.ToString("F1") + ") for " + LearnedBlockSeconds.ToString("F0") + "s; will plan around it");
        }

        private void BeginStuckRecovery(
            Vector3 towardTarget,
            bool extendedRecovery,
            bool ignoreCurrentTarget = true)
        {
            towardTarget.y = 0f;
            if (towardTarget.sqrMagnitude <= 0.001f) return;
            towardTarget.Normalize();
            ResetNativeMoveCommand();

            // A low curb / step is the most common reason for "running on the spot": climb it first.
            if (TryStepUp(towardTarget, "stuck recovery")) return;
            if (usingLocalPlan && nativeMoveDestinationValid)
            {
                Vector3 planDir = nativeMoveDestination - me.transform.position;
                planDir.y = 0f;
                if (planDir.sqrMagnitude > 0.01f && TryStepUp(planDir.normalized, "stuck recovery (route)")) return;
            }

            RememberBlockedAhead(towardTarget);

            Vector3 left = Vector3.Cross(Vector3.up, towardTarget).normalized;
            Vector3[] directions;
            if (extendedRecovery)
            {
                directions = new Vector3[16];
                for (int directionIndex = 0; directionIndex < directions.Length; directionIndex++)
                {
                    directions[directionIndex] =
                        Quaternion.AngleAxis(directionIndex * 22.5f, Vector3.up) * towardTarget;
                }
                Plugin.Log.LogDebug("[diag] full stuck-recovery direction sweep enabled");
            }
            else
            {
                directions = new[] { left, -left, -towardTarget, towardTarget };
            }

            Vector3 origin = me.transform.position + Vector3.up * 0.6f;
            for (int attempt = 0; attempt < directions.Length; attempt++)
            {
                int directionIndex = (stuckRecoveryDirectionIndex + attempt) % directions.Length;
                Vector3 direction = directions[directionIndex];
                if (IsFallbackDirectionBlocked(
                    origin, direction, 0.8f, false, ignoreCurrentTarget)) continue;

                stuckRecoveryDirectionIndex = (directionIndex + 1) % directions.Length;
                stuckRecoveryDirection = direction;
                stuckRecoveryRemaining = RecoveryDistance;
                stuckRecoveryIgnoresLivingNpcs = false;
                stuckRecoveryIgnoresTarget = ignoreCurrentTarget;
                stuckRecoveryNoDirectionChecks = 0;
                nextStuckRecovery = Time.time + StuckTimeout;
                Plugin.Log.LogDebug("[diag] stuck recovery started WID=" + (target != null ? target.WID : -1) +
                    " direction=(" + direction.x.ToString("F2") + "," + direction.z.ToString("F2") +
                    ") distance=" + RecoveryDistance.ToString("F1") +
                    " position=(" + me.transform.position.x.ToString("F2") + "," +
                    me.transform.position.z.ToString("F2") + ")");
                return;
            }

            for (int attempt = 0; attempt < directions.Length; attempt++)
            {
                int directionIndex = (stuckRecoveryDirectionIndex + attempt) % directions.Length;
                Vector3 direction = directions[directionIndex];
                if (IsFallbackDirectionBlocked(
                    origin, direction, 0.8f, true, ignoreCurrentTarget)) continue;

                stuckRecoveryDirectionIndex = (directionIndex + 1) % directions.Length;
                stuckRecoveryDirection = direction;
                stuckRecoveryRemaining = RecoveryDistance;
                stuckRecoveryIgnoresLivingNpcs = true;
                stuckRecoveryIgnoresTarget = ignoreCurrentTarget;
                stuckRecoveryNoDirectionChecks = 0;
                nextStuckRecovery = Time.time + StuckTimeout;
                Plugin.Log.LogDebug("[diag] crowd escape started WID=" + (target != null ? target.WID : -1) +
                    " direction=(" + direction.x.ToString("F2") + "," + direction.z.ToString("F2") +
                    ") distance=" + RecoveryDistance.ToString("F1") +
                    "; temporarily ignoring living NPC colliders, not world obstacles");
                return;
            }

            stuckRecoveryNoDirectionChecks++;
            if (stuckRecoveryNoDirectionChecks < 3)
            {
                nextStuckRecovery = Time.time + StuckRecoveryRetryInterval;
                Plugin.Log.LogDebug("[diag] stuck recovery found no clear step; retry " +
                    stuckRecoveryNoDirectionChecks + "/3 WID=" + (target != null ? target.WID : -1));
                return;
            }

            Vector3 fallbackDirection = Vector3.zero;
            float bestPartialClearance = 0f;
            for (int attempt = 0; attempt < directions.Length; attempt++)
            {
                Vector3 direction = directions[attempt];
                RaycastHit hit;
                bool blocked = TryGetFallbackObstacle(
                    origin, direction, RecoveryDistance, false, ignoreCurrentTarget, out hit);
                float clearance = blocked ? hit.distance : RecoveryDistance;
                if (clearance > bestPartialClearance)
                {
                    bestPartialClearance = clearance;
                    fallbackDirection = direction;
                }

                blocked = TryGetFallbackObstacle(
                    origin, direction, RecoveryDistance, true, ignoreCurrentTarget, out hit);
                clearance = blocked ? hit.distance : RecoveryDistance;
                if (clearance > bestPartialClearance)
                {
                    bestPartialClearance = clearance;
                    fallbackDirection = direction;
                }
            }

            if (bestPartialClearance < 0.5f || fallbackDirection.sqrMagnitude <= 0.001f)
            {
                fallbackDirection = -me.transform.forward;
                fallbackDirection.y = 0f;
                if (fallbackDirection.sqrMagnitude <= 0.001f)
                    fallbackDirection = -towardTarget;
                fallbackDirection.Normalize();
            }

            Vector3 fallbackTarget = me.transform.position + fallbackDirection * 5f;
            NavMeshHit fallbackNavHit;
            if (NavMesh.SamplePosition(fallbackTarget, out fallbackNavHit, 10f, NavMesh.AllAreas))
            {
                Vector3 offset = fallbackNavHit.position - me.transform.position;
                offset.y = 0f;
                if (offset.magnitude >= 0.5f &&
                    Mathf.Abs(fallbackNavHit.position.y - me.transform.position.y) <= 3f)
                {
                    NavMeshAgent agent = nativeNavAgent != null ? nativeNavAgent : navigationAgent;
                    bool warped = agent != null &&
                        agent.enabled &&
                        agent.gameObject == me.gameObject &&
                        agent.isOnNavMesh &&
                        agent.Warp(fallbackNavHit.position);
                    if (!warped) me.transform.position = fallbackNavHit.position;
                    uc.SendMove(
                        fallbackNavHit.position.x,
                        fallbackNavHit.position.y,
                        fallbackNavHit.position.z);
                    lastMovementProgressPosition = me.transform.position;
                    lastMovementProgressTime = Time.time;
                    stuckRecoveryNoDirectionChecks = 0;
                    nextStuckRecovery = Time.time + StuckTimeout;
                    Plugin.Log.LogWarning("[diag] stuck recovery forced a NavMesh fallback after three failed direction checks WID=" +
                        (target != null ? target.WID : -1) + " displacement=" + offset.magnitude.ToString("F1"));
                    return;
                }
            }

            stuckRecoveryDirection = fallbackDirection;
            stuckRecoveryRemaining = RecoveryDistance;
            stuckRecoveryIgnoresLivingNpcs = true;
            stuckRecoveryIgnoresTarget = ignoreCurrentTarget;
            stuckRecoveryNoDirectionChecks = 0;
            nextStuckRecovery = Time.time + StuckTimeout;
            Plugin.Log.LogWarning("[diag] stuck recovery forced a partial-clearance escape after three failed direction checks WID=" +
                (target != null ? target.WID : -1) + " clearance=" + bestPartialClearance.ToString("F1"));
        }

        private bool ProcessBusDestroyedRecovery()
        {
            if (!busDestroyedRecoveryPending) return false;

            RestorePlayerMoveSpeed();
            if (!movementDisabled)
            {
                DisableGameMovement(me.gameObject);
                movementDisabled = true;
            }

            Vector3 position = me.transform.position;
            Vector3 away;
            float clearance = GetBusClearance(position, out away);
            Vector3 displacement = position - busDestroyedRecoveryStartPosition;
            displacement.y = 0f;

            if (clearance >= BusEscapeClearDistance ||
                displacement.magnitude >= BusEscapeMinDisplacement)
            {
                FinishBusEscape(true);
                WriteStatusLog("BUS RECOVERY cleared the destroyed bus collision");
                return true;
            }

            if (Time.time >= busDestroyedRecoveryDeadline ||
                (!busEscapeDestinationValid &&
                    busDestroyedRecoveryAttempts >= MaxBusDestroyedRecoveryAttempts))
            {
                FinishBusEscape(false);
                Plugin.Log.LogWarning("[status] BUS RECOVERY could not find a clear escape route; resuming bus search");
                return true;
            }

            if (!busEscapeDestinationValid && Time.time >= nextBusDestroyedRecoveryAttempt)
            {
                busDestroyedRecoveryAttempts++;
                nextBusDestroyedRecoveryAttempt = Time.time + 0.4f;
                WriteStatusLog("BUS RECOVERY attempt " + busDestroyedRecoveryAttempts + " clearance=" +
                    (clearance >= 1000000f ? "none" : clearance.ToString("F2")) +
                    " away=(" + away.x.ToString("F2") + "," + away.z.ToString("F2") + ")");
                busEscapeDestinationValid = TryPickBusEscapeDestination(
                    position, away, busDestroyedRecoveryAttempts);
            }

            if (busEscapeDestinationValid && Time.time >= nextMoveSend)
            {
                PerformBusEscapeStep();
                nextMoveSend = Time.time + moveSendInterval;
            }

            return true;
        }

        // ---- F5 only: obstacle-aware destination + "stuck -> hit the nearest NPC" watchdog (1.9.8) ----
        private bool busStuckSampleValid;
        private Vector3 busStuckSamplePosition;
        private float busStuckSampleTime;
        private float nextBusStuckNpcAllowed;
        private woInfo busStuckNpc;
        private float busStuckNpcUntil;
        private float nextBusStuckNpcAttack;
        private Vector3 busStuckNpcStartPosition;
        private const float BusStuckNoMoveSeconds = 3f;
        private const float BusStuckMoveThreshold = 0.3f;
        private const float BusStuckNpcRadius = 6f;
        private const float BusStuckNpcAttackSeconds = 4f;
        private const float BusStuckNpcCooldownSeconds = 8f;

        // Returns a nearby waypoint that goes AROUND walls and buses (the same planner / sliding logic the
        // F2-F4 fallback movement uses), or the destination itself when the straight route is clear.
        private Vector3 GetBusObstacleAwareDestination(Vector3 destination)
        {
            if (focusMode != TargetFocusMode.BusOnly || me == null) return destination;

            Vector3 position = me.transform.position;
            Vector3[] corners;
            if (TryPlanDetour(position, destination, out corners) && corners != null && corners.Length > 1)
            {
                int index = 1;
                while (index < corners.Length - 1 &&
                    HorizontalDistance(position, corners[index]) < 0.8f)
                {
                    index++;
                }
                return corners[index];
            }

            Vector3 waypoint;
            Collider blockingCollider;
            bool ignoringLivingNpcs;
            if (TryBuildNativeAvoidanceWaypoint(
                    position, destination, out waypoint, out blockingCollider, out ignoringLivingNpcs) &&
                blockingCollider != null)
            {
                return waypoint;
            }

            return destination;
        }

        private woInfo FindNearestNpcToHit(float radius)
        {
            woInfo best = null;
            float bestDistance = radius;
            Vector3 myPosition = me.transform.position;
            woInfo[] all;
            try
            {
                all = GetServerRegisteredObjects();
            }
            catch (Exception)
            {
                return null;
            }
            for (int i = 0; i < all.Length; i++)
            {
                woInfo w = all[i];
                if (w == null || w.WID == me.WID || w.UID != 0) continue;
                if (IsBus(w) || !IsTargetTypeSupported(w) || IsNpcDeadOrInactive(w)) continue;
                float distance = HorizontalDistance(myPosition, w.transform.position);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = w;
                }
            }
            return best;
        }

        // Returns true while it is hitting an NPC (the caller then skips the normal movement this tick).
        private bool ProcessBusStuckNpcAttack()
        {
            if (me == null || uc == null) return false;
            Vector3 position = me.transform.position;

            if (busStuckNpc != null)
            {
                Vector3 moved = position - busStuckNpcStartPosition;
                moved.y = 0f;
                if (IsNpcDeadOrInactive(busStuckNpc) ||
                    Time.time >= busStuckNpcUntil ||
                    moved.magnitude >= 1.0f)
                {
                    WriteStatusLog("STUCK: finished hitting nearest NPC; resuming bus movement");
                    busStuckNpc = null;
                    busStuckSampleValid = false;
                    nextBusStuckNpcAllowed = Time.time + BusStuckNpcCooldownSeconds;
                    return false;
                }

                Vector3 toNpc = busStuckNpc.transform.position - position;
                toNpc.y = 0f;
                if (toNpc.sqrMagnitude > 0.001f)
                    me.transform.rotation = Quaternion.LookRotation(toNpc);
                if (Time.time >= nextBusStuckNpcAttack)
                {
                    nextBusStuckNpcAttack = Time.time + attackCooldown;
                    uc.SendAtack((short)busStuckNpc.WID, attackButton);
                }
                return true;
            }

            // Only count "not moving" while the bot actually wants to move
            // (travelling/searching, or walking to a bus that is still out of attack range).
            bool wantsToMove = target == null;
            if (target != null && IsBus(target))
                wantsToMove = GetTargetAttackDistance(target, position) > attackRange;
            if (!wantsToMove || stuckRecoveryRemaining > 0f)
            {
                busStuckSampleValid = false;
                return false;
            }

            Vector3 sampleDelta = position - busStuckSamplePosition;
            sampleDelta.y = 0f;
            if (!busStuckSampleValid || sampleDelta.magnitude >= BusStuckMoveThreshold)
            {
                busStuckSampleValid = true;
                busStuckSamplePosition = position;
                busStuckSampleTime = Time.time;
                return false;
            }

            if (Time.time - busStuckSampleTime < BusStuckNoMoveSeconds ||
                Time.time < nextBusStuckNpcAllowed)
            {
                return false;
            }

            woInfo npc = FindNearestNpcToHit(BusStuckNpcRadius);
            if (npc == null)
            {
                nextBusStuckNpcAllowed = Time.time + BusStuckNoMoveSeconds;
                busStuckSampleTime = Time.time;
                return false;
            }

            StopNavigation();
            ResetNativeMoveCommand();
            busStuckNpc = npc;
            busStuckNpcStartPosition = position;
            busStuckNpcUntil = Time.time + BusStuckNpcAttackSeconds;
            nextBusStuckNpcAttack = Time.time;
            WriteStatusLog("STUCK: no movement for " + BusStuckNoMoveSeconds.ToString("F0") +
                "s; hitting nearest NPC WID=" + npc.WID);
            return true;
        }

        private void FinishBusEscape(bool success)
        {
            busDestroyedRecoveryPending = false;
            busEscapeDestinationValid = false;
            busDestroyedRecoveryColliders = new Collider[0];
            stuckRecoveryRemaining = 0f;
            ResetNativeMoveCommand();
            ResetStuckProgressTracking();
            if (!success)
            {
                RestoreGameMovement();
                movementDisabled = false;
            }
        }

        // Collects every bus collider near 'position' (the destroyed bus' own colliders plus any other bus,
        // alive or dead). Bus-only helper: other focus modes never call it.
        private List<Collider> CollectNearbyBusColliders(Vector3 position, float radius)
        {
            List<Collider> result = new List<Collider>();
            for (int i = 0; i < busDestroyedRecoveryColliders.Length; i++)
            {
                Collider c = busDestroyedRecoveryColliders[i];
                if (c != null && c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy)
                    result.Add(c);
            }

            Collider[] nearby = Physics.OverlapSphere(
                position, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < nearby.Length; i++)
            {
                Collider c = nearby[i];
                if (c == null || result.Contains(c)) continue;
                woInfo owner = c.GetComponentInParent<woInfo>();
                if (owner != null && IsBus(owner))
                    result.Add(c);
            }
            return result;
        }

        private static Vector3 ClosestPointOnBusCollider(Collider collider, Vector3 position)
        {
            MeshCollider meshCollider = collider as MeshCollider;
            if (meshCollider != null && !meshCollider.convex)
                return collider.bounds.ClosestPoint(position);
            return collider.ClosestPoint(position);
        }

        // Horizontal distance from 'position' to the nearest bus collider (large when none) and the
        // horizontal direction pointing directly away from it.
        private float GetBusClearance(Vector3 position, out Vector3 away)
        {
            away = busDestroyedRecoveryDirection;
            away.y = 0f;
            float best = float.MaxValue;
            Vector3 bestClosest = position;
            Bounds all = new Bounds(position, Vector3.zero);
            bool any = false;

            List<Collider> colliders = CollectNearbyBusColliders(position, 8f);
            for (int i = 0; i < colliders.Count; i++)
            {
                Collider c = colliders[i];
                Bounds b = c.bounds;
                if (b.max.y < position.y - 0.3f || b.min.y > position.y + 2.5f) continue;

                Vector3 closest = ClosestPointOnBusCollider(c, position);
                Vector3 delta = position - closest;
                delta.y = 0f;
                float distance = delta.magnitude;
                if (!any) { all = b; any = true; } else all.Encapsulate(b);
                if (distance < best)
                {
                    best = distance;
                    bestClosest = closest;
                }
            }

            if (!any) return float.MaxValue;

            Vector3 fromSurface = position - bestClosest;
            fromSurface.y = 0f;
            if (fromSurface.sqrMagnitude > 0.0004f)
            {
                away = fromSurface.normalized;
            }
            else
            {
                // Inside (or exactly on) a collider: push out from the bus centre.
                Vector3 fromCenter = position - all.center;
                fromCenter.y = 0f;
                if (fromCenter.sqrMagnitude > 0.001f) away = fromCenter.normalized;
            }
            if (away.sqrMagnitude <= 0.001f) away = Vector3.forward;
            away.Normalize();
            return best;
        }

        private bool IsNearBusCollider(Vector3 point, float margin)
        {
            Collider[] hits = Physics.OverlapSphere(
                point + Vector3.up * 0.9f, margin, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i];
                if (c == null) continue;
                if (me != null && (c.transform == me.transform || c.transform.IsChildOf(me.transform)))
                    continue;
                woInfo owner = c.GetComponentInParent<woInfo>();
                if (owner != null && IsBus(owner)) return true;
            }
            for (int i = 0; i < busDestroyedRecoveryColliders.Length; i++)
            {
                Collider c = busDestroyedRecoveryColliders[i];
                if (c == null || !c.enabled || c.isTrigger || !c.gameObject.activeInHierarchy) continue;
                Vector3 closest = ClosestPointOnBusCollider(c, point + Vector3.up * 0.9f);
                if ((closest - (point + Vector3.up * 0.9f)).sqrMagnitude < margin * margin) return true;
            }
            return false;
        }

        // Picks the escape direction by measuring how far the character can walk in each of 24 directions
        // before touching ANY bus (the destroyed one, or another bus standing behind/next to the character).
        // The direction with the longest free run wins; "away from the nearest bus" is only a weak tie-break,
        // because with a second bus behind the character it would point straight into that bus.
        private bool TryPickBusEscapeDestination(Vector3 position, Vector3 away, int attempt)
        {
            Vector3 origin = position + Vector3.up * 0.6f;
            const float maxRun = 8f;
            float bestScore = float.MinValue;
            float bestRun = 0f;
            Vector3 bestDirection = Vector3.zero;

            for (int i = 0; i < 24; i++)
            {
                Vector3 direction = Quaternion.AngleAxis(i * 15f, Vector3.up) * Vector3.forward;
                direction.y = 0f;
                direction.Normalize();

                bool alreadyFailed = false;
                for (int f = 0; f < busEscapeFailedDirections.Count; f++)
                {
                    if (Vector3.Dot(direction, busEscapeFailedDirections[f]) > 0.85f)
                    {
                        alreadyFailed = true;
                        break;
                    }
                }
                if (alreadyFailed) continue;

                float run = 0f;
                for (float t = 0.5f; t <= maxRun; t += 0.5f)
                {
                    if (IsNearBusCollider(position + direction * t, 0.15f)) break;
                    run = t;
                }

                RaycastHit obstacleHit;
                if (run > 0f &&
                    TryGetFallbackObstacle(origin, direction, run, true, true, out obstacleHit))
                {
                    run = Mathf.Max(0f, obstacleHit.distance - 0.3f);
                }

                float score = run + 0.75f * Vector3.Dot(direction, away);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRun = run;
                    bestDirection = direction;
                }
            }

            if (bestDirection.sqrMagnitude <= 0.001f || bestRun < 1.0f)
            {
                // Boxed in (or every direction already failed): hop straight away from the nearest bus.
                busEscapeFailedDirections.Clear();
                Vector3 forced = position + away * 4.5f;
                forced.y = GroundYAt(forced, position.y);
                busEscapeDestination = forced;
                busEscapeDirection = away;
                WriteStatusLog("BUS RECOVERY boxed in; forced hop away attempt=" + attempt);
                return true;
            }

            float travel = Mathf.Min(bestRun, 6f);
            Vector3 destination = position + bestDirection * travel;
            NavMeshHit navHit;
            if (NavMesh.SamplePosition(destination, out navHit, 1.5f, NavMesh.AllAreas) &&
                !IsNearBusCollider(navHit.position, 0.3f))
            {
                destination = navHit.position;
            }
            else
            {
                destination.y = GroundYAt(destination, position.y);
            }

            busEscapeDestination = destination;
            busEscapeDirection = bestDirection;
            WriteStatusLog("BUS RECOVERY escaping along free run=" + bestRun.ToString("F1") +
                " direction=(" + bestDirection.x.ToString("F2") + "," + bestDirection.z.ToString("F2") +
                ") attempt=" + attempt);
            return true;
        }

        private void PerformBusEscapeStep()
        {
            Vector3 oldPosition = me.transform.position;
            Vector3 toDestination = busEscapeDestination - oldPosition;
            toDestination.y = 0f;
            float remaining = toDestination.magnitude;
            if (remaining <= 0.15f)
            {
                busEscapeDestinationValid = false;
                return;
            }

            float stepDistance = Mathf.Min(moveSpeed * moveSendInterval, remaining);
            Vector3 newPosition = oldPosition + toDestination.normalized * stepDistance;
            newPosition.y = GroundYAt(newPosition, oldPosition.y);

            NavMeshAgent agent = nativeNavAgent != null ? nativeNavAgent : navigationAgent;
            bool warped = false;
            if (agent != null && agent.enabled && agent.gameObject == me.gameObject && agent.isOnNavMesh)
                warped = agent.Warp(newPosition);
            if (!warped) me.transform.position = newPosition;
            uc.SendMove(newPosition.x, newPosition.y, newPosition.z);

            lastMovementProgressPosition = me.transform.position;
            lastMovementProgressTime = Time.time;

            // If the position did not change (something pushed us back), pick a new destination next tick.
            Vector3 moved = me.transform.position - oldPosition;
            moved.y = 0f;
            if (moved.magnitude < stepDistance * 0.25f)
            {
                busEscapeDestinationValid = false;
                if (busEscapeDirection.sqrMagnitude > 0.001f)
                    busEscapeFailedDirections.Add(busEscapeDirection);
            }
        }

        private void PerformStuckRecoveryStep()
        {
            Vector3 origin = me.transform.position + Vector3.up * 0.6f;
            float stepDistance = Mathf.Min(moveSpeed * moveSendInterval, stuckRecoveryRemaining);
            if (TryGetFallbackObstacle(
                origin,
                stuckRecoveryDirection,
                stepDistance + 0.25f,
                stuckRecoveryIgnoresLivingNpcs,
                stuckRecoveryIgnoresTarget,
                out RaycastHit hit))
            {
                Plugin.Log.LogDebug("[diag] stuck recovery step blocked WID=" + (target != null ? target.WID : -1) +
                    " collider='" + hit.collider.name + "' remaining=" + stuckRecoveryRemaining.ToString("F2"));
                stuckRecoveryRemaining = 0f;
                return;
            }

            Vector3 oldPosition = me.transform.position;
            Vector3 newPosition = oldPosition + stuckRecoveryDirection * stepDistance;
            newPosition.y = GroundYAt(newPosition, oldPosition.y);
            me.transform.position = newPosition;
            uc.SendMove(newPosition.x, newPosition.y, newPosition.z);
            Vector3 actualDisplacement = me.transform.position - oldPosition;
            actualDisplacement.y = 0f;
            if (actualDisplacement.magnitude >= 0.25f)
                stuckRecoveryNoDirectionChecks = 0;
            stuckRecoveryRemaining -= stepDistance;
            if (stuckRecoveryRemaining <= 0.01f)
            {
                stuckRecoveryRemaining = 0f;
                lastMovementProgressPosition = me.transform.position;
                lastMovementProgressTime = Time.time;
                Plugin.Log.LogDebug("[diag] stuck recovery step complete WID=" + (target != null ? target.WID : -1) +
                    " newPosition=(" + me.transform.position.x.ToString("F2") + "," +
                    me.transform.position.z.ToString("F2") + ")");
            }
        }

        private bool IsFallbackDirectionBlocked(Vector3 origin, Vector3 direction, float distance, bool ignoreLivingNpcs)
        {
            return IsFallbackDirectionBlocked(origin, direction, distance, ignoreLivingNpcs, true);
        }

        private bool IsFallbackDirectionBlocked(
            Vector3 origin,
            Vector3 direction,
            float distance,
            bool ignoreLivingNpcs,
            bool ignoreCurrentTarget)
        {
            return TryGetFallbackObstacle(
                origin, direction, distance, ignoreLivingNpcs, ignoreCurrentTarget, out _);
        }

        private bool TryGetFallbackObstacle(Vector3 origin, Vector3 direction, float distance, out RaycastHit nearestHit)
        {
            return TryGetFallbackObstacle(origin, direction, distance, false, true, out nearestHit);
        }

        private bool TryGetFallbackObstacle(
            Vector3 origin,
            Vector3 direction,
            float distance,
            bool ignoreLivingNpcs,
            out RaycastHit nearestHit)
        {
            return TryGetFallbackObstacle(
                origin, direction, distance, ignoreLivingNpcs, true, out nearestHit);
        }

        private bool TryGetFallbackObstacle(
            Vector3 origin,
            Vector3 direction,
            float distance,
            bool ignoreLivingNpcs,
            bool ignoreCurrentTarget,
            out RaycastHit nearestHit)
        {
            nearestHit = default(RaycastHit);
            float nearestDistance = float.MaxValue;
            Vector3[] probeOrigins =
            {
                origin,
                origin + Vector3.up * 0.55f
            };
            foreach (Vector3 probeOrigin in probeOrigins)
            {
                int hitCount = Physics.SphereCastNonAlloc(
                    probeOrigin,
                    0.35f,
                    direction,
                    obstacleHits,
                    distance,
                    Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                for (int hitIndex = 0; hitIndex < hitCount; hitIndex++)
                {
                    RaycastHit hit = obstacleHits[hitIndex];
                    ConsiderFallbackObstacleHit(
                        hit, direction, ignoreLivingNpcs, ignoreCurrentTarget,
                        ref nearestDistance, ref nearestHit);
                }
            }

            Vector3 lowProbeOrigin = origin - Vector3.up * 0.48f;
            int lowHitCount = Physics.RaycastNonAlloc(
                lowProbeOrigin,
                direction,
                obstacleHits,
                distance,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            for (int hitIndex = 0; hitIndex < lowHitCount; hitIndex++)
            {
                ConsiderFallbackObstacleHit(
                    obstacleHits[hitIndex],
                    direction,
                    ignoreLivingNpcs,
                    ignoreCurrentTarget,
                    ref nearestDistance,
                    ref nearestHit);
            }

            return nearestDistance < float.MaxValue;
        }

        private void ConsiderFallbackObstacleHit(
            RaycastHit hit,
            Vector3 direction,
            bool ignoreLivingNpcs,
            bool ignoreCurrentTarget,
            ref float nearestDistance,
            ref RaycastHit nearestHit)
        {
            if (hit.collider == null) return;

            Transform hitTransform = hit.collider.transform;
            if (me != null && (hitTransform == me.transform ||
                hitTransform.IsChildOf(me.transform) ||
                me.transform.IsChildOf(hitTransform)))
            {
                return;
            }

            if (ignoreCurrentTarget && target != null && (hitTransform == target.transform ||
                hitTransform.IsChildOf(target.transform) ||
                target.transform.IsChildOf(hitTransform)))
            {
                return;
            }

            if (hitTransform.GetComponentInParent<woInfo>() == null && IsClimbableStepHit(hit, direction))
                return;

            woInfo hitNpc = hitTransform.GetComponentInParent<woInfo>();
            bool busObstacle = focusMode == TargetFocusMode.BusOnly &&
                hitNpc != null && IsBus(hitNpc) &&
                !(target != null && ReferenceEquals(hitNpc, target));
            if (!busObstacle)
            {
                if (hitNpc != null &&
                    (ignoredTargetWids.Contains(hitNpc.WID) ||
                        IsNpcDeadOrInactive(hitNpc)))
                {
                    return;
                }
                if (ignoreLivingNpcs && hitNpc != null) return;
            }

            if (hit.distance <= 0.01f && Vector3.Dot(direction, hit.normal) > 0.1f)
                return;

            if (hit.distance < nearestDistance)
            {
                nearestDistance = hit.distance;
                nearestHit = hit;
            }
        }

        private bool TryBuildFallbackPath(Vector3 startPosition, Vector3 targetPosition, out Vector3[] bestCorners)
        {
            bestCorners = null;
            float bestPathLength = float.MaxValue;
            float candidateRadius = attackRange * 0.7f;
            float sampleRadius = Mathf.Max(0.5f, attackRange * 0.5f);
            Vector3 sampledStart = startPosition;

            if (NavMesh.SamplePosition(startPosition, out NavMeshHit startHit, 2f, NavMesh.AllAreas))
                sampledStart = startHit.position;

            for (int i = 0; i < 9; i++)
            {
                Vector3 candidate = targetPosition;
                if (i > 0)
                {
                    float angle = (i - 1) * (Mathf.PI / 4f);
                    candidate += new Vector3(Mathf.Cos(angle) * candidateRadius, 0f, Mathf.Sin(angle) * candidateRadius);
                }

                if (!NavMesh.SamplePosition(candidate, out NavMeshHit targetHit, sampleRadius, NavMesh.AllAreas) ||
                    HorizontalDistance(targetHit.position, targetPosition) > attackRange)
                {
                    continue;
                }

                var path = new NavMeshPath();
                if (!NavMesh.CalculatePath(sampledStart, targetHit.position, NavMesh.AllAreas, path) ||
                    path.status != NavMeshPathStatus.PathComplete ||
                    path.corners == null ||
                    path.corners.Length == 0)
                {
                    continue;
                }

                float pathLength = 0f;
                for (int corner = 1; corner < path.corners.Length; corner++)
                    pathLength += Vector3.Distance(path.corners[corner - 1], path.corners[corner]);

                if (pathLength < bestPathLength)
                {
                    bestPathLength = pathLength;
                    bestCorners = path.corners;
                }
            }

            return bestCorners != null;
        }

        private void ReleaseTarget(string reason, bool ignoreTarget)
        {
            if (target != null)
            {
                if (ignoreTarget) ignoredTargetWids.Add(target.WID);
                WriteStatusLog("STOP FOLLOWING " + DescribeTarget(target) +
                    "; reason=" + reason + "; ignored=" + ignoreTarget);
                Plugin.Log.LogDebug("[diag] releasing target WID=" + target.WID + " HP=" + target.ZdrowieP + " reason=" + reason + " ignored=" + ignoreTarget);
            }
            StopNavigation();
            target = null;
            trackedTarget = null;
            trackedTargetUiHealthInitialized = false;
            fallbackPathTargetWid = -1;
            nativeMoveDestinationValid = false;
            ResetNativeMoveCommand();
            ResetStuckProgressTracking();
            stuckRecoveryRemaining = 0f;
            nextScan = Time.time;
        }

        private void ReleaseDestroyedBusTarget(string reason)
        {
            woInfo destroyedBus = target;
            if (destroyedBus == null) return;

            RecordPoliceKill(destroyedBus);
            Bounds busBounds;
            Vector3 busCenter = TryGetBusBodyBounds(destroyedBus, out busBounds)
                ? busBounds.center
                : destroyedBus.transform.position;
            Vector3 escapeDirection = me.transform.position - busCenter;
            escapeDirection.y = 0f;
            if (escapeDirection.sqrMagnitude <= 0.001f)
            {
                escapeDirection = destroyedBus.transform.forward;
                escapeDirection.y = 0f;
            }
            if (escapeDirection.sqrMagnitude <= 0.001f)
                escapeDirection = Vector3.forward;

            int destroyedBusWID = destroyedBus.WID;
            Vector3 recoveryStartPosition = me.transform.position;
            Collider[] destroyedBusColliders = destroyedBus.GetComponentsInChildren<Collider>();
            MarkBusDestroyed(destroyedBus);
            Plugin.Log.LogDebug("[diag] bus destroyed or inactive WID=" + destroyedBusWID +
                " HP=" + destroyedBus.ZdrowieP + " UIhp=" + GetUiHealth(destroyedBus) +
                " focus=" + GetFocusModeName() + "; releasing target");
            ReleaseTarget(reason, true);

            if (focusMode != TargetFocusMode.BusOnly) return;

            busDestroyedRecoveryPending = true;
            busDestroyedRecoveryColliders = destroyedBusColliders != null ? destroyedBusColliders : new Collider[0];
            busEscapeDestinationValid = false;
            busEscapeFailedDirections.Clear();
            busDestroyedRecoveryDeadline = Time.time + BusEscapeTimeoutSeconds;
            busDestroyedRecoveryDirection = escapeDirection.normalized;
            busDestroyedRecoveryStartPosition = recoveryStartPosition;
            busDestroyedRecoveryAttempts = 0;
            nextBusDestroyedRecoveryAttempt = Time.time;
            stuckRecoveryRemaining = 0f;
            WriteStatusLog("BUS RECOVERY escaping the destroyed bus");
        }

        private void StopNavigation()
        {
            if (nativeNavMove != null &&
                nativeNavMove.isActiveAndEnabled &&
                nativeNavAgent != null &&
                nativeNavAgent.enabled &&
                nativeNavAgent.isOnNavMesh)
                nativeNavMove.MoveToPosition(nativeNavMove.transform.position);

            if (navigationAgent != null && navigationAgent.enabled && navigationAgent.isOnNavMesh)
            {
                navigationAgent.isStopped = true;
                navigationAgent.ResetPath();
            }
        }

        private void TryUseSpell(int spellIndex)
        {
            if (IsTrackedTargetDeadOrInactive(target))
            {
                Plugin.Log.LogDebug("[diag] spell skipped because target is dead or inactive: Atak" + spellIndex);
                return;
            }

            GUIGameController gameGui = GUIGameController.getInstance();
            if (gameGui == null)
            {
                Plugin.Log.LogDebug("[diag] spell unavailable: game controller is not ready; Atak" + spellIndex);
                return;
            }

            string spellId = "Atak" + spellIndex;
            if (!gameGui.AtakIsAvailable(spellId))
            {
                Plugin.Log.LogDebug("[diag] spell skipped: " + spellId + " is on cooldown or unavailable");
                return;
            }

            uc.SendAtack((short)target.WID, (short)spellIndex);
            Plugin.Log.LogDebug("[diag] sent spell " + spellId + " to WID=" + target.WID);
        }

        private static bool IsNpcDeadOrInactive(woInfo candidate)
        {
            if (candidate == null ||
                candidate.gameObject == null ||
                !candidate.gameObject.activeInHierarchy ||
                candidate.ZdrowieP <= 0)
            {
                return true;
            }

            return candidate.UI != null &&
                (!candidate.UI.isLife || candidate.UI.getZdrowie() <= 0f);
        }

        private bool IsTrackedTargetDeadOrInactive(woInfo candidate)
        {
            return IsNpcDeadOrInactive(candidate) ||
                (candidate == trackedTarget &&
                    trackedTargetUiHealthInitialized &&
                    candidate.UI != null &&
                    !candidate.UI.isLife);
        }

        private static string GetUiHealth(woInfo candidate)
        {
            if (candidate == null || candidate.UI == null) return "n/a";
            return candidate.UI.getZdrowie().ToString("F2");
        }

        private bool ObserveTargetDamageProgress()
        {
            if (target == null) return false;

            float serverHealth = target.ZdrowieP;
            float uiHealth = target.UI != null ? target.UI.getZdrowie() : float.NaN;
            if (!targetHealthSnapshotInitialized || progressTargetWID != target.WID)
            {
                progressTargetWID = target.WID;
                lastObservedTargetServerHealth = serverHealth;
                lastObservedTargetUiHealth = uiHealth;
                targetHealthSnapshotInitialized = true;
                return false;
            }

            bool serverHealthDecreased = serverHealth < lastObservedTargetServerHealth;
            bool uiHealthDecreased = !float.IsNaN(uiHealth) &&
                !float.IsNaN(lastObservedTargetUiHealth) &&
                uiHealth < lastObservedTargetUiHealth;
            lastObservedTargetServerHealth = serverHealth;
            lastObservedTargetUiHealth = uiHealth;
            return serverHealthDecreased || uiHealthDecreased;
        }

        private bool ObservePlayerDamage()
        {
            int playerHealth = me.ZdrowieP;
            if (!playerHealthSnapshotInitialized || playerHealthSnapshotWID != me.WID)
            {
                playerHealthSnapshotWID = me.WID;
                lastObservedPlayerHealth = playerHealth;
                playerHealthSnapshotInitialized = true;
                return false;
            }

            bool healthDecreased = playerHealth < lastObservedPlayerHealth;
            lastObservedPlayerHealth = playerHealth;
            return healthDecreased;
        }

        private void RetaliateAgainstNearestFocusedTarget()
        {
            woInfo retaliatoryTarget = null;
            try
            {
                int excludedTargetWID = target != null ? target.WID : int.MinValue;
                retaliatoryTarget = FindNearestFocusedTarget(excludedTargetWID);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[diag] retaliation target scan failed: " + ex);
                return;
            }

            if (retaliatoryTarget == null)
            {
                Plugin.Log.LogDebug("[diag] player health decreased; no other living target matched focus=" +
                    GetFocusModeName() + " for retaliation");
                return;
            }

            Plugin.Log.LogDebug("[diag] player health decreased; retaliating against nearest other focus target " +
                DescribeTarget(retaliatoryTarget) +
                " (attacker identity is not available in the synchronized NPC data)");
            SetTarget(retaliatoryTarget);
            nextRetargetScan = Time.time + 5f;
            noTargetSince = -1f;
            searchDirection = Vector3.zero;
            searchOriginInitialized = false;
        }

        private void SetTarget(woInfo newTarget)
        {
            target = newTarget;
            trackedTarget = newTarget;
            trackedTargetUiHealthInitialized = newTarget.UI != null && newTarget.UI.isLife;
            spellAttackTimerStarted = false;
            fallbackPathTargetWid = -1;
            nativeMoveDestinationValid = false;
            ResetNativeMoveCommand();
            stuckRecoveryRemaining = 0f;
            lastMovementProgressPosition = me.transform.position;
            lastMovementProgressTime = Time.time;
            ResetStuckProgressTracking();
        }

        private void ResetStuckProgressTracking()
        {
            progressTargetWID = int.MinValue;
            targetHealthSnapshotInitialized = false;
            extendedRecoveryAttempted = false;
            usingLocalPlan = false;
            bestPlanRemaining = float.MaxValue;
            lastPlanRemaining = float.MaxValue;
        }

        private void SelectClickedTarget()
        {
            if (!Input.GetMouseButtonDown(0)) return;

            Camera mainCamera = Camera.main;
            if (mainCamera == null)
            {
                Plugin.Log.LogDebug("[diag] manual target selection unavailable: MainCamera not found");
                return;
            }

            Ray clickRay = mainCamera.ScreenPointToRay(Input.mousePosition);
            int hitCount = Physics.RaycastNonAlloc(
                clickRay,
                targetClickHits,
                500f,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            int nearestHitIndex = -1;
            float nearestHitDistance = float.MaxValue;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = targetClickHits[i];
                if (hit.collider == null) continue;

                Transform hitTransform = hit.collider.transform;
                if (me != null && (hitTransform == me.transform ||
                    hitTransform.IsChildOf(me.transform) ||
                    me.transform.IsChildOf(hitTransform)))
                {
                    continue;
                }

                if (hit.distance < nearestHitDistance)
                {
                    nearestHitDistance = hit.distance;
                    nearestHitIndex = i;
                }
            }

            if (nearestHitIndex < 0) return;

            woInfo clickedNpc = targetClickHits[nearestHitIndex].collider
                .GetComponentInParent<woInfo>();
            if (clickedNpc == null) return;

            bool matchesFocus = MatchesFocus(clickedNpc);
            bool supportedType = IsTargetTypeSupported(clickedNpc);
            bool deadOrInactive = IsNpcDeadOrInactive(clickedNpc);
            string nick = clickedNpc.UI != null ? clickedNpc.UI.nick : "<none>";
            WriteStatusLog("NPC INSPECT clicked WID=" + clickedNpc.WID +
                " class='" + (clickedNpc.Klasa ?? "<null>") +
                "' object='" + clickedNpc.name +
                "' nick='" + (nick ?? "<null>") +
                "' Type=" + clickedNpc.Type +
                " UID=" + clickedNpc.UID +
                " HP=" + clickedNpc.ZdrowieP +
                " UIhp=" + GetUiHealth(clickedNpc) +
                " active=" + clickedNpc.gameObject.activeInHierarchy +
                " pooled=" + clickedNpc.isPooled +
                " matchesFocus=" + matchesFocus +
                " supportedType=" + supportedType +
                " alive=" + !deadOrInactive);

            if (!matchesFocus ||
                !supportedType ||
                clickedNpc.UID != 0 ||
                deadOrInactive)
            {
                Plugin.Log.LogDebug("[diag] manual click did not select a living target for focus=" +
                    GetFocusModeName() + " WID=" +
                    clickedNpc.WID + " class='" + clickedNpc.Klasa + "' type=" +
                    clickedNpc.Type + " UID=" + clickedNpc.UID +
                    " HP=" + clickedNpc.ZdrowieP +
                    " active=" + clickedNpc.gameObject.activeInHierarchy);
                return;
            }

            woInfo registeredNpc = Spawner.getWO(clickedNpc.WID);
            if (!ReferenceEquals(registeredNpc, clickedNpc))
            {
                Plugin.Log.LogDebug("[diag] clicked target WID=" + clickedNpc.WID +
                    " is not in Spawner's server registry; cannot safely attack it");
                return;
            }

            if (target == clickedNpc)
            {
                Plugin.Log.LogDebug("[diag] clicked target is already active WID=" +
                    clickedNpc.WID);
                return;
            }

            if (target != null)
                ReleaseTarget("manual click selected target WID=" + clickedNpc.WID, false);

            ignoredTargetWids.Remove(clickedNpc.WID);
            target = clickedNpc;
            trackedTarget = clickedNpc;
            trackedTargetUiHealthInitialized = clickedNpc.UI != null && clickedNpc.UI.isLife;
            lastMovementProgressPosition = me.transform.position;
            lastMovementProgressTime = Time.time;
            spellAttackTimerStarted = false;
            fallbackPathTargetWid = -1;
            nativeMoveDestinationValid = false;
            ResetNativeMoveCommand();
            nextPathUpdate = 0f;
            noTargetSince = -1f;
            searchDirection = Vector3.zero;
            searchOriginInitialized = false;
            ResetStuckProgressTracking();

            WriteStatusLog("MANUAL TARGET SELECTED " + DescribeTarget(clickedNpc) +
                " dist=" + HorizontalDistance(me.transform.position, clickedNpc.transform.position).ToString("F1") +
                "; bot will chase and attack until defeated");
        }

        private woInfo FindNearestFocusedTarget(int excludedWID = int.MinValue)
        {
            woInfo best = null;
            float bestDistSqr = float.MaxValue;
            Vector3 myPos = me.transform.position;
            int considered = 0;
            int filtered_by_type = 0;
            int filtered_by_uid = 0;
            int filtered_by_hp = 0;
            int filtered_by_bus_cooldown = 0;
            int filtered_by_ignored = 0;
            int filtered_by_focus = 0;
            int active_positive_hp_pooled_flag = 0;
            int eligible = 0;
            var focusRoster = new List<string>();

            woInfo[] all = GetServerRegisteredObjects();
            foreach (var w in all)
            {
                if (w == null) continue;
                if (w.WID == me.WID) continue;
            if (w.WID == excludedWID) continue;
            considered++;
                string className = string.IsNullOrEmpty(w.Klasa) ? "<empty>" : w.Klasa.Trim();
                string discoveryKey = className + "|Type=" + w.Type;
                if (discoveredClasses.Add(discoveryKey))
                {
                    Plugin.Log.LogDebug("[diag] woInfo observed Klasa='" + className + "' nick='" +
                        (w.UI != null ? w.UI.nick : "<none>") + "' Type=" + w.Type +
                        " UID=" + w.UID + " HP=" + w.ZdrowieP +
                        " active=" + w.gameObject.activeInHierarchy + " pooled=" + w.isPooled +
                        " UIhp=" + GetUiHealth(w) + " WID=" + w.WID + " object=" + w.name +
                        (w.Type == 3 ? " mapItem=" + DescribeMapItem(w) : ""));
                }
                if (MatchesFocus(w))
                {
                    focusRoster.Add("WID=" + w.WID +
                        ",class=" + className +
                        ",type=" + w.Type +
                        ",uid=" + w.UID +
                        ",hp=" + w.ZdrowieP +
                        ",uihp=" + GetUiHealth(w) +
                        ",uiAlive=" + (w.UI != null ? w.UI.isLife.ToString() : "n/a") +
                        ",active=" + w.gameObject.activeInHierarchy +
                        ",dist=" + HorizontalDistance(myPos, w.transform.position).ToString("F1") +
                        ",pos=(" + w.transform.position.x.ToString("F1") + "," +
                            w.transform.position.y.ToString("F1") + "," +
                            w.transform.position.z.ToString("F1") + ")" +
                        ",nick='" + (w.UI != null ? w.UI.nick : "") + "'");
                }
                if (!IsTargetTypeSupported(w)) { filtered_by_type++; continue; }
                if (w.UID != 0) { filtered_by_uid++; continue; }
                bool deadOrInactive = IsNpcDeadOrInactive(w);
                if (focusMode == TargetFocusMode.BusOnly && IsBus(w))
                {
                    KnownBusLocation busLocation = RecordKnownBusLocation(w);
                    if (deadOrInactive)
                    {
                        MarkBusDestroyed(w, busLocation);
                    }
                    else if (IsBusCooldownActive(busLocation))
                    {
                        filtered_by_bus_cooldown++;
                        continue;
                    }
                }
                if (deadOrInactive) { filtered_by_hp++; continue; }
                if (ignoredTargetWids.Remove(w.WID))
                {
                    Plugin.Log.LogDebug("[diag] reconsidering living NPC whose WID was previously ignored WID=" +
                        w.WID + " Klasa=" + w.Klasa);
                }
                if (w.isPooled) active_positive_hp_pooled_flag++;

                if (!MatchesFocus(w)) { filtered_by_focus++; continue; }
                eligible++;

                Vector3 offset = w.transform.position - myPos;
                offset.y = 0f;
                float distSqr = offset.sqrMagnitude;
                if (distSqr < bestDistSqr) { bestDistSqr = distSqr; best = w; }
            }
            string nearest = best == null
                ? "none"
                : "WID=" + best.WID + " Klasa=" + best.Klasa +
                    " nick=" + (best.UI != null ? best.UI.nick : "<none>") +
                    " dist=" + Mathf.Sqrt(bestDistSqr).ToString("F2");
            Plugin.Log.LogDebug("[diag] scan summary focus=" + GetFocusModeName() +
                " all=" + all.Length + " considered=" + considered + " eligible=" + eligible +
                " nearest=" + nearest + " filtered[type=" + filtered_by_type +
                ",uid=" + filtered_by_uid + ",hp=" + filtered_by_hp +
                ",busRespawn=" + filtered_by_bus_cooldown +
                ",ignored=" + filtered_by_ignored + ",focus=" + filtered_by_focus +
                "] activePositiveHpPooledFlag=" + active_positive_hp_pooled_flag);
            if (focusMode == TargetFocusMode.BusOnly)
                LogBusCoordinateRosterIfNeeded();
            if (Time.time >= nextFocusRosterDiag)
            {
                nextFocusRosterDiag = Time.time + 5f;
                Plugin.Log.LogDebug("[diag] server target roster focus=" + GetFocusModeName() +
                    " count=" + focusRoster.Count +
                    " entries=[" + string.Join("; ", focusRoster.ToArray()) + "]");
            }
            return best;
        }

        private woInfo[] GetServerRegisteredObjects()
        {
            if (spawner == null)
                throw new InvalidOperationException("Spawner is unavailable; cannot read server NPC registry.");
            if (ReferenceEquals(ServerObjectsField, null))
                throw new MissingFieldException(typeof(Spawner).FullName, "WObyWID");

            var registeredObjects = ServerObjectsField.GetValue(spawner) as Dictionary<int, woInfo>;
            if (registeredObjects == null)
                throw new InvalidOperationException("Spawner.WObyWID is not initialized.");

            if (!serverRegistrySourceLogged)
            {
                serverRegistrySourceLogged = true;
                Plugin.Log.LogDebug("[diag] target source=server-synchronized Spawner.WObyWID registry");
            }

            return registeredObjects.Values.ToArray();
        }

        private static bool IsPolice(woInfo candidate)
        {
            return ContainsPolice(candidate.Klasa) || ContainsPolice(candidate.name);
        }

        private static bool IsMotorcycle(woInfo candidate)
        {
            return candidate != null &&
                (ContainsMotorcycle(candidate.Klasa) || ContainsMotorcycle(candidate.name));
        }

        private static bool IsBotSecurity(woInfo candidate)
        {
            return candidate != null &&
                ((candidate.Klasa != null &&
                    candidate.Klasa.IndexOf("BotSecurity_02", StringComparison.OrdinalIgnoreCase) >= 0) ||
                 (candidate.name != null &&
                    candidate.name.IndexOf("BotSecurity_02", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static bool IsF3Zombie(woInfo candidate)
        {
            return candidate != null &&
                (ContainsF3Zombie(candidate.Klasa) || ContainsF3Zombie(candidate.name));
        }

        private static bool ContainsF3Zombie(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;

            return value.IndexOf("ZombiePolice", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("HoolHalloween2026", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("HoolJack", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsBus(woInfo candidate)
        {
            return candidate != null &&
                candidate.Type == 3 &&
                (ContainsBus(candidate.Klasa) ||
                    ContainsBus(candidate.name) ||
                    ContainsBusMapItem(candidate));
        }

        private KnownBusLocation RecordKnownBusLocation(woInfo bus)
        {
            RefreshBusLocationMap();
            string identity = GetBusIdentity(bus);
            if (string.IsNullOrEmpty(identity))
                return null;

            KnownBusLocation location = FindKnownBusLocation(currentBusMapName, identity);
            if (location == null)
            {
                location = new KnownBusLocation
                {
                    MapName = currentBusMapName ?? "unknown",
                    Identity = identity,
                    DisplayName = GetBusDisplayName(bus),
                    Position = bus.transform.position,
                    LastObservedWID = bus.WID
                };
                knownBusLocations.Add(location);
                Plugin.Log.LogDebug("[diag] bus coordinate discovered name='" + location.DisplayName +
                    "' WID=" + bus.WID + " pos=(" +
                    location.Position.x.ToString("F2") + "," +
                    location.Position.y.ToString("F2") + "," +
                    location.Position.z.ToString("F2") + ")");
                SaveBusLocationData();
                return location;
            }

            location.LastObservedWID = bus.WID;
            if (!IsNpcDeadOrInactive(bus) &&
                location.CooldownUntil > 0f &&
                Time.realtimeSinceStartup >= location.CooldownUntil)
            {
                location.CooldownUntil = 0f;
                location.LastDestroyedWID = int.MinValue;
                Plugin.Log.LogDebug("[diag] bus respawn cooldown ended name='" +
                    location.DisplayName + "' WID=" + bus.WID);
                SaveBusLocationData();
            }
            return location;
        }

        private void MarkBusDestroyed(woInfo bus, KnownBusLocation location = null)
        {
            if (bus == null) return;
            if (location == null)
                location = RecordKnownBusLocation(bus);
            if (location == null) return;

            float now = Time.realtimeSinceStartup;
            if (location.LastDestroyedWID == bus.WID || location.CooldownUntil > now)
                return;

            location.LastDestroyedWID = bus.WID;
            location.CooldownUntil = now + BusRespawnCooldownSeconds;
            location.NextCoordinateVisitAt = location.CooldownUntil;
            location.CoordinateVisitStartedAt = 0f;
            Plugin.Log.LogDebug("[diag] bus destroyed name='" + location.DisplayName +
                "' WID=" + bus.WID + " coord=(" +
                location.Position.x.ToString("F2") + "," +
                location.Position.y.ToString("F2") + "," +
                location.Position.z.ToString("F2") +
                "); skipping for 15 minutes before checking its respawn");
            SaveBusLocationData();
        }

        private static bool IsBusCooldownActive(KnownBusLocation location)
        {
            return location != null &&
                Time.realtimeSinceStartup < location.CooldownUntil;
        }

        private KnownBusLocation FindKnownBusLocation(string mapName, string identity)
        {
            foreach (KnownBusLocation location in knownBusLocations)
            {
                if (string.Equals(location.MapName, mapName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(location.Identity, identity, StringComparison.OrdinalIgnoreCase))
                {
                    return location;
                }
            }
            return null;
        }

        private static string GetBusIdentity(woInfo bus)
        {
            if (bus == null) return null;

            string[] values =
            {
                bus.MIT != null ? bus.MIT.content : null,
                bus.Klasa,
                bus.name
            };
            foreach (string identifier in BusIdentifiers)
            {
                string normalizedIdentifier = NormalizeBusIdentifier(identifier);
                foreach (string value in values)
                {
                    if (!string.IsNullOrEmpty(value) &&
                        NormalizeBusIdentifier(value).IndexOf(
                            normalizedIdentifier,
                            StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return normalizedIdentifier.ToLowerInvariant();
                    }
                }
            }

            foreach (string value in values)
            {
                if (ContainsBus(value))
                    return "other:" + NormalizeBusIdentifier(value).ToLowerInvariant();
            }
            return null;
        }

        private static string GetBusDisplayName(woInfo bus)
        {
            string identity = GetBusIdentity(bus);
            return string.IsNullOrEmpty(identity) ? "unknown bus" : identity;
        }

        private void LogBusCoordinateRosterIfNeeded()
        {
            if (Time.realtimeSinceStartup < nextBusCoordinateRosterDiag) return;
            nextBusCoordinateRosterDiag = Time.realtimeSinceStartup + 30f;
            var entries = new List<string>();
            foreach (KnownBusLocation location in knownBusLocations)
            {
                if (!string.Equals(
                    location.MapName,
                    currentBusMapName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                float cooldownRemaining = Mathf.Max(
                    0f,
                    location.CooldownUntil - Time.realtimeSinceStartup);
                entries.Add(location.DisplayName +
                    "=(" + location.Position.x.ToString("F1") + "," +
                    location.Position.y.ToString("F1") + "," +
                    location.Position.z.ToString("F1") + ")" +
                    (cooldownRemaining > 0f
                        ? " respawnIn=" + (cooldownRemaining / 60f).ToString("F1") + "m"
                        : " ready"));
            }
            Plugin.Log.LogDebug("[diag] known bus coordinates count=" + entries.Count +
                " map='" + currentBusMapName + "' entries=[" +
                string.Join("; ", entries.ToArray()) + "]");
        }

        private void RefreshBusLocationMap()
        {
            NJG.NJGMapBase map = NJG.NJGMapBase.instance;
            if (map == null) return;

            string mapName = map.worldName;
            if (IsNullOrWhiteSpaceCompat(mapName))
            {
                Bounds bounds = map.bounds;
                mapName = "bounds:" +
                    bounds.center.x.ToString("F1", CultureInfo.InvariantCulture) + ":" +
                    bounds.center.z.ToString("F1", CultureInfo.InvariantCulture) + ":" +
                    bounds.size.x.ToString("F1", CultureInfo.InvariantCulture) + ":" +
                    bounds.size.z.ToString("F1", CultureInfo.InvariantCulture);
            }
            mapName = mapName.Trim();

            if (!busLocationsConfigLoaded)
            {
                currentBusMapName = mapName;
                LoadBusLocationData();
                busLocationsConfigLoaded = true;
                Plugin.Log.LogDebug("[diag] bus coordinate storage loaded map='" +
                    currentBusMapName + "' locations=" + knownBusLocations.Count);
                return;
            }

            if (!string.Equals(currentBusMapName, mapName, StringComparison.OrdinalIgnoreCase))
            {
                currentBusMapName = mapName;
                Plugin.Log.LogDebug("[diag] bus coordinate storage switched to map='" +
                    currentBusMapName + "'");
            }
        }

        private void LoadBusLocationData()
        {
            if (Plugin.KnownBusLocationsConfig == null)
            {
                Plugin.Log.LogError("[diag] bus coordinate storage config is unavailable; learned coordinates will not persist");
                return;
            }

            string serializedData = Plugin.KnownBusLocationsConfig.Value;
            if (string.IsNullOrEmpty(serializedData)) return;

            string[] records = serializedData.Split(';');
            for (int recordIndex = 0; recordIndex < records.Length; recordIndex++)
            {
                string record = records[recordIndex];
                if (IsNullOrWhiteSpaceCompat(record)) continue;
                string[] fields = record.Split('|');
                if (fields.Length != 8 || fields[0] != "1")
                {
                    Plugin.Log.LogDebug("[diag] skipping malformed saved bus coordinate record index=" +
                        recordIndex);
                    continue;
                }

                try
                {
                    string mapName = DecodeBusConfigField(fields[1]);
                    string identity = DecodeBusConfigField(fields[2]);
                    string displayName = DecodeBusConfigField(fields[3]);
                    if (IsNullOrWhiteSpaceCompat(mapName) ||
                        IsNullOrWhiteSpaceCompat(identity) ||
                        IsNullOrWhiteSpaceCompat(displayName))
                    {
                        throw new FormatException("map name or bus identity is empty");
                    }

                    if (!float.TryParse(fields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                        !float.TryParse(fields[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
                        !float.TryParse(fields[6], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
                        !long.TryParse(fields[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out long cooldownExpiryTicks) ||
                        float.IsNaN(x) || float.IsInfinity(x) ||
                        float.IsNaN(y) || float.IsInfinity(y) ||
                        float.IsNaN(z) || float.IsInfinity(z) ||
                        cooldownExpiryTicks < DateTime.MinValue.Ticks ||
                        cooldownExpiryTicks > DateTime.MaxValue.Ticks)
                    {
                        throw new FormatException("coordinate or cooldown value is invalid");
                    }

                    if (FindKnownBusLocation(mapName, identity) != null)
                    {
                        Plugin.Log.LogDebug("[diag] skipping duplicate saved bus coordinate name='" +
                            displayName + "' map='" + mapName + "'");
                        continue;
                    }

                    float cooldownRemaining = 0f;
                    long nowTicks = DateTime.UtcNow.Ticks;
                    if (cooldownExpiryTicks > nowTicks)
                    {
                        double remainingSeconds =
                            (cooldownExpiryTicks - nowTicks) / (double)TimeSpan.TicksPerSecond;
                        cooldownRemaining = (float)Math.Min(
                            remainingSeconds,
                            BusRespawnCooldownSeconds);
                    }

                    float cooldownUntil = cooldownRemaining > 0f
                        ? Time.realtimeSinceStartup + cooldownRemaining
                        : 0f;
                    knownBusLocations.Add(new KnownBusLocation
                    {
                        MapName = mapName,
                        Identity = identity,
                        DisplayName = displayName,
                        Position = new Vector3(x, y, z),
                        LastObservedWID = int.MinValue,
                        CooldownUntil = cooldownUntil,
                        NextCoordinateVisitAt = cooldownUntil
                    });
                }
                catch (FormatException ex)
                {
                    Plugin.Log.LogDebug("[diag] skipping invalid saved bus coordinate record index=" +
                        recordIndex + " reason=" + ex.Message);
                }
            }
        }

        private void SaveBusLocationData()
        {
            if (!busLocationsConfigLoaded ||
                Plugin.KnownBusLocationsConfig == null ||
                Plugin.Settings == null)
            {
                Plugin.Log.LogDebug("[diag] cannot save learned bus coordinates because config is not initialized");
                return;
            }

            float now = Time.realtimeSinceStartup;
            DateTime utcNow = DateTime.UtcNow;
            var records = new List<string>();
            foreach (KnownBusLocation location in knownBusLocations)
            {
                float remainingCooldown = Mathf.Max(0f, location.CooldownUntil - now);
                long expiryTicks = remainingCooldown > 0f
                    ? utcNow.AddSeconds(remainingCooldown).Ticks
                    : 0L;
                records.Add(string.Join("|", new[]
                {
                    "1",
                    EncodeBusConfigField(location.MapName),
                    EncodeBusConfigField(location.Identity),
                    EncodeBusConfigField(location.DisplayName),
                    location.Position.x.ToString("R", CultureInfo.InvariantCulture),
                    location.Position.y.ToString("R", CultureInfo.InvariantCulture),
                    location.Position.z.ToString("R", CultureInfo.InvariantCulture),
                    expiryTicks.ToString(CultureInfo.InvariantCulture)
                }));
            }

            try
            {
                Plugin.KnownBusLocationsConfig.Value = string.Join(";", records.ToArray());
                Plugin.Settings.Save();
            }
            catch (IOException ex)
            {
                Plugin.Log.LogError("[diag] failed to save persistent bus coordinates: " + ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                Plugin.Log.LogError("[diag] access denied saving persistent bus coordinates: " + ex);
            }
        }

        private static string EncodeBusConfigField(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
        }

        private static string DecodeBusConfigField(string value)
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }

        private static bool IsNullOrWhiteSpaceCompat(string value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            foreach (char character in value)
            {
                if (!char.IsWhiteSpace(character))
                    return false;
            }
            return true;
        }

        private static bool ContainsBusMapItem(woInfo candidate)
        {
            return candidate.MIT != null && ContainsBus(candidate.MIT.content);
        }

        private static string DescribeMapItem(woInfo candidate)
        {
            if (candidate.MIT == null) return "none";

            return "content='" + (candidate.MIT.content ?? "<null>") +
                "' type=" + candidate.MIT.type +
                " showIcon=" + candidate.MIT.showIcon +
                " active=" + candidate.MIT.isActive;
        }

        private bool IsTargetTypeSupported(woInfo candidate)
        {
            if (candidate == null) return false;
            if (candidate.Type == 1 || candidate.Type == 2) return true;
            return focusMode == TargetFocusMode.BusOnly && IsBus(candidate);
        }

        private bool MatchesFocus(woInfo candidate)
        {
            if (candidate == null) return false;

            switch (focusMode)
            {
                case TargetFocusMode.PoliceOnly:
                    return IsPolice(candidate);
                case TargetFocusMode.ZombieOnly:
                    return IsF3Zombie(candidate);
                case TargetFocusMode.PoliceAndMotorcycle:
                    return IsPolice(candidate) || IsMotorcycle(candidate) || IsBotSecurity(candidate);
                case TargetFocusMode.BusOnly:
                    return IsBus(candidate);
                default:
                    throw new InvalidOperationException("Unsupported target focus mode: " + focusMode);
            }
        }

        private string GetFocusModeName()
        {
            switch (focusMode)
            {
                case TargetFocusMode.PoliceOnly:
                    return "Police only";
                case TargetFocusMode.ZombieOnly:
                    return "ZombiePolice + HoolHalloween2026 + HoolJack";
                case TargetFocusMode.PoliceAndMotorcycle:
                    return "Police + Motorcycle + BotSecurity_02";
                case TargetFocusMode.BusOnly:
                    return "Bus only";
                default:
                    throw new InvalidOperationException("Unsupported target focus mode: " + focusMode);
            }
        }

        private void SetFocusMode(TargetFocusMode newFocusMode)
        {
            focusMode = newFocusMode;
            ignoredTargetWids.Clear();
            activeBusStopIdentity = null;
            foreach (KnownBusLocation location in knownBusLocations)
            {
                location.CoordinateVisitStartedAt = 0f;
                location.CoordinateVisitDeadlineAt = 0f;
            }
            activeBusSearchDestination = null;
            busSearchStartedStatusLogged = false;
            ReleaseTarget("focus changed to " + GetFocusModeName(), false);
            noTargetSince = -1f;
            searchDirection = Vector3.zero;
            searchOriginInitialized = false;
            nextScan = Time.time;
            bool enabledByFocus = !botEnabled;
            if (enabledByFocus)
            {
                botEnabled = true;
                nextScan = Time.time;
            }
            WriteStatusLog((enabledByFocus ? "BOT ON; " : string.Empty) +
                "FOCUS=" + GetFocusModeName() + "; selecting nearest matching target");
        }

        private void RecordPoliceKill(woInfo deadTarget)
        {
            if (deadTarget == null || !IsPolice(deadTarget)) return;

            policeKillCount++;
            WriteStatusLog("POLICE KILLED; total=" + policeKillCount +
                " WID=" + deadTarget.WID +
                " elapsedMinutes=" + policeTestTimer.Elapsed.TotalMinutes.ToString("F1"));
        }

        private static string DescribeTarget(woInfo candidate)
        {
            if (candidate == null) return "none";
            string displayName = candidate.UI != null ? candidate.UI.nick : null;
            if (string.IsNullOrEmpty(displayName)) displayName = candidate.Klasa;
            if (string.IsNullOrEmpty(displayName)) displayName = candidate.name;
            return "'" + displayName + "' (WID=" + candidate.WID + ")";
        }

        internal static void WriteStatusLog(string message)
        {
            string line = "[status] " + message;
            Plugin.Log.LogInfo(line);
            Console.WriteLine(line);
        }

        private static bool ContainsPolice(string value)
        {
            return !string.IsNullOrEmpty(value) &&
                value.IndexOf("police", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool ContainsBus(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;

            string normalizedValue = NormalizeBusIdentifier(value);
            if (normalizedValue.IndexOf("bus", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalizedValue.IndexOf("autobus", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            foreach (string identifier in BusIdentifiers)
            {
                if (normalizedValue.IndexOf(identifier, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        private static string NormalizeBusIdentifier(string value)
        {
            string decomposed = value
                .Replace('\u0141', 'L')
                .Replace('\u0142', 'l')
                .Normalize(NormalizationForm.FormD);
            var normalized = new StringBuilder(decomposed.Length);
            foreach (char character in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                    normalized.Append(character);
            }

            return normalized.ToString().Normalize(NormalizationForm.FormC);
        }

        private static bool ContainsMotorcycle(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;

            return value.IndexOf("biker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("motorcycle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("motorbike", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("moto", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("bike", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static float HorizontalDistance(Vector3 first, Vector3 second)
        {
            Vector3 offset = second - first;
            offset.y = 0f;
            return offset.magnitude;
        }

        private void DisableGameMovement(GameObject player)
        {
            TryDisable<AxisPlayerMove>(player);
            TryDisable<AxisMousePlayerMove>(player);
            TryDisable<MobileARPGPlayerMove>(player);
            TryDisable<MobileARPGJoystickPlayerMove>(player);
            TryDisable<MobileAxisMousePlayerMove>(player);
            TryDisable<MobileAxisTurnPlayerMove>(player);
        }

        private void TryDisable<T>(GameObject go) where T : MonoBehaviour
        {
            var c = go.GetComponent<T>();
            if (c != null && c.enabled && !ReferenceEquals(c, playerMove))
            {
                CaptureNativeMovementSpeed(c);
                c.enabled = false;
                disabledMovementComponents.Add(c);
            }
        }

        private void CaptureNativeMovementSpeed(Behaviour movement)
        {
            FieldInfo speedField = movement.GetType().GetField(
                "moveSpeed",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (object.ReferenceEquals(speedField, null)) return;

            object value = speedField.GetValue(movement);
            float speed;
            if (value is float)
            {
                speed = (float)value;
            }
            else if (value is int)
            {
                speed = (int)value;
            }
            else
            {
                Plugin.Log.LogDebug("[diag] cannot use native movement speed from " +
                    movement.GetType().Name + "; moveSpeed type=" + speedField.FieldType.Name);
                return;
            }

            KeepAtLeastNativeMoveSpeed(movement.GetType().Name, speed);
        }

        private void KeepAtLeastNativeMoveSpeed(string componentName, float nativeSpeed)
        {
            if (float.IsNaN(nativeSpeed) || float.IsInfinity(nativeSpeed) || nativeSpeed <= 0f)
            {
                Plugin.Log.LogDebug("[diag] invalid native movement speed from " +
                    componentName + ": " + nativeSpeed);
                return;
            }

            Plugin.Log.LogDebug("[diag] native movement speed detected component=" +
                componentName + " speed=" + nativeSpeed.ToString("F2"));
            if (nativeSpeed <= moveSpeed) return;

            float previousSpeed = moveSpeed;
            moveSpeed = nativeSpeed;
            Plugin.Log.LogDebug("[diag] bot speed raised to native movement speed=" +
                nativeSpeed.ToString("F2") + " (previous=" + previousSpeed.ToString("F2") + ")");
        }

        private static ARPGPlayerMove FindPlayerMove(GameObject player)
        {
            ARPGPlayerMove movement = player.GetComponent<ARPGPlayerMove>();
            return movement != null ? movement : player.GetComponentInChildren<ARPGPlayerMove>();
        }

        private static ARPGPlayerNavMove FindPlayerNavMove(GameObject player)
        {
            ARPGPlayerNavMove movement = player.GetComponent<ARPGPlayerNavMove>();
            return movement != null ? movement : player.GetComponentInChildren<ARPGPlayerNavMove>();
        }

        private void ApplyPlayerMoveSpeed()
        {
            if (playerMove == null || !playerMove.enabled) return;

            if (!ReferenceEquals(speedAdjustedPlayerMove, playerMove))
            {
                RestorePlayerMoveSpeed();
                speedAdjustedPlayerMove = playerMove;
                originalPlayerMoveSpeed = playerMove.moveSpeed;
                originalPlayerMoveSpeedCaptured = true;
                KeepAtLeastNativeMoveSpeed(playerMove.GetType().Name, originalPlayerMoveSpeed);
            }

            int desiredSpeed = Mathf.Max(
                originalPlayerMoveSpeed,
                Mathf.Max(1, Mathf.RoundToInt(moveSpeed)));
            if (playerMove.moveSpeed == desiredSpeed) return;

            playerMove.moveSpeed = desiredSpeed;
            Plugin.Log.LogDebug("[diag] native player movement speed set to " + desiredSpeed +
                " (previous=" + originalPlayerMoveSpeed + ")");
        }

        private void RestorePlayerMoveSpeed()
        {
            if (originalPlayerMoveSpeedCaptured && speedAdjustedPlayerMove != null)
            {
                speedAdjustedPlayerMove.moveSpeed = originalPlayerMoveSpeed;
                Plugin.Log.LogDebug("[diag] native player movement speed restored to " +
                    originalPlayerMoveSpeed);
            }
            speedAdjustedPlayerMove = null;
            originalPlayerMoveSpeedCaptured = false;
        }

        private void IssueNativeMoveCommand(Vector3 destination)
        {
            if (nativeMoveCommandValid &&
                target != null &&
                nativeMoveCommandTargetWid == target.WID &&
                HorizontalDistance(lastNativeMoveCommand, destination) < NativeMoveCommandThreshold)
            {
                return;
            }

            playerMove.MoveToPosition(destination);
            lastNativeMoveCommand = destination;
            nativeMoveCommandTargetWid = target.WID;
            nativeMoveCommandValid = true;
        }

        private void ResetNativeMoveCommand()
        {
            nativeMoveCommandValid = false;
            nativeMoveCommandTargetWid = int.MinValue;
        }

        private void RestoreGameMovement()
        {
            foreach (var component in disabledMovementComponents)
            {
                if (component != null) component.enabled = true;
            }
            disabledMovementComponents.Clear();
            RestorePlayerMoveSpeed();
        }
    }
}