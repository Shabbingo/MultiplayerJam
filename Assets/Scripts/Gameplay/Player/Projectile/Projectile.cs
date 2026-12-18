using System.Collections.Generic;
using System;
using System.Threading.Tasks;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using UnityEngine;

namespace Unity.MP_FPS
{
    public class Projectile : GhostMonoBehaviour, IUpdateServer, IUpdateClient
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            PredictedProjectiles = new List<PredictedProjectileInfo>();
        }

        public static List<PredictedProjectileInfo> PredictedProjectiles = new List<PredictedProjectileInfo>();
        private int _hitLayerMask;
        private int _homingObstructionLayerMask;
        private readonly Collider[] _overlapResults = new Collider[16];
        private readonly RaycastHit[] _castResults = new RaycastHit[16];
        private const float ProjectileRadius = 0.2f;
        private const float BounceSurfaceOffset = 0.025f;
        private const float BounceCollisionGrace = 0.04f;
        private const float HardReconciliationDistance = 2f;
        private const float RemoteBounceCorrectionSeconds = 0.075f;
        private const float OwnedBounceCorrectionSeconds = 0.1f;
        private const string UnpenetrableTag = "Unpenetrable";

        private Vector3 _velocity;
        private bool _motionInitialized;
        private int _bounceCount;
        private float _collisionGraceTimer;

        // Holds the projectile's networked state
        public struct ProjectileData : IComponentData
        {
            [GhostField] public int OwnerNetworkId;
            [GhostField] public uint SpawnTick;
            [GhostField] public uint WeaponID;
            [GhostField] public int PelletIndex;
            [GhostField] public float3 Position;
            [GhostField] public float3 Velocity;
            [GhostField] public byte UsesTrajectory;
            [GhostField] public float3 TrajectoryOrigin;
            [GhostField] public float3 TrajectoryInitialVelocity;
            [GhostField] public float3 TrajectoryAcceleration;
            [GhostField] public uint TrajectoryStartTick;
            [GhostField] public float TrajectoryAgeOffset;
            [GhostField] public float TrajectoryDistanceOffset;
            [GhostField] public float3 TargetPosition;
            [GhostField] public int BounceCount;
            [GhostField] public float Age;
            [GhostField] public uint MotionRevision;
            [GhostField] public float SignedSizeDelta;
            [GhostField] public byte IsHoming;
            [GhostField] public byte HasHomingTarget;
            [GhostField] public byte TracksPlayers;
            [GhostField] public byte TracksAim;
            [GhostField] public float HomingTurnSpeed;
            [GhostField] public byte HasExplosion;
            [GhostField] public float ExplosionRadius;
            [GhostField] public byte AppliesSlow;
            [GhostField] public float SlowPercent;
            [GhostField] public float SlowDuration;
            [GhostField] public float ProjectileSpeed;
            public float ProjectileLifetime;
            [GhostField] public ulong CardParticleStackLow;
            [GhostField] public ulong CardParticleStackHigh;
            [GhostField] public byte CardParticleEmissionPercent;
            [GhostField] public int MaxBounces;
            [GhostField] public float ProjectileScale;
            [GhostField] public byte GrowsOverDistance;
            [GhostField] public float BleedDamagePerSecond;
            [GhostField] public float BleedDuration;
            [GhostField] public float LifeStealPercent;
            [GhostField] public float GrowthPerMetre;
            [GhostField] public float3 DamageFalloff;
            [GhostField] public float BounceVelocityRetention;
            [GhostField] public int WallPenetrations;
            [GhostField] public float WallDamageRetention;
            [GhostField] public float GravityWellPullStrength;
        }

        public class PredictedProjectileInfo
        {
            public GameObject Instance;
            public uint SpawnTick;
            public uint WeaponId;
            public int PelletIndex;
        }

        private void Awake()
        {
            _hitLayerMask = LayerMask.GetMask("ServerPlayer", "Ground", "Default");
            _homingObstructionLayerMask = LayerMask.GetMask("Ground", "Default");
        }

        private void Update()
        {
            if (GhostGameObject == null || !GhostGameObject.IsGhostLinked())
            {
                var weaponData = WeaponManager.Instance.WeaponRegistry.GetWeaponData(_weaponId);
                if (weaponData != null)
                {
                    if (_trajectoryInitialized &&
                        SimulatePredictedTrajectory(weaponData))
                    {
                        return;
                    }
                    SimulateCosmeticProjectile(Time.deltaTime, weaponData);
                }
            }
        }

#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
        private uint _scatterTraceTick;
        private bool _scatterTraceHandoffPending;
        private int _scatterTraceFramesRemaining;
        private Vector3 _scatterTracePreviousPosition;
        private float _scatterTracePreviousAge;

        internal void BeginScatterTrace(uint shotTick, float gravityPull,
            float3 initialVelocity, float3 acceleration)
        {
            _scatterTraceTick = shotTick;
            _scatterTraceHandoffPending = true;
            _scatterTraceFramesRemaining = 12;
            _scatterTracePreviousPosition = transform.position;
            _scatterTracePreviousAge = _localTime;
            Debug.Log($"[ScatterPellet] launch tick={shotTick} frame={Time.frameCount} " +
                $"startTick={shotTick} trajectory={_trajectoryInitialized} " +
                $"gravityPull={gravityPull:F2} origin={transform.position:F3} " +
                $"velocity={initialVelocity} acceleration={acceleration}");
        }

        private void TraceScatterFrame()
        {
            if (_scatterTraceFramesRemaining <= 0)
                return;

            _scatterTraceFramesRemaining--;
            Vector3 position = transform.position;
            bool linked = GhostGameObject != null && GhostGameObject.IsGhostLinked();
            Debug.Log($"[ScatterPellet] tick={_scatterTraceTick} frame={Time.frameCount} " +
                $"linked={linked} trajectory={_trajectoryInitialized} frameMs={Time.unscaledDeltaTime * 1000f:F2} " +
                $"age={_localTime:F5} ageDelta={_localTime - _scatterTracePreviousAge:F5} " +
                $"position={position:F3} movement={(position - _scatterTracePreviousPosition):F3}");
            _scatterTracePreviousPosition = position;
            _scatterTracePreviousAge = _localTime;
        }

        internal void TraceScatterHandoff(Vector3 before, in ProjectileData serverData)
        {
            if (!_scatterTraceHandoffPending)
                return;

            _scatterTraceHandoffPending = false;
            Debug.Log($"[ScatterPellet] handoff tick={_scatterTraceTick} serverSpawnTick={serverData.SpawnTick} " +
                $"frame={Time.frameCount} before={before:F3} after={transform.position:F3} " +
                $"snapshot={serverData.Position:F3} snapshotAge={serverData.Age:F5} " +
                $"serverTrajectory={serverData.UsesTrajectory != 0} serverStartTick={serverData.TrajectoryStartTick} " +
                $"serverOrigin={serverData.TrajectoryOrigin} serverVelocity={serverData.TrajectoryInitialVelocity} " +
                $"serverAcceleration={serverData.TrajectoryAcceleration}");
        }
