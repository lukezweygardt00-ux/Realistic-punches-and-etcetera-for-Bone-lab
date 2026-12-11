using System;
using Il2CppSLZ.Marrow;
using Il2CppSLZ.Marrow.AI;
using Il2CppSLZ.Marrow.PuppetMasta;
using MelonLoader;
using UnityEngine;
using InputDevices = UnityEngine.XR.InputDevices;
using XRNode = UnityEngine.XR.XRNode;
using Hand = Il2CppSLZ.Marrow.Hand;

namespace RealisticBrawl.Core
{
    /// <summary>
    /// The ONLY file touching BONELAB-specific (Il2CppSLZ) members. If a game patch renames something,
    /// fix it here; every other system talks to these wrappers. Each call is guarded so a missing member
    /// degrades one feature instead of crashing the mod.
    /// </summary>
    public static class GameApi
    {
        // ---------------- NPC discovery
        public static AIBrain[] FindBrains() => UnityEngine.Object.FindObjectsOfType<AIBrain>();

        public static PuppetMaster GetPuppet(AIBrain b)
        {
            try { return b.puppetMaster; } catch { return b.GetComponentInChildren<PuppetMaster>(); }
        }

        public static BehaviourBaseNav GetNav(AIBrain b)
        {
            try { return b.behaviour; } catch { return null; }
        }

        public static float GetMaxHealth(AIBrain b)
        {
            try { return b.behaviour.health.maxHitPoints; } catch { return 1f; }
        }

        public static bool IsDead(AIBrain b)
        {
            try { return b.isDead; } catch { return false; }
        }

        // ---------------- Puppet / muscles
        public static Muscle[] GetMuscles(PuppetMaster pm)
        {
            var arr = pm.muscles;
            var res = new Muscle[arr.Length];
            for (int i = 0; i < arr.Length; i++) res[i] = arr[i];
            return res;
        }

        public static Rigidbody MuscleRb(Muscle m)
        {
            try
            {
                var mb = m.marrowBody;
                if (mb == null) return null;
                try { var rb = mb._rigidbody; if (rb != null) return rb; } catch { }
                return mb.GetComponent<Rigidbody>();   // registration only, never per frame
            }
            catch { return null; }
        }
        public static Transform MuscleTarget(Muscle m) => m.target;
        public static float GetMuscleWeight(Muscle m) => m.props.muscleWeight;
        // Marrow's PuppetMaster has no pin weight: "pin" is folded into muscleWeight by the Euphoria controller.
        public static float GetPinWeight(Muscle m) => 1f;
        public static void SetMuscleWeight(Muscle m, float w) => m.props.muscleWeight = w;
        public static void SetPinWeight(Muscle m, float w) { }

        public static void SetGlobalPin(PuppetMaster pm, float w) { }
        public static float GetGlobalPin(PuppetMaster pm) => 1f;
        public static void SetGlobalMuscle(PuppetMaster pm, float w) => pm.muscleWeight = w;

        public static void Kill(AIBrain b, PuppetMaster pm)
        {
            try { pm.Kill(); }
            catch (Exception e) { MelonLogger.Warning("Kill failed: " + e.Message); }
        }

        // ---------------- AI behaviour (fight / flight)
        public static void SetAggro(BehaviourBaseNav nav)
        {
            if (nav == null) return;
            try { nav.SwitchMentalState(BehaviourBaseNav.MentalState.Agroed); } catch { }
        }

        public static void SetFlee(BehaviourBaseNav nav, Vector3 fleePoint)
        {
            if (nav == null) return;
            try
            {
                nav.SwitchMentalState(BehaviourBaseNav.MentalState.Roam);
                nav.SetPath(fleePoint);
            }
            catch { }
        }

        // ---------------- Player
        public static RigManager Rig => BoneLib.Player.RigManager;
        public static Hand LeftHand => BoneLib.Player.LeftHand;
        public static Hand RightHand => BoneLib.Player.RightHand;

        public static bool TryPlayerHead(out Vector3 pos)
        {
            pos = default;
            try { var h = BoneLib.Player.Head; if (h == null) return false; pos = h.position; return true; }
            catch { return false; }
        }

        public static Rigidbody HandRb(Hand h)
        {
            try { return h.rb; } catch { return h ? h.GetComponent<Rigidbody>() : null; }
        }

        /// Returns the rigidbody the hand is currently holding, or null.
        public static Rigidbody HeldRb(Hand h)
        {
            try
            {
                var go = BoneLib.Player.GetObjectInHand(h);
                return go ? go.GetComponentInParent<Rigidbody>() : null;
            }
            catch { return null; }
        }

        public static Animator PlayerAnimator()
        {
            try { return Rig.avatar.animator; } catch { return null; }
        }

        // ---------------- Haptics (plain Unity XR – no SLZ dependency)
        public static void Haptic(bool left, float amp, float dur)
        {
            var d = InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand);
            if (d.isValid) d.SendHapticImpulse(0, Mathf.Clamp01(amp), dur);
        }
    }
}
