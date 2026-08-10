using System.Collections;
using UnityEngine;

namespace HollowKit
{
    /// <summary>
    /// HIVE KNIGHT — dựng theo sprite sheet "Bosses - Hive Knight".
    /// Nhóm animation đọc được: Intro / Idle / Turn /
    /// Teleport Out (Part 1 "Jump (Anticipate); reverse for Land and Rear Recover") /
    /// Teleport Out (Part 2) / Teleport In (Part 1-2) /
    /// Teleport Slash (Part 1-2, Recover) / Jump (3 frame cuộn tròn thành quả cầu) /
    /// Stab (Anticipate) + chuỗi frame đâm giáo dài.
    ///
    /// TRIẾT LÝ TRẬN ĐÁNH: Hive Knight nằm giữa Grimm và Broken Vessel. Hắn dịch chuyển
    /// như Grimm nhưng chỉ dịch chuyển NGẮN, và luôn hiện ra ở rìa tầm đánh — nên trận
    /// này là bài đọc HƯỚNG chứ không phải đọc khoảng cách.
    ///
    ///   Teleport Slash → hiện ra sau lưng, quét một vòng cung. Phải quay người kịp.
    ///   Lance Stab     → đâm thẳng, tầm rất xa nhưng cực hẹp. Né bằng nhảy, không bằng lùi.
    ///   Ball Bounce    → cuộn tròn nảy quanh phòng. Đây là đòn duy nhất pogo được -
    ///                    người chơi đạp lên quả cầu để tránh, biến phòng thủ thành cơ hội.
    ///   Hive Blast     → phase 2: gọi bầy ong từ trần, phủ vùng.
    ///
    /// Ball Bounce cố ý pogo được: mọi trận boss nên có ít nhất một đòn mà kỹ năng cốt lõi
    /// của game (pogo) là câu trả lời đẹp nhất.
    /// </summary>
    public class HiveKnight : BossBase
    {
        [Header("Teleport")]
        public float TeleportOutTime = 0.24f;
        public float TeleportInTime = 0.26f;
        public float BehindOffset = 2.8f;
        public float ArenaHalfWidth = 10f;
        public float FloorY = 0f;

        [Header("Teleport Slash")]
        public float SlashWindup = 0.26f;
        public float SlashActive = 0.2f;
        public float SlashRecover = 0.5f;
        public Vector2 SlashHitbox = new Vector2(3.4f, 2.2f);

        [Header("Lance Stab")]
        public float StabAnticipate = 0.55f;
        public float StabLunge = 14f;
        public float StabTime = 0.34f;
        public float StabRecover = 0.6f;
        [Tooltip("Rất dài nhưng rất mỏng — né bằng cách lên không, không phải bằng lùi.")]
        public Vector2 StabHitbox = new Vector2(5.2f, 0.9f);

        [Header("Ball Bounce")]
        public float BallWindup = 0.4f;
        public int BallBounces = 4;
        public float BallSpeedX = 9f;
        public float BallHopForce = 14f;
        [Tooltip("Trong lúc cuộn tròn, đầu hắn là mục tiêu pogo hợp lệ.")]
        public bool BallIsPogoable = true;

        [Header("Hive Blast — mở ở phase 2")]
        public GameObject BeePrefab;
        public float BlastTelegraph = 0.75f;
        public int BeeCount = 7;
        public float BeeSpeed = 7f;

        [Header("Damage")]
        public int TouchDamage = 1;

        private float _defaultHeadBottom;

        protected override void Awake()
        {
            base.Awake();
            MaxHP = Mathf.Max(MaxHP, 750);
            ContactDamage = TouchDamage;
            RecoverTime = 0.8f;
            PhaseThresholds = new[] { 0.6f, 0.3f };
            _defaultHeadBottom = HeadZoneBottom;
        }

        protected override void BuildMoveset()
        {
            Moves.Add(new Move { Name = "TeleportSlash", Weight = 1.2f });
            Moves.Add(new Move { Name = "LanceStab",     Weight = 1.0f, MinRange = 2.5f });
            Moves.Add(new Move { Name = "BallBounce",    Weight = 0.9f });
            Moves.Add(new Move { Name = "HiveBlast",     Weight = 0f });    // mở ở phase 2
        }

        protected override float WeightFor(Move m, int phase)
        {
            if (m.Name == "HiveBlast") return phase >= 1 ? 0.9f : 0f;
            if (m.Name == "BallBounce") return m.Weight + phase * 0.3f;
            return m.Weight;
        }

        // ==================================================================
        protected override IEnumerator PerformMove(string move)
        {
            switch (move)
            {
                case "TeleportSlash": yield return DoTeleportSlash(); break;
                case "LanceStab":     yield return DoLanceStab(); break;
                case "BallBounce":    yield return DoBallBounce(); break;
                case "HiveBlast":     yield return DoHiveBlast(); break;
            }
        }

        private Vector2 PlayerPos => Player != null ? (Vector2)Player.position : Vector2.zero;

