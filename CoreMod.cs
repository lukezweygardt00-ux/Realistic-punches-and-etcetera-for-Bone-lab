using System;
using MelonLoader;
using RealisticBrawl.AI;
using RealisticBrawl.Audio;
using RealisticBrawl.Combat;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using RealisticBrawl.Physics;
using UnityEngine;

[assembly: MelonInfo(typeof(RealisticBrawl.CoreMod), "Realistic Brawl & Euphoria", "1.0.0", "lukezweygardt00-ux",
    "https://github.com/lukezweygardt00-ux/Realistic-punches-and-etcetera-for-Bone-lab")]
[assembly: MelonGame("Stress Level Zero", "BONELAB")]
[assembly: MelonAdditionalDependencies("BoneLib")]
[assembly: MelonOptionalDependencies("PunchingRevised")]

namespace RealisticBrawl
{
    /// <summary>
    /// Entry point and impact router. Every FixedUpdate each registered NPC muscle's velocity change is
    /// compared with the previous step; a large change is classified as a punch/kick (player limb nearby),
    /// a head-slam (head touching static geometry) or a fall landing. This needs no game-method patches,
    /// so it coexists with PunchingRevised, Better Physics, Avatar Stats/Mass and No Random Slow Down:
    /// we never alter their impulses, we only read the result and layer behaviour on top.
    /// </summary>
    public class CoreMod : MelonMod
    {
        const float ImpactDv = 2.2f;          // m/s change in one step that counts as a hit
        const float HitCooldown = 0.12f;
        const float ScanInterval = 2.0f;

        float _nextScan;
        bool _ready;

        // player strikers: 0 = L hand, 1 = R hand, 2 = L foot, 3 = R foot
        readonly Transform[] _strikerT = new Transform[4];
        readonly Rigidbody[] _strikerRb = new Rigidbody[4];
        readonly Vector3[] _strikerPrev = new Vector3[4];
        readonly Vector3[] _strikerVel = new Vector3[4];
        float[] _cooldown = new float[0];

        public override void OnInitializeMelon()
        {
            ModConfig.Init();
            CombatFoleyEngine.Build();
            ModConfig.BuildMenu();

            EuphoriaRagdollController.Init();
            FallImpactTracker.Init();
            HeadSlamAndCurbStomp.Init();
            FightOrFlightController.Init();

            NpcRegistry.OnRegistered += s =>
            {
                ToughnessMeterSystem.SetupNpc(s);
                BoneBreakSystem.SetupNpc(s);
            };
            BoneLib.Hooking.OnLevelLoaded += _ => OnLevel();
            BoneLib.Hooking.OnSwitchAvatarPostfix += _ => OnAvatar();
            LoggerInstance.Msg("Realistic Brawl & Euphoria initialised (procedural audio + textures built).");
        }

        void OnLevel()
        {
            try
            {
                CombatFoleyEngine.PrewarmPool();
                DecalFactory.Build();   // after the first scene so the game's shaders are loaded
                if (!_ready)
                {
                    PunchBloodAndFists.Init();
                    BulletHolePool.Init();
                    BloodyFootprintsSystem.Init();
                    _ready = true;
                }
                PunchBloodAndFists.ClearWorld();
                BulletHolePool.Clear();
                BloodyFootprintsSystem.Clear();
                NpcRegistry.Clear();
                NpcRegistry.Scan();
                ToughnessMeterSystem.OnLevelLoaded();
                OnAvatar();
            }
            catch (Exception e) { LoggerInstance.Error("Level setup failed: " + e); }
        }

        void OnAvatar()
        {
            if (!_ready) return;
            try
            {
                BloodyFootprintsSystem.Calibrate();
                PunchBloodAndFists.OnAvatarChanged();
                var anim = GameApi.PlayerAnimator();
                _strikerRb[0] = GameApi.HandRb(GameApi.LeftHand);
                _strikerRb[1] = GameApi.HandRb(GameApi.RightHand);
                _strikerT[0] = _strikerRb[0] ? _strikerRb[0].transform : null;
                _strikerT[1] = _strikerRb[1] ? _strikerRb[1].transform : null;
                _strikerT[2] = anim ? anim.GetBoneTransform(HumanBodyBones.LeftFoot) : null;
                _strikerT[3] = anim ? anim.GetBoneTransform(HumanBodyBones.RightFoot) : null;
                for (int i = 0; i < 4; i++) if (_strikerT[i]) _strikerPrev[i] = _strikerT[i].position;
            }
            catch (Exception e) { LoggerInstance.Warning("Avatar calibration failed: " + e.Message); }
        }

        public override void OnFixedUpdate()
        {
            if (!_ready || !ModConfig.Enabled) return;
            float dt = Time.fixedDeltaTime, now = Time.time;

            if (now >= _nextScan) { _nextScan = now + ScanInterval; NpcRegistry.Scan(); }

            for (int i = 0; i < 4; i++)
            {
                var t = _strikerT[i];
                if (t == null) continue;
                _strikerVel[i] = _strikerRb[i] != null ? _strikerRb[i].velocity : (t.position - _strikerPrev[i]) / dt;
                _strikerPrev[i] = t.position;
            }

            var heldL = GameApi.HeldRb(GameApi.LeftHand);
            var heldR = GameApi.HeldRb(GameApi.RightHand);
            BloodyFootprintsSystem.FixedTick();

            var all = NpcRegistry.All;
            for (int n = 0; n < all.Count; n++)
            {
                var s = all[n];
                if (!s.Valid) continue;
                if (!s.Dead && GameApi.IsDead(s.Brain)) s.Dead = true;
                if (s.Dead) continue;

                bool grabbed = IsHeld(s, heldL) || IsHeld(s, heldR);
                if (grabbed) FightOrFlightProxy.Provoke(s);

                RouteImpacts(s, grabbed, now);
                EuphoriaRagdollController.FixedTick(s, dt);
                FallImpactTracker.FixedTick(s, dt);
                BoneBreakSystem.FixedTickGrip(s, heldL, heldR, dt);

                // stomp check (feet)
                for (int f = 2; f < 4; f++)
                    if (_strikerT[f] != null) HeadSlamAndCurbStomp.TryStomp(s, _strikerT[f].position, _strikerVel[f]);
            }
        }

