using UnityEngine;
using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using Unity.Mathematics;
using Unity.NetCode;

namespace Unity.MP_FPS
{
    public struct ClientSpawnVfxRpc : IRpcCommand
    {
        public int OwnerNetworkId;
        public uint WeaponId;
    }

    public struct ClientHitConfirmedRpc : IRpcCommand
    {
        public int AttackerNetworkId;
    }

    public struct ClientSpawnPlayerExplosionRpc : IRpcCommand
    {
        public float3 Position;
    }

    public struct ClientProjectileImpactSoundRpc : IRpcCommand
    {
        public float3 Position;
        public byte SizeTier;
        public float ExplosionRadius;
        public Unity.Entities.Hash128 FinishedProjectile;
        public bool Bounced;
        public byte CloudFamily;
        public bool Gravity;
        public bool Ice;
        public float GravityReach;
        public uint SmokeAccent;
    }

    internal enum SpellCloudFamily : byte
    {
        None,
        Payload,
        Airburst,
        Grenade
    }

    public struct ClientMirrorImageRpc : IRpcCommand
    {
        public int OwnerNetworkId;
        public int Slot;
        public float3 Position;
        public float Duration;
        public uint WeaponId;
    }

    public struct ClientCameraBlastRpc : IRpcCommand
    {
        public float3 Position;
        public float Radius;
    }

    public struct ClientHeavyFootedImpactRpc : IRpcCommand
    {
        public float3 Position;
        public float3 Normal;
        public float Radius;
    }

    public struct ClientCardParticlesRpc : IRpcCommand
    {
        public ulong StackLow;
        public ulong StackHigh;
        public byte EmissionPercent;
        public byte Trigger;
        public float3 Position;
        public float3 Direction;
        public float AreaRadius;
    }

    public class VisualEffectManager : GhostSingleton<VisualEffectManager>, IUpdateServer, IUpdateClient, IGhostManager
    {
        private Queue<ClientSpawnVfxRpc> _vfxQueue = new();
        private Queue<ClientSpawnPlayerExplosionRpc> m_PlayerExplosionQueue = new();
        private Queue<ClientProjectileImpactSoundRpc> m_ProjectileImpactSoundQueue = new();
        private Queue<ClientHitConfirmedRpc> m_HitConfirmationQueue = new();
        private readonly Queue<ClientHeavyFootedImpactRpc> m_HeavyFootedQueue = new();
        private readonly Queue<ClientMirrorImageRpc> m_MirrorImageQueue = new();
        private readonly Queue<ClientCameraBlastRpc> m_CameraBlastQueue = new();
        private readonly List<HeavyFootedImpact> m_HeavyFootedPool = new();
        private readonly Queue<ClientCardParticlesRpc> m_CardParticlesQueue = new();
        private HashSet<ulong> m_PendingHitConfirmationKeys = new();
        public float LastLocalDeflectTime { get; private set; } = float.NegativeInfinity;
        public float LastLocalHitTime { get; private set; } = float.NegativeInfinity;

        [SerializeField] private GameObject m_PlayerExplosionPrefab;
        [SerializeField] private Shader m_HeavyFootedSurface;
        [SerializeField] private Shader m_HeavyFootedDecal;
        [SerializeField] private SoundDef m_HeavyFootedSlam;
        [SerializeField] private Material m_HeavyFootedDust;
        [SerializeField, Tooltip("Non-spatial confirmation played only for the player whose attack hit an opponent.")]
        private SoundDef m_HitMarkerSound;
        [SerializeField, Tooltip("Spatial impact sound for projectiles below the normal size range.")]
        private SoundDef m_SmallProjectileImpactSound;
        [SerializeField, Tooltip("Spatial impact sound for normal-sized projectiles.")]
        private SoundDef m_MediumProjectileImpactSound;
        [SerializeField, Tooltip("Spatial impact sound for projectiles above the normal size range.")]
        private SoundDef m_LargeProjectileImpactSound;
        [SerializeField, Range(0.1f, 1f),
         Tooltip("Base muzzle flash size before it is scaled by the firing player's size.")]
        private float m_MuzzleFlashScale = 0.5f;

