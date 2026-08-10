using UnityEngine;

namespace HollowKit
{
    /// <summary>
    /// HEAVY SENTRY — dựng theo sprite sheet "Enemies - Heavy Sentry".
    /// Nhóm animation có trong sheet: Spawn / Idle / Walk / Turn / Evade / Run /
    /// Attack (kèm 3 frame vệt chém trắng) / Jump (Anticipate) / Jump /
    /// Jump Attack ("ends with last 3 frames of Attack") / Charge (Anticipate) /
    /// Charge / Charge (Exit) / Death (Air) / Death (Land).
    ///
    /// Ý đồ thiết kế: con này là bài kiểm tra khoảng cách. Nó có ba đòn và mỗi đòn
    /// phủ đúng một vùng cự ly, nên người chơi không thể đứng yên một chỗ mà thắng:
    ///
    ///   gần  (< 2.2)  → Attack        : vung ngang, 0.30s gồng, hitbox 0.14s
    ///   vừa  (2.2-5)  → Jump Attack   : nhảy vòng cung, giáng xuống ngay đầu người chơi
    ///   xa   (> 5)    → Charge        : lao thẳng bằng giáo, dừng khi chạm tường
    ///
    /// Evade là thứ làm nó khác Hornhead: khi người chơi áp sát TRONG lúc nó vừa đánh xong,
    /// nó lùi một bước thay vì đứng chịu trận. Cửa sổ punish vì thế ngắn hơn và phải
    /// đọc đúng nhịp, chứ không phải cứ đánh bừa.
    /// </summary>
    public class HeavySentry : EnemyBase
    {
        [Header("Locomotion")]
        public float WalkSpeed = 2.0f;
        public float RunSpeed = 4.6f;
        public float RunRange = 6.5f;

        [Header("Attack — vung ngang")]
        public float AttackRange = 2.2f;
        public float AttackAnticipate = 0.30f;
        public float AttackActive = 0.14f;
        public float AttackRecover = 0.40f;
        public Vector2 AttackHitbox = new Vector2(2.6f, 1.4f);
        public float AttackHitboxOffset = 1.5f;

        [Header("Jump Attack — giáng từ trên xuống")]
        public float JumpRangeMin = 2.2f;
        public float JumpRangeMax = 5.0f;
        public float JumpAnticipate = 0.34f;
        public float JumpForce = 13.0f;
        public float JumpTrackSpeed = 6.5f;
        public float SlamRecover = 0.55f;

        [Header("Charge — lao bằng giáo")]
        public float ChargeRangeMin = 5.0f;
        public float ChargeAnticipate = 0.55f;
        public float ChargeSpeed = 12.5f;
        public float ChargeMaxTime = 1.4f;
        public float ChargeExit = 0.65f;

        [Header("Evade — lùi bước")]
        public float EvadeTrigger = 1.5f;
        public float EvadeSpeed = 7.0f;
        public float EvadeTime = 0.26f;
        public float EvadeCooldown = 2.2f;

        [Header("Damage")]
        public int AttackDamage = 1;
        public LayerMask PlayerLayer;
        public LayerMask GroundLayer;

        private float _decisionTimer;
        private float _evadeReady;
        private int _lockedDir;
        private bool _swungThisAttack;

        protected override void Awake()
        {
            base.Awake();
            MaxHP = Mathf.Max(MaxHP, 12);
            ContactDamage = 1;
        }

        protected override void Update()
        {
            base.Update();
            if (!IsAlive) return;
            if (_evadeReady > 0f) _evadeReady -= Time.deltaTime;

            switch (State)
            {
                case "Idle":              TickIdle(); break;
                case "Walk":              TickApproach(WalkSpeed); break;
                case "Run":               TickApproach(RunSpeed); break;
                case "Evade":             TickEvade(); break;
                case "Attack_Anticipate": TickAttackAnticipate(); break;
                case "Attack_Active":     TickAttackActive(); break;
                case "Attack_Recover":    TickRecover(AttackRecover); break;
                case "Jump_Anticipate":   TickJumpAnticipate(); break;
                case "Jump_Air":          TickJumpAir(); break;
                case "Jump_Slam":         TickRecover(SlamRecover); break;
                case "Charge_Anticipate": TickChargeAnticipate(); break;
                case "Charge":            TickCharge(); break;
                case "Charge_Exit":       TickRecover(ChargeExit); break;
                default: SetState("Idle"); break;
            }
        }

        // ------------------------------------------------------------------
        private bool Grounded => Physics2D.OverlapBox(
            (Vector2)transform.position + Vector2.down * (Col.bounds.extents.y + 0.06f),
            new Vector2(Col.bounds.size.x * 0.85f, 0.12f), 0f, GroundLayer);

        private void TickIdle()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            FaceThePlayer();
            if (StateTime > 0.25f) ChooseAction();
        }

