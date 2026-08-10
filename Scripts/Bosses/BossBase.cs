using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace HollowKit
{
    /// <summary>
    /// Nền cho boss: phase theo % máu, chọn đòn có trọng số, và chống lặp đòn.
    ///
    /// Ba luật thiết kế được ép ngay trong lớp này, không để subclass tự quyết:
    ///
    ///  1. KHÔNG LẶP ĐÒN LIÊN TIẾP. Một moveset ngẫu nhiên thuần tuý sẽ có lúc tung
    ///     cùng một đòn 3-4 lần liền, và người chơi đọc đó là "boss bị bug" chứ không
    ///     phải "xui". `_recent` chặn N đòn vừa dùng.
    ///  2. MỌI ĐÒN CÓ TELEGRAPH. Đòn được viết dạng coroutine với pha Anticipate rõ ràng.
    ///  3. CÓ KHOẢNG THỞ. Sau mỗi đòn là `RecoverTime` — người chơi cần chỗ để đánh trả
    ///     và để hồi Soul. Boss không có khoảng thở là boss chỉ thắng bằng bào mòn.
    /// </summary>
    public abstract class BossBase : EnemyBase
    {
        [System.Serializable]
        public class Move
        {
            public string Name;
            [Tooltip("Trọng số chọn đòn. 0 = khoá ở phase này.")]
            public float Weight = 1f;
            [Tooltip("Cự ly tối thiểu / tối đa để đòn này hợp lệ.")]
            public float MinRange = 0f;
            public float MaxRange = 99f;
        }

        [Header("Phases")]
        [Tooltip("Ngưỡng % máu để chuyển phase, giảm dần. Ví dụ 0.66 và 0.33 -> 3 phase.")]
        public float[] PhaseThresholds = { 0.66f, 0.33f };
        [Tooltip("Mỗi phase rút ngắn khoảng thở đi bấy nhiêu giây.")]
        public float RecoverShrinkPerPhase = 0.12f;

        [Header("Pacing")]
        public float RecoverTime = 0.9f;
        [Tooltip("Số đòn gần nhất bị cấm lặp lại.")]
        public int NoRepeatWindow = 2;

        [Header("Intro")]
        public float IntroTime = 1.6f;
        public bool StartAsleep = false;

        [Header("Events")]
        public UnityEvent<int> OnPhaseChanged;
        public UnityEvent<string> OnMoveStarted;
        public UnityEvent OnIntroFinished;

        public int Phase { get; private set; }
        public bool InCombat { get; private set; }

        protected readonly List<Move> Moves = new List<Move>();
        private readonly Queue<string> _recent = new Queue<string>();
        private Coroutine _routine;

        protected override void Awake()
        {
            base.Awake();
            BuildMoveset();
        }

        protected override void Start()
        {
            base.Start();
            if (!StartAsleep) BeginFight();
        }

        /// <summary>Subclass khai báo danh sách đòn ở đây.</summary>
        protected abstract void BuildMoveset();

        /// <summary>Trả về coroutine thực thi đòn tên <paramref name="move"/>.</summary>
        protected abstract IEnumerator PerformMove(string move);

        /// <summary>Trọng số động theo phase. Mặc định giữ nguyên trọng số tĩnh.</summary>
        protected virtual float WeightFor(Move m, int phase) => m.Weight;

        // ------------------------------------------------------------------
        public void BeginFight()
        {
            if (InCombat) return;
            InCombat = true;
            _routine = StartCoroutine(FightLoop());
        }

        private IEnumerator FightLoop()
        {
            SetState("Intro");
            yield return new WaitForSeconds(IntroTime);
            OnIntroFinished?.Invoke();

            while (IsAlive)
            {
                string move = PickMove();
                if (move == null) { yield return null; continue; }

                Remember(move);
                OnMoveStarted?.Invoke(move);
                yield return PerformMove(move);

                IsAttackActive = false;
                SetState("Recover");
                float rec = Mathf.Max(0.2f, RecoverTime - Phase * RecoverShrinkPerPhase);
                yield return new WaitForSeconds(rec);
            }
        }

        private string PickMove()
        {
            float d = DistanceToPlayer;
            float total = 0f;
            var pool = new List<(Move m, float w)>();

            foreach (var m in Moves)
            {
                if (d < m.MinRange || d > m.MaxRange) continue;
                if (_recent.Contains(m.Name)) continue;
                float w = WeightFor(m, Phase);
                if (w <= 0f) continue;
                pool.Add((m, w));
                total += w;
            }

            // Nếu bộ lọc chống lặp làm cạn pool, nới ràng buộc thay vì đứng hình.
            if (pool.Count == 0)
            {
                _recent.Clear();
                foreach (var m in Moves)
                {
                    float w = WeightFor(m, Phase);
                    if (w <= 0f) continue;
                    pool.Add((m, w));
                    total += w;
                }
            }
            if (pool.Count == 0) return null;

            float r = Random.value * total;
            foreach (var (m, w) in pool)
            {
                r -= w;
                if (r <= 0f) return m.Name;
            }
            return pool[pool.Count - 1].m.Name;
        }

        private void Remember(string move)
        {
            _recent.Enqueue(move);
            while (_recent.Count > NoRepeatWindow) _recent.Dequeue();
        }

        protected override void OnDamagedHook()
        {
            int want = 0;
            for (int i = 0; i < PhaseThresholds.Length; i++)
                if (HealthFraction <= PhaseThresholds[i]) want = i + 1;

            if (want != Phase)
            {
                Phase = want;
                OnPhaseChanged?.Invoke(Phase);
                OnPhaseEnter(Phase);
            }
        }

        /// <summary>Cho subclass mở đòn mới / đổi hành vi khi sang phase.</summary>
        protected virtual void OnPhaseEnter(int phase) { }

        protected override void Die()
        {
            if (_routine != null) StopCoroutine(_routine);
            InCombat = false;
            base.Die();
        }

        // ------------------------------------------------------------------
        // Tiện ích dùng chung cho các đòn
        // ------------------------------------------------------------------
        protected IEnumerator Telegraph(string stateName, float seconds)
        {
            SetState(stateName);
            SetVelocity(new Vector2(0f, GetVelocity().y));
            FaceThePlayer();
            yield return new WaitForSeconds(seconds);
        }

        protected void Hit(Vector2 center, Vector2 size, int damage)
        {
            Collider2D c = Physics2D.OverlapBox(center, size, 0f, PlayerMask);
            if (c == null) return;
            var hp = c.GetComponentInParent<PlayerHealth>();
            if (hp != null) hp.TakeDamage(damage, center, Vector2.zero);
        }

        [Header("Targeting")]
        public LayerMask PlayerMask;
        public LayerMask GroundMask;
    }
}
