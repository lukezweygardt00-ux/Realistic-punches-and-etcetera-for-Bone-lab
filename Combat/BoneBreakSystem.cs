using System.Collections.Generic;
using RealisticBrawl.Audio;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using RealisticBrawl.Physics;
using UnityEngine;

namespace RealisticBrawl.Combat
{
    /// <summary>
    /// Jaw (hangs open), nose, ribs, collarbone, arms/elbows/wrists, legs/knees. Every break plays its
    /// dedicated crack foley at the break point. Breaks come from strikes, head-slams, falls and grab-twists.
    /// </summary>
    public static class BoneBreakSystem
    {
        struct Chain { public Part Parent, Child; public Zone Zone; }
        static readonly Chain[] Chains =
        {
            new Chain { Parent = Part.LUpperArm, Child = Part.LForearm, Zone = Zone.LArm },   // elbow
            new Chain { Parent = Part.LForearm,  Child = Part.LHand,    Zone = Zone.LArm },   // wrist
            new Chain { Parent = Part.RUpperArm, Child = Part.RForearm, Zone = Zone.RArm },
            new Chain { Parent = Part.RForearm,  Child = Part.RHand,    Zone = Zone.RArm },
            new Chain { Parent = Part.LThigh,    Child = Part.LCalf,    Zone = Zone.LLeg },   // knee
            new Chain { Parent = Part.LCalf,     Child = Part.LFoot,    Zone = Zone.LLeg },   // ankle
            new Chain { Parent = Part.RThigh,    Child = Part.RCalf,    Zone = Zone.RLeg },
            new Chain { Parent = Part.RCalf,     Child = Part.RFoot,    Zone = Zone.RLeg },
            new Chain { Parent = Part.Chest,     Child = Part.Head,     Zone = Zone.Jaw },    // wrenching the head
        };

        class TwistState { public Quaternion[] Rest; public float[] Over; }
        static readonly Dictionary<int, TwistState> _twist = new();

        public static void SetupNpc(NpcState s)
        {
            var ts = new TwistState { Rest = new Quaternion[Chains.Length], Over = new float[Chains.Length] };
            for (int c = 0; c < Chains.Length; c++)
            {
                var a = s.Rb(Chains[c].Parent); var b = s.Rb(Chains[c].Child);
                ts.Rest[c] = a && b ? Quaternion.Inverse(a.rotation) * b.rotation : Quaternion.identity;
            }
            _twist[s.Id] = ts;
        }

        public static void Forget(NpcState s) => _twist.Remove(s.Id);

        /// Performs a break. Always plays the matching crack immediately.
        public static bool Break(NpcState s, Zone z, Vector3 at, bool fromPlayerGrip = false)
        {
            if (!ModConfig.BoneBreakingEnabled || s.Has(z)) return false;
            s.Broken |= z;
            var head = s.Rb(Part.Head);
            switch (z)
            {
                case Zone.Nose:
                    CombatFoleyEngine.Play(Foley.NoseCrunch, at, 1f);
                    s.NoseBleedUntil = Time.time + 120f;
                    if (head) PunchBloodAndFists.Mist(at, head.transform.forward, 18);
                    EuphoriaRagdollController.Clutch(s, Part.Head, 2.2f);
                    break;
                case Zone.Jaw:
                    CombatFoleyEngine.Play(Foley.JawCrack, at, 1f);
                    s.JawDroolUntil = Time.time + 180f;
                    if (head) PunchBloodAndFists.Mist(at, -head.transform.up + head.transform.forward, 10);
                    EuphoriaRagdollController.Clutch(s, Part.Head, 3f);
                    break;
                case Zone.Ribs:
                case Zone.Collarbone:
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    CombatFoleyEngine.Play(Foley.BodyThud, at, 0.6f);
                    EuphoriaRagdollController.Clutch(s, Part.Chest, 3f);
                    break;
                case Zone.LArm: case Zone.RArm:
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    EuphoriaRagdollController.Clutch(s, z == Zone.LArm ? Part.LForearm : Part.RForearm, 3.5f);
                    break;
                case Zone.LLeg: case Zone.RLeg:
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    CombatFoleyEngine.Play(Foley.BodyThud, at, 0.5f);
                    EuphoriaRagdollController.Clutch(s, z == Zone.LLeg ? Part.LCalf : Part.RCalf, 3f);
                    s.StaggerT = Mathf.Max(s.StaggerT, 1.2f);   // collapses to a knee
                    break;
            }
            if (fromPlayerGrip) { GameApi.Haptic(true, 0.9f, 0.18f); GameApi.Haptic(false, 0.9f, 0.18f); }
            ToughnessMeterSystem.ApplyUnits(s, 1.5f);
            FightOrFlightProxy.Provoke(s);
            return true;
        }