        private IEnumerator Blink(Vector2 target)
        {
            SetState("Teleport_Out");
            SetVelocity(Vector2.zero);
            Col.enabled = false;
            yield return new WaitForSeconds(TeleportOutTime);

            target.x = Mathf.Clamp(target.x, -ArenaHalfWidth, ArenaHalfWidth);
            transform.position = target;
            FaceThePlayer();

            SetState("Teleport_In");
            yield return new WaitForSeconds(TeleportInTime);
            Col.enabled = true;
        }

        // ------------------------------------------------------------------
        /// <summary>Hiện ra sau lưng người chơi rồi quét vòng cung. Bài đọc hướng.</summary>
        private IEnumerator DoTeleportSlash()
        {
            // Xuất hiện ở phía SAU: lấy hướng người chơi đang nhìn làm mốc.
            float behind = -SignedToPlayer;
            yield return Blink(new Vector2(PlayerPos.x + behind * BehindOffset, FloorY));

            SetState("Slash_Windup");
            yield return new WaitForSeconds(SlashWindup);

            IsAttackActive = true;
            SetState("Slash");
            float t = 0f;
            while (t < SlashActive)
            {
                t += Time.deltaTime;
                Hit((Vector2)transform.position + new Vector2(Facing * 1.4f, 0.3f), SlashHitbox, TouchDamage);
                yield return null;
            }
            IsAttackActive = false;
            SetState("Slash_Recover");
            yield return new WaitForSeconds(SlashRecover);
        }

        // ------------------------------------------------------------------
        /// <summary>Đâm giáo: tầm cực xa, tiết diện cực mỏng. Nhảy lên là thoát.</summary>
        private IEnumerator DoLanceStab()
        {
            yield return Telegraph("Stab_Anticipate", StabAnticipate);

            int dir = Facing;
            IsAttackActive = true;
            SetState("Stab");

            float t = 0f;
            while (t < StabTime)
            {
                t += Time.deltaTime;
                SetVelocity(new Vector2(dir * StabLunge, GetVelocity().y));
                Hit((Vector2)transform.position + new Vector2(dir * StabHitbox.x * 0.5f, 0f), StabHitbox, TouchDamage);
                yield return null;
            }

            IsAttackActive = false;
            SetVelocity(new Vector2(0f, GetVelocity().y));
            SetState("Stab_Recover");
            yield return new WaitForSeconds(StabRecover);
        }

        // ------------------------------------------------------------------
        /// <summary>Cuộn tròn nảy quanh phòng — đòn duy nhất pogo được.</summary>
        private IEnumerator DoBallBounce()
        {
            yield return Telegraph("Ball_Windup", BallWindup);

            SetState("Ball");
            if (BallIsPogoable) HeadZoneBottom = 0f;    // cả quả cầu là vùng pogo hợp lệ

            int dir = Facing;
            for (int i = 0; i < BallBounces; i++)
            {
                SetVelocity(new Vector2(dir * BallSpeedX, BallHopForce));
                IsAttackActive = true;

                float guard = 0f;
                yield return new WaitForSeconds(0.1f);
                while (guard < 2f)
                {
                    guard += Time.deltaTime;
                    Hit(transform.position, new Vector2(1.6f, 1.6f), TouchDamage);

                    bool landed = Physics2D.OverlapBox(
                        (Vector2)transform.position + Vector2.down * (Col.bounds.extents.y + 0.08f),
                        new Vector2(Col.bounds.size.x * 0.8f, 0.14f), 0f, GroundMask);
                    if (landed && GetVelocity().y <= 0.1f) break;

                    // Chạm biên sàn đấu thì bật ngược lại.
                    if (Mathf.Abs(transform.position.x) > ArenaHalfWidth) dir = -dir;
                    yield return null;
                }
            }

            IsAttackActive = false;
            HeadZoneBottom = _defaultHeadBottom;
            SetVelocity(new Vector2(0f, GetVelocity().y));
            SetState("Ball_Recover");
            yield return new WaitForSeconds(0.55f);
        }

        // ------------------------------------------------------------------
        /// <summary>Phase 2+: gọi bầy ong rơi từ trần xuống, phủ vùng theo chiều ngang.</summary>
        private IEnumerator DoHiveBlast()
        {
            yield return Blink(new Vector2(transform.position.x, FloorY));
            yield return Telegraph("Blast_Anticipate", BlastTelegraph);

            SetState("Blast");
            for (int i = 0; i < BeeCount; i++)
            {
                if (BeePrefab == null) break;
                float x = Mathf.Lerp(-ArenaHalfWidth, ArenaHalfWidth, (i + 0.5f) / BeeCount);
                var go = Instantiate(BeePrefab, new Vector2(x, FloorY + 9f), Quaternion.identity);
                var rb = go.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    var v = new Vector2(Random.Range(-1.5f, 1.5f), -BeeSpeed);
#if UNITY_6000_0_OR_NEWER
                    rb.linearVelocity = v;
#else
                    rb.velocity = v;
#endif
                }
                Destroy(go, 4f);
                yield return new WaitForSeconds(0.07f);
            }
            yield return new WaitForSeconds(0.35f);
        }
    }
}
