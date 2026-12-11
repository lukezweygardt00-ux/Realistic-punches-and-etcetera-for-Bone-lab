using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using RealisticBrawl.Physics;
using UnityEngine;

namespace RealisticBrawl.AI
{
    /// <summary>
    /// Persistent 75/25 (tunable) flight-or-fight roll per NPC on first provocation (hit, grab, nearby violence).
    /// Morale re-roll: every broken bone or big toughness loss can flip a fighter into flight.
    /// Fleeing NPCs repath away from the player, glance back, shield their head, and limp/crawl with a broken leg.
    /// </summary>
    public static class FightOrFlightController
    {
        const float WitnessRadius = 9f;

        public static void Init() => FightOrFlightProxy.ProvokeHandler = Provoke;

        public static void Provoke(NpcState s)
        {
            if (s == null || s.Dead) return;
            if (s.Stance == Stance.Undecided)
            {
                s.Stance = Random.value < ModConfig.FleeChance ? Stance.Flee : Stance.Fight;
                Apply(s);
                SpreadPanic(s);
                return;
            }
            // morale break: badly hurt fighters may switch to flight
            if (s.Stance == Stance.Fight && (s.Broken != Zone.None || s.Toughness < s.MaxToughness * 0.3f) && Random.value < 0.35f)
            {
                s.Stance = Stance.Flee;
                Apply(s);
            }
        }

        /// Nearby undecided NPCs witnessing violence also roll.
        static void SpreadPanic(NpcState origin)
        {
            Vector3 p = origin.Com;
            foreach (var o in NpcRegistry.All)
            {
                if (o == origin || o.Dead || o.Stance != Stance.Undecided || !o.Valid) continue;
                if ((o.Com - p).sqrMagnitude > WitnessRadius * WitnessRadius) continue;
                o.Stance = Random.value < ModConfig.FleeChance ? Stance.Flee : Stance.Fight;
                Apply(o);
            }
        }

        static void Apply(NpcState s)
        {
            if (s.Stance == Stance.Fight) GameApi.SetAggro(s.Nav);
            else s.NextFleeRepath = 0f;
        }

        /// ~every frame, cheap: repath flee target every 1.5 s, add fear behaviours.
        public static void Tick(NpcState s, float dt)
        {
            if (s.Dead || s.KoT > 0f || s.Stance != Stance.Flee) return;
            if (!GameApi.TryPlayerHead(out Vector3 player)) return;
            Vector3 me = s.Com;
            Vector3 away = me - player; away.y = 0;
            if (away.sqrMagnitude < 1e-3f) away = Random.insideUnitSphere;
            away.y = 0; away.Normalize();

            if (Time.time >= s.NextFleeRepath)
            {
                s.NextFleeRepath = Time.time + 1.5f;
                // pick the most open direction within ±60° of "away" (toward cover / exits, not walls)
                Vector3 best = away; float bestD = 0f;
                for (int k = -2; k <= 2; k++)
                {
                    Vector3 d = Quaternion.Euler(0, k * 30f, 0) * away;
                    float dist = UnityEngine.Physics.Raycast(me + Vector3.up * 0.5f, d, out var h, 15f, ~0, QueryTriggerInteraction.Ignore) ? h.distance : 15f;
                    if (dist > bestD) { bestD = dist; best = d; }
                }
                GameApi.SetFlee(s.Nav, me + best * Mathf.Max(4f, bestD - 1f));
                // occasional glance back / shield head while fleeing
                if (Random.value < 0.35f) EuphoriaRagdollController.Clutch(s, Part.Head, 0.8f);
            }

            // broken leg: desperate limp/crawl — pull torso along the ground away from the player
            if (s.Has(Zone.LLeg) || s.Has(Zone.RLeg))
            {
                var chest = s.Rb(Part.Chest);
                if (chest) chest.AddForce(away * 6f * ModConfig.EuphoriaIntensity, ForceMode.Acceleration);
                var hand = s.Rb(s.Has(Zone.LArm) ? Part.RHand : Part.LHand);
                if (hand && chest) EuphoriaRagdollController.Reach(hand, chest.position + away * 0.6f + Vector3.down * 0.4f, 25f, 4f, 20f);
            }
        }
    }
}
