using RealisticBrawl.Audio;
using RealisticBrawl.Combat;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using UnityEngine;

namespace RealisticBrawl.Physics
{
    /// <summary>
    /// Airborne tracking (pelvis ground ray), mid-air flailing/bracing above 1.5 m, and landing
    /// impacts scaled by drop height and peak speed: medium = slam + wind knocked out + likely leg/wrist break,
    /// high = multi-bone breaks by first-contact part, severe or lethal damage.
    /// </summary>
    public static class FallImpactTracker
    {
        static int _mask;
        public static void Init() => _mask = ~LayerMask.GetMask("Player", "NoCollide", "Socket", "Feet", "EnemyColliders");

        public static void FixedTick(NpcState s, float dt)
        {
            if (!ModConfig.FallImpactEnabled || s.Dead) return;
            var pelvis = s.Rb(Part.Pelvis); if (pelvis == null) pelvis = s.Rbs[0];
            if (pelvis == null) return;

            bool grounded = UnityEngine.Physics.Raycast(pelvis.position, Vector3.down, 1.25f, _mask, QueryTriggerInteraction.Ignore);
            float vy = pelvis.velocity.y;

            if (!s.Airborne)
            {
                if (!grounded && vy < -1.5f) { s.Airborne = true; s.FallStartY = pelvis.position.y; s.PeakFallSpeed = 0f; }
                return;
            }

            s.PeakFallSpeed = Mathf.Max(s.PeakFallSpeed, pelvis.velocity.magnitude);
            float dropped = s.FallStartY - pelvis.position.y;
            if (dropped > 1.5f) Flail(s, ModConfig.EuphoriaIntensity);

            // landing: the body has stopped falling and something is under it
            if (grounded && vy > -1.0f)
            {
                s.Airborne = false;
                Land(s, dropped, s.PeakFallSpeed);
            }
        }

        /// Arms windmill/reach toward the ground, legs kick, torso tenses.
        static void Flail(NpcState s, float I)
        {
            float t = Time.time * 9f + s.WritheSeed;
            var chest = s.Rb(Part.Chest);
            if (chest == null) return;
            Vector3 ground = chest.position + Vector3.down * 1.2f;
            var lh = s.Rb(Part.LHand); var rh = s.Rb(Part.RHand);
            Vector3 swing = chest.transform.right * Mathf.Sin(t) * 0.35f + chest.transform.forward * Mathf.Cos(t) * 0.3f;
            if (lh && !s.Has(Zone.LArm)) EuphoriaRagdollController.Reach(lh, ground - chest.transform.right * 0.3f + swing, 30f * I, 4f, 35f);
            if (rh && !s.Has(Zone.RArm)) EuphoriaRagdollController.Reach(rh, ground + chest.transform.right * 0.3f - swing, 30f * I, 4f, 35f);
            var lf = s.Rb(Part.LFoot); var rf = s.Rb(Part.RFoot);
            if (lf) lf.AddForce(chest.transform.forward * Mathf.Sin(t * 1.3f) * 12f * I, ForceMode.Acceleration);
            if (rf) rf.AddForce(chest.transform.forward * -Mathf.Sin(t * 1.3f) * 12f * I, ForceMode.Acceleration);
        }

        static void Land(NpcState s, float height, float speed)
        {
            float mul = ModConfig.FallDamageMultiplier;
            bool medium = height >= 2.5f || speed >= 6f;
            bool high = height >= 5f || speed > 10f;
            if (!medium) return;

            Part first = FirstContact(s, out Vector3 at);
            var hit = new RaycastHit();
            bool floor = UnityEngine.Physics.Raycast(at + Vector3.up * 0.3f, Vector3.down, out hit, 1.2f, _mask, QueryTriggerInteraction.Ignore);
            float sev = Mathf.Clamp01(Mathf.Max((height - 2.5f) / 6f, (speed - 6f) / 8f));

            CombatFoleyEngine.Play(Foley.GroundSlam, at, 0.75f + sev * 0.25f);
            CombatFoleyEngine.Play(Foley.BodyThud, at, 0.8f);
            if (floor) PunchBloodAndFists.SplatAt(hit, high ? 0.6f : 0.25f);

            if (!high)
            {
                // wind knocked out + likely leg/ankle or (if bracing) wrist
                ToughnessMeterSystem.ApplyUnits(s, (3f + sev * 3f) * mul);
                if (Random.value < 0.55f * mul)
                {
                    if (s.BraceT > 0f && Random.value < 0.5f) BoneBreakSystem.Break(s, Random.value < 0.5f ? Zone.LArm : Zone.RArm, at);
                    else BoneBreakSystem.Break(s, Random.value < 0.5f ? Zone.LLeg : Zone.RLeg, at);
                }
                ToughnessMeterSystem.Knockout(s, Random.Range(2f, 4f));   // brief "wind knocked out"
                s.Health -= 0.15f * mul;
            }
            else
            {
                switch (first)
                {
                    case Part.Head:
                        BoneBreakSystem.Break(s, Zone.Jaw, at); BoneBreakSystem.Break(s, Zone.Nose, at);
                        s.Health -= 0.8f * mul;
                        break;
                    case Part.Chest: case Part.Pelvis:
                        BoneBreakSystem.Break(s, Zone.Ribs, at);
                        if (Random.value < 0.5f) BoneBreakSystem.Break(s, Zone.Collarbone, at);
                        s.Health -= 0.6f * mul;
                        break;
                    case Part.LHand: case Part.LForearm: case Part.LUpperArm:
                        BoneBreakSystem.Break(s, Zone.LArm, at); s.Health -= 0.45f * mul; break;
                    case Part.RHand: case Part.RForearm: case Part.RUpperArm:
                        BoneBreakSystem.Break(s, Zone.RArm, at); s.Health -= 0.45f * mul; break;
                    default:
                        BoneBreakSystem.Break(s, Zone.LLeg, at); BoneBreakSystem.Break(s, Zone.RLeg, at);
                        s.Health -= 0.5f * mul;
                        break;
                }
                s.Health -= sev * 0.5f * mul;
                ToughnessMeterSystem.Knockout(s, Random.Range(15f, 30f));
                if (s.Health <= 0f)
                {
                    s.Dead = true;
                    GameApi.Kill(s.Brain, s.Puppet);
                }
            }
            FightOrFlightProxy.Provoke(s);
        }

        /// Which body part is lowest / touching ground at landing.
        static Part FirstContact(NpcState s, out Vector3 at)
        {
            Part best = Part.Pelvis; float lowest = float.MaxValue; at = s.Com;
            for (int i = 0; i < s.Rbs.Length; i++)
            {
                var rb = s.Rbs[i];
                if (rb == null || s.Parts[i] == Part.Other) continue;
                if (rb.position.y < lowest) { lowest = rb.position.y; best = s.Parts[i]; at = rb.position; }
            }
            return best;
        }
    }
}