#endif

        private const float HandLaunchBlendSeconds = 0.08f;
        private const float MaxRemoteHandLaunchAge = 0.18f;
        private Transform _launchVisual;
        private Transform _pendingLaunchHand;
        private PlayerGhost _pendingViewmodelOwner;
        private Task<PlayerGhost.FirstPersonLaunchPose> _firstPersonLaunch;
        private bool _showVisualAfterLaunch;
        private Vector3 _launchVisualRestPosition;
        private Vector3 _launchVisualOffset;
        private float _launchBlendRemaining;
        private Cards.CardParticleStacks? _pendingLaunchParticles;

        private bool HasPendingVisualLaunch => _pendingLaunchHand || _firstPersonLaunch != null;

        private bool PrepareLaunchVisual()
        {
            if (_launchVisual)
                return false;

            _launchVisual = transform.Find("Visuals");
            if (!_launchVisual)
                return false;

            _launchVisualRestPosition = _launchVisual.localPosition;
            return true;
        }

        internal void SetFirstPersonLaunch(Task<PlayerGhost.FirstPersonLaunchPose> launch)
        {
            if (launch == null || !PrepareLaunchVisual())
                return;

            _firstPersonLaunch = launch;
            if (!launch.IsCompleted && _launchVisual.gameObject.activeSelf)
            {
                _showVisualAfterLaunch = true;
                _launchVisual.gameObject.SetActive(false);
            }
        }

        internal void SetLaunchVisualOrigin(Transform hand, PlayerGhost viewmodelOwner = null)
        {
            if (!hand || !PrepareLaunchVisual())
                return;

            _pendingLaunchHand = hand;
            _pendingViewmodelOwner = viewmodelOwner;
        }

        private void LateUpdate()
        {
#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
            TraceScatterFrame();
#endif
            if (!_launchVisual)
                return;

            bool launching = false;
            Vector3 position = default;
            if (_firstPersonLaunch != null)
            {
                if (!_firstPersonLaunch.IsCompleted)
                    return;
                position = _firstPersonLaunch.IsCompletedSuccessfully
                    ? _firstPersonLaunch.Result.ProjectilePosition
                    : transform.TransformPoint(_launchVisualRestPosition);
                _firstPersonLaunch = null;
                launching = true;
            }
            else if (_pendingLaunchHand)
            {
                position = _pendingLaunchHand.position;
                if (_pendingViewmodelOwner)
                    position = _pendingViewmodelOwner.ProjectViewmodelEffectToWorld(position);
                _pendingLaunchHand = null;
                _pendingViewmodelOwner = null;
                launching = true;
            }

            if (launching)
            {
                _launchVisualOffset = position -
                    transform.TransformPoint(_launchVisualRestPosition);
                _launchBlendRemaining = HandLaunchBlendSeconds;
            }

            float weight = _launchBlendRemaining / HandLaunchBlendSeconds;
            _launchVisual.localPosition = _launchVisualRestPosition +
                transform.InverseTransformVector(_launchVisualOffset * weight);
            if (_showVisualAfterLaunch)
            {
                _showVisualAfterLaunch = false;
                _launchVisual.gameObject.SetActive(true);
            }
            if (launching)
                StartDefaultSpellTrace(position);

            if (launching &&
                _launchVisual.TryGetComponent<TrailRenderer>(out var trail) && trail.enabled)
            {
                trail.Clear();
                trail.AddPosition(_launchVisual.position);
                trail.emitting = true;
            }
            if (_pendingLaunchParticles is { } stacks)
            {
                _pendingLaunchParticles = null;
                SetCardParticleTrails(stacks);
            }
            _launchBlendRemaining = Mathf.Max(0f, _launchBlendRemaining - Time.deltaTime);
            if (weight <= 0f)
                _launchVisual = null;
        }

        public void SetWeaponId(uint weaponId)
        {
            _weaponId = weaponId;
            _motionInitialized = false;
        }

        private float _localTime;
        private uint _weaponId;
        private uint _lastServerMotionRevision;
        private bool _loggedServerTrajectoryAcceleration;
        private bool _loggedServerTrajectoryTimingFailure;
        private int _debugPelletIndex = -1;
        private int _debugTrajectorySamplesRemaining;
        private bool _debugServerSamplesInitialized;
        private Vector3 _guidedTarget;
        private bool _hasGuidedTarget;
        private bool _runtimeHoming;
        private float _runtimeHomingTurnSpeed;
        private float _runtimeProjectileSpeed;
        private float _runtimeProjectileScale = 1f;
        private bool _growsOverDistance;
        private int _runtimeMaxBounces;
        private float _distanceTravelled;
        private float _growthPerMetre;
        private float _bounceVelocityRetention = 1f;
        private int _remainingWallPenetrations;
        private float _wallDamageRetention = 0.4f;
        private float3 _runtimeAcceleration;
        private ProjectileTrajectory _trajectory;
        private bool _trajectoryInitialized;
        private uint _predictedTrajectoryStartTick;
        private float _trajectoryAgeOffset;
        private float _trajectoryDistanceOffset;
        private bool _pendingTrajectoryVisualCorrection;
        private Vector3 _trajectoryVisualOffset;
        private float _trajectoryVisualCorrectionRemaining;

        private float CurrentProjectileScale => Mathf.Max(0.1f,
            _runtimeProjectileScale * (_growsOverDistance
                ? 1f + _distanceTravelled * _growthPerMetre
                : 1f));

        private float CurrentCollisionRadius => GetCollisionRadius(CurrentProjectileScale);

        internal static float GetCollisionRadius(float projectileScale) =>
            ProjectileRadius * Mathf.Max(0.1f, projectileScale);

        public void SetGuidedTarget(Vector3 targetPosition, bool isActive = true)
        {
            _guidedTarget = targetPosition;
            _hasGuidedTarget = isActive;
        }

        public void SetDebugPelletIndex(int pelletIndex)
        {
            _debugPelletIndex = pelletIndex;
        }

        public void SetRuntimeMotion(bool isHoming, float homingTurnSpeed)
        {
            _runtimeHoming = isHoming;
            _runtimeHomingTurnSpeed = Mathf.Max(0f, homingTurnSpeed);
        }

        public void SetRuntimeProjectileProperties(float speed, float scale,
            bool growsOverDistance, int maxBounces, float growthPerMetre,
            float bounceVelocityRetention, int wallPenetrations = 0,
            float wallDamageRetention = 0.4f,
            float3 trajectoryAcceleration = default)
        {
            _runtimeProjectileSpeed = Mathf.Max(0f, speed);
            _runtimeProjectileScale = Mathf.Max(0.1f, scale);
            _growsOverDistance = growsOverDistance;
            _runtimeMaxBounces = Mathf.Max(0, maxBounces);
            _growthPerMetre = Mathf.Max(0f, growthPerMetre);
            _bounceVelocityRetention = Mathf.Clamp01(bounceVelocityRetention);
            _remainingWallPenetrations = Mathf.Max(0, wallPenetrations);
            _wallDamageRetention = Mathf.Clamp01(wallDamageRetention);
            _runtimeAcceleration = trajectoryAcceleration;
            transform.localScale = Vector3.one * _runtimeProjectileScale;
        }

        public void SetPredictedTrajectory(uint startTick, Vector3 origin,
            float3 initialVelocity, float3 acceleration,
            float gravityWellPullStrength = 0f)
        {
            if (!SupportsTrajectory(_runtimeHoming,
                    _remainingWallPenetrations,
                    gravityWellPullStrength))
            {
                return;
            }

            _trajectory = new ProjectileTrajectory(origin, initialVelocity,
                acceleration);
            _predictedTrajectoryStartTick = startTick;
            _trajectoryAgeOffset = 0f;
            _trajectoryDistanceOffset = 0f;
            _trajectoryInitialized = true;
            _velocity = _trajectory.InitialVelocity;
            _motionInitialized = true;
            if (_debugPelletIndex == 0 && math.lengthsq(acceleration) > 0.000001f)
            {
                _debugTrajectorySamplesRemaining = 6;
            }
        }

        public static bool SupportsTrajectory(bool isHoming,
            int wallPenetrations,
            float gravityWellPullStrength)
        {
            return !isHoming && wallPenetrations <= 0 &&
                   gravityWellPullStrength <= 0f;
        }

        [Header("Default Projectile Trail")]
        [SerializeField] private Shader _defaultSpellTraceShader;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset[] _spellIonWakes;
        [SerializeField] private DefaultSpellTraceSettings _defaultSpellTraceSettings = new();
        private DefaultSpellTrace _defaultSpellTrace;
        private Transform _defaultSpellTraceHead;
        private bool _defaultSpellTraceEnded;
        private SpellTraceStyle _defaultSpellTraceStyle;
        private ulong _traceCardsLow;
        private ulong _traceCardsHigh;
        private float _traceFuseLifetime;

        internal float TraceFuseRemaining => _traceFuseLifetime > 0f ? _traceFuseLifetime - _localTime : float.MaxValue;

        private void OnDisable()
        {
            if (_defaultSpellTrace)
                _defaultSpellTrace.StopFollowing();
            _defaultSpellTrace = null;
            _defaultSpellTraceHead = null;
            _defaultSpellTraceEnded = false;
            _traceFuseLifetime = 0f;
        }

        private void StartDefaultSpellTrace(Vector3 origin)
        {
            if (_defaultSpellTraceEnded || _defaultSpellTrace || !_defaultSpellTraceHead || !_defaultSpellTraceShader)
                return;

            _defaultSpellTrace = DefaultSpellTrace.Follow(_defaultSpellTraceShader, _defaultSpellTraceSettings, _spellIonWakes,
                this, _defaultSpellTraceHead, origin, in _defaultSpellTraceStyle);
            if (GhostGameObject != null && GhostGameObject.IsGhostLinked())
                _defaultSpellTrace.BindProjectile(GhostGameObject.Guid);
        }

        internal Vector3 ClampTraceHead(Vector3 previous, Vector3 position)
        {
            Vector3 displacement = position - previous;
            float distance = displacement.magnitude;
            if (distance <= 0.001f)
                return position;

            Vector3 direction = displacement / distance;
            float end = distance;
            if (ShieldWallCollider.TryCast(previous, direction, distance, _homingObstructionLayerMask,
                    _castResults, out RaycastHit hit) &&
                !CanPenetrateGeometry(hit.collider, hit.normal))
                end = hit.distance;

            if (VisualEffectManager.ClientInstance is { } effects &&
                effects.TryGetBlockingShieldDistance(previous, direction, end, _remainingWallPenetrations,
                    out float shieldDistance))
                end = Mathf.Min(end, shieldDistance);

            return end < distance ? previous + direction * Mathf.Max(0f, end - 0.01f) : position;
        }

        internal void FinishDefaultSpellTrace(Vector3 impact)
        {
            _defaultSpellTraceEnded = true;
            if (_defaultSpellTrace)
                _defaultSpellTrace.StopFollowing(impact);
            _defaultSpellTrace = null;
        }

        internal void SetDefaultTraceStyle(in Cards.CardParticleStacks stacks)
        {
            if (!_defaultSpellTraceShader || (
                _traceCardsLow == stacks.Low && _traceCardsHigh == stacks.High))
                return;

            _traceCardsLow = stacks.Low;
            _traceCardsHigh = stacks.High;
            _defaultSpellTraceStyle = SpellTraceStyle.Resolve(WeaponManager.Instance?.CardModifierCatalog,
                in stacks, _spellIonWakes);
            if (_defaultSpellTrace)
                _defaultSpellTrace.ApplyStyle(in _defaultSpellTraceStyle);
        }

        private GameObject _cardParticleTrails;
        private Cards.CardParticleStacks _cardParticleStacks;

        internal void EnableDefaultTracer(float speed, Vector3? launchOrigin = null)
        {
            var visuals = transform.Find("Visuals");
            if (!visuals) return;
            if (_defaultSpellTraceShader)
            {
                _defaultSpellTraceHead = visuals;
                if (visuals.Find("Default Spell Trail") is { } oldParticles)
                    oldParticles.gameObject.SetActive(false);
                if (visuals.TryGetComponent<TrailRenderer>(out var oldTrail))
                {
                    oldTrail.emitting = false;
                    oldTrail.enabled = false;
                }
                if (!HasPendingVisualLaunch)
                    StartDefaultSpellTrace(launchOrigin ?? visuals.position);
                return;
            }

            if (visuals.Find("Default Spell Trail") is { } particleTrail &&
                particleTrail.TryGetComponent<ParticleSystem>(out var particles))
            {
                if (visuals.TryGetComponent<TrailRenderer>(out var legacyTrail))
                {
                    legacyTrail.emitting = false;
                    legacyTrail.enabled = false;
                }
                if (!HasPendingVisualLaunch && !particles.isPlaying)
                    particles.Play(false);
                return;
            }
            if (!visuals.TryGetComponent<TrailRenderer>(out var trail)) return;
            trail.time = Mathf.Clamp(18f / Mathf.Max(1f, speed), 0.1f, 0.6f);
            if (!trail.enabled)
            {
                trail.Clear();
                trail.enabled = true;
            }
            trail.emitting = !HasPendingVisualLaunch;
        }

        internal void SetCardParticleTrails(Cards.CardParticleStacks stacks)
        {
            if (HasPendingVisualLaunch)
            {
                _pendingLaunchParticles = stacks;
                return;
            }

            if (stacks.Low == _cardParticleStacks.Low && stacks.High == _cardParticleStacks.High)
            {
                if (_cardParticleTrails != null && stacks.EmissionPercent != _cardParticleStacks.EmissionPercent)
                    Cards.CardParticleEffects.ScaleEmission(_cardParticleTrails.transform,
                        stacks.EmissionMultiplier / _cardParticleStacks.EmissionMultiplier, scaleBursts: false);
                _cardParticleStacks = stacks;
                return;
            }
            _cardParticleStacks = stacks;
            if (_cardParticleTrails != null)
            {
                _cardParticleTrails.SetActive(false);
                Destroy(_cardParticleTrails);
            }
            if (!Cards.CardParticleEffects.HasLayers(stacks.Mask, Cards.CardParticleTrigger.ProjectileTrail)) return;
            _cardParticleTrails = new GameObject("Card Particle Trails");
            var visualRoot = transform.Find("Visuals");
            _cardParticleTrails.transform.SetParent(visualRoot ? visualRoot : transform, false);
            Cards.CardParticleEffects.Play(stacks, Cards.CardParticleTrigger.ProjectileTrail,
                _cardParticleTrails.transform.position, transform.rotation, _cardParticleTrails.transform);
        }

        public override void OnGhostLinked()
        {
            var projectileData = GhostGameObject.ReadGhostComponentData<ProjectileData>();
            if (GhostGameObject.Role != MultiplayerRole.Server)
            {
                _traceFuseLifetime = projectileData.ProjectileLifetime;
                if (GhostGameObject.Role == MultiplayerRole.ClientOwned &&
                    !PlayerGhost.UsesOrbProjectileLaunch(projectileData.WeaponID) &&
                    !_trajectoryInitialized && projectileData.Age <= MaxRemoteHandLaunchAge &&
                    PlayerGhostManager.TryGetInstanceByRole(MultiplayerRole.ClientOwned, out var localManager) &&
                    localManager.TryGetPlayersByRole(MultiplayerRole.ClientOwned, out var localPlayers))
                {
                    foreach (var player in localPlayers)
                    {
                        if (player.GhostGameObject?.Owner == projectileData.OwnerNetworkId &&
                            player.TryGetFirstPersonLaunch(projectileData.SpawnTick, out var launch))
                        {
                            SetFirstPersonLaunch(launch);
                            break;
                        }
                    }
                }
                if (GhostGameObject.Role == MultiplayerRole.ClientProxy &&
                    !PlayerGhost.UsesOrbProjectileLaunch(projectileData.WeaponID) &&
                    projectileData.Age <= MaxRemoteHandLaunchAge &&
                    projectileData.BounceCount == 0 &&
                    PlayerGhostManager.TryGetInstanceByRole(MultiplayerRole.ClientAll, out var manager) &&
                    manager.TryGetPlayersByRole(MultiplayerRole.ClientAll, out var players))
                {
                    foreach (var player in players)
                    {
                        if (player.GhostGameObject?.Owner != projectileData.OwnerNetworkId)
                            continue;

                        SetLaunchVisualOrigin(player.GetVisualShotOrigin(projectileData.WeaponID, false));
                        break;
                    }
                }
                _remainingWallPenetrations = Mathf.Max(0, projectileData.WallPenetrations);
                if (_defaultSpellTrace)
                    _defaultSpellTrace.BindProjectile(GhostGameObject.Guid);
                var stacks = GetCardParticleStacks(in projectileData);
                SetDefaultTraceStyle(in stacks);
                SetCardParticleTrails(stacks);
                // A remote ghost can first show up a few metres into its flight.
                // Seed a fresh, unbounced shot from the server's release point.
                Vector3? traceOrigin = null;
                if (projectileData.BounceCount == 0 && projectileData.SpawnTick != 0 &&
                    math.all(math.isfinite(projectileData.TrajectoryOrigin)) &&
                    math.distancesq(projectileData.TrajectoryOrigin, (float3)transform.position) < 30f * 30f)
                    traceOrigin = projectileData.TrajectoryOrigin;
                EnableDefaultTracer(projectileData.ProjectileSpeed, traceOrigin);
            }
            _weaponId = projectileData.WeaponID;
            SetGuidedTarget(projectileData.TargetPosition,
                projectileData.HasHomingTarget != 0);
            SetRuntimeMotion(projectileData.IsHoming != 0,
                projectileData.HomingTurnSpeed);
            _runtimeProjectileSpeed = projectileData.ProjectileSpeed;
            _runtimeProjectileScale = Mathf.Max(0.1f, projectileData.ProjectileScale);
            _growsOverDistance = projectileData.GrowsOverDistance != 0;
            _runtimeMaxBounces = Mathf.Max(0, projectileData.MaxBounces);
            _growthPerMetre = Mathf.Max(0f, projectileData.GrowthPerMetre);
            _bounceVelocityRetention = Mathf.Clamp01(
                projectileData.BounceVelocityRetention);
            _remainingWallPenetrations = Mathf.Max(0,
                projectileData.WallPenetrations);
            _wallDamageRetention = Mathf.Clamp01(
                projectileData.WallDamageRetention);
            _runtimeAcceleration = projectileData.TrajectoryAcceleration;
            transform.localScale = Vector3.one * _runtimeProjectileScale;
            bool correctPredictedLaunch = GhostGameObject.Role == MultiplayerRole.ClientOwned &&
                _trajectoryInitialized && projectileData.UsesTrajectory != 0 &&
                (_predictedTrajectoryStartTick != projectileData.TrajectoryStartTick ||
                 math.distancesq(_trajectory.Origin, projectileData.TrajectoryOrigin) > 0.000001f ||
                 math.distancesq(_trajectory.InitialVelocity, projectileData.TrajectoryInitialVelocity) > 0.000001f);
            ApplyTrajectoryState(projectileData);
            if (correctPredictedLaunch)
                _pendingTrajectoryVisualCorrection = true;
            ApplyServerMotionState(projectileData);
        }

        public void UpdateServer(float deltaTime)
        {
            var weaponData = WeaponManager.Instance.WeaponRegistry.GetWeaponData(_weaponId);
            if (weaponData == null)
            {
                return;
            }

            var projectileData = GhostGameObject.ReadGhostComponentData<ProjectileData>();
            _runtimeAcceleration = projectileData.TrajectoryAcceleration;
            if (!_debugServerSamplesInitialized)
            {
                _debugServerSamplesInitialized = true;
                _debugPelletIndex = projectileData.PelletIndex;
                if (_debugPelletIndex == 0 &&
                    math.lengthsq(projectileData.TrajectoryAcceleration) > 0.000001f)
                {
                    _debugTrajectorySamplesRemaining = 6;
                }
            }
            if (!_loggedServerTrajectoryAcceleration &&
                (projectileData.HasExplosion != 0 ||
                 math.lengthsq(projectileData.TrajectoryAcceleration) > 0.000001f))
            {
                _loggedServerTrajectoryAcceleration = true;
                // Projectile trajectory simulation diagnostic disabled.
            }
            SetRuntimeMotion(projectileData.IsHoming != 0,
                projectileData.HomingTurnSpeed);
            if (projectileData.UsesTrajectory != 0)
            {
                if (!SimulateServerTrajectory(weaponData, projectileData) &&
                    !_loggedServerTrajectoryTimingFailure)
                {
                    _loggedServerTrajectoryTimingFailure = true;
                    // Projectile trajectory timing diagnostic disabled.
                }
                return;
            }
            EnsureMotionInitialized(weaponData);
            if (_runtimeHoming)
            {
                var movementSystem = GhostGameObject.World
                    .GetExistingSystemManaged<ServerPlayerMovementSystem>();
                Vector3 liveAimPoint = default;
                bool foundTarget = false;
                if (movementSystem != null && projectileData.TracksAim != 0)
                {
                    foundTarget = movementSystem.TryGetGuidedAimPoint(
                        projectileData.OwnerNetworkId, transform.position, weaponData.GuidedTargetRange,
                        projectileData.TracksPlayers != 0, out liveAimPoint);
                }
                else if (movementSystem != null && projectileData.TracksPlayers != 0)
                {
                    foundTarget = movementSystem.TryGetNearestOpponentAimPoint(
                            projectileData.OwnerNetworkId,
                            transform.position,
                            weaponData.GuidedTargetRange,
                            out liveAimPoint);
                }
                if (foundTarget)
                {
                    SetGuidedTarget(liveAimPoint);
                }
                else if (projectileData.TracksPlayers != 0 ||
                         projectileData.TracksAim != 0)
                {
                    _hasGuidedTarget = false;
                }
            }
            UpdateVelocity(deltaTime, weaponData);
            _collisionGraceTimer = Mathf.Max(0f, _collisionGraceTimer - deltaTime);
            Vector3 displacement = _velocity * deltaTime;

            var nullFieldSystem = GhostGameObject.World
                .GetExistingSystemManaged<ServerPlayerMovementSystem>();
            if (nullFieldSystem != null &&
                nullFieldSystem.TryAbsorbProjectile(transform.position,
                    transform.position + displacement,
                    projectileData.OwnerNetworkId,
                    out Vector3 absorptionPosition))
            {
                if (weaponData.ProjectileHitVfxPrefab != null)
                {
                    Vector3 effectDirection = _velocity.sqrMagnitude > 0.0001f
                        ? -_velocity.normalized
                        : -transform.forward;
                    SpawnImpactEffect(weaponData, absorptionPosition,
                        effectDirection, 0f,
                        GetSignedSizeDelta(weaponData, projectileData),
                        CurrentProjectileScale);
                }
                RequestImpactSound(absorptionPosition, weaponData, projectileData);
                HandleGeometryImpact(absorptionPosition);
                return;
            }

            // Test the segment the projectile is about to travel. The previous implementation
            // moved first and cast forward from the new position, which skipped close targets.
            if (CheckForCollision(weaponData, displacement))
            {
                return;
            }

            Move(displacement);
            _distanceTravelled += displacement.magnitude;

            _localTime += deltaTime;
            if (_growsOverDistance)
                transform.localScale = Vector3.one * _runtimeProjectileScale *
                                       (1f + _distanceTravelled * _growthPerMetre);
            PublishServerMotionState();

            if (_localTime > GetProjectileLifetime(in projectileData, weaponData))
            {
                DetonateFromFuse(weaponData);
                return;
            }
        }

        private void EnsureMotionInitialized(WeaponData weaponData)
        {
            if (_motionInitialized)
            {
                return;
            }

            float launchSpeed = _runtimeProjectileSpeed > 0f
                ? _runtimeProjectileSpeed
                : weaponData.ProjectileSpeed;
            _velocity = transform.forward * launchSpeed;

            _motionInitialized = true;
        }

        private void UpdateVelocity(float deltaTime, WeaponData weaponData)
        {
            if (_runtimeHoming && _hasGuidedTarget)
            {
                Vector3 toTarget = _guidedTarget - transform.position;
                if (toTarget.sqrMagnitude > 0.0001f &&
                    HasClearLineOfSight(toTarget))
                {
                    Vector3 currentDirection = _velocity.sqrMagnitude > 0.0001f
                        ? _velocity.normalized
                        : transform.forward;
                    Vector3 steeredDirection = Vector3.RotateTowards(
                        currentDirection,
                        toTarget.normalized,
                        Mathf.Deg2Rad * Mathf.Max(0f, _runtimeHomingTurnSpeed) * deltaTime,
                        0f);
                    float currentSpeed = Mathf.Max(_velocity.magnitude, 0.01f);
                    float targetSpeed = Mathf.Max(0.01f, _runtimeProjectileSpeed > 0f
                        ? _runtimeProjectileSpeed
                        : weaponData.ProjectileSpeed);
                    float speed = weaponData.GuidedAcceleration > 0f
                        ? Mathf.MoveTowards(currentSpeed, targetSpeed,
                            weaponData.GuidedAcceleration * deltaTime)
                        : currentSpeed;
                    _velocity = steeredDirection * speed;
                }
            }
            _velocity += (Vector3)_runtimeAcceleration * deltaTime;
        }

        private bool HasClearLineOfSight(Vector3 toTarget)
        {
            float targetDistance = toTarget.magnitude;
            if (targetDistance <= 0.0001f)
            {
                return true;
            }

            // Leave a small endpoint tolerance so a guided aim point located on a
            // visible wall is still valid. Geometry meaningfully before the target
            // blocks homing until the target becomes visible again.
            float obstructionDistance = Mathf.Max(0f,
                targetDistance - BounceSurfaceOffset);
            return obstructionDistance <= 0f ||
                   !ShieldWallCollider.TryCast(transform.position, toTarget / targetDistance,
                       obstructionDistance, _homingObstructionLayerMask, _castResults, out _);
        }

        private void Move(Vector3 displacement)
        {
            transform.position += displacement;
            if (_velocity.sqrMagnitude > 0.0001f)
            {
                transform.rotation = Quaternion.LookRotation(_velocity.normalized);
            }
        }

        public void UpdateClient(float deltaTime)
        {
            var weaponData = WeaponManager.Instance.WeaponRegistry
                .GetWeaponData(_weaponId);
            if (GhostGameObject != null && GhostGameObject.IsGhostLinked())
            {
                var projectileData = GhostGameObject.ReadGhostComponentData<ProjectileData>();
                SetRuntimeMotion(projectileData.IsHoming != 0,
                    projectileData.HomingTurnSpeed);
                if (projectileData.UsesTrajectory != 0)
                {
                    bool retainUnconfirmedOwnedBounce =
                        GhostGameObject.Role == MultiplayerRole.ClientOwned &&
                        _trajectoryInitialized &&
                        _bounceCount > projectileData.BounceCount;
                    if (!retainUnconfirmedOwnedBounce)
                    {
                        ApplyTrajectoryState(projectileData);
                    }

                    bool predictOwnedBounce =
                        GhostGameObject.Role == MultiplayerRole.ClientOwned &&
                        weaponData != null &&
                        (retainUnconfirmedOwnedBounce ||
                         (!_pendingTrajectoryVisualCorrection &&
                          _trajectoryVisualCorrectionRemaining <= 0f));
                    if (predictOwnedBounce &&
                        SimulatePredictedTrajectory(weaponData))
                    {
                        return;
                    }
                    if (SimulateClientTrajectory(projectileData, deltaTime))
                    {
                        return;
                    }
                }
                ApplyServerMotionState(projectileData);
            }

            if (weaponData != null)
            {
                SimulateCosmeticProjectile(deltaTime, weaponData);
            }
        }

        private bool SimulateServerTrajectory(WeaponData weaponData,
            in ProjectileData projectileData)
        {
            ApplyTrajectoryState(projectileData);
            if (!_trajectoryInitialized ||
                !TryGetTrajectoryElapsedSeconds(projectileData.TrajectoryStartTick,
                    true, out float elapsedSeconds))
            {
                return false;
            }

            Vector3 targetPosition = _trajectory.EvaluatePosition(elapsedSeconds);
            _velocity = _trajectory.EvaluateVelocity(elapsedSeconds);
            Vector3 displacement = targetPosition - transform.position;

            var movementSystem = GhostGameObject.World
                .GetExistingSystemManaged<ServerPlayerMovementSystem>();
            if (movementSystem != null &&
                movementSystem.TryAbsorbProjectile(transform.position,
                    targetPosition, projectileData.OwnerNetworkId,
                    out Vector3 absorptionPosition))
            {
                if (weaponData.ProjectileHitVfxPrefab != null)
                {
                    Vector3 effectDirection = _velocity.sqrMagnitude > 0.0001f
                        ? -_velocity.normalized
                        : -transform.forward;
                    SpawnImpactEffect(weaponData, absorptionPosition,
                        effectDirection, 0f,
                        GetSignedSizeDelta(weaponData, projectileData),
                        CurrentProjectileScale);
                }
                RequestImpactSound(absorptionPosition, weaponData, projectileData);
                HandleGeometryImpact(absorptionPosition);
                return true;
            }

            if (CheckForCollision(weaponData, displacement, elapsedSeconds))
            {
                return true;
            }

            Move(displacement);
            _distanceTravelled = _trajectoryDistanceOffset +
                                 Vector3.Distance(_trajectory.Origin,
                                     transform.position);
            _localTime = _trajectoryAgeOffset + elapsedSeconds;
            if (_growsOverDistance)
            {
                transform.localScale = Vector3.one * _runtimeProjectileScale *
                                       (1f + _distanceTravelled * _growthPerMetre);
            }

            PublishServerMotionState();

            if (_debugPelletIndex == 0 &&
                _debugTrajectorySamplesRemaining > 0)
            {
                int sample = 7 - _debugTrajectorySamplesRemaining;
                float horizontalSpeed = new Vector2(_velocity.x,
                    _velocity.z).magnitude;
                // Projectile server speed diagnostic disabled.
                _debugTrajectorySamplesRemaining--;
            }

            if (_localTime > GetProjectileLifetime(in projectileData, weaponData))
            {
                DetonateFromFuse(weaponData);
            }

            return true;
        }

        private static float GetProjectileLifetime(in ProjectileData projectileData, WeaponData weaponData) =>
            projectileData.ProjectileLifetime > 0f ? projectileData.ProjectileLifetime : weaponData.ProjectileFuseTime;

        private bool SimulateClientTrajectory(in ProjectileData projectileData,
            float deltaTime)
        {
            bool usePredictedTimeline = GhostGameObject.Role ==
                                        MultiplayerRole.ClientOwned;
            if (!_trajectoryInitialized ||
                !TryGetTrajectoryElapsedSeconds(projectileData.TrajectoryStartTick,
                    usePredictedTimeline, out float elapsedSeconds))
            {
                return false;
            }

            Vector3 targetPosition = _trajectory.EvaluatePosition(elapsedSeconds);
            _velocity = _trajectory.EvaluateVelocity(elapsedSeconds);
            if (_pendingTrajectoryVisualCorrection)
            {
                _trajectoryVisualOffset = transform.position - targetPosition;
                _trajectoryVisualCorrectionRemaining =
                    GhostGameObject.Role == MultiplayerRole.ClientOwned
                        ? OwnedBounceCorrectionSeconds
                        : RemoteBounceCorrectionSeconds;
                _pendingTrajectoryVisualCorrection = false;
            }

            if (_trajectoryVisualCorrectionRemaining > 0f)
            {
                float correctionDelta = Mathf.Max(0f, deltaTime);
                float blend = Mathf.Clamp01(correctionDelta /
                    Mathf.Max(0.001f, _trajectoryVisualCorrectionRemaining));
                _trajectoryVisualOffset = Vector3.Lerp(
                    _trajectoryVisualOffset, Vector3.zero, blend);
                _trajectoryVisualCorrectionRemaining = Mathf.Max(0f,
                    _trajectoryVisualCorrectionRemaining - correctionDelta);
                targetPosition += _trajectoryVisualOffset;
            }
            else
            {
                _trajectoryVisualOffset = Vector3.zero;
            }
            Move(targetPosition - transform.position);
            _distanceTravelled = _trajectoryDistanceOffset +
                                 Vector3.Distance(_trajectory.Origin,
                                     transform.position);
            _localTime = _trajectoryAgeOffset + elapsedSeconds;
            if (_growsOverDistance)
            {
                transform.localScale = Vector3.one * _runtimeProjectileScale *
                                       (1f + _distanceTravelled * _growthPerMetre);
            }

            return true;
        }

        private bool SimulatePredictedTrajectory(WeaponData weaponData)
        {
            if (!TryGetTrajectoryElapsedSeconds(_predictedTrajectoryStartTick,
                    true, out float elapsedSeconds))
            {
                return false;
            }

            Vector3 targetPosition = _trajectory.EvaluatePosition(elapsedSeconds);
            _velocity = _trajectory.EvaluateVelocity(elapsedSeconds);
            Vector3 displacement = targetPosition - transform.position;
            _collisionGraceTimer = Mathf.Max(0f,
                _collisionGraceTimer - Time.deltaTime);
            bool predictedBounce = false;
            if (_collisionGraceTimer <= 0f && _runtimeMaxBounces > 0 &&
                _bounceCount < _runtimeMaxBounces &&
                displacement.sqrMagnitude > 0.000001f &&
                ShieldWallCollider.TryCast(transform.position, displacement.normalized,
                    displacement.magnitude, _homingObstructionLayerMask, _castResults,
                    out RaycastHit hit, CurrentCollisionRadius) &&
                !IsPlayerCollider(hit.collider) && !hit.collider.TryGetComponent<ShieldWallCollider>(out _))
            {
                float previousElapsed = Mathf.Max(0f,
                    _localTime - _trajectoryAgeOffset);
                float hitFraction = Mathf.Clamp01(hit.distance /
                    displacement.magnitude);
                float impactElapsed = Mathf.Lerp(previousElapsed,
                    elapsedSeconds, hitFraction);
                float impactAge = _trajectoryAgeOffset + impactElapsed;
                float impactDistance = _distanceTravelled + hit.distance;
                Vector3 impactVelocity =
                    _trajectory.EvaluateVelocity(impactElapsed);
                Vector3 normal = hit.normal.sqrMagnitude > 0.0001f
                    ? hit.normal.normalized
                    : -impactVelocity.normalized;
                Vector3 bounceOrigin = hit.point + normal *
                    (CurrentCollisionRadius + BounceSurfaceOffset);
                Vector3 bounceVelocity = Vector3.Reflect(
                    impactVelocity, normal) * _bounceVelocityRetention;

                if (TryGetTrajectoryFixedTimeStep(out float fixedTimeStep))
                {
                    float previousStartFraction = Mathf.Repeat(
                        _trajectoryAgeOffset / fixedTimeStep, 1f);
                    float ticksFromPreviousStart = previousStartFraction +
                        impactElapsed / fixedTimeStep;
                    uint wholeTickOffset = (uint)Mathf.Max(0,
                        Mathf.FloorToInt(ticksFromPreviousStart));
                    _predictedTrajectoryStartTick += wholeTickOffset;
                }

                _trajectory = new ProjectileTrajectory(bounceOrigin,
                    bounceVelocity, _trajectory.Acceleration);
                _trajectoryAgeOffset = impactAge;
                _trajectoryDistanceOffset = impactDistance;
                _bounceCount++;

                float remainingSeconds = Mathf.Max(0f,
                    elapsedSeconds - impactElapsed);
                targetPosition = _trajectory.EvaluatePosition(remainingSeconds);
                _velocity = _trajectory.EvaluateVelocity(remainingSeconds);
                _localTime = impactAge + remainingSeconds;
                _distanceTravelled = impactDistance + Vector3.Distance(
                    bounceOrigin, targetPosition);
                predictedBounce = true;
            }
            Move(targetPosition - transform.position);
            if (!predictedBounce)
            {
                _distanceTravelled = _trajectoryDistanceOffset +
                    Vector3.Distance(_trajectory.Origin, transform.position);
                _localTime = _trajectoryAgeOffset + elapsedSeconds;
            }
            if (_growsOverDistance)
            {
                transform.localScale = Vector3.one * _runtimeProjectileScale *
                                       (1f + _distanceTravelled * _growthPerMetre);
            }

            if (_debugPelletIndex == 0 &&
                _debugTrajectorySamplesRemaining > 0)
            {
                int sample = 7 - _debugTrajectorySamplesRemaining;
                float horizontalSpeed = new Vector2(_velocity.x,
                    _velocity.z).magnitude;
                // Projectile visual speed diagnostic disabled.
                _debugTrajectorySamplesRemaining--;
            }

            return true;
        }

        private void ApplyTrajectoryState(in ProjectileData projectileData)
        {
            if (projectileData.UsesTrajectory == 0)
            {
                return;
            }

            bool bounceSegmentChanged = _trajectoryInitialized &&
                projectileData.BounceCount > 0 &&
                (projectileData.TrajectoryStartTick !=
                     _predictedTrajectoryStartTick ||
                 math.distancesq(projectileData.TrajectoryOrigin,
                     _trajectory.Origin) > 0.000001f);
            _trajectory = new ProjectileTrajectory(
                projectileData.TrajectoryOrigin,
                projectileData.TrajectoryInitialVelocity,
                projectileData.TrajectoryAcceleration);
            _runtimeAcceleration = projectileData.TrajectoryAcceleration;
            _predictedTrajectoryStartTick = projectileData.TrajectoryStartTick;
            _trajectoryAgeOffset = projectileData.TrajectoryAgeOffset;
            _trajectoryDistanceOffset = projectileData.TrajectoryDistanceOffset;
            _bounceCount = projectileData.BounceCount;
            _trajectoryInitialized = true;
            _velocity = projectileData.TrajectoryInitialVelocity;
            _motionInitialized = true;
            if (bounceSegmentChanged && GhostGameObject != null &&
                GhostGameObject.IsGhostLinked() &&
                GhostGameObject.Role != MultiplayerRole.Server)
            {
                _pendingTrajectoryVisualCorrection = true;
            }
        }

        private bool TryGetTrajectoryFixedTimeStep(out float fixedTimeStep)
        {
            fixedTimeStep = 0f;
            World world = GhostGameObject != null &&
                          GhostGameObject.IsGhostLinked()
                ? GhostGameObject.World
                : GhostBridgeBootstrap.Instance?.ClientWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<ClientServerTickRate>());
            if (!query.TryGetSingleton(out ClientServerTickRate tickRate))
            {
                return false;
            }

            tickRate.ResolveDefaults();
            fixedTimeStep = tickRate.SimulationFixedTimeStep;
            return fixedTimeStep > 0f;
        }

        private bool TryGetTrajectoryElapsedSeconds(uint startTick,
            bool usePredictedTimeline, out float elapsedSeconds)
        {
            elapsedSeconds = 0f;
            World world = GhostGameObject != null &&
                          GhostGameObject.IsGhostLinked()
                ? GhostGameObject.World
                : GhostBridgeBootstrap.Instance?.ClientWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            // Server projectile updates already run inside the Ghost bridge update
            // loop, which caches the authoritative server tick. Use that tick rather
            // than asking the lifetime system for NetworkTime again; that lookup can
            // fail during this callback and previously sent trajectories through the
            // legacy straight-line simulation.
            if (GhostGameObject != null &&
                GhostGameObject.IsGhostLinked() &&
                GhostGameObject.Role == MultiplayerRole.Server)
            {
                float serverFixedTimeStep =
                    GhostGameObject.GetCurrentSimulationFixedTimeStep();
                if (serverFixedTimeStep <= 0f)
                {
                    return false;
                }

                uint serverTick = GhostGameObject.GetCurrentTick();
                float serverTickFraction = 1f;
                using EntityQuery serverTimeQuery = world.EntityManager
                    .CreateEntityQuery(ComponentType.ReadOnly<NetworkTime>());
                if (serverTimeQuery.TryGetSingleton(out NetworkTime serverTime))
                {
                    serverTickFraction = serverTime.ServerTickFraction;
                }

                float serverStartTickFraction = Mathf.Repeat(
                    _trajectoryAgeOffset / serverFixedTimeStep, 1f);
                elapsedSeconds = ProjectileTrajectory.ElapsedSeconds(
                    serverTick, serverTickFraction, startTick,
                    serverStartTickFraction, serverFixedTimeStep);
                return true;
            }

            NetworkTime networkTime;
            ClientServerTickRate tickRate;
            if (GhostGameObject != null && GhostGameObject.IsGhostLinked())
            {
                if (!GhostGameObject.TryReadSingleton(out networkTime) ||
                    !GhostGameObject.TryReadSingleton(out tickRate))
                {
                    return false;
                }
            }
            else
            {
                using EntityQuery networkTimeQuery = world.EntityManager
                    .CreateEntityQuery(ComponentType.ReadOnly<NetworkTime>());
                using EntityQuery tickRateQuery = world.EntityManager
                    .CreateEntityQuery(ComponentType.ReadOnly<ClientServerTickRate>());
                if (!networkTimeQuery.TryGetSingleton(out networkTime) ||
                    !tickRateQuery.TryGetSingleton(out tickRate))
                {
                    return false;
                }
            }

            tickRate.ResolveDefaults();
            NetworkTick currentTick = usePredictedTimeline
                ? networkTime.ServerTick
                : networkTime.InterpolationTick;
            float fraction = usePredictedTimeline
                ? networkTime.ServerTickFraction
                : networkTime.InterpolationTickFraction;
            if (!currentTick.IsValid)
            {
                return false;
            }

            float fixedTimeStep = tickRate.SimulationFixedTimeStep;
            float startTickFraction = fixedTimeStep > 0f
                ? Mathf.Repeat(_trajectoryAgeOffset / fixedTimeStep, 1f)
                : 0f;
            elapsedSeconds = ProjectileTrajectory.ElapsedSeconds(
                currentTick.TickIndexForValidTick, fraction, startTick,
                startTickFraction, fixedTimeStep);
            return true;
        }

        private void SimulateCosmeticProjectile(float deltaTime, WeaponData weaponData)
        {
            EnsureMotionInitialized(weaponData);
            UpdateVelocity(deltaTime, weaponData);
            _collisionGraceTimer = Mathf.Max(0f, _collisionGraceTimer - deltaTime);
            Vector3 displacement = _velocity * deltaTime;

            if ((math.lengthsq(_runtimeAcceleration) > 0.000001f ||
                 _runtimeMaxBounces > 0) &&
                _collisionGraceTimer <= 0f &&
                displacement.sqrMagnitude > 0.000001f &&
                ShieldWallCollider.TryCast(transform.position, displacement.normalized,
                    displacement.magnitude, _homingObstructionLayerMask, _castResults,
                    out RaycastHit hit, CurrentCollisionRadius))
            {
                if (TryPenetrateGeometry(hit.collider, hit.point,
                        displacement.normalized, hit.normal, false))
                {
                    return;
                }
                if (!hit.collider.TryGetComponent<ShieldWallCollider>(out _) &&
                    TryBounce(hit.collider, hit.point, hit.normal, weaponData))
                {
                    return;
                }

                transform.position = hit.point + hit.normal *
                    (CurrentCollisionRadius + BounceSurfaceOffset);
                _velocity = Vector3.zero;
                return;
            }

            Move(displacement);
            _distanceTravelled += displacement.magnitude;
            _localTime += deltaTime;
            if (_growsOverDistance)
                transform.localScale = Vector3.one * _runtimeProjectileScale *
                                       (1f + _distanceTravelled * _growthPerMetre);
        }

        private bool CheckForCollision(WeaponData weaponData, Vector3 displacement,
            float trajectoryElapsedSeconds = -1f)
        {
            if (_collisionGraceTimer > 0f || displacement.sqrMagnitude <= 0.000001f)
            {
                return false;
            }

            Vector3 travelDirection = displacement.normalized;
            float distanceThisFrame = displacement.magnitude;
            float previousTrajectoryElapsed = trajectoryElapsedSeconds >= 0f
                ? Mathf.Max(0f, _localTime - _trajectoryAgeOffset)
                : -1f;
            var projectileData = GhostGameObject.ReadGhostComponentData<ProjectileData>();
            var world = GhostGameObject.World;
            var movementSystem = world.GetExistingSystemManaged<ServerPlayerMovementSystem>();
            var playerGhostLookup = movementSystem.GetComponentLookup<PredictedPlayerGhost>();
            var ghostOwnerLookup = movementSystem.GetComponentLookup<GhostOwner>();

            // A cast does not reliably report a collider that already contains its origin.
            // Check initial overlaps first, skipping the shooter's own controller.
            int overlapCount = UnityEngine.Physics.OverlapSphereNonAlloc(
                transform.position,
                CurrentCollisionRadius,
                _overlapResults,
                _hitLayerMask,
                QueryTriggerInteraction.Ignore);

            Collider overlappingGeometry = null;
            for (int i = 0; i < overlapCount; i++)
            {
                var hitCollider = _overlapResults[i];
                if (hitCollider == null || hitCollider.TryGetComponent<ShieldWallCollider>(out _) ||
                    IsOwnerCollider(hitCollider, projectileData, ghostOwnerLookup))
                {
                    continue;
                }

                // When the projectile overlaps both the floor and a nearby player, prefer the
                // player. This avoids a small player's low muzzle clipping the floor first.
                if (IsPlayerCollider(hitCollider))
                {
                    var impactPosition = hitCollider.ClosestPoint(transform.position);
                    HandleCollision(hitCollider, impactPosition, -travelDirection, weaponData,
                        projectileData, world, playerGhostLookup, ghostOwnerLookup);
                    return true;
                }

                overlappingGeometry ??= hitCollider;
            }

            if (overlappingGeometry != null)
            {
                var impactPosition = overlappingGeometry.ClosestPoint(transform.position);
                Vector3 impactNormal = (transform.position - impactPosition).normalized;
                if (TryPenetrateGeometry(overlappingGeometry, impactPosition,
                        travelDirection, impactNormal))
                {
                    return true;
                }
                if (TryBounce(overlappingGeometry, impactPosition, impactNormal,
                        weaponData, previousTrajectoryElapsed,
                        _distanceTravelled))
                {
                    HandleCollision(overlappingGeometry, impactPosition,
                        impactNormal.sqrMagnitude > 0.0001f ? impactNormal : -travelDirection,
                        weaponData, projectileData, world, playerGhostLookup, ghostOwnerLookup,
                        bounced: true);
                    return true;
                }

                HandleCollision(overlappingGeometry, impactPosition, -travelDirection, weaponData,
                    projectileData, world, playerGhostLookup, ghostOwnerLookup);
                return true;
            }

            int castCount = UnityEngine.Physics.SphereCastNonAlloc(
                transform.position,
                CurrentCollisionRadius,
                travelDirection,
                _castResults,
                distanceThisFrame,
                _hitLayerMask,
                QueryTriggerInteraction.Ignore);

            RaycastHit closestHit = default;
            bool foundHit = false;
            float closestDistance = float.MaxValue;
            for (int i = 0; i < castCount; i++)
            {
                var candidate = _castResults[i];
                if (candidate.collider == null || candidate.collider.TryGetComponent<ShieldWallCollider>(out _) ||
                    IsOwnerCollider(candidate.collider, projectileData, ghostOwnerLookup) ||
                    candidate.distance >= closestDistance)
                {
                    continue;
                }

                closestHit = candidate;
                closestDistance = candidate.distance;
                foundHit = true;
            }

            if (movementSystem.Shelters.Cast(transform.position, travelDirection,
                    Mathf.Min(distanceThisFrame, closestDistance), CurrentCollisionRadius, out var shelterHit))
            {
                float damage = GetSignedSizeDelta(weaponData, projectileData, shelterHit.Point);
                float exitDistance = shelterHit.IsWall ? shelterHit.ExitDistance : shelterHit.Distance;
                Vector3 exit = transform.position + travelDirection * (exitDistance + BounceSurfaceOffset);
                bool penetrated = TrySpendPenetration(exit, true);
                movementSystem.DamageShelter(in shelterHit, damage, penetrated);
                if (penetrated)
                {
                    PublishServerTrajectorySegment(weaponData, -1f);
                    return true;
                }

                RequestCardParticles(in projectileData, Cards.CardParticleTrigger.Impact, shelterHit.Point, shelterHit.Normal);
                RequestImpactSound(shelterHit.Point, weaponData, projectileData);
                SpawnImpactEffect(weaponData, shelterHit.Point, shelterHit.Normal, 0f, damage, CurrentProjectileScale);
                HandleGeometryImpact(shelterHit.Point);
                return true;
            }

            if (projectileData.TracksPlayers != 0 && movementSystem.TryHitMirrorImage(
                    projectileData.OwnerNetworkId, transform.position, travelDirection,
                    Mathf.Min(distanceThisFrame, closestDistance), CurrentCollisionRadius, out var mirrorHit))
            {
                if (weaponData.ProjectileHitVfxPrefab != null)
                    SpawnImpactEffect(weaponData, mirrorHit, -travelDirection, 0f, 0f, CurrentProjectileScale);
                RequestImpactSound(mirrorHit, weaponData, projectileData);
                HandleGeometryImpact(mirrorHit);
                return true;
            }

            if (!foundHit)
            {
                return false;
            }

            if (!IsPlayerCollider(closestHit.collider) &&
                TryPenetrateGeometry(closestHit.collider, closestHit.point,
                    travelDirection, closestHit.normal))
            {
                return true;
            }

            float hitFraction = distanceThisFrame > 0.000001f
                ? Mathf.Clamp01(closestHit.distance / distanceThisFrame)
                : 0f;
            float impactElapsed = trajectoryElapsedSeconds >= 0f
                ? Mathf.Lerp(previousTrajectoryElapsed,
                    trajectoryElapsedSeconds, hitFraction)
                : -1f;
            float impactDistance = trajectoryElapsedSeconds >= 0f
                ? _distanceTravelled + closestHit.distance
                : -1f;
            if (TryBounce(closestHit.collider, closestHit.point, closestHit.normal,
                    weaponData, impactElapsed, impactDistance))
            {
                HandleCollision(closestHit.collider, closestHit.point, closestHit.normal,
                    weaponData, projectileData, world, playerGhostLookup, ghostOwnerLookup,
                    bounced: true);
                return true;
            }

            HandleCollision(closestHit.collider, closestHit.point, closestHit.normal, weaponData,
                projectileData, world, playerGhostLookup, ghostOwnerLookup);
            return true;
        }

        internal static bool IsPierceableMapSurface(Collider geometry, Vector3 normal) =>
            geometry != null && !HasTagInHierarchy(geometry, UnpenetrableTag) &&
            (!IsOnLayerInHierarchy(geometry, "Ground") ||
             (normal.sqrMagnitude > 0.001f && Mathf.Abs(normal.y) < 0.5f));

        private bool CanPenetrateGeometry(Collider geometry, Vector3 normal) =>
            _remainingWallPenetrations > 0 && IsPierceableMapSurface(geometry, normal);

        private bool TryPenetrateGeometry(Collider geometry, Vector3 impactPosition,
            Vector3 travelDirection, Vector3 normal, bool publishServerState = true)
        {
            if (!CanPenetrateGeometry(geometry, normal))
            {
                return false;
            }

            Vector3 direction = travelDirection.sqrMagnitude > 0.0001f
                ? travelDirection.normalized
                : transform.forward;
            float searchDistance = geometry.bounds.size.magnitude + CurrentCollisionRadius + BounceSurfaceOffset;
            var reverseRay = new Ray(impactPosition + direction * searchDistance, -direction);
            if (!geometry.Raycast(reverseRay, out RaycastHit exitHit, searchDistance + BounceSurfaceOffset))
                return false;

            Vector3 clearance = exitHit.normal * (CurrentCollisionRadius + BounceSurfaceOffset);
            return TrySpendPenetration(exitHit.point + clearance, publishServerState);
        }

        private bool TrySpendPenetration(Vector3 exit, bool publishServerState)
        {
            if (_remainingWallPenetrations <= 0)
                return false;

            _distanceTravelled += Vector3.Distance(transform.position, exit);
            transform.position = exit;
            _remainingWallPenetrations--;

            if (publishServerState && GhostGameObject != null &&
                GhostGameObject.IsGhostLinked())
            {
                var projectileData =
                    GhostGameObject.ReadGhostComponentData<ProjectileData>();
                projectileData.SignedSizeDelta *= _wallDamageRetention;
                projectileData.WallPenetrations = _remainingWallPenetrations;
                projectileData.Position = transform.position;
                projectileData.Velocity = _velocity;
                projectileData.MotionRevision++;
                GhostGameObject.WriteGhostComponentData(projectileData);
            }
            return true;
        }

        private static bool IsOnLayerInHierarchy(Collider collider,
            string layerName)
        {
            int targetLayer = LayerMask.NameToLayer(layerName);
            for (Transform current = collider != null ? collider.transform : null;
                 current != null; current = current.parent)
            {
                if (current.gameObject.layer == targetLayer)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasTagInHierarchy(Collider collider, string tagName)
        {
            for (Transform current = collider != null ? collider.transform : null;
                 current != null; current = current.parent)
            {
                if (current.gameObject.CompareTag(tagName))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryBounce(Collider hitCollider, Vector3 impactPosition,
            Vector3 impactNormal, WeaponData weaponData,
            float trajectoryImpactElapsedSeconds = -1f,
            float trajectoryImpactDistance = -1f)
        {
            // Bounce counts apply only to world geometry. Player colliders can live
            // on child objects, so enforce the rule here as well as at call sites.
            if (IsPlayerCollider(hitCollider) || _runtimeMaxBounces <= 0 ||
                _bounceCount >= _runtimeMaxBounces)
            {
                return false;
            }

            Vector3 normal = impactNormal.sqrMagnitude > 0.0001f
                ? impactNormal.normalized
                : -_velocity.normalized;
            transform.position = impactPosition + normal *
                (CurrentCollisionRadius + BounceSurfaceOffset);
            if (trajectoryImpactElapsedSeconds >= 0f)
            {
                _localTime = _trajectoryAgeOffset +
                             trajectoryImpactElapsedSeconds;
                _distanceTravelled = Mathf.Max(_distanceTravelled,
                    trajectoryImpactDistance);
            }
            _velocity = Vector3.Reflect(_velocity, normal) *
                        _bounceVelocityRetention;
            _bounceCount++;

            if (_velocity.sqrMagnitude > 0.0001f)
            {
                transform.rotation = Quaternion.LookRotation(_velocity.normalized);
            }

            if (!PublishServerTrajectorySegment(weaponData,
                    trajectoryImpactElapsedSeconds))
            {
                PublishServerMotionState();
            }

            return true;
        }

        private bool PublishServerTrajectorySegment(WeaponData weaponData,
            float trajectoryImpactElapsedSeconds)
        {
            if (GhostGameObject == null || !GhostGameObject.IsGhostLinked() ||
                GhostGameObject.Role != MultiplayerRole.Server)
            {
                return false;
            }

            var projectileData =
                GhostGameObject.ReadGhostComponentData<ProjectileData>();
            if (projectileData.UsesTrajectory == 0 ||
                !GhostGameObject.TryReadSingleton(out NetworkTime networkTime) ||
                !networkTime.ServerTick.IsValid)
            {
                return false;
            }

            uint segmentStartTick =
                networkTime.ServerTick.TickIndexForValidTick;
            if (trajectoryImpactElapsedSeconds >= 0f &&
                GhostGameObject.TryReadSingleton(out ClientServerTickRate tickRate))
            {
                tickRate.ResolveDefaults();
                float fixedTimeStep = tickRate.SimulationFixedTimeStep;
                if (fixedTimeStep > 0f)
                {
                    uint wholeTickOffset = (uint)Mathf.Max(0,
                        Mathf.FloorToInt(_localTime / fixedTimeStep));
                    segmentStartTick = projectileData.SpawnTick +
                                       wholeTickOffset;
                }
            }
            projectileData.Position = transform.position;
            projectileData.Velocity = _velocity;
            projectileData.BounceCount = _bounceCount;
            projectileData.Age = _localTime;
            projectileData.TrajectoryOrigin = transform.position;
            projectileData.TrajectoryInitialVelocity = _velocity;
            projectileData.TrajectoryAcceleration = _trajectory.Acceleration;
            projectileData.TrajectoryStartTick = segmentStartTick;
            projectileData.TrajectoryAgeOffset = _localTime;
            projectileData.TrajectoryDistanceOffset = _distanceTravelled;
            projectileData.MotionRevision++;
            GhostGameObject.WriteGhostComponentData(projectileData);

            ApplyTrajectoryState(projectileData);
            return true;
        }

        private void PublishServerMotionState()
        {
            if (GhostGameObject == null || !GhostGameObject.IsGhostLinked() ||
                GhostGameObject.Role != MultiplayerRole.Server)
            {
                return;
            }

            var projectileData = GhostGameObject.ReadGhostComponentData<ProjectileData>();
            projectileData.Position = transform.position;
            projectileData.Velocity = _velocity;
            projectileData.TargetPosition = _guidedTarget;
            projectileData.HasHomingTarget = _hasGuidedTarget ? (byte)1 : (byte)0;
            projectileData.BounceCount = _bounceCount;
            projectileData.Age = _localTime;
            projectileData.MotionRevision++;
            GhostGameObject.WriteGhostComponentData(projectileData);
        }

        private void ApplyServerMotionState(in ProjectileData projectileData)
        {
            SetGuidedTarget(projectileData.TargetPosition,
                projectileData.HasHomingTarget != 0);

            if (GhostGameObject == null || GhostGameObject.Role == MultiplayerRole.Server ||
                projectileData.MotionRevision == 0 ||
                projectileData.MotionRevision == _lastServerMotionRevision)
            {
                return;
            }

            Vector3 serverPosition = projectileData.Position;
            bool isFirstServerState = _lastServerMotionRevision == 0;
            bool isLocallyPredicted = GhostGameObject.Role == MultiplayerRole.ClientOwned;

            // The owning client is deliberately ahead of received snapshots by its
            // network latency. Treating that lead as position error causes repeated
            // backwards snaps at projectile speeds. Its launch data now matches the
            // server, so let prediction remain continuous and use the server only for
            // authoritative collision, damage, explosion and despawn.
            if (isLocallyPredicted)
            {
                _lastServerMotionRevision = projectileData.MotionRevision;
                return;
            }

            bool bounceStateChanged = projectileData.BounceCount != _bounceCount;
            bool hasLargePositionError =
                (transform.position - serverPosition).sqrMagnitude >
                HardReconciliationDistance * HardReconciliationDistance;

            // Normal snapshots are usually an interpolation tick or two behind the
            // locally simulated visual. Applying every one causes visible backwards
            // snaps. Only correct meaningful divergence or an authoritative bounce.
            if (isFirstServerState || bounceStateChanged || hasLargePositionError)
            {
                transform.position = serverPosition;
                _velocity = projectileData.Velocity;
                _bounceCount = projectileData.BounceCount;
                _localTime = projectileData.Age;
                _motionInitialized = true;

                if (_velocity.sqrMagnitude > 0.0001f)
                {
                    transform.rotation = Quaternion.LookRotation(_velocity.normalized);
                }
            }

            _lastServerMotionRevision = projectileData.MotionRevision;
        }

        private void DetonateFromFuse(WeaponData weaponData)
        {
            var projectileData = GhostGameObject.ReadGhostComponentData<ProjectileData>();
            var world = GhostGameObject.World;
            var movementSystem = world.GetExistingSystemManaged<ServerPlayerMovementSystem>();
            var playerGhostLookup = movementSystem.GetComponentLookup<PredictedPlayerGhost>();
            var ghostOwnerLookup = movementSystem.GetComponentLookup<GhostOwner>();
            Vector3 detonationPosition = transform.position;
            RequestCardParticles(in projectileData, Cards.CardParticleTrigger.Expiry,
                detonationPosition, -transform.forward, GetExplosionRadius(weaponData, projectileData));
            RequestImpactSound(detonationPosition, weaponData, projectileData, fuseDetonation: true);

            if (HasExplosion(weaponData, projectileData))
            {
                ApplyAreaOfEffectImpact(detonationPosition, weaponData, projectileData, world,
                    playerGhostLookup, ghostOwnerLookup);
            }
            HandleGeometryImpact(detonationPosition);

            if (weaponData.ProjectileHitVfxPrefab != null)
            {
                Vector3 effectDirection = _velocity.sqrMagnitude > 0.0001f
                    ? -_velocity.normalized
                    : Vector3.up;
                SpawnImpactEffect(weaponData, detonationPosition, effectDirection,
                    GetExplosionRadius(weaponData, projectileData),
                    GetSignedSizeDelta(weaponData, projectileData),
                    CurrentProjectileScale);
            }
        }

        private static bool IsOwnerCollider(Collider collider, in ProjectileData projectileData,
            ComponentLookup<GhostOwner> ghostOwnerLookup)
        {
            if (!IsPlayerCollider(collider) ||
                !GhostGameObject.TryFindGhostGameObject(collider.gameObject, out var hitGhostObject) ||
                !ghostOwnerLookup.HasComponent(hitGhostObject.LinkedEntity))
            {
                return false;
            }

            return ghostOwnerLookup[hitGhostObject.LinkedEntity].NetworkId == projectileData.OwnerNetworkId;
        }

        private static bool IsPlayerCollider(Collider collider)
        {
            if (collider == null)
            {
                return false;
            }

            int serverPlayerLayer = LayerMask.NameToLayer("ServerPlayer");
            for (Transform current = collider.transform; current != null;
                 current = current.parent)
            {
                if (current.gameObject.layer == serverPlayerLayer)
                {
                    return true;
                }
            }

            return false;
        }

        private void HandleCollision(Collider hitCollider, Vector3 impactPosition, Vector3 impactNormal,
            WeaponData weaponData, in ProjectileData projectileData, World world,
            ComponentLookup<PredictedPlayerGhost> playerGhostLookup,
            ComponentLookup<GhostOwner> ghostOwnerLookup, bool bounced = false)
        {
            var hitObject = hitCollider.gameObject;
            if (impactNormal.y >= 0.65f && !IsPlayerCollider(hitCollider))
            {
                world.GetExistingSystemManaged<ServerPlayerMovementSystem>()?.TryPlaceScorchedEarth(
                    projectileData.OwnerNetworkId, impactPosition, projectileData.AppliesSlow != 0);
            }
            if (bounced)
                RequestCardParticles(in projectileData, Cards.CardParticleTrigger.Bounce, impactPosition, impactNormal);

            RequestCardParticles(in projectileData, Cards.CardParticleTrigger.Impact, impactPosition, impactNormal,
                GetExplosionRadius(weaponData, projectileData));
            RequestImpactSound(impactPosition, weaponData, projectileData, bounced);
            if (HasExplosion(weaponData, projectileData))
            {
                ApplyAreaOfEffectImpact(impactPosition, weaponData, projectileData, world,
                    playerGhostLookup, ghostOwnerLookup,
                    IsPlayerCollider(hitCollider) ? Vector3.zero : impactNormal);
                if (!bounced)
                    HandleGeometryImpact(impactPosition);
            }
            else if (IsPlayerCollider(hitCollider))
            {
                HandlePlayerImpact(hitObject, impactPosition, world, projectileData, playerGhostLookup,
                    ghostOwnerLookup);
            }
            else if (!bounced)
            {
                HandleGeometryImpact(impactPosition);
            }

            if (weaponData.ProjectileHitVfxPrefab != null)
            {
                var normal = impactNormal.sqrMagnitude > 0.0001f ? impactNormal : -transform.forward;
                SpawnImpactEffect(weaponData, impactPosition, normal,
                    GetExplosionRadius(weaponData, projectileData),
                    GetSignedSizeDelta(weaponData, projectileData),
                    CurrentProjectileScale);
            }
        }

        private static void SpawnImpactEffect(WeaponData weaponData, Vector3 position,
            Vector3 effectDirection, float explosionRadius, float signedSizeDelta,
            float projectileScale)
        {
            float effectScale = explosionRadius > 0f
                ? Mathf.Max(0.01f, explosionRadius)
                : Mathf.Max(0.75f, projectileScale * 1.5f);
            GhostSpawner.GhostReference effectPrefab = weaponData.ProjectileHitVfxPrefab;
            if (explosionRadius > 0f && WeaponManager.Instance != null)
            {
                // Explosive Payload uses the existing expanding AOE-range effect so
                // every player can read the card's actual gameplay radius.
                effectPrefab = WeaponManager.Instance.GetExplosionImpactVfx(signedSizeDelta) ??
                               effectPrefab;
            }

            if (effectPrefab == null) return;
            GhostSpawner.SpawnGhostPrefab(effectPrefab,
                position,
                Quaternion.LookRotation(effectDirection),
                GhostGameObject.GenerateRandomHash(),
                effectScale);
        }

        private void ApplyAreaOfEffectImpact(Vector3 impactPosition, WeaponData weaponData,
            in ProjectileData projectileData, World world,
            ComponentLookup<PredictedPlayerGhost> playerGhostLookup,
            ComponentLookup<GhostOwner> ghostOwnerLookup, Vector3 surfaceNormal = default)
        {
            var movementSystem = world.GetExistingSystemManaged<ServerPlayerMovementSystem>();
            var serverCurrentTick = GhostGameObject.GetCurrentTick();
            movementSystem.ApplyRuntimeAreaDamage(
                impactPosition,
                GetExplosionRadius(weaponData, projectileData),
                projectileData.OwnerNetworkId,
                GetSignedSizeDelta(weaponData, projectileData, impactPosition),
                Mathf.Abs(projectileData.BleedDamagePerSecond) > 0f
                    ? PlayerResizeEffect.None
                    : weaponData.ResizeEffect,
                weaponData.ResizeEffectDuration,
                projectileData.AppliesSlow != 0 ? projectileData.SlowPercent : 0f,
                projectileData.AppliesSlow != 0 ? projectileData.SlowDuration : 0f,
                projectileData.BleedDamagePerSecond,
                projectileData.BleedDuration,
                projectileData.LifeStealPercent,
                projectileData.GravityWellPullStrength,
                serverCurrentTick,
                playerGhostLookup,
                ghostOwnerLookup,
                surfaceNormal);
        }

        private void HandleGeometryImpact(Vector3 impactPosition)
        {
            DrawGizmoAtPosition(impactPosition);
            GhostGameObject.DestroyEntity();
        }

        private static void RequestCardParticles(in ProjectileData data, Cards.CardParticleTrigger trigger,
            Vector3 position, Vector3 direction, float areaRadius = 0f)
        {
            var stacks = GetCardParticleStacks(in data);
            if (Cards.CardParticleEffects.HasLayers(stacks.Mask, trigger))
                VisualEffectManager.ServerInstance?.Server_RequestCardParticles(stacks,
                    trigger, position, direction, areaRadius);
        }

        private static Cards.CardParticleStacks GetCardParticleStacks(in ProjectileData data) =>
            new Cards.CardParticleStacks { Low = data.CardParticleStackLow, High = data.CardParticleStackHigh,
                EmissionPercent = data.CardParticleEmissionPercent };

        private void RequestImpactSound(Vector3 impactPosition,
            WeaponData weaponData, in ProjectileData projectileData, bool bounced = false,
            bool fuseDetonation = false)
        {
            if (VisualEffectManager.ServerInstance != null)
            {
                float radius = GetExplosionRadius(weaponData, projectileData);
                var stacks = GetCardParticleStacks(in projectileData);
                var catalog = WeaponManager.Instance?.CardModifierCatalog;
                var cloud = radius > 0f && !bounced
                    ? ResolveExplosionCloud(catalog, stacks, fuseDetonation)
                    : SpellCloudFamily.None;
                VisualEffectManager.ServerInstance.Server_RequestProjectileImpactSound(
                    impactPosition, GetImpactSizeTier(weaponData, projectileData),
                    radius, bounced ? default : GhostGameObject.Guid, bounced, (byte)cloud,
                    radius > 0f && !bounced && projectileData.GravityWellPullStrength > 0f,
                    radius > 0f && !bounced && projectileData.AppliesSlow != 0, radius,
                    radius > 0f && !bounced
                        ? ResolveSmokeAccent(catalog, stacks)
                        : 0u);
            }
        }

        private static uint ResolveSmokeAccent(Cards.CardModifierCatalog catalog, Cards.CardParticleStacks stacks)
        {
            if (catalog == null || stacks.Mask == 0)
                return 0;

            Color32 selected = default;
            int best = -1;
            for (int i = 0; i < catalog.Cards.Count && i < Cards.CardParticleEffects.CatalogCapacity; i++)
            {
                var card = catalog.Cards[i];
                int stackCount = stacks.CountAt(i);
                if (card == null || stackCount == 0 || card.CardId is 7 or 35 or 41)
                    continue;

                Color colour = SpellTraceStyle.GetCardColour(card);
                int priority = stackCount * 4 + (int)card.Rarity;
                if (colour.a <= 0 || priority <= best)
                    continue;

                selected = colour;
                best = priority;
            }

            return best < 0 ? 0u : 0xff000000u | ((uint)selected.r << 16) |
                ((uint)selected.g << 8) | selected.b;
        }

        private static SpellCloudFamily ResolveExplosionCloud(Cards.CardModifierCatalog catalog,
            Cards.CardParticleStacks stacks, bool fuseDetonation)
        {
            if (catalog == null || stacks.Mask == 0)
                return SpellCloudFamily.None;

            var family = SpellCloudFamily.None;
            bool hasAirburst = false;
            for (int i = 0; i < catalog.Cards.Count && i < Cards.CardParticleEffects.CatalogCapacity; i++)
            {
                var card = catalog.Cards[i];
                if (card == null || stacks.CountAt(i) == 0)
                    continue;

                // Airburst takes priority on fuse detonation, including combined builds.
                if (card.CardId == 41)
                {
                    if (fuseDetonation)
                        return SpellCloudFamily.Airburst;
                    hasAirburst = true;
                }
                if (!card.IsWorkshopCard && card.Kind == Cards.CardModifierKind.GrenadeLauncher)
                    family = SpellCloudFamily.Grenade;
                else if (!card.IsWorkshopCard && card.Kind == Cards.CardModifierKind.ExplosionRadius &&
                    family == SpellCloudFamily.None)
                    family = SpellCloudFamily.Payload;
            }

            return hasAirburst && family == SpellCloudFamily.None ? SpellCloudFamily.Airburst : family;
        }

        private byte GetImpactSizeTier(WeaponData weaponData,
            in ProjectileData projectileData)
        {
            float effectiveScale = CurrentProjectileScale;
            float explosionRadius = GetExplosionRadius(weaponData, projectileData);
            if (explosionRadius > 0f && weaponData.AoeRadius > 0.01f)
            {
                effectiveScale = Mathf.Max(effectiveScale,
                    explosionRadius / weaponData.AoeRadius);
            }

            if (effectiveScale < 0.8f)
            {
                return 0;
            }

            return effectiveScale > 1.35f ? (byte)2 : (byte)1;
        }

        private void HandlePlayerImpact(GameObject hitObject, Vector3 impactPosition, World world,
            ProjectileData projectileData,
            ComponentLookup<PredictedPlayerGhost> playerGhostLookup, ComponentLookup<GhostOwner> ghostOwnerLookup)
        {
            var weaponData = WeaponManager.Instance.WeaponRegistry.GetWeaponData(projectileData.WeaponID);
            int shooterNetworkId = projectileData.OwnerNetworkId;

            var serverCurrentTick = GhostGameObject.GetCurrentTick();

            if (GhostGameObject.TryFindGhostGameObject(hitObject, out var hitGhostObject) &&
                playerGhostLookup.HasComponent(hitGhostObject.LinkedEntity))
            {
                // Get the owner of the hit player and compare it to the projectile's owner.
                var hitPlayerOwner = ghostOwnerLookup[hitGhostObject.LinkedEntity];
                int targetNetworkId = hitPlayerOwner.NetworkId;

                if (targetNetworkId != shooterNetworkId)
                {
                    Debug.Log(
                        $"2 hitPlayerOwner.NetworkId: {hitPlayerOwner.NetworkId.ToString()}, projectileData.OwnerNetworkId: {projectileData.OwnerNetworkId.ToString()}");
                    world.GetExistingSystemManaged<ServerPlayerMovementSystem>()
                        .ApplyIncomingWeaponDamage(hitGhostObject.LinkedEntity,
                            shooterNetworkId,
                            GetSignedSizeDelta(weaponData, projectileData, impactPosition),
                            Mathf.Abs(projectileData.BleedDamagePerSecond) > 0f
                                ? PlayerResizeEffect.None
                                : weaponData.ResizeEffect,
                            weaponData.ResizeEffectDuration,
                            projectileData.AppliesSlow != 0 ? projectileData.SlowPercent : 0f,
                            projectileData.AppliesSlow != 0 ? projectileData.SlowDuration : 0f,
                            projectileData.BleedDamagePerSecond,
                            projectileData.BleedDuration,
                            projectileData.LifeStealPercent,
                            serverCurrentTick,
                            playerGhostLookup,
                            ghostOwnerLookup);

                    DrawGizmoAtPosition(impactPosition);
                    GhostGameObject.DestroyEntity();
                }
            }
        }

        private static bool HasExplosion(WeaponData weaponData,
            in ProjectileData projectileData)
        {
            return projectileData.HasExplosion != 0 ||
                   weaponData.Behavior == ProjectileBehavior.AreaOfEffect;
        }

        private static float GetExplosionRadius(WeaponData weaponData,
            in ProjectileData projectileData)
        {
            return projectileData.HasExplosion != 0
                ? Mathf.Max(0f, projectileData.ExplosionRadius)
                : weaponData.Behavior == ProjectileBehavior.AreaOfEffect
                    ? Mathf.Max(0f, weaponData.AoeRadius)
                    : 0f;
        }

        private float GetSignedSizeDelta(WeaponData weaponData,
            in ProjectileData projectileData, Vector3? impactPosition = null)
        {
            float distance = _distanceTravelled + (impactPosition.HasValue
                ? Vector3.Distance(transform.position, impactPosition.Value) : 0f);
            float baseDelta = projectileData.SignedSizeDelta *
                Cards.WeaponModifierResolver.EvaluateDamageFalloff(projectileData.DamageFalloff, distance);
            return _growsOverDistance
                ? baseDelta * (1f + _distanceTravelled * _growthPerMetre)
                : baseDelta;
        }

        private static void DrawGizmoAtPosition(Vector3 position)
        {
            var color = Color.yellow;
            const float duration = 4.0f; // How long the gizmo will be visible in seconds
            const float size = 0.25f; // The length of the lines for the cross marker

            Debug.DrawRay(position - Vector3.up * size, Vector3.up * size * 2, color, duration);
            Debug.DrawRay(position - Vector3.right * size, Vector3.right * size * 2, color, duration);
            Debug.DrawRay(position - Vector3.forward * size, Vector3.forward * size * 2, color, duration);
        }

    }
}