        public void Server_RequestVfx(int ownerNetworkId, uint weaponId)
        {
            _vfxQueue.Enqueue(new ClientSpawnVfxRpc
            {
                OwnerNetworkId = ownerNetworkId,
                WeaponId = weaponId
            });
        }

        public void Server_RequestHitConfirmation(int attackerNetworkId,
            uint hitTick)
        {
            // Scatter shots and area effects can damage several players during the
            // same simulation tick. Present one clean confirmation for the attack.
            ulong key = ((ulong)(uint)attackerNetworkId << 32) | hitTick;
            if (!m_PendingHitConfirmationKeys.Add(key))
            {
                return;
            }

            m_HitConfirmationQueue.Enqueue(new ClientHitConfirmedRpc
            {
                AttackerNetworkId = attackerNetworkId
            });
        }

        public void Server_RequestDeflectConfirmation(int defenderNetworkId, uint hitTick)
        {
            // Positive IDs carry hit confirmations. Complementing a valid owner ID
            // reserves a separate cue which older clients safely ignore.
            if (defenderNetworkId > 0)
                Server_RequestHitConfirmation(~defenderNetworkId, hitTick);
        }

        public void Server_RequestPlayerExplosion(Vector3 position)
        {
            m_PlayerExplosionQueue.Enqueue(new ClientSpawnPlayerExplosionRpc
            {
                Position = position
            });
        }

        public void Server_RequestProjectileImpactSound(Vector3 position,
            byte sizeTier, float explosionRadius, Unity.Entities.Hash128 finishedProjectile, bool bounced,
            byte cloudFamily, bool gravity, bool ice, float gravityReach, uint smokeAccent)
        {
            m_ProjectileImpactSoundQueue.Enqueue(new ClientProjectileImpactSoundRpc
            {
                Position = position,
                SizeTier = sizeTier,
                ExplosionRadius = explosionRadius,
                FinishedProjectile = finishedProjectile,
                Bounced = bounced,
                CloudFamily = cloudFamily,
                Gravity = gravity,
                Ice = ice,
                GravityReach = gravityReach,
                SmokeAccent = smokeAccent
            });
        }

        internal void Server_RequestMirrorImage(in ClientMirrorImageRpc image) => m_MirrorImageQueue.Enqueue(image);

        public void Server_RequestCameraBlast(Vector3 position, float radius)
        {
            m_CameraBlastQueue.Enqueue(new ClientCameraBlastRpc { Position = position, Radius = radius });
        }

        public void Server_RequestHeavyFootedImpact(Vector3 position, Vector3 normal, float radius)
        {
            m_HeavyFootedQueue.Enqueue(new ClientHeavyFootedImpactRpc
            {
                Position = position,
                Normal = normal,
                Radius = radius
            });
        }

        private void PlayHeavyFootedImpact(in ClientHeavyFootedImpactRpc impact)
        {
            if (!m_HeavyFootedSurface || !m_HeavyFootedDecal)
                return;

            foreach (var effect in m_HeavyFootedPool)
            {
                if (!effect.gameObject.activeSelf)
                {
                    effect.Play(impact.Position, impact.Normal, impact.Radius);
                    return;
                }
            }

            var instance = new GameObject("Heavy Footed Impact");
            instance.transform.SetParent(transform, false);
            var added = instance.AddComponent<HeavyFootedImpact>();
            added.Initialize(m_HeavyFootedSurface, m_HeavyFootedDecal, m_HeavyFootedDust);
            m_HeavyFootedPool.Add(added);
            added.Play(impact.Position, impact.Normal, impact.Radius);
        }

        public void Server_RequestCardParticles(Cards.CardParticleStacks stacks, Cards.CardParticleTrigger trigger,
            Vector3 position, Vector3 direction, float areaRadius = 0f)
        {
            m_CardParticlesQueue.Enqueue(new ClientCardParticlesRpc
            {
                StackLow = stacks.Low,
                StackHigh = stacks.High,
                EmissionPercent = stacks.EmissionPercent,
                Trigger = (byte)trigger,
                Position = position,
                Direction = direction,
                AreaRadius = areaRadius
            });
        }