        /// <summary>Chọn đòn theo cự ly. Mỗi vùng cự ly có đúng một câu trả lời.</summary>
        private void ChooseAction()
        {
            if (Player == null) { SetState("Walk"); return; }
            FaceThePlayer();
            float d = DistanceToPlayer;

            if (d <= EvadeTrigger && _evadeReady <= 0f) { SetState("Evade"); return; }
            if (d <= AttackRange) { SetState("Attack_Anticipate"); return; }
            if (d <= JumpRangeMax && Mathf.Abs(VerticalToPlayer) < 3f) { SetState("Jump_Anticipate"); return; }
            if (d >= ChargeRangeMin && Mathf.Abs(VerticalToPlayer) < 2f) { SetState("Charge_Anticipate"); return; }
            SetState(d > RunRange ? "Run" : "Walk");
        }

        private void TickApproach(float speed)
        {
            FaceThePlayer();
            SetVelocity(new Vector2(Facing * speed, GetVelocity().y));
            if (StateTime > 0.2f) ChooseAction();
        }

        private void TickEvade()
        {
            // Lùi ngược hướng người chơi, giữ mặt hướng về phía họ.
            SetVelocity(new Vector2(-Facing * EvadeSpeed * (1f - StateTime / EvadeTime), GetVelocity().y));
            if (StateTime >= EvadeTime)
            {
                _evadeReady = EvadeCooldown;
                SetState("Idle");
            }
        }

        // ------------------------------------------------------------------
        private void TickAttackAnticipate()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            if (StateTime >= AttackAnticipate)
            {
                _swungThisAttack = false;
                IsAttackActive = true;
                SetState("Attack_Active");
            }
        }

        private void TickAttackActive()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            if (!_swungThisAttack) { _swungThisAttack = true; StrikeBox(AttackHitbox, AttackHitboxOffset, 0f); }
            if (StateTime >= AttackActive) { IsAttackActive = false; SetState("Attack_Recover"); }
        }

        private void TickRecover(float duration)
        {
            SetVelocity(new Vector2(Mathf.MoveTowards(GetVelocity().x, 0f, 30f * Time.deltaTime), GetVelocity().y));
            if (StateTime >= duration) ChooseAction();
        }

        // ------------------------------------------------------------------
        private void TickJumpAnticipate()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            FaceThePlayer();
            if (StateTime >= JumpAnticipate)
            {
                // Bắt vị trí người chơi MỘT lần rồi bay theo quán tính — nhảy bám dính
                // suốt hành trình sẽ khiến người chơi không thể né bằng dash.
                float dx = Player != null ? Player.position.x - transform.position.x : Facing;
                SetVelocity(new Vector2(Mathf.Clamp(dx * 2f, -JumpTrackSpeed, JumpTrackSpeed), JumpForce));
                SetState("Jump_Air");
            }
        }

        private void TickJumpAir()
        {
            if (StateTime > 0.15f && Grounded && GetVelocity().y <= 0.1f)
            {
                _swungThisAttack = false;
                IsAttackActive = true;
                StrikeBox(new Vector2(3.4f, 1.6f), 0f, -0.3f);   // sóng xung kích khi tiếp đất
                IsAttackActive = false;
                SetState("Jump_Slam");
            }
            if (StateTime > 3f) SetState("Idle");                 // van an toàn nếu rơi vào hố
        }

        // ------------------------------------------------------------------
        private void TickChargeAnticipate()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            FaceThePlayer();
            if (StateTime >= ChargeAnticipate)
            {
                _lockedDir = Facing;                              // chốt hướng, giống Hornhead
                IsAttackActive = true;
                SetState("Charge");
            }
        }

        private void TickCharge()
        {
            SetVelocity(new Vector2(_lockedDir * ChargeSpeed, GetVelocity().y));

            bool wall = Physics2D.OverlapCircle(
                (Vector2)transform.position + new Vector2(_lockedDir * (Col.bounds.extents.x + 0.14f), 0f),
                0.16f, GroundLayer);

            if (wall || StateTime >= ChargeMaxTime)
            {
                IsAttackActive = false;
                SetState("Charge_Exit");                          // đâm tường = choáng, cửa sổ punish dài nhất
            }
        }

        // ------------------------------------------------------------------
        private void StrikeBox(Vector2 size, float forwardOffset, float verticalOffset)
        {
            Vector2 center = (Vector2)transform.position +
                             new Vector2(Facing * forwardOffset, verticalOffset);
            Collider2D hit = Physics2D.OverlapBox(center, size, 0f, PlayerLayer);
            if (hit == null) return;
            var hp = hit.GetComponentInParent<PlayerHealth>();
            if (hp != null) hp.TakeDamage(AttackDamage, center, Vector2.zero);
        }

        protected override void OnDamagedHook()
        {
            // Không gãy đòn giữa chừng: Heavy Sentry là quái "nặng", đã vung là vung hết.
            // Chỉ pha gồng Charge dài 0.55s mới bị huỷ, nếu không nó quá khó chịu.
            if (State == "Charge_Anticipate") SetState("Attack_Recover");
        }
    }
}
