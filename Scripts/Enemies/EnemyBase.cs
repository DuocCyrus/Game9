using UnityEngine;
using UnityEngine.Events;

namespace HollowKit
{
    /// <summary>
    /// Nền chung cho mọi quái thường và boss.
    ///
    /// Mọi moveset trong thư mục này được dựng theo đúng các nhóm animation có thật
    /// trong sprite sheet của dự án, nên số frame và tên state khớp 1-1 với art:
    /// mỗi đòn đều có bộ ba Anticipate → Active → Recover. Cửa sổ Recover chính là
    /// "punish window" — chỗ người chơi được phép phản đòn. Đây là hợp đồng thiết kế
    /// quan trọng nhất: không đòn nào của quái được phép không có telegraph.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(Collider2D))]
    public abstract class EnemyBase : MonoBehaviour, IDamageable
    {
        [Header("Vitals")]
        public int MaxHP = 5;
        public float HurtFlashTime = 0.14f;
        [Tooltip("Bất tử ngắn sau khi trúng đòn, tránh 1 nhịp chém ăn nhiều lần.")]
        public float HitInvulnerability = 0.05f;

        [Header("Contact")]
        public int ContactDamage = 1;
        [Tooltip("Đẩy lùi khi bị Nail chém, theo hướng ngược người chơi.")]
        public float NailKnockback = 3.5f;

        [Header("Pogo")]
        [Tooltip("Vùng đầu cho phép người chơi pogo, tính theo tỉ lệ chiều cao collider.")]
        [Range(0f, 1f)] public float HeadZoneTop = 1.0f;
        [Range(0f, 1f)] public float HeadZoneBottom = 0.55f;

        [Header("Events")]
        public UnityEvent<int> OnHurt;
        public UnityEvent OnDied;
        public UnityEvent<string> OnStateChanged;

        public bool IsAlive => _hp > 0;
        public int CurrentHP => _hp;
        public float HealthFraction => MaxHP <= 0 ? 0f : (float)_hp / MaxHP;
        public int Facing { get; protected set; } = -1;
        public string State { get; private set; } = "Idle";
        /// <summary>Đang trong pha ra đòn — dùng cho parry: đòn cận chiến của địch parry được.</summary>
        public bool IsAttackActive { get; protected set; }

        protected Rigidbody2D Rb;
        protected Collider2D Col;
        protected Transform Player;
        protected PlayerHealth PlayerHealth;

        private int _hp;
        private float _hurtTimer;
        private float _invulnTimer;
        private float _stateTimer;

        /// <summary>Thời gian đã trôi trong state hiện tại. Mọi moveset đọc giá trị này.</summary>
        protected float StateTime => _stateTimer;

        protected virtual void Awake()
        {
            Rb = GetComponent<Rigidbody2D>();
            Col = GetComponent<Collider2D>();
            Rb.freezeRotation = true;
            _hp = MaxHP;
        }

        protected virtual void Start()
        {
            var p = GameObject.FindGameObjectWithTag("Player");
            if (p != null)
            {
                Player = p.transform;
                PlayerHealth = p.GetComponent<PlayerHealth>();
            }
        }

        protected virtual void Update()
        {
            float dt = Time.deltaTime;
            if (_hurtTimer > 0f) _hurtTimer -= dt;
            if (_invulnTimer > 0f) _invulnTimer -= dt;
            _stateTimer += dt;
        }

        // ------------------------------------------------------------------
        protected void SetState(string next)
        {
            if (State == next) return;
            State = next;
            _stateTimer = 0f;
            OnStateChanged?.Invoke(next);
        }

        protected float DistanceToPlayer => Player == null ? 999f : Mathf.Abs(Player.position.x - transform.position.x);
        protected float SignedToPlayer => Player == null ? 1f : Mathf.Sign(Player.position.x - transform.position.x);
        protected float VerticalToPlayer => Player == null ? 0f : Player.position.y - transform.position.y;

        protected void FaceThePlayer()
        {
            if (Player == null) return;
            int want = SignedToPlayer >= 0f ? 1 : -1;
            if (want != Facing) Facing = want;
        }

        protected void SetVelocity(Vector2 v)
        {
#if UNITY_6000_0_OR_NEWER
            Rb.linearVelocity = v;
#else
            Rb.velocity = v;
#endif
        }

        protected Vector2 GetVelocity()
        {
#if UNITY_6000_0_OR_NEWER
            return Rb.linearVelocity;
#else
            return Rb.velocity;
#endif
        }

        // ------------------------------------------------------------------
        public virtual void TakeDamage(int amount, Vector2 hitPoint, Vector2 hitNormal)
        {
            if (!IsAlive || _invulnTimer > 0f) return;

            _hp = Mathf.Max(0, _hp - amount);
            _hurtTimer = HurtFlashTime;
            _invulnTimer = HitInvulnerability;
            OnHurt?.Invoke(amount);

            if (NailKnockback > 0f)
            {
                Vector2 v = GetVelocity();
                v.x = Mathf.Sign(transform.position.x - hitPoint.x) * NailKnockback;
                SetVelocity(v);
            }

            if (_hp <= 0) Die();
            else OnDamagedHook();
        }

        /// <summary>Cho subclass phản ứng khi ăn đòn (đổi phase, gãy đòn đang ra...).</summary>
        protected virtual void OnDamagedHook() { }

        protected virtual void Die()
        {
            IsAttackActive = false;
            SetState("Death");
            OnDied?.Invoke();
            Destroy(gameObject, 0.6f);
        }

        // ------------------------------------------------------------------
        protected virtual void OnCollisionStay2D(Collision2D c) => TryContactDamage(c.collider);
        protected virtual void OnTriggerStay2D(Collider2D c) => TryContactDamage(c);

        private void TryContactDamage(Collider2D other)
        {
            if (!IsAlive || ContactDamage <= 0) return;
            var hp = other.GetComponentInParent<PlayerHealth>();
            if (hp == null) return;
            hp.TakeDamage(ContactDamage, transform.position, Vector2.zero);
        }

#if UNITY_EDITOR
        protected virtual void OnDrawGizmosSelected()
        {
            var col = GetComponent<Collider2D>();
            if (col == null) return;
            Bounds b = col.bounds;
            Gizmos.color = new Color(1f, 0.55f, 0.2f, 0.85f);
            float y0 = Mathf.Lerp(b.min.y, b.max.y, HeadZoneBottom);
            float y1 = Mathf.Lerp(b.min.y, b.max.y, HeadZoneTop);
            Gizmos.DrawWireCube(new Vector3(b.center.x, (y0 + y1) * 0.5f, 0f),
                                new Vector3(b.size.x, y1 - y0, 0f));
        }
#endif
    }
}