        [SerializeField] private Material m_DeployableShieldMaterial;
        [SerializeField] private Material m_OrbitalRuneMaterial;
        [SerializeField] private Material m_ScorchedRingMaterial;
        [SerializeField] private Material m_FrozenScorchedMaterial;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset m_SolarImpact;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset m_RicochetFlash;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset m_ReloadGlyphs;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset[] m_PayloadClouds;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset[] m_AirburstClouds;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset[] m_GrenadeClouds;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset m_GravityCollapse;
        [SerializeField] private UnityEngine.VFX.VisualEffectAsset m_IceImpact;
        [SerializeField] private Material m_OrbitalMist;
        [SerializeField] private Material m_ScorchEmbers;
        [SerializeField] private Material m_FrostEmbers;
        [SerializeField] private Material m_BloodDrops;
        [SerializeField] private Material m_GrenadeSmoke;
        [SerializeField] private Material m_PiercingHeat;
        private readonly CHATGPT_Spell_Bursts_ m_SpellBursts = new();
        private readonly Dictionary<uint, Gradient> m_SmokeAccents = new();
        private uint m_CloudVariant;

        internal void PlayReloadGlyphs(Vector3 position) => m_SpellBursts.Play(m_ReloadGlyphs, position, 0.45f);

        private void PlayExplosionCloud(in ClientProjectileImpactSoundRpc impact)
        {
            var family = (SpellCloudFamily)impact.CloudFamily;
            var variants = family switch
            {
                SpellCloudFamily.Payload => m_PayloadClouds,
                SpellCloudFamily.Airburst => m_AirburstClouds,
                SpellCloudFamily.Grenade => m_GrenadeClouds,
                _ => m_PayloadClouds
            };
            if (variants == null || variants.Length == 0)
                return;

            bool fullSmoke = family is SpellCloudFamily.Airburst or SpellCloudFamily.Payload or SpellCloudFamily.Grenade;
            float radius = Mathf.Max(0.15f, impact.ExplosionRadius) * (fullSmoke ? 1f : .58f);
            int desiredLayers = fullSmoke ? (impact.ExplosionRadius >= 2f ? 3 : 2) : 1;
            // Preserve slots for flashes, ricochets, Gravity Well, and ice during a busy fight.
            int count = Mathf.Clamp(ParticleCullingSettings.Limits.Smoke - m_SpellBursts.ActiveCount, 0, desiredLayers);
            float phase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            int firstVariant = (int)(m_CloudVariant++ % (uint)variants.Length);
            for (int i = 0; i < count; i++)
            {
                var graph = variants[(firstVariant + i) % variants.Length];
                bool centre = i == 0;
                float angle = phase + i * 2.7f;
                float reach = centre ? 0f : radius * UnityEngine.Random.Range(0.46f, 0.53f);
                float rise = family == SpellCloudFamily.Grenade ? 0.40f : 0.25f;
                Vector3 offset = new(Mathf.Cos(angle) * reach, radius * (centre ? rise * 0.65f : rise), Mathf.Sin(angle) * reach);
                float spin = UnityEngine.Random.Range(16f, 38f) * (i % 2 == 0 ? 1f : -1f);
                Gradient accent = impact.SmokeAccent == 0 ? null : GetSmokeAccent(impact.SmokeAccent);
                // Contact flash leads. The centre ignites first, then the outer banks roll out.
                float delay = centre ? 0.025f : 0.065f + 0.055f * (i - 1);
                m_SpellBursts.Play(graph, impact.Position, radius * (centre ? 1.72f : 1.02f),
                    spin, offset, accent, delay);
            }
        }

