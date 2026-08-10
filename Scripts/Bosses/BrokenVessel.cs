using System.Collections;
using UnityEngine;

namespace HollowKit
{
    /// <summary>
    /// BROKEN VESSEL / LOST KIN — dựng theo sprite sheet "Bosses - Broken Vessel _ Lost Kin".
    /// Nhóm animation đọc được: Sleep / Wake (Part 1-3) / Roar (Start, Roar, End) /
    /// Idle / Walk / Turn / Evade (Anticipate, Evade, Recover) /
    /// Dash (Anticipate Part 1-3) / Dash Attack (Part 1-3) / Dash (Recover) / Dash (Slash) /
    /// Jump (Anticipate) / Jump / Fall / Land / Downstab (Anticipate, Land, Slam).
    ///
    /// TRIẾT LÝ TRẬN ĐÁNH: ngược hẳn Grimm. Broken Vessel KHÔNG dịch chuyển — nó chạy,
    /// nhảy, và luôn ở trên sàn cùng người chơi. Vậy nên toàn bộ trận đánh xoay quanh
    /// việc giành lấy khoảng trống, và mọi đòn của nó đều là đòn ĐUỔI:
    ///
    ///   Dash Attack → nuốt khoảng cách ngang. Chốt hướng khi xuất phát, né bằng dash ngược.
    ///   Downstab    → nuốt khoảng cách dọc.  Bám theo trục X khi đang bay, đáp xuống gây sóng.
    ///   Evade       → nó tự tạo khoảng cách khi bị dồn, để reset thế trận.
    ///
    /// Điều làm nó "công bằng" là cái đầu: vùng đầu pogo được, và mỗi lần Downstab nó
    /// nằm phơi ra 0.7s. Người chơi giỏi sẽ pogo lên đầu nó thay vì chạy vòng quanh.
    ///
    /// Biến thể LOST KIN: bật <see cref="IsLostKin"/> để nó nhả Infected Balloon
    /// sau mỗi lần tiếp đất — biến sàn đấu thành thứ dần hết chỗ đứng.
    /// </summary>
    public class BrokenVessel : BossBase
    {
        [Header("Biến thể")]
        [Tooltip("Lost Kin: mạnh hơn, nhả bóng nhiễm bệnh sau mỗi lần tiếp đất.")]
        public bool IsLostKin = false;

        [Header("Wake / Roar")]
        public float WakeTime = 1.1f;
        public float RoarTime = 1.0f;

        [Header("Locomotion")]
        public float WalkSpeed = 3.4f;
        public float FloorY = 0f;

        [Header("Dash Attack")]
        public float DashAnticipate = 0.46f;
        public float DashSpeed = 16f;
        public float DashTime = 0.5f;
        public float DashRecover = 0.55f;
        public Vector2 DashHitbox = new Vector2(2.4f, 1.8f);

        [Header("Downstab")]
        public float JumpAnticipate = 0.34f;
        public float JumpForce = 17f;
        public float AirTrackSpeed = 7f;
        public float SlamSpeed = 26f;
        public float SlamRecover = 0.70f;
        public Vector2 SlamHitbox = new Vector2(4.2f, 1.6f);
        [Tooltip("Sóng xung kích lan ngang khi giáng xuống — buộc người chơi phải nhảy, không chỉ đi tránh.")]
        public GameObject ShockwavePrefab;

        [Header("Evade")]
        public float EvadeTrigger = 2.0f;
        public float EvadeSpeed = 9f;
        public float EvadeTime = 0.3f;

        [Header("Lost Kin")]
        public GameObject InfectedBalloonPrefab;
        public int BalloonsPerLanding = 2;

        [Header("Damage")]
        public int TouchDamage = 1;

        protected override void Awake()
        {
            base.Awake();
            MaxHP = Mathf.Max(MaxHP, IsLostKin ? 1150 : 500);
            ContactDamage = TouchDamage;
            RecoverTime = IsLostKin ? 0.6f : 0.85f;
            StartAsleep = true;                 // nó ngủ cho tới khi người chơi bước vào
            PhaseThresholds = new[] { 0.55f, 0.25f };
        }

        protected override void BuildMoveset()
        {
            Moves.Add(new Move { Name = "DashAttack", Weight = 1.2f, MinRange = 2.5f });
            Moves.Add(new Move { Name = "Downstab",   Weight = 1.0f });
            Moves.Add(new Move { Name = "Evade",      Weight = 0.7f, MaxRange = EvadeTrigger });
            Moves.Add(new Move { Name = "Advance",    Weight = 0.5f, MinRange = 6f });
        }

        protected override float WeightFor(Move m, int phase)
        {
            // Càng gần chết càng lì: bớt lùi, tăng đuổi.
            if (m.Name == "Evade") return phase >= 2 ? 0.25f : m.Weight;
            if (m.Name == "Downstab") return m.Weight + phase * 0.35f;
            return m.Weight;
        }

        /// <summary>Gọi khi người chơi bước vào phòng — chuỗi Sleep → Wake → Roar.</summary>
        public void Awaken()
        {
            if (InCombat) return;
            StartCoroutine(WakeSequence());
        }

        private IEnumerator WakeSequence()
        {
            SetState("Sleep");
            yield return new WaitForSeconds(0.35f);
            SetState("Wake");
            yield return new WaitForSeconds(WakeTime);
            SetState("Roar");
            yield return new WaitForSeconds(RoarTime);
            IntroTime = 0f;
            BeginFight();
        }

        protected override void Start()
        {
            base.Start();
            if (!StartAsleep) BeginFight();
            else SetState("Sleep");
        }

