using System.Collections;
using UnityEngine;

namespace HollowKit
{
    /// <summary>
    /// TROUPE MASTER GRIMM — dựng theo sprite sheet "Bosses - Troupe Master Grimm".
    /// Nhóm animation đọc được trên sheet: Idle / Bow / Teleport Out / Teleport In /
    /// Slash (Part 1-3) / Uppercut (Anticipate, Uppercut, Exit) / Cast /
    /// cột lửa dọc / cape xoè hình màng dơi / Fire Bat (transparent).
    ///
    /// TRIẾT LÝ TRẬN ĐÁNH: Grimm không đuổi theo người chơi — hắn dịch chuyển. Nghĩa là
    /// khoảng cách không bao giờ do người chơi kiểm soát, nên mọi đòn phải trừng phạt
    /// một THÓI QUEN đứng chứ không phải một vị trí:
    ///
    ///   Fire Bats   → phạt đứng yên   (đàn dơi phủ theo chiều ngang, phải nhảy/dash)
    ///   Fire Pillar → phạt chạy đất   (cột lửa mọc từ sàn, phải lên không)
    ///   Slash Dash  → phạt đứng trên không lâu (hắn quét ngang cả màn)
    ///   Uppercut    → phạt áp sát     (hắn dịch chuyển tới sát rồi bổ lên)
    ///
    /// Bốn đòn phủ kín bốn cách né, nên không có "chỗ an toàn tuyệt đối". Đó là toàn bộ
    /// thiết kế của trận này.
    ///
    /// Phase 2 (&lt;66% máu): mở Cape Burst. Phase 3 (&lt;33%): Fire Pillar bắn 2 loạt,
    /// Fire Bats tăng từ 3 lên 5 con, khoảng thở rút ngắn.
    /// </summary>
    public class TroupeMasterGrimm : BossBase
    {
        [Header("Teleport")]
        public float TeleportOutTime = 0.28f;
        public float TeleportInTime = 0.32f;
        [Tooltip("Khoảng cách hắn hiện ra so với người chơi khi dịch chuyển tới gần.")]
        public float TeleportNearOffset = 3.2f;
        public float ArenaHalfWidth = 11f;
        public float FloorY = 0f;

        [Header("Fire Bats")]
        public GameObject FireBatPrefab;
        public int BatsPhase1 = 3;
        public int BatsPhase3 = 5;
        public float BatCastTime = 0.55f;
        public float BatInterval = 0.16f;
        public float BatSpeed = 8.5f;

        [Header("Fire Pillar")]
        public GameObject FirePillarPrefab;
        public float PillarTelegraph = 0.62f;
        public int PillarCount = 5;
        public float PillarSpacing = 2.6f;
        public float PillarLife = 1.1f;

        [Header("Slash Dash")]
        public float SlashTelegraph = 0.45f;
        public float SlashSpeed = 20f;
        public float SlashTime = 0.55f;
        public Vector2 SlashHitbox = new Vector2(3.2f, 2.0f);

        [Header("Uppercut")]
        public float UppercutTelegraph = 0.38f;
        public float UppercutRise = 15f;
        public float UppercutTime = 0.42f;
        public Vector2 UppercutHitbox = new Vector2(2.4f, 3.6f);

        [Header("Cape Burst — mở ở phase 2")]
        public float CapeTelegraph = 0.7f;
        public int CapeBats = 8;

        [Header("Damage")]
        public int TouchDamage = 1;

        protected override void Awake()
        {
            base.Awake();
            MaxHP = Mathf.Max(MaxHP, 900);
            ContactDamage = TouchDamage;
            RecoverTime = 0.95f;
            PhaseThresholds = new[] { 0.66f, 0.33f };
        }

        protected override void BuildMoveset()
        {
            Moves.Add(new Move { Name = "FireBats",   Weight = 1.0f });
            Moves.Add(new Move { Name = "FirePillar", Weight = 1.0f });
            Moves.Add(new Move { Name = "SlashDash",  Weight = 1.1f });
            Moves.Add(new Move { Name = "Uppercut",   Weight = 0.9f, MaxRange = 7f });
            Moves.Add(new Move { Name = "CapeBurst",  Weight = 0f });   // mở ở phase 2
        }

        protected override float WeightFor(Move m, int phase)
        {
            switch (m.Name)
            {
                case "CapeBurst":  return phase >= 1 ? 0.85f : 0f;
                case "FirePillar": return phase >= 2 ? 1.4f : m.Weight;
                case "Uppercut":   return phase >= 1 ? 1.1f : m.Weight;
                default:           return m.Weight;
            }
        }

        protected override void OnPhaseEnter(int phase)
        {
            // Mỗi lần đổi phase hắn cúi chào — vừa là điểm nghỉ cho người chơi,
            // vừa báo rõ "luật vừa đổi".
            StartCoroutine(BowFlourish());
        }

        private IEnumerator BowFlourish()
        {
            SetState("Bow");
            SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.6f);
        }

        // ==================================================================
        protected override IEnumerator PerformMove(string move)
        {
            switch (move)
            {
                case "FireBats":   yield return DoFireBats(); break;
                case "FirePillar": yield return DoFirePillar(); break;
                case "SlashDash":  yield return DoSlashDash(); break;
                case "Uppercut":   yield return DoUppercut(); break;
                case "CapeBurst":  yield return DoCapeBurst(); break;
            }
        }

        // ------------------------------------------------------------------
        private IEnumerator TeleportTo(Vector2 target)
        {
            SetState("Teleport_Out");
            SetVelocity(Vector2.zero);
            Col.enabled = false;                       // vô hình = bất khả xâm phạm, và không cản người chơi
            yield return new WaitForSeconds(TeleportOutTime);

            target.x = Mathf.Clamp(target.x, -ArenaHalfWidth, ArenaHalfWidth);
            transform.position = target;
            FaceThePlayer();

            SetState("Teleport_In");
            yield return new WaitForSeconds(TeleportInTime);
            Col.enabled = true;
        }