        static bool IsHeld(NpcState s, Rigidbody held) => held != null && s.RbIdToIndex.ContainsKey(held.GetInstanceID());

        void RouteImpacts(NpcState s, bool grabbed, float now)
        {
            int baseIdx = s.Id * 64;
            if (_cooldown.Length < baseIdx + 64) Array.Resize(ref _cooldown, baseIdx + 128);

            for (int i = 0; i < s.Rbs.Length && i < 64; i++)
            {
                var rb = s.Rbs[i];
                if (rb == null) continue;
                Vector3 v = rb.velocity, prev = s.PrevVel[i];
                s.PrevVel[i] = v;
                Vector3 dv = v - prev;
                if (dv.sqrMagnitude < ImpactDv * ImpactDv || now < _cooldown[baseIdx + i]) continue;
                _cooldown[baseIdx + i] = now + HitCooldown;
                Part part = s.Parts[i];

                // 1) player strike (hands, then feet for kicks)
                int striker = NearestStriker(rb.worldCenterOfMass, 0.32f);
                if (striker >= 0)
                {
                    Vector3 rel = _strikerVel[striker] - prev;
                    OnStrike(s, part, rb, rel, dv.magnitude, striker);
                    continue;
                }

                // 2) head into environment
                if (part == Part.Head && HeadSlamAndCurbStomp.TryHeadSlam(s, rb, prev, dv, grabbed)) continue;

                // 3) torso into wall/barrier while thrown (edge collisions) — falls handle the floor
                if ((part == Part.Chest || part == Part.Pelvis) && grabbed && prev.magnitude > 4f)
                {
                    CombatFoleyEngine.Play(Foley.BodyThud, rb.position, 0.8f);
                    ToughnessMeterSystem.ApplyUnits(s, 1.2f);
                    if (prev.magnitude > 7f) BoneBreakSystem.Break(s, Zone.Ribs, rb.position);
                }
            }
        }

        int NearestStriker(Vector3 p, float radius)
        {
            int best = -1; float bd = radius * radius;
            for (int i = 0; i < 4; i++)
            {
                var t = _strikerT[i];
                if (t == null) continue;
                float d = (t.position - p).sqrMagnitude;
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        void OnStrike(NpcState s, Part part, Rigidbody rb, Vector3 relVel, float npcDv, int striker)
        {
            float rel = relVel.magnitude;
            float units = ToughnessMeterSystem.ComputePunchUnits(rel, npcDv, part, s);
            if (units <= 0f) return;   // weak/accidental tap: no ragdoll, no damage
            Vector3 at = rb.worldCenterOfMass;

            CombatFoleyEngine.Play(Foley.FleshSlap, at, Mathf.Clamp01(0.45f + units * 0.4f));
            CombatFoleyEngine.Play(Foley.BodyThud, at, Mathf.Clamp01(0.35f + units * 0.4f));

            bool bloody = part == Part.Head && units > 0.6f;
            if (bloody)
            {
                PunchBloodAndFists.Mist(at, relVel, (int)(3 + units * 6));
                if (units > 1f) PunchBloodAndFists.Splatter(at, relVel, 0.2f, 2f);
            }
            if (s.Has(Zone.Nose) && part == Part.Head) PunchBloodAndFists.Mist(at, relVel, 8);   // crimson mist on follow-ups

            bool hand = striker < 2;
            if (hand)
            {
                PunchBloodAndFists.RegisterKnuckleHit(striker == 0, Mathf.Clamp01(units), bloody || s.Has(Zone.Nose));
                GameApi.Haptic(striker == 0, 0.3f + units * 0.35f, 0.05f);
            }

            BoneBreakSystem.OnStrike(s, part, at, relVel, units);
            bool ko = ToughnessMeterSystem.ApplyUnits(s, units);
            if (!ko) EuphoriaRagdollController.Stagger(s, relVel, Mathf.Clamp01(units * 0.6f));
            FightOrFlightProxy.Provoke(s);
        }

        public override void OnUpdate()
        {
            if (!_ready || !ModConfig.Enabled) return;
            float dt = Time.deltaTime;
            PunchBloodAndFists.TickFists(dt);
            var all = NpcRegistry.All;
            for (int n = 0; n < all.Count; n++)
            {
                var s = all[n];
                if (!s.Valid) continue;
                ToughnessMeterSystem.Tick(s, dt);
                FightOrFlightController.Tick(s, dt);
                PunchBloodAndFists.TickFaces(s);
            }
        }

        public override void OnLateUpdate()
        {
            if (!_ready) return;
            float dt = Time.deltaTime;
            var all = NpcRegistry.All;
            for (int n = 0; n < all.Count; n++)
            {
                var s = all[n];
                if (!s.Valid) continue;
                EuphoriaRagdollController.LateTickJaw(s, dt);
                ToughnessMeterSystem.LateTick(s);
            }
        }
    }
}
