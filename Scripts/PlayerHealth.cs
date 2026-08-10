using UnityEngine;
using UnityEngine.Events;

namespace HollowKit
{
    /// <summary>
    /// Tệp hỗ trợ (ngoài 3 tệp yêu cầu) — Focus cần một nơi để trả HP về, và Dash i-frames
    /// cần một nơi để chặn sát thương. Giữ riêng để PlayerMovement không phải biết gì về máu.
    ///
    /// Ba nguồn miễn nhiễm được gộp tại một chỗ duy nhất:
    ///   1. DashIFrames        (PHẦN 2)
    ///   2. Parry immunity     (PHẦN 3.3)
    ///   3. I-frames sau khi trúng đòn
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerHealth : MonoBehaviour, IDamageable
    {
        [Header("Masks")]
        public int MaxHP = 5;
        public float InvulnerabilityAfterHit = 1.3f;

        [Header("Knockback")]
        public float KnockbackX = 9f;
        public float KnockbackY = 6f;
        public float KnockbackControlLock = 0.22f;

        [Header("Events")]
        public UnityEvent<int> OnDamaged;       // lượng sát thương — SoulSystem lắng nghe để ngắt Focus
        public UnityEvent<int> OnHealed;
        public UnityEvent<int> OnHPChanged;     // HP hiện tại
        public UnityEvent OnDeath;

        public int CurrentHP { get; private set; }
        public bool IsAlive => CurrentHP > 0;
        public bool IsFull => CurrentHP >= MaxHP;
        public bool IsInvulnerable =>
            _invulnTimer > 0f ||
            (_movement != null && _movement.IsInvincible) ||
            (_soul != null && _soul.HasParryImmunity);

        private PlayerMovement _movement;
        private SoulSystem _soul;
        private float _invulnTimer;

        private void Awake()
        {
            _movement = GetComponent<PlayerMovement>();
            _soul = GetComponent<SoulSystem>();
            CurrentHP = MaxHP;
        }

        private void FixedUpdate()
        {
            if (_invulnTimer > 0f) _invulnTimer -= Time.fixedDeltaTime;
        }

        public void TakeDamage(int amount, Vector2 hitPoint, Vector2 hitNormal)
        {
            if (!IsAlive || amount <= 0) return;
            if (IsInvulnerable) return;      // dash i-frame / parry / vừa trúng đòn

            CurrentHP = Mathf.Max(0, CurrentHP - amount);
            _invulnTimer = InvulnerabilityAfterHit;

            // Bắn sự kiện TRƯỚC — SoulSystem cần biết ngay để huỷ Focus trong cùng bước vật lý.
            OnDamaged?.Invoke(amount);
            OnHPChanged?.Invoke(CurrentHP);

            if (_movement != null)
            {
                float dir = Mathf.Sign(transform.position.x - hitPoint.x);
                if (Mathf.Approximately(dir, 0f)) dir = -_movement.FacingDirection;
                _movement.ApplyKnockback(new Vector2(dir * KnockbackX, KnockbackY), KnockbackControlLock);
            }

            if (CurrentHP <= 0) OnDeath?.Invoke();
        }

        public void Heal(int amount)
        {
            if (amount <= 0 || IsFull) return;
            CurrentHP = Mathf.Min(MaxHP, CurrentHP + amount);
            OnHealed?.Invoke(amount);
            OnHPChanged?.Invoke(CurrentHP);
        }

        public void ResetHealth()
        {
            CurrentHP = MaxHP;
            _invulnTimer = 0f;
            OnHPChanged?.Invoke(CurrentHP);
        }
    }
}
