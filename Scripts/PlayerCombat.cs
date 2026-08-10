using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace HollowKit
{
    /// <summary>Bất kỳ thứ gì Nail có thể gây sát thương.</summary>
    public interface IDamageable
    {
        void TakeDamage(int amount, Vector2 hitPoint, Vector2 hitNormal);
        bool IsAlive { get; }
    }

    /// <summary>Projectile / đòn đánh của địch có thể bị gạt (parry).</summary>
    public interface IParryable
    {
        void OnParried(Vector2 fromPosition);
    }

    public enum SlashDirection { Horizontal, Up, Down }

    /// <summary>
    /// PHẦN 3 — The Nail Combat: chém 4 hướng, Pogo Bounce, Parry.
    ///
    /// Hitbox không dùng GameObject con bật/tắt (dễ lệch 1 frame và tốn SetActive).
    /// Thay vào đó mỗi bước vật lý trong cửa sổ HitboxActiveTime ta quét một OverlapBox
    /// non-alloc — chính xác theo frame, không rác GC, không stutter.
    /// </summary>
    [RequireComponent(typeof(PlayerMovement))]
    [DisallowMultipleComponent]
    public class PlayerCombat : MonoBehaviour
    {
        // ------------------------------------------------------------------
        // PHẦN 3.1 — 4-Directional Nail Slash
        // ------------------------------------------------------------------
        [Header("Nail Timing")]
        public float HitboxActiveTime = 0.08f;
        public float AttackCooldown = 0.25f;
        public int NailDamage = 1;

        [Header("Nail Hitbox (đơn vị world, tương đối so với tâm nhân vật)")]
        public Vector2 HorizontalHitboxSize = new Vector2(1.7f, 1.0f);
        public float HorizontalHitboxOffset = 1.15f;
        public Vector2 VerticalHitboxSize = new Vector2(1.0f, 1.7f);
        public float VerticalHitboxOffset = 1.15f;

        // ------------------------------------------------------------------
        // PHẦN 3.2 — Pogo Bounce
        // ------------------------------------------------------------------
        [Header("Pogo Bounce")]
        public float UpwardBounceForce = 14.0f;
        [Tooltip("Layer chứa EnemyHead / BouncableObject.")]
        public LayerMask BouncableLayers;
        public string EnemyHeadTag = "EnemyHead";
        public string BouncableTag = "BouncableObject";
        [Tooltip("Chặn pogo lặp lại trong cùng một nhịp chém.")]
        public float PogoRefireLock = 0.05f;

        // ------------------------------------------------------------------
        // PHẦN 3.3 — Parry
        // ------------------------------------------------------------------
        [Header("Parry")]
        [Tooltip("Số khung hình vật lý đầu tiên của hitbox được tính là parry.")]
        public int ParryWindowFrames = 2;
        public LayerMask ParryableLayers;
        public int ParrySoulRefund = 11;

        [Header("Targets")]
        public LayerMask EnemyLayers;
        [Tooltip("Vật thể môi trường chặn đòn chém (tường gai, mai rùa...).")]
        public LayerMask SolidLayers;

        [Header("Input Bindings")]
        public KeyCode KeyAttack = KeyCode.Z;
        public KeyCode KeyUp = KeyCode.UpArrow;
        public KeyCode KeyUpAlt = KeyCode.W;
        public KeyCode KeyDown = KeyCode.DownArrow;
        public KeyCode KeyDownAlt = KeyCode.S;

        // ------------------------------------------------------------------
        // Feedback hooks — nối particle / SFX / screen shake trong Inspector.
        // ------------------------------------------------------------------
        [Header("Feedback")]
        public UnityEvent<SlashDirection> OnSlashStarted;
        public UnityEvent<Vector2> OnEnemyHit;
        public UnityEvent<Vector2> OnPogoBounce;
        public UnityEvent<Vector2> OnParry;
        [Tooltip("Cường độ rung màn hình (đơn vị tuỳ hệ thống camera của bạn).")]
        public UnityEvent<float> OnScreenShake;
        public float PogoShakeStrength = 0.18f;
        public float ParryShakeStrength = 0.30f;

        // ------------------------------------------------------------------
        // Public state
        // ------------------------------------------------------------------
        public bool IsAttacking { get; private set; }
        public SlashDirection CurrentSlash { get; private set; }
        public float AttackCooldownTimer => _cooldownTimer;
        public bool HitboxActive => _hitboxTimer > 0f;
        public bool InParryWindow => _hitboxFramesElapsed < ParryWindowFrames && HitboxActive;

        // ------------------------------------------------------------------
        private PlayerMovement _movement;
        private SoulSystem _soul;

        private float _cooldownTimer;
        private float _hitboxTimer;
        private float _pogoLockTimer;
        private int _hitboxFramesElapsed;
        private bool _attackBuffered;
        private float _attackBufferTimer;
        private const float AttackBufferWindow = 0.08f;

        // Non-alloc
        private readonly Collider2D[] _overlapBuffer = new Collider2D[16];
        private readonly HashSet<int> _hitThisSwing = new HashSet<int>();
        private ContactFilter2D _enemyFilter;
        private ContactFilter2D _bounceFilter;
        private ContactFilter2D _parryFilter;

        // ==================================================================
        private void Awake()
        {
            _movement = GetComponent<PlayerMovement>();
            _soul = GetComponent<SoulSystem>();

            _enemyFilter = MakeFilter(EnemyLayers);
            _bounceFilter = MakeFilter(BouncableLayers);
            _parryFilter = MakeFilter(ParryableLayers);
        }

        private static ContactFilter2D MakeFilter(LayerMask mask)
        {
            return new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = mask,
                useTriggers = true      // hitbox địch và projectile thường là trigger
            };
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyAttack)) _attackBufferTimer = AttackBufferWindow;
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;

            if (_cooldownTimer > 0f) _cooldownTimer -= dt;
            if (_pogoLockTimer > 0f) _pogoLockTimer -= dt;
            if (_attackBufferTimer > 0f) _attackBufferTimer -= dt;

            if (_attackBufferTimer > 0f && _cooldownTimer <= 0f && CanAttack())
                BeginSlash();

            if (_hitboxTimer > 0f)
            {
                EvaluateHitbox();
                _hitboxFramesElapsed++;
                _hitboxTimer -= dt;

                if (_hitboxTimer <= 0f)
                {
                    IsAttacking = false;
                    _hitThisSwing.Clear();
                }
            }
        }

        private bool CanAttack()
        {
            // Đang Focus thì không chém. Dash thì CÓ — dash-slash là combo hợp lệ.
            if (_soul != null && _soul.IsFocusing) return false;
            return true;
        }

        // ------------------------------------------------------------------
        // PHẦN 3.1 — chọn hướng chém
        // ------------------------------------------------------------------
        private void BeginSlash()
        {
            bool holdUp = Input.GetKey(KeyUp) || Input.GetKey(KeyUpAlt);
            bool holdDown = Input.GetKey(KeyDown) || Input.GetKey(KeyDownAlt);

            if (holdUp) CurrentSlash = SlashDirection.Up;
            else if (holdDown && !_movement.IsGrounded) CurrentSlash = SlashDirection.Down; // Slash_Down chỉ khi trên không
            else CurrentSlash = SlashDirection.Horizontal;

            IsAttacking = true;
            _hitboxTimer = HitboxActiveTime;
            _cooldownTimer = AttackCooldown;
            _hitboxFramesElapsed = 0;
            _attackBufferTimer = 0f;
            _hitThisSwing.Clear();

            OnSlashStarted?.Invoke(CurrentSlash);
        }

        private void GetHitboxRect(out Vector2 center, out Vector2 size)
        {
            Vector2 origin = transform.position;

            switch (CurrentSlash)
            {
                case SlashDirection.Up:
                    center = origin + Vector2.up * VerticalHitboxOffset;
                    size = VerticalHitboxSize;
                    break;
                case SlashDirection.Down:
                    center = origin + Vector2.down * VerticalHitboxOffset;
                    size = VerticalHitboxSize;
                    break;
                default:
                    center = origin + Vector2.right * (_movement.FacingDirection * HorizontalHitboxOffset);
                    size = HorizontalHitboxSize;
                    break;
            }
        }

        // ------------------------------------------------------------------
        private void EvaluateHitbox()
        {
            GetHitboxRect(out Vector2 center, out Vector2 size);

            // 1) PARRY được kiểm tra TRƯỚC — 2 khung hình đầu tiên có quyền ưu tiên
            //    tuyệt đối, nếu không projectile có thể trúng người chơi cùng bước vật lý.
            if (_hitboxFramesElapsed < ParryWindowFrames)
                TryParry(center, size);

            // 2) POGO — chỉ khi Slash_Down đang hoạt động.
            bool bounced = false;
            if (CurrentSlash == SlashDirection.Down && _pogoLockTimer <= 0f)
                bounced = TryPogo(center, size);

            // 3) Sát thương lên địch.
            TryDamageEnemies(center, size, bounced);
        }

        private void TryParry(Vector2 center, Vector2 size)
        {
            int count = Physics2D.OverlapBox(center, size, 0f, _parryFilter, _overlapBuffer);
            for (int i = 0; i < count; i++)
            {
                Collider2D col = _overlapBuffer[i];
                if (col == null || col.transform.root == transform.root) continue;

                var parryable = col.GetComponentInParent<IParryable>();
                if (parryable != null) parryable.OnParried(transform.position);
                else Destroy(col.gameObject);   // fallback cho projectile "câm"

                // Vô hiệu hoá sát thương nhận vào + hoàn trả Soul.
                _soul?.GrantSoul(ParrySoulRefund);
                _soul?.TriggerParryImmunity();

                OnParry?.Invoke(col.bounds.ClosestPoint(center));
                OnScreenShake?.Invoke(ParryShakeStrength);
                return;         // một parry cho mỗi bước vật lý là đủ
            }
        }

        /// <summary>
        /// PHẦN 3.2 — Nail-Bouncing.
        /// Điều kiện: đang Slash_Down VÀ hitbox chạm collider có layer BouncableLayers
        /// hoặc tag EnemyHead / BouncableObject.
        /// </summary>
        private bool TryPogo(Vector2 center, Vector2 size)
        {
            int count = Physics2D.OverlapBox(center, size, 0f, _bounceFilter, _overlapBuffer);
            Collider2D target = null;

            for (int i = 0; i < count; i++)
            {
                Collider2D col = _overlapBuffer[i];
                if (col == null || col.transform.root == transform.root) continue;
                if (col.CompareTag(EnemyHeadTag) || col.CompareTag(BouncableTag) || IsInLayerMask(col.gameObject.layer, BouncableLayers))
                {
                    target = col;
                    break;
                }
            }

            if (target == null) return false;

            // Ghi đè vận tốc dọc + reset tài nguyên trên không (double jump / dash).
            _movement.ApplyPogoBounce(UpwardBounceForce);
            _pogoLockTimer = PogoRefireLock;

            // Nhịp đánh được reset để có thể pogo liên tiếp — đây là điều làm
            // chuỗi nail-bounce của Hollow Knight khả thi.
            _cooldownTimer = Mathf.Min(_cooldownTimer, AttackCooldown * 0.5f);

            Vector2 point = target.bounds.ClosestPoint(center);
            OnPogoBounce?.Invoke(point);
            OnScreenShake?.Invoke(PogoShakeStrength);
            return true;
        }

        private void TryDamageEnemies(Vector2 center, Vector2 size, bool alreadyBounced)
        {
            int count = Physics2D.OverlapBox(center, size, 0f, _enemyFilter, _overlapBuffer);
            for (int i = 0; i < count; i++)
            {
                Collider2D col = _overlapBuffer[i];
                if (col == null || col.transform.root == transform.root) continue;

                var damageable = col.GetComponentInParent<IDamageable>();
                if (damageable == null || !damageable.IsAlive) continue;

                // Mỗi mục tiêu chỉ ăn một lần cho mỗi nhịp chém, dù hitbox sống nhiều bước vật lý.
                int id = ((Component)damageable).gameObject.GetInstanceID();
                if (!_hitThisSwing.Add(id)) continue;

                Vector2 point = col.bounds.ClosestPoint(center);
                Vector2 normal = ((Vector2)transform.position - point).normalized;
                damageable.TakeDamage(NailDamage, point, normal);

                // PHẦN 4.1 — mỗi cú chém trúng cộng +11 Soul.
                _soul?.GrantSoulOnNailHit();

                OnEnemyHit?.Invoke(point);
                if (!alreadyBounced) OnScreenShake?.Invoke(PogoShakeStrength * 0.5f);
            }
        }

        private static bool IsInLayerMask(int layer, LayerMask mask)
        {
            return (mask.value & (1 << layer)) != 0;
        }

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            if (!Application.isPlaying || !HitboxActive) return;
            GetHitboxRect(out Vector2 c, out Vector2 s);
            Gizmos.color = InParryWindow ? Color.white : new Color(1f, 0.55f, 0.2f, 0.9f);
            Gizmos.DrawWireCube(c, s);
        }
#endif
    }

    /// <summary>
    /// Gắn lên collider phụ ở đỉnh đầu kẻ địch, hoặc lên vật thể môi trường pogo được.
    /// Đặt tag "EnemyHead" hoặc "BouncableObject", hoặc để layer nằm trong BouncableLayers.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class PogoTarget : MonoBehaviour
    {
        [Tooltip("Cho phép ghi đè lực nảy riêng cho vật thể này (<= 0 nghĩa là dùng mặc định).")]
        public float OverrideBounceForce = -1f;
    }
}