        /// Strike-based break rolls. dir = strike direction (hand velocity), units = punch units.
        public static void OnStrike(NpcState s, Part part, Vector3 at, Vector3 dir, float units)
        {
            if (!ModConfig.BoneBreakingEnabled) return;
            float diff = Mathf.Max(0.2f, ModConfig.BoneBreakDifficulty);
            float roll = Random.value * diff;
            switch (part)
            {
                case Part.Head:
                {
                    var head = s.Rb(Part.Head);
                    if (head == null) return;
                    Vector3 f = head.transform.forward, up = head.transform.up;
                    float straight = Vector3.Dot(-dir.normalized, f);           // hit along the face axis
                    float upper = Vector3.Dot(dir.normalized, up);              // uppercut component
                    float hook = Mathf.Abs(Vector3.Dot(dir.normalized, head.transform.right));
                    if (straight > 0.6f && units > 0.8f && roll < 0.12f + units * 0.12f) Break(s, Zone.Nose, at);
                    else if ((hook > 0.55f || upper > 0.5f) && units > 1.0f && roll < 0.06f + units * 0.1f) Break(s, Zone.Jaw, at);
                    if (straight > 0.4f && units > 0.6f && !s.Has(Zone.Nose)) s.NoseBleedUntil = Mathf.Max(s.NoseBleedUntil, Time.time + 20f);
                    break;
                }
                case Part.Chest:
                    if (units > 1.1f && roll < 0.05f + units * 0.08f) Break(s, Random.value < 0.75f ? Zone.Ribs : Zone.Collarbone, at);
                    break;
                case Part.LForearm: case Part.LUpperArm: case Part.LHand:
                    if (units > 1.4f && roll < 0.04f + units * 0.05f) Break(s, Zone.LArm, at); break;
                case Part.RForearm: case Part.RUpperArm: case Part.RHand:
                    if (units > 1.4f && roll < 0.04f + units * 0.05f) Break(s, Zone.RArm, at); break;
                case Part.LCalf: case Part.LThigh: case Part.LFoot:
                    if (units > 1.5f && roll < 0.04f + units * 0.05f) Break(s, Zone.LLeg, at); break;
                case Part.RCalf: case Part.RThigh: case Part.RFoot:
                    if (units > 1.5f && roll < 0.04f + units * 0.05f) Break(s, Zone.RLeg, at); break;
            }
        }

        /// Grab-twist detection: player holds one or both segments of a joint and bends/twists it well
        /// beyond rest for ~0.25 s → snap.
        public static void FixedTickGrip(NpcState s, Rigidbody heldL, Rigidbody heldR, float dt)
        {
            if (!ModConfig.BoneBreakingEnabled || s.Dead) return;
            if (!_twist.TryGetValue(s.Id, out var ts)) return;
            bool anyHeld = (heldL != null && s.RbIdToIndex.ContainsKey(heldL.GetInstanceID())) ||
                           (heldR != null && s.RbIdToIndex.ContainsKey(heldR.GetInstanceID()));
            if (!anyHeld) { for (int c = 0; c < ts.Over.Length; c++) ts.Over[c] = 0; return; }

            float threshold = 62f * Mathf.Clamp(ModConfig.BoneBreakDifficulty, 0.3f, 2.5f);
            for (int c = 0; c < Chains.Length; c++)
            {
                var ch = Chains[c];
                if (s.Has(ch.Zone)) continue;
                var a = s.Rb(ch.Parent); var b = s.Rb(ch.Child);
                if (a == null || b == null) continue;
                bool gripped = heldL == a || heldL == b || heldR == a || heldR == b;
                if (!gripped) { ts.Over[c] = 0; continue; }
                bool twoHanded = (heldL == a && heldR == b) || (heldL == b && heldR == a);

                Quaternion rel = Quaternion.Inverse(a.rotation) * b.rotation;
                float dev = Quaternion.Angle(ts.Rest[c], rel);
                float relAngVel = (b.angularVelocity - a.angularVelocity).magnitude;
                float need = twoHanded ? threshold : threshold * 1.3f;   // single-hand wrench is harder
                if (dev > need && relAngVel > 0.5f) ts.Over[c] += dt; else ts.Over[c] = Mathf.Max(0, ts.Over[c] - dt * 2f);

                if (ts.Over[c] >= 0.25f)
                {
                    ts.Over[c] = 0;
                    Vector3 at = (a.position + b.position) * 0.5f;
                    Zone z = ch.Zone;
                    if (z == Zone.Jaw)   // wrenching the head: jaw or (if already broken) nothing more
                        at = b.position - b.transform.up * 0.08f + b.transform.forward * 0.06f;
                    Break(s, z, at, true);
                    PunchBloodAndFists.Mist(at, Vector3.up, 4);
                }
            }
        }
    }
}
