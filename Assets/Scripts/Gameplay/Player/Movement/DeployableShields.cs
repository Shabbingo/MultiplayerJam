using System.Collections.Generic;
using Unity.Mathematics;
using Unity.NetCode;
using UnityEngine;
using UnityEngine.Rendering;

namespace Unity.MP_FPS
{
    public struct DeployableShieldStateRpc : IRpcCommand
    {
        public int Owner;
        public int DeploymentId;
        public float3 Feet;
        public float3 Forward;
        public float4 Dimensions;
        public float HealthFraction;
        public byte Parts;
        public byte NullField;
    }

    internal sealed class ShieldWallCollider : MonoBehaviour
    {
        internal static bool AllowsOutgoing(float forwardComponent) => forwardComponent > 0f;

        internal static bool TryCast(Vector3 origin, Vector3 direction, float distance, int mask,
            RaycastHit[] hits, out RaycastHit closest, float radius = 0f)
        {
            int count = radius > 0f
                ? UnityEngine.Physics.SphereCastNonAlloc(origin, radius, direction, hits, distance, mask,
                    QueryTriggerInteraction.Ignore)
                : UnityEngine.Physics.RaycastNonAlloc(origin, direction, hits, distance, mask,
                    QueryTriggerInteraction.Ignore);
            closest = default;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                if (!hit.collider || hit.distance >= nearest)
                    continue;

                if (hit.collider.TryGetComponent<ShieldWallCollider>(out var wall) &&
                    AllowsOutgoing(Vector3.Dot(direction, wall.transform.forward)))
                    continue;

                closest = hit;
                nearest = hit.distance;
            }
            return closest.collider != null;
        }
    }

    internal sealed class DeployableShields
    {
        private const byte Bubble = 1;
        private const byte Wall = 2;
        private const float WallThickness = 0.18f;
        private const float WallDistance = 1f;
        private const float MaximumLifetimeExtension = 3f;
        private readonly Dictionary<int, Shelter> m_Shelters = new();
        private readonly List<int> m_Expired = new();
        private float m_SyncTime;
        private int m_NextDeploymentId;

        internal sealed class Shelter
        {
            public DeployableShieldStateRpc State;
            public float Health;
            public float MaximumHealth;
            public float BubbleTime;
            public float WallTime;
            public float BubbleExtension;
            public float WallExtension;
            public float AbsorptionBonus;
            public GameObject Root;
            public Transform Dome;
            public Transform Barrier;
            public Mesh DomeMesh;
            public float DomeFront;
        }

        internal readonly struct Contact
        {
            public readonly Shelter Shelter;
            public readonly bool IsWall;
            public readonly float Distance;
            public readonly float ExitDistance;
            public readonly Vector3 Point;
            public readonly Vector3 Normal;

            public Contact(Shelter shelter, bool isWall, float distance, Vector3 point, Vector3 normal, float exitDistance = 0f)
            {
                Shelter = shelter;
                IsWall = isWall;
                Distance = distance;
                ExitDistance = exitDistance;
                Point = point;
                Normal = normal;
            }
        }

        internal void Deploy(int owner, Vector3 feet, Vector3 forward, in Cards.PlayerEffectValues effects,
            System.Action<DeployableShieldStateRpc> publish)
        {
            var bubble = effects.BubbleShield;
            var wall = effects.ShieldWall;
            float multiplier = GameSettings.Instance?.HostRules.ShieldHealthMultiplier ?? 1f;
            bubble.Health *= multiplier;
            wall.Health *= multiplier;
            byte parts = (byte)((bubble.Health > 0f ? Bubble : 0) | (wall.Health > 0f ? Wall : 0));
            if (parts == 0)
                return;

            var state = new DeployableShieldStateRpc
            {
                Owner = owner,
                DeploymentId = ++m_NextDeploymentId,
                Feet = feet,
                Forward = forward,
                Dimensions = new float4(bubble.Width, bubble.Height, wall.Width, wall.Height),
                HealthFraction = 1f,
                Parts = parts,
                NullField = effects.AbsorbsProjectiles ? (byte)1 : (byte)0
            };
            float health = bubble.Health + wall.Health;
            var shelter = new Shelter
            {
                State = state, Health = health, MaximumHealth = health, BubbleTime = bubble.Lifetime,
                WallTime = wall.Lifetime, AbsorptionBonus = effects.AbsorptionDurationBonus
            };
            m_Shelters.Add(state.DeploymentId, shelter);
            UpdateObjects(shelter, false, true);
            publish(state);
        }

        internal void Tick(float dt, System.Action<DeployableShieldStateRpc> publish)
        {
            m_SyncTime -= dt;
            m_Expired.Clear();
            foreach (var shelter in m_Shelters.Values)
            {
                shelter.BubbleTime -= dt;
                shelter.WallTime -= dt;
                byte oldParts = shelter.State.Parts;
                if (shelter.BubbleTime <= 0f) shelter.State.Parts &= unchecked((byte)~Bubble);
                if (shelter.WallTime <= 0f) shelter.State.Parts &= unchecked((byte)~Wall);
                if (oldParts != shelter.State.Parts)
                    UpdateObjects(shelter, false, true);
                if (oldParts != shelter.State.Parts || m_SyncTime <= 0f)
                    publish(shelter.State);
                if (shelter.State.Parts == 0)
                    m_Expired.Add(shelter.State.DeploymentId);
            }
            foreach (int id in m_Expired)
                Remove(id);
            if (m_SyncTime <= 0f)
                m_SyncTime = 0.5f;
        }

        internal void Apply(DeployableShieldStateRpc state, bool collider, Material material)
        {
            if (state.Parts == 0)
            {
                Remove(state.DeploymentId);
                return;
            }
            if (!m_Shelters.TryGetValue(state.DeploymentId, out var shelter))
            {
                shelter = new Shelter();
                m_Shelters.Add(state.DeploymentId, shelter);
            }
            else if (!shelter.State.Feet.Equals(state.Feet) || !shelter.State.Forward.Equals(state.Forward) ||
                     !shelter.State.Dimensions.Equals(state.Dimensions))
            {
                Remove(state.DeploymentId);
                shelter = new Shelter();
                m_Shelters.Add(state.DeploymentId, shelter);
            }
            else if (shelter.State.Parts == state.Parts && shelter.State.HealthFraction == state.HealthFraction &&
                     shelter.State.NullField == state.NullField)
            {
                return;
            }
            shelter.State = state;
            UpdateObjects(shelter, true, collider, material);
        }

        internal void Damage(in Contact hit, float damage, bool penetrated,
            System.Action<DeployableShieldStateRpc> publish)
        {
            Shelter shelter = hit.Shelter;
            if (shelter.State.Parts == 0 || damage <= 0f)
                return;
            if (!penetrated && shelter.State.NullField != 0)
            {
                if (hit.IsWall)
                    Extend(ref shelter.WallTime, ref shelter.WallExtension, shelter.AbsorptionBonus);
                else
                    Extend(ref shelter.BubbleTime, ref shelter.BubbleExtension, shelter.AbsorptionBonus);
            }

            shelter.Health = Mathf.Max(0f, shelter.Health - damage);
            shelter.State.HealthFraction = shelter.Health / shelter.MaximumHealth;
            if (shelter.Health <= 0f)
                shelter.State.Parts = 0;
            UpdateObjects(shelter, false, true);
            publish(shelter.State);
            if (shelter.State.Parts == 0)
                Remove(shelter.State.DeploymentId);
        }

        private static void Extend(ref float time, ref float total, float requested)
        {
            float added = Mathf.Min(requested, MaximumLifetimeExtension - total);
            total += added;
            time += added;
        }

        internal bool Cast(Vector3 origin, Vector3 direction, float distance, float radius,
            out Contact result, float afterDistance = -1f)
        {
            result = default;
            bool found = false;
            foreach (var shelter in m_Shelters.Values)
            {
                var state = shelter.State;
                Quaternion rotation = Quaternion.LookRotation(state.Forward, Vector3.up);
                Quaternion inverse = Quaternion.Inverse(rotation);
                Vector3 start = inverse * (origin - (Vector3)state.Feet);
                Vector3 ray = inverse * direction;
                float fraction = state.HealthFraction;
                if ((state.Parts & Wall) != 0 && !ShieldWallCollider.AllowsOutgoing(ray.z))
                {
                    float height = state.Dimensions.w * fraction;
                    var bounds = new Bounds(new Vector3(0f, height * 0.5f, WallDistance),
                        new Vector3(state.Dimensions.z, height, WallThickness) + Vector3.one * (2f * radius));
                    if (bounds.IntersectRay(new Ray(start, ray), out float wallDistance) &&
                        wallDistance > afterDistance && wallDistance <= distance)
                    {
                        distance = wallDistance;
                        float far = wallDistance + bounds.size.magnitude + 0.01f;
                        bounds.IntersectRay(new Ray(start + ray * far, -ray), out float backtrack);
                        result = new Contact(shelter, true, wallDistance, origin + direction * wallDistance,
                            rotation * (ray.z < 0f ? Vector3.forward : Vector3.back), far - backtrack);
                        found = true;
                    }
                }

                if ((state.Parts & Bubble) != 0)
                {
                    var extents = new Vector3(state.Dimensions.x * 0.5f + radius,
                        state.Dimensions.y * fraction + radius, state.Dimensions.x * 0.5f + radius);
                    Vector3 scaledStart = Divide(start, extents);
                    Vector3 scaledRay = Divide(ray, extents);
                    float c = scaledStart.sqrMagnitude - 1f;
                    float b = Vector3.Dot(scaledStart, scaledRay);
                    float a = scaledRay.sqrMagnitude;
                    float discriminant = b * b - a * c;
                    if (c <= 0f || b >= 0f || discriminant < 0f)
                        continue;
                    float bubbleDistance = (-b - Mathf.Sqrt(discriminant)) / a;
                    Vector3 localHit = start + ray * bubbleDistance;
                    if (bubbleDistance <= afterDistance || bubbleDistance < 0f || bubbleDistance > distance ||
                        localHit.y < -radius || ((state.Parts & Wall) != 0 && localHit.z > WallDistance + radius))
                        continue;
                    Vector3 normal = rotation * Divide(Divide(localHit, extents), extents).normalized;
                    distance = bubbleDistance;
                    result = new Contact(shelter, false, bubbleDistance, origin + direction * bubbleDistance, normal);
                    found = true;
                }
            }
            return found;
        }

        internal bool BlocksBlast(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;
            return length > 0.001f && Cast(from, delta / length, length, 0f, out _);
        }

        private static Vector3 Divide(Vector3 numerator, Vector3 divisor) =>
            new(numerator.x / divisor.x, numerator.y / divisor.y, numerator.z / divisor.z);

        private void UpdateObjects(Shelter shelter, bool render, bool collision, Material material = null)
        {
            var state = shelter.State;
            if (state.Parts == 0)
            {
                if (shelter.Root) shelter.Root.SetActive(false);
                return;
            }
            if (!shelter.Root)
            {
                shelter.Root = new GameObject("Deployed Shield");
                shelter.Root.transform.SetPositionAndRotation(state.Feet, Quaternion.LookRotation(state.Forward));
                if (render && state.Dimensions.x > 0f)
                {
                    var dome = new GameObject("Bubble");
                    dome.transform.SetParent(shelter.Root.transform, false);
                    dome.AddComponent<MeshFilter>();
                    dome.AddComponent<MeshRenderer>();
                    shelter.Dome = dome.transform;
                }
                if (state.Dimensions.z > 0f)
                {
                    var wall = render ? GameObject.CreatePrimitive(PrimitiveType.Cube) : new GameObject("Shield Wall");
                    wall.name = "Shield Wall";
                    wall.transform.SetParent(shelter.Root.transform, false);
                    var box = wall.GetComponent<BoxCollider>();
                    if (collision)
                    {
                        if (!box) wall.AddComponent<BoxCollider>();
                        wall.AddComponent<ShieldWallCollider>();
                    }
                    else if (box)
                        box.enabled = false;
                    shelter.Barrier = wall.transform;
                }
            }

            if (shelter.Dome)
            {
                bool visible = (state.Parts & Bubble) != 0;
                shelter.Dome.gameObject.SetActive(visible);
                if (visible)
                {
                    float radius = state.Dimensions.x * 0.5f;
                    float front = (state.Parts & Wall) != 0 ? Mathf.Min(1f, WallDistance / radius) : 1f;
                    if (!shelter.DomeMesh || shelter.DomeFront != front)
                    {
                        if (shelter.DomeMesh) Object.Destroy(shelter.DomeMesh);
                        shelter.DomeMesh = CreateDome(front);
                        shelter.DomeFront = front;
                        shelter.Dome.GetComponent<MeshFilter>().sharedMesh = shelter.DomeMesh;
                    }
                    shelter.Dome.localScale = new Vector3(radius, state.Dimensions.y * state.HealthFraction, radius);
                    Style(shelter.Dome, material);
                }
            }

            if (shelter.Barrier)
            {
                shelter.Barrier.gameObject.SetActive((state.Parts & Wall) != 0);
                float height = state.Dimensions.w * state.HealthFraction;
                shelter.Barrier.localPosition = new Vector3(0f, height * 0.5f, WallDistance);
                shelter.Barrier.localScale = new Vector3(state.Dimensions.z, height, WallThickness);
                if (render)
                    Style(shelter.Barrier, material);
            }
        }

        private static void Style(Transform part, Material material)
        {
            var renderer = part.GetComponent<MeshRenderer>();
            renderer.enabled = material != null;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static Mesh CreateDome(float front)
        {
            const int rings = 8;
            const int sides = 32;
            var vertices = new Vector3[(rings + 1) * (sides + 1)];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[rings * sides * 6];
            int triangle = 0;
            for (int y = 0; y <= rings; y++)
            {
                float pitch = y * Mathf.PI / (2f * rings);
                for (int x = 0; x <= sides; x++)
                {
                    float angle = x * 2f * Mathf.PI / sides;
                    int index = y * (sides + 1) + x;
                    vertices[index] = new Vector3(Mathf.Sin(angle) * Mathf.Cos(pitch), Mathf.Sin(pitch),
                        Mathf.Min(front, Mathf.Cos(angle) * Mathf.Cos(pitch)));
                    uv[index] = new Vector2((float)x / sides, (float)y / rings);
                    if (x == sides || y == rings) continue;
                    int next = index + sides + 1;
                    triangles[triangle++] = index;
                    triangles[triangle++] = index + 1;
                    triangles[triangle++] = next;
                    triangles[triangle++] = index + 1;
                    triangles[triangle++] = next + 1;
                    triangles[triangle++] = next;
                }
            }
            var mesh = new Mesh { name = "Deployable Bubble", vertices = vertices, uv = uv, triangles = triangles };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private void Remove(int deploymentId, System.Action<DeployableShieldStateRpc> publish = null)
        {
            if (!m_Shelters.Remove(deploymentId, out var shelter)) return;
            shelter.State.Parts = 0;
            publish?.Invoke(shelter.State);
            if (shelter.Root)
            {
                shelter.Root.SetActive(false);
                Object.Destroy(shelter.Root);
            }
            if (shelter.DomeMesh) Object.Destroy(shelter.DomeMesh);
        }

        internal void RemoveOwner(int owner, System.Action<DeployableShieldStateRpc> publish)
        {
            m_Expired.Clear();
            foreach (var shelter in m_Shelters.Values)
                if (shelter.State.Owner == owner)
                    m_Expired.Add(shelter.State.DeploymentId);
            foreach (int deploymentId in m_Expired)
                Remove(deploymentId, publish);
        }

        internal void Clear(System.Action<DeployableShieldStateRpc> publish = null)
        {
            m_Expired.Clear();
            foreach (var shield in m_Shelters.Values)
            {
                shield.State.Parts = 0;
                publish?.Invoke(shield.State);
                m_Expired.Add(shield.State.DeploymentId);
            }
            foreach (int deploymentId in m_Expired)
                Remove(deploymentId);
        }

        internal void Dispose()
        {
            Clear();
        }
    }
}

