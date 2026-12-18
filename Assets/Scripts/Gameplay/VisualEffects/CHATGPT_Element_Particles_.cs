using System;
using UnityEngine;

namespace Unity.MP_FPS
{
    [Flags]
    internal enum CHATGPT_Trail_Accent_ : byte { None = 0, Bleed = 1, Smoke = 2, Heat = 4, Ice = 8 }

    internal static class CHATGPT_Element_Particles_
    {
        internal static ParticleSystem CreateEdge(Transform parent, Material material, float radius, bool fire)
        {
            var system = Create(parent, material, "CHATGPT_Ground_Motes_", 48);
            var main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(.55f, 1.05f);
            main.startSize = new ParticleSystem.MinMaxCurve(.08f, .19f);
            main.startSpeed = 0f;
            var shape = system.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.rotation = new Vector3(90f, 0f, 0f);
            shape.radius = Mathf.Max(.01f, radius);
            shape.radiusThickness = fire ? .78f : .08f;
            var velocity = system.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(-.18f, .18f);
            velocity.y = new ParticleSystem.MinMaxCurve(.52f, 1.65f);
            velocity.z = new ParticleSystem.MinMaxCurve(-.18f, .18f);
            var emission = system.emission;
            emission.rateOverTime = Mathf.Min(26f, radius * 8f);
            system.Play();
            return system;
        }

        internal static ParticleSystem CreateTrail(Transform parent, Material material, CHATGPT_Trail_Accent_ accent)
        {
            bool smoke = accent == CHATGPT_Trail_Accent_.Smoke;
            bool bleed = accent == CHATGPT_Trail_Accent_.Bleed;
            var system = Create(parent, material, "CHATGPT_" + accent + "_Trail_", 18);
            var main = system.main;
            main.startLifetime = smoke ? new ParticleSystem.MinMaxCurve(.27f, .48f) : new ParticleSystem.MinMaxCurve(.16f, .4f);
            main.startSize = smoke ? new ParticleSystem.MinMaxCurve(.19f, .34f) : new ParticleSystem.MinMaxCurve(.08f, .18f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(.10f, smoke ? .22f : 1.0f);
            main.gravityModifier = bleed ? 1.25f : smoke ? -.12f : .27f;
            var shape = system.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = smoke ? .035f : .14f;
            var emission = system.emission;
            emission.rateOverTime = smoke ? 0f : bleed ? 14f : 10f;
            emission.rateOverDistance = smoke ? 4f : .4f;
            return system;
        }

        private static ParticleSystem Create(Transform parent, Material material, string name, int maximum)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            var system = child.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.loop = true;
            main.playOnAwake = false;
            main.maxParticles = maximum;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 2f * Mathf.PI);
            var appearance = system.colorOverLifetime;
            appearance.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(.85f, .16f),
                    new GradientAlphaKey(.45f, .62f), new GradientAlphaKey(0f, 1f) });
            appearance.color = gradient;
            var renderer = child.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return system;
        }
    }
}