        // ==================================================================
        protected override IEnumerator PerformMove(string move)
        {
            switch (move)
            {
                case "DashAttack": yield return DoDashAttack(); break;
                case "Downstab":   yield return DoDownstab(); break;
                case "Evade":      yield return DoEvade(); break;
                case "Advance":    yield return DoAdvance(); break;
            }
        }

        private bool Grounded => Physics2D.OverlapBox(
            (Vector2)transform.position + Vector2.down * (Col.bounds.extents.y + 0.08f),
            new Vector2(Col.bounds.size.x * 0.8f, 0.14f), 0f, GroundMask);

        // ------------------------------------------------------------------
        private IEnumerator DoAdvance()
        {
            SetState("Walk");
            float t = 0f;
            while (t < 0.8f && DistanceToPlayer > 3f)
            {
                t += Time.deltaTime;
                FaceThePlayer();
                SetVelocity(new Vector2(Facing * WalkSpeed, GetVelocity().y));
                yield return null;
            }
            SetVelocity(new Vector2(0f, GetVelocity().y));
        }

        // ------------------------------------------------------------------
        private IEnumerator DoDashAttack()
        {
            yield return Telegraph("Dash_Anticipate", DashAnticipate);

            int dir = Facing;                   // chốt hướng: né được bằng dash xuyên qua
            IsAttackActive = true;
            SetState("Dash_Attack");

            float t = 0f;
            while (t < DashTime)
            {
                t += Time.deltaTime;
                SetVelocity(new Vector2(dir * DashSpeed, GetVelocity().y));
                Hit((Vector2)transform.position + new Vector2(dir * 1.0f, 0f), DashHitbox, TouchDamage);

                bool wall = Physics2D.OverlapCircle(
                    (Vector2)transform.position + new Vector2(dir * (Col.bounds.extents.x + 0.15f), 0f),
                    0.16f, GroundMask);
                if (wall) break;
                yield return null;
            }

            IsAttackActive = false;
            SetVelocity(new Vector2(0f, GetVelocity().y));
            SetState("Dash_Recover");
            yield return new WaitForSeconds(DashRecover);
        }

        // ------------------------------------------------------------------
        private IEnumerator DoDownstab()
        {
            yield return Telegraph("Jump_Anticipate", JumpAnticipate);

            SetState("Jump");
            SetVelocity(new Vector2(Facing * 3f, JumpForce));
            yield return new WaitForSeconds(0.18f);

            // Pha bay: bám theo trục X của người chơi, nhưng có trần tốc độ nên
            // vẫn chạy thoát được nếu chịu chạy.
            SetState("Fall");
            float guard = 0f;
            while (guard < 2.5f)
            {
                guard += Time.deltaTime;
                float dx = Player != null ? Player.position.x - transform.position.x : 0f;
                float vx = Mathf.Clamp(dx * 3f, -AirTrackSpeed, AirTrackSpeed);
                SetVelocity(new Vector2(vx, GetVelocity().y));

                // Khi đã ở trên đầu người chơi thì bổ nhào.
                if (Mathf.Abs(dx) < 0.8f && GetVelocity().y < 2f) break;
                yield return null;
            }

            SetState("Downstab_Anticipate");
            SetVelocity(new Vector2(0f, 0f));
            yield return new WaitForSeconds(0.16f);      // khựng trên không: dấu hiệu sắp giáng

            IsAttackActive = true;
            SetState("Downstab");
            while (!Grounded && guard < 4f)
            {
                guard += Time.deltaTime;
                SetVelocity(new Vector2(0f, -SlamSpeed));
                yield return null;
            }

            // Tiếp đất: sóng xung kích hai bên + damage tại chỗ.
            Hit((Vector2)transform.position + Vector2.down * 0.4f, SlamHitbox, TouchDamage);
            SpawnShockwaves();
            if (IsLostKin) SpawnBalloons();

            IsAttackActive = false;
            SetVelocity(Vector2.zero);
            SetState("Downstab_Land");
            yield return new WaitForSeconds(SlamRecover);  // cửa sổ punish dài nhất của nó
        }

        private void SpawnShockwaves()
        {
            if (ShockwavePrefab == null) return;
            for (int s = -1; s <= 1; s += 2)
            {
                var go = Instantiate(ShockwavePrefab,
                    (Vector2)transform.position + new Vector2(s * 1.2f, -Col.bounds.extents.y + 0.3f),
                    Quaternion.identity);
                go.transform.localScale = new Vector3(s, 1f, 1f);
                Destroy(go, 1.2f);
            }
        }

        private void SpawnBalloons()
        {
            if (InfectedBalloonPrefab == null) return;
            for (int i = 0; i < BalloonsPerLanding; i++)
            {
                Vector2 p = (Vector2)transform.position + new Vector2(Random.Range(-2f, 2f), 1.5f + Random.value);
                Instantiate(InfectedBalloonPrefab, p, Quaternion.identity);
            }
        }

        // ------------------------------------------------------------------
        private IEnumerator DoEvade()
        {
            SetState("Evade_Anticipate");
            yield return new WaitForSeconds(0.12f);

            SetState("Evade");
            float t = 0f;
            while (t < EvadeTime)
            {
                t += Time.deltaTime;
                SetVelocity(new Vector2(-Facing * EvadeSpeed * (1f - t / EvadeTime), GetVelocity().y));
                yield return null;
            }
            SetState("Evade_Recover");
            yield return new WaitForSeconds(0.15f);
        }
    }
}
