using UnityEngine;

namespace HollowKit
{
    /// <summary>
    /// HUSK HORNHEAD — dựng theo sprite sheet "Enemies - Husk Hornhead".
    /// Các nhóm animation có trong sheet: Idle / Walk / Turn /
    /// Attack (Anticipate) / Attack (Lunge) / Attack (Cooldown) / Death (Air) / Death (Land).
    ///
    /// Ý đồ thiết kế: đây là con quái dạy người chơi đọc telegraph. Nó chỉ có MỘT đòn,
    /// và đòn đó tự tố cáo mình trong 0.42s (ngẩng sừng lên, lùi nhẹ về sau) trước khi
    /// phóng đi. Sau cú lao, nó đứng chết trân 0.6s — đúng bằng 2 nhịp Nail của người chơi.
    ///
    ///   Anticipate 0.42s   →   Lunge 0.45s (bất khả chuyển hướng)   →   Cooldown 0.60s
    ///        ^ tránh                ^ va chạm gây 1 damage              ^ punish window
    ///
    /// Cú lao KHÔNG bám theo người chơi: hướng được chốt ở frame cuối Anticipate.
    /// Nếu để nó tự lái giữa chừng thì né sẽ thành vô nghĩa và telegraph mất tác dụng.
    /// </summary>
    public class HuskHornhead : EnemyBase
    {
        [Header("Patrol")]
        public float WalkSpeed = 2.2f;
        public float PatrolRadius = 4.5f;
        public float TurnPause = 0.35f;

        [Header("Detection")]
        public float AggroRange = 7.0f;
        [Tooltip("Chỉ lao khi người chơi ở xấp xỉ cùng cao độ.")]
        public float VerticalTolerance = 1.8f;

        [Header("Horn Charge")]
        public float AnticipateTime = 0.42f;
        public float LungeSpeed = 11.0f;
        public float LungeTime = 0.45f;
        public float CooldownTime = 0.60f;
        [Tooltip("Lùi nhẹ về sau trong lúc gồng — dấu hiệu thị giác của telegraph.")]
        public float AnticipateBackstep = 1.4f;

        [Header("Ground")]
        public LayerMask GroundLayer;
        public float LedgeProbe = 0.7f;

        private Vector2 _home;
        private float _turnTimer;
        private int _lungeDir;

        protected override void Awake()
        {
            base.Awake();
            _home = transform.position;
            MaxHP = Mathf.Max(MaxHP, 4);
        }

        protected override void Update()
        {
            base.Update();
            if (!IsAlive) return;

            switch (State)
            {
                case "Idle": TickIdle(); break;
                case "Walk": TickWalk(); break;
                case "Turn": TickTurn(); break;
                case "Attack_Anticipate": TickAnticipate(); break;
                case "Attack_Lunge": TickLunge(); break;
                case "Attack_Cooldown": TickCooldown(); break;
                default: SetState("Idle"); break;
            }
        }

        // ------------------------------------------------------------------
        private bool PlayerInChargeLane()
        {
            if (Player == null) return false;
            return DistanceToPlayer <= AggroRange &&
                   Mathf.Abs(VerticalToPlayer) <= VerticalTolerance;
        }

        private void TickIdle()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            if (PlayerInChargeLane()) { FaceThePlayer(); SetState("Attack_Anticipate"); return; }
            if (StateTime > 0.5f) SetState("Walk");
        }

        private void TickWalk()
        {
            if (PlayerInChargeLane()) { FaceThePlayer(); SetState("Attack_Anticipate"); return; }

            SetVelocity(new Vector2(Facing * WalkSpeed, GetVelocity().y));

            bool atEdge = !Physics2D.OverlapCircle(
                (Vector2)transform.position + new Vector2(Facing * LedgeProbe, -Col.bounds.extents.y - 0.15f),
                0.12f, GroundLayer);
            bool atWall = Physics2D.OverlapCircle(
                (Vector2)transform.position + new Vector2(Facing * (Col.bounds.extents.x + 0.12f), 0f),
                0.12f, GroundLayer);
            bool outOfLeash = Mathf.Abs(transform.position.x - _home.x) > PatrolRadius;

            if (atEdge || atWall || outOfLeash) SetState("Turn");
        }

        private void TickTurn()
        {
            SetVelocity(new Vector2(0f, GetVelocity().y));
            if (StateTime >= TurnPause) { Facing = -Facing; SetState("Walk"); }
        }

        // ------------------------------------------------------------------
        private void TickAnticipate()
        {
            // Lùi về sau trong lúc ngẩng sừng — telegraph phải đọc được cả khi tắt tiếng.
            float t = StateTime / AnticipateTime;
            SetVelocity(new Vector2(-Facing * AnticipateBackstep * (1f - t), GetVelocity().y));

            if (StateTime >= AnticipateTime)
            {
                // Chốt hướng ở đây, KHÔNG cập nhật nữa trong lúc lao.
                _lungeDir = Facing;
                IsAttackActive = true;
                SetState("Attack_Lunge");
            }
        }

        private void TickLunge()
        {
            SetVelocity(new Vector2(_lungeDir * LungeSpeed, GetVelocity().y));

            bool hitWall = Physics2D.OverlapCircle(
                (Vector2)transform.position + new Vector2(_lungeDir * (Col.bounds.extents.x + 0.12f), 0f),
                0.14f, GroundLayer);

            if (StateTime >= LungeTime || hitWall)
            {
                IsAttackActive = false;
                SetState("Attack_Cooldown");
            }
        }

        private void TickCooldown()
        {
            // Đứng yên hoàn toàn: đây là phần thưởng cho người chơi đã né đúng.
            SetVelocity(new Vector2(0f, GetVelocity().y));
            if (StateTime >= CooldownTime) SetState(PlayerInChargeLane() ? "Attack_Anticipate" : "Walk");
        }

        protected override void OnDamagedHook()
        {
            // Trúng đòn khi đang gồng thì gãy đòn — thưởng cho người chơi ra tay sớm.
            if (State == "Attack_Anticipate") SetState("Attack_Cooldown");
        }
    }
}