        private Gradient GetSmokeAccent(uint packed)
        {
            if (m_SmokeAccents.TryGetValue(packed, out var gradient))
                return gradient;

            Color tint = new Color32((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed, 255);
            Color flame = Color.Lerp(tint.linear, Color.white, .15f);
            gradient = new Gradient();
            gradient.SetKeys(new[] {
                new GradientColorKey(flame * 1.85f, 0f),
                new GradientColorKey(flame * 3.1f, .12f),
                new GradientColorKey(flame * 2.45f, .24f),
                new GradientColorKey(Color.Lerp(new Color(.52f, .54f, .58f), tint * 1.08f, .78f), .48f),
                new GradientColorKey(Color.Lerp(new Color(.25f, .27f, .30f), tint * .65f, .72f), 1f)
            }, new[] {
                new GradientAlphaKey(.94f, 0f), new GradientAlphaKey(.94f, .37f),
                new GradientAlphaKey(.65f, .77f), new GradientAlphaKey(0f, 1f)
            });
            m_SmokeAccents.Add(packed, gradient);
            return gradient;
        }

        internal Material TrailAccentMaterial(CHATGPT_Trail_Accent_ accent) => accent switch
        {
            CHATGPT_Trail_Accent_.Bleed => m_BloodDrops,
            CHATGPT_Trail_Accent_.Smoke => m_GrenadeSmoke,
            CHATGPT_Trail_Accent_.Heat => m_PiercingHeat,
            CHATGPT_Trail_Accent_.Ice => m_FrostEmbers,
            _ => null
        };
        [SerializeField] private Material m_NullFieldDeployableShieldMaterial;

        private readonly OrbitalPortalVisuals m_OrbitalPortalVisuals = new();
        private readonly Queue<OrbitalPortalViewRpc> m_OrbitalPortalMessages = new();
        internal void PublishOrbitalPortal(OrbitalPortalViewRpc portal) => m_OrbitalPortalMessages.Enqueue(portal);

        private readonly DeployableShields m_ClientShelters = new();
        private readonly Dictionary<int, DeployableShieldStateRpc> m_ShieldUpdates = new();
        internal bool TryGetBlockingShieldDistance(Vector3 origin, Vector3 direction, float distance,
            int penetrations, out float shieldDistance)
        {
            shieldDistance = -1f;
            while (m_ClientShelters.Cast(origin, direction, distance, 0f, out var hit, shieldDistance))
            {
                shieldDistance = hit.Distance;
                if (penetrations <= 0)
                    return true;
                penetrations--;
            }
            return false;
        }

        internal void PublishShield(DeployableShieldStateRpc state) => m_ShieldUpdates[state.DeploymentId] = state;

        public override void OnGhostPreDestroy()
        {
            m_ClientShelters.Dispose();
            m_OrbitalPortalVisuals.Dispose();
            m_SpellBursts.Dispose();
            base.OnGhostPreDestroy();
        }

        public void UpdateServer(float deltaTime)
        {
            while (m_OrbitalPortalMessages.Count > 0)
                GhostGameObject.BroadcastRPC(m_OrbitalPortalMessages.Dequeue());

            foreach (var shield in m_ShieldUpdates.Values)
                GhostGameObject.BroadcastRPC(shield);
            m_ShieldUpdates.Clear();

            while (_vfxQueue.Count > 0)
            {
                var vfxRequest = _vfxQueue.Dequeue();
                GhostGameObject.BroadcastRPC(vfxRequest);
            }

            while (m_PlayerExplosionQueue.Count > 0)
            {
                GhostGameObject.BroadcastRPC(m_PlayerExplosionQueue.Dequeue());
            }

            while (m_ProjectileImpactSoundQueue.Count > 0)
            {
                GhostGameObject.BroadcastRPC(m_ProjectileImpactSoundQueue.Dequeue());
            }

            while (m_HitConfirmationQueue.Count > 0)
            {
                GhostGameObject.BroadcastRPC(m_HitConfirmationQueue.Dequeue());
            }
            m_PendingHitConfirmationKeys.Clear();
            while (m_MirrorImageQueue.Count > 0)
                GhostGameObject.BroadcastRPC(m_MirrorImageQueue.Dequeue());

            while (m_CameraBlastQueue.Count > 0)
                GhostGameObject.BroadcastRPC(m_CameraBlastQueue.Dequeue());

            while (m_HeavyFootedQueue.Count > 0)
                GhostGameObject.BroadcastRPC(m_HeavyFootedQueue.Dequeue());

            while (m_CardParticlesQueue.Count > 0)
                GhostGameObject.BroadcastRPC(m_CardParticlesQueue.Dequeue());
        }

        public void UpdateClient(float deltaTime)
        {
            while (GhostGameObject.ConsumeRPC(out OrbitalPortalViewRpc portal))
                m_OrbitalPortalVisuals.Apply(in portal, m_OrbitalRuneMaterial,
                    portal.Frost && m_FrozenScorchedMaterial ? m_FrozenScorchedMaterial : m_ScorchedRingMaterial,
                    portal.Phase == OrbitalPortalPhase.ScorchedEarth
                        ? (portal.Frost ? m_FrostEmbers : m_ScorchEmbers)
                        : m_OrbitalMist);
            m_OrbitalPortalVisuals.Tick(deltaTime);
            m_SpellBursts.Tick();

            while (GhostGameObject.ConsumeRPC(out DeployableShieldStateRpc shield))
            {
                Material material = shield.NullField != 0 && m_NullFieldDeployableShieldMaterial
                    ? m_NullFieldDeployableShieldMaterial : m_DeployableShieldMaterial;
                m_ClientShelters.Apply(shield, ServerInstance == null, material);
            }

            while (GhostGameObject.ConsumeRPC(out ClientMirrorImageRpc image))
            {
                if (!PlayerGhostManager.TryGetInstanceByRole(MultiplayerRole.ClientAll, out var manager) ||
                    !manager.TryGetPlayersByRole(MultiplayerRole.ClientAll, out var players))
                    continue;

                foreach (var player in players)
                {
                    if (player.GhostGameObject.Owner != image.OwnerNetworkId)
                        continue;

                    player.PresentMirrorImage(in image);
                    break;
                }
            }

            while (GhostGameObject.ConsumeRPC(out ClientHeavyFootedImpactRpc impact))
            {
                PlayHeavyFootedImpact(in impact);
                GameplayCameraShake.Blast(impact.Position, impact.Radius + 6f, 0.84f);
                if (m_HeavyFootedSlam != null && GameManager.Instance?.SoundSystem != null)
                    GameManager.Instance.SoundSystem.CreateEmitter(m_HeavyFootedSlam, (Vector3)impact.Position);
            }

            while (GhostGameObject.ConsumeRPC(out ClientCameraBlastRpc blast))
                GameplayCameraShake.Blast(blast.Position, blast.Radius + 4f, 0.64f);

            while (GhostGameObject.ConsumeRPC(out ClientCardParticlesRpc particles))
            {
                Vector3 direction = particles.Direction;
                Quaternion rotation = direction.sqrMagnitude > 0.0001f
                    ? Quaternion.LookRotation(direction) : Quaternion.identity;
                var stacks = new Cards.CardParticleStacks { Low = particles.StackLow, High = particles.StackHigh,
                    EmissionPercent = particles.EmissionPercent };
                Cards.CardParticleEffects.Play(stacks, (Cards.CardParticleTrigger)particles.Trigger,
                    particles.Position, rotation, areaRadius: particles.AreaRadius);
            }
            int localPlayerNetworkId = GetLocalPlayerNetworkId();

            while (GhostGameObject.ConsumeRPC(out ClientHitConfirmedRpc hitRpc))
            {
                if (localPlayerNetworkId > 0 && hitRpc.AttackerNetworkId == ~localPlayerNetworkId)
                {
                    LastLocalDeflectTime = Time.unscaledTime;
                    continue;
                }

                if (localPlayerNetworkId <= 0 || hitRpc.AttackerNetworkId != localPlayerNetworkId)
                    continue;

                LastLocalHitTime = Time.unscaledTime;
                if (m_HitMarkerSound != null && GameManager.Instance?.SoundSystem != null)
                {
                    // The confirmation belongs to the listener, not the impact
                    // location, so its SoundDef is configured as a 2D sound.
                    GameManager.Instance.SoundSystem.CreateEmitter(
                        m_HitMarkerSound, Vector3.zero);
                }
            }

            while (GhostGameObject.ConsumeRPC(out ClientSpawnPlayerExplosionRpc explosionRpc))
            {
                GameplayCameraShake.Blast(explosionRpc.Position, 9f, 0.68f);
                if (m_PlayerExplosionPrefab != null)
                {
                    Instantiate(m_PlayerExplosionPrefab, (Vector3)explosionRpc.Position,
                        Quaternion.identity);
                }
            }

            while (GhostGameObject.ConsumeRPC(out ClientProjectileImpactSoundRpc impactSoundRpc))
            {
                if (impactSoundRpc.FinishedProjectile.IsValid)
                {
                    if (GhostGameObject.TryFindWorldGhost(impactSoundRpc.FinishedProjectile, out var projectileGhost) &&
                        projectileGhost.TryGetComponent(out Projectile projectile))
                        projectile.FinishDefaultSpellTrace(impactSoundRpc.Position);
                    else
                        DefaultSpellTrace.FinishDespawnedProjectile(impactSoundRpc.FinishedProjectile, impactSoundRpc.Position);
                }

                float blastRadius = impactSoundRpc.ExplosionRadius;
                if (impactSoundRpc.Bounced)
                    m_SpellBursts.Play(m_RicochetFlash, impactSoundRpc.Position, 0.65f);
                if (impactSoundRpc.Gravity)
                    m_SpellBursts.Play(m_GravityCollapse, impactSoundRpc.Position,
                        Mathf.Clamp(Mathf.Max(blastRadius, impactSoundRpc.GravityReach) * 0.8f, 1.1f, 3.5f));
                else if (blastRadius > 0f && !impactSoundRpc.Bounced)
                {
                    m_SpellBursts.Play(m_SolarImpact, impactSoundRpc.Position, Mathf.Max(0.7f, blastRadius * 0.92f));
                    PlayExplosionCloud(in impactSoundRpc);
                }
                if (impactSoundRpc.Ice)
                    m_SpellBursts.Play(m_IceImpact, impactSoundRpc.Position, Mathf.Clamp(blastRadius * 0.45f, 0.55f, 2.1f),
                        delay: blastRadius > 0f && !impactSoundRpc.Bounced && !impactSoundRpc.Gravity ? 0.065f : 0f);
                float shakeRange = blastRadius > 0f ? blastRadius + 4f : 4f;
                float shakeStrength = blastRadius > 0f
                    ? Mathf.Clamp(0.41f + blastRadius * 0.082f, 0.41f, 0.9f)
                    : 0.13f + impactSoundRpc.SizeTier * 0.07f;
                GameplayCameraShake.Blast(impactSoundRpc.Position, shakeRange, shakeStrength);
                SoundDef impactSound = m_MediumProjectileImpactSound;
                if (impactSoundRpc.SizeTier == 0)
                {
                    impactSound = m_SmallProjectileImpactSound;
                }
                else if (impactSoundRpc.SizeTier >= 2)
                {
                    impactSound = m_LargeProjectileImpactSound;
                }

                if (impactSound != null && GameManager.Instance?.SoundSystem != null)
                {
                    GameManager.Instance.SoundSystem.CreateEmitter(
                        impactSound, (Vector3)impactSoundRpc.Position);
                }
            }

            while (GhostGameObject.ConsumeRPC(out ClientSpawnVfxRpc rpc))
            {
                // If the RPC is for the local player, skip it.
                // The local player already spawned their own VFX in the prediction system.
                if (localPlayerNetworkId != -1 && localPlayerNetworkId == rpc.OwnerNetworkId)
                {
                    continue;
                }

                // This is for a remote player. Find them and spawn the effect.
                if (PlayerGhostManager.TryGetInstanceByRole(MultiplayerRole.ClientAll, out var allPlayersManager) &&
                    allPlayersManager.TryGetPlayersByRole(MultiplayerRole.ClientAll, out var allPlayers) && allPlayers.Count > 0)
                {
                    foreach (var player in allPlayers)
                    {
                        if (player.GhostGameObject.Owner == rpc.OwnerNetworkId)
                        {
                            // This reliable RPC represents one accepted server shot.
                            // Play at a world position instead of parenting a pooled
                            // AudioSource beneath the animated remote hierarchy.
                            Transform shotOrigin = player.GetVisualShotOrigin(
                                rpc.WeaponId, false);
                            Vector3 soundPosition = shotOrigin != null
                                ? shotOrigin.position
                                : player.transform.position;
                            PlayWeaponFireSound(
                                rpc.WeaponId, soundPosition, 1.25f);

                            // Audio was handled synchronously above; the muzzle
                            // visual can continue loading asynchronously.
                            SpawnMuzzleFlash(player, rpc.WeaponId, false, false);
                            break;
                        }
                    }
                }
            }
        }

        private static int GetLocalPlayerNetworkId()
        {
            if (PlayerGhostManager.TryGetInstanceByRole(
                    MultiplayerRole.ClientOwned, out var playerManager) &&
                playerManager.TryGetPlayersByRole(
                    MultiplayerRole.ClientOwned, out var players) &&
                players.Count > 0)
            {
                var localPlayer = players[0];
                if (localPlayer != null && localPlayer.GhostGameObject != null)
                {
                    return localPlayer.GhostGameObject.Owner;
                }
            }

            return -1;
        }

        public static void PlayWeaponFireSound(uint weaponId, Vector3 position,
            float volume)
        {
            var weaponData = WeaponManager.Instance?.WeaponRegistry?
                .GetWeaponData(weaponId);
            if (weaponData?.WeaponFireSfx != null &&
                GameManager.Instance?.SoundSystem != null)
            {
                GameManager.Instance.SoundSystem.CreateEmitter(
                    weaponData.WeaponFireSfx, position, volume);
            }
        }

        public async void SpawnMuzzleFlash(PlayerGhost player, uint weaponId,
            bool isFirstPerson, bool playAudio = true,
            Task<PlayerGhost.FirstPersonLaunchPose> firstPersonLaunch = null)
        {
            try
            {
                if (player == null)
                {
                    Debug.Log("Cannot spawn muzzle flash: player is null");
                    return;
                }

                var weaponData = WeaponManager.Instance.WeaponRegistry.GetWeaponData(weaponId);
                if (weaponData == null)
                {
                    Debug.Log("Cannot spawn muzzle flash: weapon data is null");
                    return;
                }

                var spawnPoint = player.GetVisualShotOrigin(weaponId, isFirstPerson);
                if (spawnPoint == null)
                {
                    spawnPoint = player.transform; // Fallback
                }

                // Audio is gameplay feedback, so do not make it wait for the
                // asynchronous muzzle-flash load. Remote shots also receive a
                // small boost so they remain readable over the local weapon mix.
                if (playAudio)
                {
                    float shotVolume = isFirstPerson ? 1f : 1.25f;
                    PlayWeaponFireSound(weaponId, spawnPoint.position, shotVolume);
                }

                try
                {
                    var position = spawnPoint.position;
                    var rotation = spawnPoint.rotation;
                    var parent = spawnPoint;
                    bool useViewmodelLayer = isFirstPerson && player.UsesViewmodelCamera;
                    if (firstPersonLaunch != null)
                    {
                        var launch = await firstPersonLaunch;
                        position = launch.HandPosition;
                        rotation = launch.HandRotation;
                        parent = null;
                        useViewmodelLayer = launch.UseViewmodelLayer;
                    }

                    var vfxInstance = await weaponData.MuzzleFlashVfxPrefab.GhostPrefab.InstantiateAsync(
                        position, rotation, parent).Task;
                    if (vfxInstance == null)
                    {
                        Debug.LogWarning("Cannot spawn muzzle flash: vfx instance is null");
                        return;
                    }

                    if (useViewmodelLayer)
                    {
                        foreach (var child in vfxInstance.GetComponentsInChildren<Transform>(true))
                            child.gameObject.layer = (int)LayerIndex.FirstPersonOverlay;
                    }
                    vfxInstance.transform.localScale *= m_MuzzleFlashScale;
                    vfxInstance.AddComponent<DestroyAfterDelay>().Lifetime = 0.5f;

                    vfxInstance.SetActive(true);
                }
                catch (OperationCanceledException) when (firstPersonLaunch?.IsCanceled == true)
                {
                    // The local player despawned before the release pose was available.
                }
                catch (Exception e)
                {
                    Debug.LogError($"Failed to spawn muzzle flash: {e.Message}");
                }
            }
            catch (Exception e)
            {
                Debug.LogError("Error in SpawnMuzzleFlash: " + e.Message);
            }
        }

        private static void DrawGizmoAtPosition(Vector3 position)
        {
            var color = Color.red;
            const float duration = 4.0f; // How long the gizmo will be visible in seconds
            const float size = 0.5f; // The length of the lines for the cross marker

            Debug.DrawRay(position - Vector3.up * size, Vector3.up * size * 2, color, duration);
            Debug.DrawRay(position - Vector3.right * size, Vector3.right * size * 2, color, duration);
            Debug.DrawRay(position - Vector3.forward * size, Vector3.forward * size * 2, color, duration);
        }
    }
}