        private Vector2 PlayerPos => Player != null ? (Vector2)Player.position : Vector2.zero;

        // ------------------------------------------------------------------
        /// <summary>Phạt đứng yên: đàn dơi lửa bay ngang tầm người chơi.</summary>
        private IEnumerator DoFireBats()
        {
            yield return TeleportTo(new Vector2(PlayerPos.x - SignedToPlayer * 7f, FloorY));
            yield return Telegraph("Cast", BatCastTime);

            int n = Phase >= 2 ? BatsPhase3 : BatsPhase1;
            for (int i = 0; i < n; i++)
            {
                SpawnBat(Facing, i);
                yield return new WaitForSeconds(BatInterval);
            }
            yield return new WaitForSeconds(0.2f);
        }

        private void SpawnBat(int dir, int index)
        {
            if (FireBatPrefab == null) return;
            // Rải cao độ so le để người chơi không thể né cả đàn bằng một cú nhảy.
            float yOff = 0.6f + (index % 3) * 1.15f;
            var go = Instantiate(FireBatPrefab, (Vector2)transform.position + new Vector2(dir * 0.8f, yOff), Quaternion.identity);
            var rb = go.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
#if UNITY_6000_0_OR_NEWER
                rb.linearVelocity = new Vector2(dir * BatSpeed, 0f);
#else
                rb.velocity = new Vector2(dir * BatSpeed, 0f);
#endif
            }
            Destroy(go, 4f);
        }

        // ------------------------------------------------------------------
        /// <summary>Phạt chạy dưới đất: một dãy cột lửa mọc lên từ sàn.</summary>
        private IEnumerator DoFirePillar()
        {
            yield return TeleportTo(new Vector2(transform.position.x, FloorY + 5f));

            int volleys = Phase >= 2 ? 2 : 1;
            for (int v = 0; v < volleys; v++)
            {
                SetState("Cast");
                // Telegraph: vệt sáng dưới sàn hiện trước, người chơi có 0.62s để rời chỗ.
                float originX = PlayerPos.x - (PillarCount - 1) * PillarSpacing * 0.5f;
                for (int i = 0; i < PillarCount; i++)
                    SpawnPillar(originX + i * PillarSpacing);

                yield return new WaitForSeconds(PillarTelegraph + PillarLife * 0.5f);
            }
        }

        private void SpawnPillar(float x)
        {
            if (FirePillarPrefab == null) return;
            var go = Instantiate(FirePillarPrefab, new Vector2(x, FloorY), Quaternion.identity);
            Destroy(go, PillarTelegraph + PillarLife);
        }

        // ------------------------------------------------------------------
        /// <summary>Phạt lơ lửng trên không: quét ngang cả sàn đấu.</summary>
        private IEnumerator DoSlashDash()
        {
            float side = PlayerPos.x > 0f ? 1f : -1f;
            yield return TeleportTo(new Vector2(side * ArenaHalfWidth, PlayerPos.y));

            yield return Telegraph("Slash_Anticipate", SlashTelegraph);

            int dir = -(int)side;
            IsAttackActive = true;
            SetState("Slash");
            float t = 0f;
            while (t < SlashTime)
            {
                t += Time.deltaTime;
                SetVelocity(new Vector2(dir * SlashSpeed, 0f));
                Hit((Vector2)transform.position + new Vector2(dir * 1.2f, 0f), SlashHitbox, TouchDamage);
                yield return null;
            }
            IsAttackActive = false;
            SetVelocity(Vector2.zero);
            SetState("Slash_Exit");
            yield return new WaitForSeconds(0.22f);
        }

        // ------------------------------------------------------------------
        /// <summary>Phạt áp sát: dịch chuyển tới cạnh người chơi rồi bổ ngược lên.</summary>
        private IEnumerator DoUppercut()
        {
            yield return TeleportTo(new Vector2(PlayerPos.x - SignedToPlayer * TeleportNearOffset, FloorY));
            yield return Telegraph("Uppercut_Anticipate", UppercutTelegraph);

            IsAttackActive = true;
            SetState("Uppercut");
            SetVelocity(new Vector2(Facing * 5f, UppercutRise));

            float t = 0f;
            while (t < UppercutTime)
            {
                t += Time.deltaTime;
                Hit((Vector2)transform.position + new Vector2(Facing * 0.6f, 1.2f), UppercutHitbox, TouchDamage);
                yield return null;
            }
            IsAttackActive = false;
            SetState("Uppercut_Exit");
            yield return new WaitForSeconds(0.3f);
        }

        // ------------------------------------------------------------------
        /// <summary>Phase 2+: xoè cape rồi bung dơi ra mọi hướng. Chỉ né được bằng dash i-frame.</summary>
        private IEnumerator DoCapeBurst()
        {
            yield return TeleportTo(new Vector2(PlayerPos.x, FloorY));
            yield return Telegraph("Cape_Anticipate", CapeTelegraph);

            SetState("Cape");
            for (int i = 0; i < CapeBats; i++)
            {
                float a = (i / (float)CapeBats) * Mathf.PI * 2f;
                if (FireBatPrefab == null) continue;
                var go = Instantiate(FireBatPrefab, (Vector2)transform.position, Quaternion.identity);
                var rb = go.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    var v = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * BatSpeed * 0.8f;
#if UNITY_6000_0_OR_NEWER
                    rb.linearVelocity = v;
#else
                    rb.velocity = v;
#endif
                }
                Destroy(go, 3.5f);
            }
            yield return new WaitForSeconds(0.4f);
        }
    }
}
